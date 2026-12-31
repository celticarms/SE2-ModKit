namespace SE2ML;

/// <summary>One machine with a designated supply and destination. Runtime IDs expire on unload.</summary>
public sealed record StockRule(long GridId,InventoryKey Supply,InventoryKey Destination,StockTarget Target)
{
    public bool RequirePhysicalPath { get; init; }
}
public sealed record StockStep(string Status,decimal Stock,int Batches=0,RouteStep? Transfer=null);
internal sealed record StockGuard(StockRule Rule,decimal Output,decimal Stored,decimal Multiplier);

public sealed partial class Block
{
    /// <summary>Persist only the recipe, item, quantity and cap. Rebind current inventory keys each session.</summary>
    public void SaveStockTarget(string name,StockTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if(target.Recipe==Guid.Empty || target.Item==Guid.Empty) throw new ArgumentException("Missing recipe or item ID.");
        target.Plan(0,1);
        Settings.Write(name,target);
    }

    public StockTarget? LoadStockTarget(string name) =>
        Settings.TryRead<StockTarget>(name,out var value) && value is { Quantity: >0, BatchLimit: >=1 and <=100 } &&
        value.Recipe!=Guid.Empty && value.Item!=Guid.Empty ? value : null;

    /// <summary>One action per pass. Return output first, then stage ingredients, then enqueue on an idle machine.</summary>
    public Task<StockStep> RunStockRuleAsync(StockRule rule,bool preview=true,CancellationToken token=default) =>
        RunStockRuleAsync(rule,preview,token,false);

    internal async Task<StockStep> RunStockRuleAsync(StockRule rule,bool preview,CancellationToken token,bool deliverOnly)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(rule.Target);
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        var ct=linked.Token;
        ct.ThrowIfCancellationRequested();
        var target=rule.Target;
        var machine=context.GetMachineRecipes(Id);
        if(machine?.InputIndex is not int input || machine.OutputIndex is not int output ||
            !machine.Recipes.Contains(target.Recipe) ||
            !context.RecipeCatalog.Recipes.TryGetValue(target.Recipe,out var recipe) ||
            rule.Destination.BlockId==Id || rule.Supply.BlockId==Id)
            throw new ArgumentException("Choose external inventories and a supported machine recipe.");
        decimal multiplier=UpgradeAccess.Yield(Id);
        decimal yield=recipe.Outputs.Where(i=>i.Item==target.Item).Sum(i=>i.Amount)*multiplier;
        target.Plan(0,yield);
        var queue=await ReadQueueAsync(ct).ConfigureAwait(false);
        if(queue==null) return new("Unavailable",0);
        var scan=await context.ReadGridLogisticsAsync(rule.GridId,ct).ConfigureAwait(false);
        InventoryKey from=new(Id,output),to=new(Id,input);
        if(!scan.IsCurrentGrid || !scan.Bins.TryGetValue(from,out var produced) ||
            !scan.Bins.TryGetValue(to,out var staged) || !scan.Bins.TryGetValue(rule.Supply,out var supply) ||
            !scan.Bins.TryGetValue(rule.Destination,out var destination)) return new("TopologyChanged",0);
        decimal ready=produced.Items.GetValueOrDefault(target.Item);
        decimal stored=destination.Items.GetValueOrDefault(target.Item);
        if(stored>=target.Quantity) return new("Satisfied",stored);
        if(!produced.Peers.Contains(rule.Destination)) return new("Disconnected",stored);
        if(rule.RequirePhysicalPath &&
            await context.FindConveyorPathAsync(rule.GridId,from,rule.Destination,ct).ConfigureAwait(false)==null)
            return new("NoPath",stored);
        async Task<StockStep> Move(InventoryKey a,InventoryKey b,Guid item,decimal amount,string action)
        {
            var result=await scan.TransferCoreAsync(a,b,item,amount,rule.RequirePhysicalPath,preview,ct).ConfigureAwait(false);
            var step=result.Steps.Single();
            return new(step.Status switch { "Connected"=>"Preview"+action,"Moved"=>action,_=>step.Status },stored,0,step);
        }
        if(ready>0)
        {
            decimal amount=target.Quantity-stored;
            if(!context.RecipeCatalog.Items[target.Item].Divisible) amount=decimal.Ceiling(amount);
            return await Move(from,rule.Destination,target.Item,Math.Min(ready,amount),"Deliver").ConfigureAwait(false);
        }
        if(deliverOnly) return new("Changed",stored);
        if(queue.Active!=null || !queue.Waiting.IsEmpty) return new("Busy",stored);
        int batches=target.Plan(stored,yield);
        foreach(var group in recipe.Inputs.GroupBy(i=>i.Item))
        {
            decimal need=group.Sum(i=>i.Amount)*batches-staged.Items.GetValueOrDefault(group.Key);
            if(need<=0) continue;
            if(!supply.Peers.Contains(to)) return new("Disconnected",stored);
            if(rule.RequirePhysicalPath &&
                await context.FindConveyorPathAsync(rule.GridId,rule.Supply,to,ct).ConfigureAwait(false)==null)
                return new("NoPath",stored);
            if(supply.Items.GetValueOrDefault(group.Key)<need) return new("MissingInput",stored);
            return await Move(rule.Supply,to,group.Key,need,"Feed").ConfigureAwait(false);
        }
        if(!scan.IsCurrentGrid) return new("TopologyChanged",stored);
        if(preview) return new("PreviewQueue",stored,batches);
        var after=await QueueOperation(queue,new(target.Recipe,batches),null,ct,new(rule,ready,stored,multiplier)).ConfigureAwait(false);
        return after==null ? new("Refused",stored) : new("Queued",stored,batches);
    }

    /// <summary>Run a live rule until disposed, world shutdown or a detected split or merge. Rebind explicitly after a change.</summary>
    public IDisposable AutomateStock(StockRule rule,TimeSpan interval,Action<StockStep>? report=null)
    {
        ArgumentNullException.ThrowIfNull(rule);
        world.ThrowIfCancellationRequested();
        if(interval<TimeSpan.FromSeconds(1)) throw new ArgumentOutOfRangeException(nameof(interval));
        var revision=context.Revision(rule.GridId);
        IDisposable? job=null;
        job=context.Every(interval,async token=>{
            var step=revision!=context.Revision(rule.GridId) || !Exists
                ? new StockStep("TopologyChanged",0)
                : await RunStockRuleAsync(rule,false,token).ConfigureAwait(false);
            if(step.Status=="TopologyChanged") job?.Dispose();
            report?.Invoke(step);
        });
        return job;
    }
}
