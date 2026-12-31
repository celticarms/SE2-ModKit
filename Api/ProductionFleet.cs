using System.Collections.Immutable;

namespace SE2ML;

public sealed record MachineStep(long MachineId,StockStep Step);
public sealed record FleetReport(string Status,decimal Stored,decimal Pending,ImmutableArray<MachineStep> Machines);

public sealed partial class ModContext
{
    // Serialize cooperative fleet decisions, including independent mods sharing a destination.
    private static readonly SemaphoreSlim fleetGate=new(1,1);

    internal static int[] DivideByOutput(decimal deficit,decimal[] outputs,int limit)
    {
        if(outputs.Length is <1 or >32 || outputs.Any(q=>q<=0) || limit is <1 or >100)
            throw new ArgumentOutOfRangeException(nameof(outputs));
        if(outputs.All(q=>q==outputs[0])) return DivideBatches(deficit,outputs[0],outputs.Length,limit);
        var shares=new int[outputs.Length];
        for(int round=0;round<limit && deficit>0;round++)
            for(int i=0;i<outputs.Length && deficit>0;i++)
            {
                shares[i]++;
                deficit-=outputs[i];
            }
        return shares;
    }

    internal static int[] DivideBatches(decimal deficit,decimal yield,int machines,int limit)
    {
        if(yield<=0 || machines is <1 or >32 || limit is <1 or >100)
            throw new ArgumentOutOfRangeException(nameof(machines));
        int total=(int)Math.Min(machines*limit,decimal.Ceiling(Math.Max(0,deficit)/yield));
        return Enumerable.Range(0,machines).Select(i=>total/machines+(i<total%machines?1:0)).ToArray();
    }

    /// <summary>Share one destination target across up to 32 machines. Counts active, waiting and finished units.</summary>
    public async Task<FleetReport> BalanceStockAsync(StockRule rule,IEnumerable<long> machineIds,
        bool preview=true,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(machineIds);
        var ids=machineIds.Take(33).ToArray();
        var target=rule.Target;
        if(ids.Length is <1 or >32 || ids.Distinct().Count()!=ids.Length ||
            ids.Contains(rule.Supply.BlockId) || ids.Contains(rule.Destination.BlockId))
            throw new ArgumentException("Use distinct machines and external inventories.");
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,token);
        var ct=linked.Token;
        await fleetGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if(!RecipeCatalog.Recipes.TryGetValue(target.Recipe,out var recipe)) throw new ArgumentException("Unknown recipe.");
            decimal yield=recipe.Outputs.Where(o=>o.Item==target.Item).Sum(o=>o.Amount);
            target.Plan(0,yield);
            var machines=new List<(Block Block,InventoryKey Output,QueueSnapshot Queue)>();
            foreach(long id in ids)
            {
                if(Block(id) is not {} block || block.Info.GridId!=rule.GridId ||
                    GetMachineRecipes(id) is not {OutputIndex:int output,InputIndex:not null} machine ||
                    !machine.Recipes.Contains(target.Recipe) || await block.ReadQueueAsync(ct).ConfigureAwait(false) is not {} q)
                    return new("Unavailable",0,0,[]);
                machines.Add((block,new(id,output),q));
            }
            var stock=await ReadGridLogisticsAsync(rule.GridId,ct).ConfigureAwait(false);
            if(!stock.IsCurrentGrid || !stock.Bins.TryGetValue(rule.Destination,out var store) ||
                !stock.Bins.ContainsKey(rule.Supply) || machines.Any(m=>!stock.Bins.ContainsKey(m.Output)))
                return new("TopologyChanged",0,0,[]);
            decimal stored=store.Items.GetValueOrDefault(target.Item);
            decimal ready=machines.Sum(m=>stock.Bins[m.Output].Items.GetValueOrDefault(target.Item));
            decimal pending=ready+machines.Sum(m=>m.Queue.CountBatches(target.Recipe)*yield*UpgradeAccess.Yield(m.Block.Id));
            if(stored>=target.Quantity) return new("Satisfied",stored,pending,[]);
            var steps=ImmutableArray.CreateBuilder<MachineStep>();
            var idle=machines.Where(m=>m.Queue.Active==null && m.Queue.Waiting.IsEmpty).ToArray();
            if(ready>0)
            {
                // Only deliver in this pass. Recalculate after output moves or other machines finish.
                foreach(var m in machines.Where(m=>stock.Bins[m.Output].Items.GetValueOrDefault(target.Item)>0))
                {
                    if(!stock.IsCurrentGrid) return new("TopologyChanged",stored,pending,steps.ToImmutable());
                    var result=await m.Block.RunStockRuleAsync(rule,preview,ct,true).ConfigureAwait(false);
                    steps.Add(new(m.Block.Id,result));
                }
            }
            else if(idle.Length>0)
            {
                var shares=DivideByOutput(target.Quantity-stored-pending,idle.Select(m=>yield*UpgradeAccess.Yield(m.Block.Id)).ToArray(),target.BatchLimit);
                for(int i=0;i<idle.Length;i++)
                {
                    if(shares[i]==0) continue;
                    if(!stock.IsCurrentGrid) return new("TopologyChanged",stored,pending,steps.ToImmutable());
                    var local=rule with {Target=target with {BatchLimit=shares[i]}};
                    var step=await idle[i].Block.RunStockRuleAsync(local,preview,ct).ConfigureAwait(false);
                    steps.Add(new(idle[i].Block.Id,step));
                }
            }
            return new(steps.Count==0?"Pending":preview?"Preview":"Processed",stored,pending,steps.ToImmutable());
        }
        finally { fleetGate.Release(); }
    }
}
