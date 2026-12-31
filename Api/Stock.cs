namespace SE2ML;

public sealed record ProductionDecision(string Status,int Batches,decimal Stock,decimal Target);
public sealed record StockTarget(Guid Recipe,Guid Item,decimal Quantity,int BatchLimit=1)
{
    internal int Plan(decimal stock,decimal yield)
    {
        if(Quantity<=0 || BatchLimit is <1 or >100 || yield<=0 || stock<0)
            throw new ArgumentOutOfRangeException(nameof(Quantity));
        if(stock>=Quantity) return 0;
        return (int)Math.Min(BatchLimit,decimal.Ceiling((Quantity-stock)/yield));
    }
}

public sealed partial class Block
{
    public async Task<ProductionDecision> RestockAsync(StockTarget target,bool preview=true,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(target);
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        var ct=linked.Token;
        ct.ThrowIfCancellationRequested();
        var machine=context.GetMachineRecipes(Id);
        if(machine?.OutputIndex is not int output || !machine.Recipes.Contains(target.Recipe) ||
            !context.RecipeCatalog.Recipes.TryGetValue(target.Recipe,out var recipe) ||
            recipe.Outputs.FirstOrDefault(o=>o.Item==target.Item).Amount is not >0)
            throw new ArgumentException("Choose an output of a supported recipe on a machine with an output inventory.");
        var inventory=context.GetInventory(new(Id,output))??throw new InvalidOperationException("Output inventory unavailable.");
        var stock=inventory.GetAmount(target.Item);
        var batches=target.Plan(stock,recipe.Outputs.First(o=>o.Item==target.Item).Amount*UpgradeAccess.Yield(Id));
        ProductionDecision Result(string status,int n=0)=>new(status,n,stock,target.Quantity);
        if(batches==0) return Result("Satisfied");
        if(!CanEditProperties) return Result("Denied");
        var queue=await ReadQueueAsync(ct).ConfigureAwait(false);
        if(queue==null) return Result("Unavailable");
        if(queue.Active!=null || !queue.Waiting.IsEmpty) return Result("Busy");
        if(preview) return Result("Planned",batches);
        if(context.GetInventory(inventory.Key)?.GetAmount(target.Item)!=stock) return Result("Changed");
        return await AppendAsync(queue,target.Recipe,batches,ct).ConfigureAwait(false)==null ?
            Result("Refused") : Result("Queued",batches);
    }

    public IDisposable MaintainStock(StockTarget target,TimeSpan interval,Action<ProductionDecision>? report=null)
    {
        world.ThrowIfCancellationRequested();
        if(interval<TimeSpan.FromSeconds(1)) throw new ArgumentOutOfRangeException(nameof(interval));
        return context.Every(interval,async token=>
        {
            var result=await RestockAsync(target,false,token).ConfigureAwait(false);
            report?.Invoke(result);
        });
    }

    public async Task<bool> TrialRecipeAsync(Guid recipe,CancellationToken token=default)
    {
        if(!CanEditProperties || context.Session?.LocalPlayerId is not long player ||
            Volatile.Read(ref Operations.RecipeTrial) is not {} trial) return false;
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        return (await trial(Id,recipe,player,linked.Token).ConfigureAwait(false)).Accepted;
    }
}

internal static partial class Operations
{
    internal static Func<long,Guid,long,CancellationToken,Task<CraftState>>? RecipeTrial;
    internal static Func<RouteRequest,CancellationToken,Task<InventoryTrial?>>? RouteTrial;
}

public sealed partial class ModContext
{
    public async Task<InventoryTrial?> TrialRouteAsync(InventoryKey from,InventoryKey to,Guid item,CancellationToken token=default)
    {
        if(from.BlockId==to.BlockId || Block(from.BlockId)?.CanEditProperties!=true ||
            Block(to.BlockId)?.CanEditProperties!=true || Session?.LocalPlayerId is not long player ||
            Volatile.Read(ref Operations.RouteTrial) is not {} trial) return null;
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,token);
        return await trial(new(from,[to],item,1,false,player),linked.Token).ConfigureAwait(false);
    }
}
