using System.Collections.Immutable;

namespace SE2ML;

/// <summary>Directed from the supplying grid to the consuming grid. Only Imports may leave Buffer.</summary>
public sealed record ProductionSupplier(ConnectorPair Dock,InventoryKey Buffer,ImmutableArray<Guid> Imports,
    ImmutableArray<ProductionStage> Stages,float ReserveMW=0)
{
    /// <summary>Allow another reciprocal connector pair between these same two grids.</summary>
    public bool AutoDetect { get; init; }

    internal void Validate(ProductionSchedule plan)
    {
        if(Dock.RemoteGrid!=plan.GridId || Dock.LocalGrid<=0 || Dock.LocalGrid==plan.GridId ||
           Imports.IsDefaultOrEmpty || Imports.Length>64 || Imports.Contains(Guid.Empty) ||
           Imports.Distinct().Count()!=Imports.Length || plan.Stages.Any(s=>Imports.Contains(s.Product)) ||
           Stages.IsDefault || !float.IsFinite(ReserveMW) || ReserveMW<0)
            throw new ArgumentException("Use one inbound connector pair and distinct imports without local producers.");
        if(!Stages.IsEmpty)
            new ProductionSchedule(Dock.LocalGrid,Buffer,Buffer,Stages,[new("Check",Stages[0].Product,1)],ReserveMW).Ranked();
    }
}

public sealed partial class ModContext
{
    private static bool IsAction(string status)=>status is "Deliver" or "Feed" or "Queued" or
        "PreviewDeliver" or "PreviewFeed" or "PreviewQueue" or "Resupply" or "PreviewResupply";

    private async Task<OrderReport> SupplyAsync(ProductionSchedule plan,ProductionSupplier supplier,GridStock home,GridStock source,
        ProductionOrder order,Guid item,decimal missing,bool preview,CancellationToken ct)
    {
        var pair=supplier.Dock;
        OrderReport State(string status)=>new(order.Name,order.Priority,0,order.Target,status,pair.LocalBlock,item,missing);
        if(GetConnectorPair(pair.LocalBlock)!=pair) return State("DockChanged");

        if(!source.IsCurrentGrid || !home.IsCurrentGrid || !source.Bins.TryGetValue(supplier.Buffer,out var bin))
            return State("TopologyChanged");
        var available=bin.Items.GetValueOrDefault(item);
        if(available<=0)
        {
            if(!supplier.Stages.Any(s=>s.Product==item)) return State("MissingSupply");
            var request=order with { Product=item,Target=missing };
            var upstream=new ProductionSchedule(pair.LocalGrid,supplier.Buffer,supplier.Buffer,
                supplier.Stages,[request],supplier.ReserveMW){RequirePhysicalPath=plan.RequirePhysicalPath};
            var report=await RunCoreAsync(upstream,[request],preview,ct).ConfigureAwait(false);
            return report.Orders[0];
        }
        if(!RecipeCatalog.Items[item].Divisible) missing=decimal.Ceiling(missing);
        if(Block(supplier.Buffer.BlockId)?.CanEditProperties!=true) return State("Unavailable");
        var route=await RouteConnectorAsync(pair,supplier.Buffer,plan.Buffer,item,Math.Min(available,missing),preview,ct)
            .ConfigureAwait(false);
        return State(route.Steps.Single().Status switch
        {
            "Moved"=>"Resupply","Connected"=>"PreviewResupply",var other=>other
        });
    }
}
