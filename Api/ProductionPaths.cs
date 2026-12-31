using System.Collections.Immutable;

namespace SE2ML;

public sealed record ProductionPath(long GridId,long BlockId,string Leg,ConveyorPath? Path)
{
    public bool Connected=>Path!=null;
}

public sealed partial class ModContext
{
    private async Task<(ConnectorPair? Dock,ConveyorPath? Path)> SelectDockPathAsync(
        ProductionSupplier source,InventoryKey destination,ImmutableArray<ConnectorPair> docks,CancellationToken ct)
    {
        var pair=SelectDock(source,GetConnectorPair(source.Dock.LocalBlock),docks);
        if(pair==null) return (null,null);
        var path=await FindDockPathAsync(pair,source.Buffer,destination,ct).ConfigureAwait(false);
        if(path!=null || !source.AutoDetect) return (pair,path);
        foreach(var other in docks.Where(d=>d!=pair && d.LocalGrid==pair.LocalGrid && d.RemoteGrid==pair.RemoteGrid))
        {
            path=await FindDockPathAsync(other,source.Buffer,destination,ct).ConfigureAwait(false);
            if(path!=null) return (other,path);
        }
        return (pair,null);
    }

    /// <summary>Read-only physical checks, including idle stages and a connector path per configured supplier.</summary>
    public async Task<ImmutableArray<ProductionPath>> ValidateProductionPathsAsync(ProductionSchedule schedule,
        CancellationToken token=default)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        schedule.Ranked();
        var results=ImmutableArray.CreateBuilder<ProductionPath>();
        async Task Check(long grid,InventoryKey buffer,InventoryKey destination,ProductionStage stage)
        {
            token.ThrowIfCancellationRequested();
            var id=stage.MachineId;
            var machine=GetMachineRecipes(id);
            var input=machine?.InputIndex is int i ?
                await FindConveyorPathAsync(grid,buffer,new(id,i),token).ConfigureAwait(false) : null;
            results.Add(new(grid,id,"Input",input));
            var output=machine?.OutputIndex is int o ?
                await FindConveyorPathAsync(grid,new(id,o),destination,token).ConfigureAwait(false) : null;
            results.Add(new(grid,id,"Output",output));
        }
        foreach(var stage in schedule.Stages)
        {
            bool final=schedule.Orders.Any(o=>o.Product==stage.Product);
            await Check(schedule.GridId,schedule.Buffer,final?schedule.Destination:schedule.Buffer,stage).ConfigureAwait(false);
            if(final && schedule.Destination!=schedule.Buffer && schedule.Stages.Any(s=>
                RecipeCatalog.Recipes.TryGetValue(s.Recipe,out var recipe) && recipe.Inputs.Any(i=>i.Item==stage.Product)))
            {
                var path=GetMachineRecipes(stage.MachineId)?.OutputIndex is int index ?
                    await FindConveyorPathAsync(schedule.GridId,new(stage.MachineId,index),schedule.Buffer,token).ConfigureAwait(false) : null;
                results.Add(new(schedule.GridId,stage.MachineId,"Intermediate",path));
            }
        }
        var docks=GetInboundDocks(schedule.GridId);
        foreach(var source in schedule.Sources)
        {
            var (pair,path)=await SelectDockPathAsync(source,schedule.Buffer,docks,token).ConfigureAwait(false);
            results.Add(new(source.Dock.LocalGrid,pair?.LocalBlock??source.Dock.LocalBlock,"Dock",path));
            foreach(var stage in source.Stages)
                await Check(source.Dock.LocalGrid,source.Buffer,source.Buffer,stage).ConfigureAwait(false);
        }
        return results.ToImmutable();
    }
}
