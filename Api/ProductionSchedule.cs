using System.Collections.Immutable;

namespace SE2ML;

/// <summary>One explicit producer and recipe for a product. BatchLimit also limits staged inputs.</summary>
public sealed record ProductionStage(long MachineId,Guid Recipe,Guid Product,int BatchLimit=4);
public sealed record ProductionOrder(string Name,Guid Product,decimal Target,int Priority=0);
public sealed record ProductionSchedule(long GridId,InventoryKey Buffer,InventoryKey Destination,
    ImmutableArray<ProductionStage> Stages,ImmutableArray<ProductionOrder> Orders,float ReserveMW=0)
{
    public ProductionSupplier? Supplier { get; init; }
    public ImmutableArray<ProductionSupplier> Suppliers { get; init; }=[];
    internal IEnumerable<ProductionSupplier> Sources=>Supplier==null?Suppliers:Suppliers.Prepend(Supplier);
    public bool RequirePhysicalPath { get; init; }

    internal ProductionOrder[] Ranked()
    {
        if(GridId<=0 || !float.IsFinite(ReserveMW) || ReserveMW<0 || Stages.IsDefaultOrEmpty || Orders.IsDefaultOrEmpty ||
            Stages.Length>64 || Orders.Length>64 || Stages.Select(s=>s.Product).Distinct().Count()!=Stages.Length ||
            Stages.Any(s=>s.BatchLimit is <1 or >100 || s.MachineId==Buffer.BlockId || s.MachineId==Destination.BlockId) ||
            Orders.Any(o=>o.Target<=0 || string.IsNullOrWhiteSpace(o.Name) || !Stages.Any(s=>s.Product==o.Product)) ||
            Orders.Select(o=>o.Product).Distinct().Count()!=Orders.Length)
            throw new ArgumentException("Use a nonnegative power reserve, external bins and one producer and order per product.");
        if(Suppliers.IsDefault || Sources.Count()>8 || Sources.Select(s=>s.Dock.LocalGrid).Distinct().Count()!=Sources.Count())
            throw new ArgumentException("Configure up to eight distinct supplier grids.");
        foreach(var source in Sources) source.Validate(this);
        return Orders.OrderByDescending(o=>o.Priority).ToArray();
    }
}

public sealed record OrderReport(string Name,int Priority,decimal Stored,decimal Target,string Status,
    long? MachineId=null,Guid? Product=null,decimal Missing=0);
public sealed record ProductionReport(long GridId,float? HeadroomMW,float ReserveMW,ImmutableArray<OrderReport> Orders);

public sealed partial class ModContext
{
    internal static string? ResourceHold(float? headroom,float reserve,IEnumerable<ResourceInput> inputs)
    {
        var power=inputs.Where(i=>i.Resource=="Electricity").ToArray();
        if(headroom==null || !float.IsFinite(headroom.Value) || power.Length==0) return "NoPowerSample";
        if(inputs.Any(i=>(i.Required>0 || i.Resource=="Electricity") && !i.IsPowered)) return "UnderSupplied";
        return headroom.Value<reserve+power.Sum(i=>Math.Max(0,i.Capacity-i.Current)) ? "PowerReserve" : null;
    }

    /// <summary>Preview by default. Issues at most one feed, queue or delivery action per call.</summary>
    public async Task<ProductionReport> RunScheduleAsync(ProductionSchedule schedule,bool preview=true,CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        var ranked=schedule.Ranked();
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,token);
        var ct=linked.Token;
        await fleetGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await RunCoreAsync(schedule,ranked,preview,ct).ConfigureAwait(false);
        }
        finally { fleetGate.Release(); }
    }

    private async Task<ProductionReport> RunCoreAsync(ProductionSchedule schedule,ProductionOrder[] ranked,bool preview,CancellationToken ct)
    {
        var stock=await ReadGridLogisticsAsync(schedule.GridId,ct).ConfigureAwait(false);
        var power=GetGridResources(schedule.GridId).FirstOrDefault(r=>r.Name=="Electricity")?.Headroom;
        var stages=schedule.Stages.ToDictionary(s=>s.Product);
        var reports=ImmutableArray.CreateBuilder<OrderReport>();
        bool issued=false;
        decimal Count(InventoryKey bin,Guid item)=>stock.Bins[bin].Items.GetValueOrDefault(item);
        bool valid=stock.IsCurrentGrid && stock.Bins.ContainsKey(schedule.Destination) && stock.Bins.ContainsKey(schedule.Buffer);
        foreach(var order in ranked)
        {
            ct.ThrowIfCancellationRequested();
            decimal stored=valid?Count(schedule.Destination,order.Product):0;
            OrderReport Result(string status,ProductionStage? stage=null,Guid? item=null,decimal missing=0)=>
                new(order.Name,order.Priority,stored,order.Target,status,stage?.MachineId,item??stage?.Product,missing);
            async Task<OrderReport> Produce(Guid product,decimal target,InventoryKey destination,HashSet<Guid> visiting)
            {
                if(!visiting.Add(product)) return Result("Cycle",item:product);
                if(!stages.TryGetValue(product,out var stage))
                {
                    var missing=target-Count(destination,product);
                    if(!schedule.Sources.Any(s=>s.Imports.Contains(product)))
                        return Result("MissingInput",item:product,missing:missing);
                    var next=await BalanceSupplyAsync(schedule,stock,order,product,missing,preview,ct).ConfigureAwait(false);
                    issued=IsAction(next.Status);
                    return next with { Stored=stored,Target=order.Target };
                }
                var id=stage.MachineId;
                if(Block(id) is not {} block || block.Info.GridId!=schedule.GridId ||
                    GetMachineRecipes(id) is not {InputIndex:int input,OutputIndex:int output} machine ||
                    !machine.Recipes.Contains(stage.Recipe) || !RecipeCatalog.Recipes.TryGetValue(stage.Recipe,out var recipe) ||
                    !stock.Bins.ContainsKey(new(id,input)) || !stock.Bins.ContainsKey(new(id,output)))
                    return Result("Unavailable",stage);
                decimal yield=recipe.Outputs.Where(o=>o.Item==product).Sum(o=>o.Amount)*UpgradeAccess.Yield(id);
                if(yield<=0) return Result("WrongRecipe",stage);
                var goal=new StockTarget(stage.Recipe,product,target,stage.BatchLimit);
                bool deliver=Count(new(id,output),product)>0;
                if(schedule.RequirePhysicalPath)
                {
                    if(await FindConveyorPathAsync(schedule.GridId,new(id,output),destination,ct).ConfigureAwait(false)==null)
                        return Result("NoOutputPath",stage);
                    if(!deliver && await FindConveyorPathAsync(schedule.GridId,schedule.Buffer,new(id,input),ct).ConfigureAwait(false)==null)
                        return Result("NoInputPath",stage);
                }
                if(!deliver)
                {
                    var queue=await block.ReadQueueAsync(ct).ConfigureAwait(false);
                    if(queue==null) return Result("Unavailable",stage);
                    if(queue.Active!=null || !queue.Waiting.IsEmpty) return Result("Busy",stage);
                    int batches=goal.Plan(Count(destination,product),yield);
                    foreach(var group in recipe.Inputs.GroupBy(i=>i.Item))
                    {
                        decimal need=group.Sum(i=>i.Amount)*batches-Count(new(id,input),group.Key);
                        if(need>Count(schedule.Buffer,group.Key))
                            return await Produce(group.Key,need,schedule.Buffer,visiting).ConfigureAwait(false);
                    }
                    if(ResourceHold(power,schedule.ReserveMW,GetResourceInputs(id)) is {} reason)
                        return Result(reason,stage);
                }
                if(!stock.IsCurrentGrid) return Result("TopologyChanged",stage);
                var rule=new StockRule(schedule.GridId,schedule.Buffer,destination,goal)
                    {RequirePhysicalPath=schedule.RequirePhysicalPath};
                var step=await block.RunStockRuleAsync(rule,preview,ct,deliver).ConfigureAwait(false);
                issued=IsAction(step.Status);
                return Result(step.Status,stage);
            }
            reports.Add(!valid || !stock.IsCurrentGrid ? Result("TopologyChanged") :
                stored>=order.Target ? Result("Satisfied") : issued ? Result("Waiting") :
                await Produce(order.Product,order.Target,schedule.Destination,[]).ConfigureAwait(false));
        }
        return new(schedule.GridId,power,schedule.ReserveMW,reports.ToImmutable());
    }

    internal static ProductionReport MarkOffline(ProductionReport report,IEnumerable<Guid> imports)
    {
        var expected=imports.ToHashSet();
        return report with { Orders=report.Orders.Select(o=>o.Status=="MissingInput" &&
            o.Product is Guid item && expected.Contains(item) ? o with {Status="SupplierOffline"} : o).ToImmutableArray() };
    }

    public IDisposable ScheduleProduction(ProductionSchedule schedule,TimeSpan interval,Action<ProductionReport> report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if(interval<TimeSpan.FromSeconds(1)) throw new ArgumentOutOfRangeException(nameof(interval));
        var orders=schedule.Ranked();
        var revision=Revision(schedule.GridId);
        var remotes=schedule.Sources.ToDictionary(s=>s.Dock.LocalGrid,s=>Revision(s.Dock.LocalGrid));
        IDisposable? job=null;
        job=Every(interval,async ct=>{
            bool Current(ProductionSupplier s)=>remotes[s.Dock.LocalGrid]==Revision(s.Dock.LocalGrid);
            var active=schedule with
            {
                Supplier=schedule.Supplier is {} single && Current(single)?single:null,
                Suppliers=schedule.Suppliers.Where(Current).ToImmutableArray()
            };
            var update=Revision(schedule.GridId)!=revision || schedule.Sources.Any(s=>!s.AutoDetect && !Current(s)) ?
                new ProductionReport(schedule.GridId,null,schedule.ReserveMW,
                    orders.Select(o=>new OrderReport(o.Name,o.Priority,0,o.Target,"TopologyChanged")).ToImmutableArray()) :
                await RunScheduleAsync(active,false,ct).ConfigureAwait(false);
            if(active.Sources.Count()!=remotes.Count)
                update=MarkOffline(update,schedule.Sources.SelectMany(s=>s.Imports));
            if(update.Orders.Any(o=>o.Status=="TopologyChanged")) job?.Dispose();
            report(update);
        });
        return job;
    }
}
