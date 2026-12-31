using System.Collections.Immutable;

namespace SE2ML;

public sealed partial class ModContext
{
    /// <summary>Live reciprocal pairs directed into a factory. Discovery grants no access.</summary>
    public ImmutableArray<ConnectorPair> GetInboundDocks(long factoryGrid)
    {
        if(factoryGrid<=0) throw new ArgumentOutOfRangeException(nameof(factoryGrid));
        return GetBlocks().Where(b=>b.GridId==factoryGrid && GetConnectionKind(b.Id)==ConnectionKind.Connector)
            .Select(b=>GetConnectorPair(b.Id)).OfType<ConnectorPair>()
            .Select(p=>new ConnectorPair(p.RemoteBlock,p.LocalBlock,p.RemoteGrid,p.LocalGrid))
            .OrderBy(p=>p.LocalGrid).ThenBy(p=>p.LocalBlock).ToImmutableArray();
    }

    internal static ConnectorPair? SelectDock(ProductionSupplier source,ConnectorPair? current,
        IEnumerable<ConnectorPair> inbound)
    {
        if(current==source.Dock) return current;
        return source.AutoDetect ? inbound.FirstOrDefault(d=>d.LocalGrid==source.Dock.LocalGrid &&
            d.RemoteGrid==source.Dock.RemoteGrid) : null;
    }

    // Only touched under fleetGate. Keep one rotation per factory and product.
    private readonly Dictionary<(long Grid,Guid Item),long> lastDispatch=new();
    private sealed record Candidate(ProductionSupplier Source,GridStock Stock,decimal Available,decimal Ready,
        decimal Pending,bool Staged,bool Busy,decimal Yield);

    internal static decimal SupplierShare(decimal missing,decimal pending,decimal yield,int producers)
    {
        if(yield<=0 || producers<1) throw new ArgumentOutOfRangeException(nameof(producers));
        return decimal.Ceiling(Math.Max(0,missing-pending)/yield/producers)*yield;
    }

    private async Task<OrderReport> BalanceSupplyAsync(ProductionSchedule plan,GridStock home,ProductionOrder order,
        Guid item,decimal missing,bool preview,CancellationToken ct)
    {
        var links=plan.Sources.Where(s=>s.Imports.Contains(item)).ToArray();
        var docks=links.Any(s=>s.AutoDetect)?GetInboundDocks(plan.GridId):[];
        var candidates=new List<Candidate>();
        bool broken=false;
        foreach(var configured in links)
        {
            var (pair,path)=await SelectDockPathAsync(configured,plan.Buffer,docks,ct).ConfigureAwait(false);
            if(pair==null) continue;
            if(path==null){broken=true;continue;}
            var source=configured with {Dock=pair};
            var stock=await ReadGridLogisticsAsync(pair.LocalGrid,ct).ConfigureAwait(false);
            if(!stock.IsCurrentGrid || !stock.Bins.TryGetValue(source.Buffer,out var bin)) continue;
            decimal available=bin.Items.GetValueOrDefault(item),ready=0,pending=0,yield=0;
            bool busy=false,staged=false;
            if(source.Stages.FirstOrDefault(s=>s.Product==item) is {} stage &&
                GetMachineRecipes(stage.MachineId) is { InputIndex:int input,OutputIndex:int output } &&
                stock.Bins.TryGetValue(new(stage.MachineId,output),out var produced) &&
                stock.Bins.TryGetValue(new(stage.MachineId,input),out var supplied) &&
                RecipeCatalog.Recipes.TryGetValue(stage.Recipe,out var recipe) &&
                Block(stage.MachineId) is {} machine && await machine.ReadQueueAsync(ct).ConfigureAwait(false) is {} queue)
            {
                if(available<=0 && plan.RequirePhysicalPath &&
                   (await FindConveyorPathAsync(pair.LocalGrid,new(stage.MachineId,output),source.Buffer,ct).ConfigureAwait(false)==null ||
                    produced.Items.GetValueOrDefault(item)==0 &&
                    await FindConveyorPathAsync(pair.LocalGrid,source.Buffer,new(stage.MachineId,input),ct).ConfigureAwait(false)==null))
                {
                    broken=true;
                    continue;
                }
                yield=recipe.Outputs.Where(o=>o.Item==item).Sum(o=>o.Amount)*UpgradeAccess.Yield(stage.MachineId);
                ready=produced.Items.GetValueOrDefault(item);
                pending=queue.CountBatches(stage.Recipe)*yield;
                busy=queue.Active!=null || !queue.Waiting.IsEmpty;
                staged=recipe.Inputs.Any(i=>supplied.Items.GetValueOrDefault(i.Item)>0);
            }
            candidates.Add(new(source,stock,available,ready,pending,staged,busy,yield));
        }
        OrderReport Hold(string reason)=>new(order.Name,order.Priority,0,order.Target,reason,null,item,missing);
        if(candidates.Count==0) return Hold(broken?"NoDockPath":"DockChanged");
        var key=(plan.GridId,item);
        var last=lastDispatch.GetValueOrDefault(key);
        var pendingTotal=candidates.Sum(c=>c.Pending);
        int idle=candidates.Count(c=>!c.Busy && c.Yield>0);
        OrderReport? blocked=null;
        foreach(var c in candidates.OrderByDescending(c=>c.Available>0).ThenByDescending(c=>c.Ready>0)
            .ThenByDescending(c=>c.Staged).ThenBy(c=>c.Source.Dock.LocalGrid<=last).ThenBy(c=>c.Source.Dock.LocalGrid))
        {
            var target=missing;
            if(c.Available<=0 && c.Ready<=0 && c.Yield>0)
            {
                if(c.Busy || pendingTotal>=missing){blocked??=Hold("Busy");continue;}
                target=Math.Min(missing,SupplierShare(missing,pendingTotal,c.Yield,Math.Max(1,idle)));
            }
            var step=await SupplyAsync(plan,c.Source,home,c.Stock,order,item,target,preview,ct).ConfigureAwait(false);
            if(IsAction(step.Status))
            {
                if(!preview && step.Status is "Queued" or "Resupply")
                {
                    if(lastDispatch.Count>=1024) lastDispatch.Clear();
                    lastDispatch[key]=c.Source.Dock.LocalGrid;
                }
                return step;
            }
            blocked??=c.Source.AutoDetect && step.Status=="TopologyChanged" ? Hold("SupplierOffline") : step;
        }
        return blocked??Hold("MissingSupply");
    }
}
