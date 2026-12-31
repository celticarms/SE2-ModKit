using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using System.Collections.Immutable;
using Keen.Game2.Simulation.WorldObjects.Items;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private Task<ConveyorPath?> FindPath(long gridId,InventoryKey source,InventoryKey destination,CancellationToken token)
        => WithInventories<ConveyorPath?>(map=>
            map.TryGetValue(source,out var a) && map.TryGetValue(destination,out var b)
                ? PhysicalPath(gridId,source,destination,a,b,token) : null,gridId,token);

    private ConveyorPath? PhysicalPath(long gridId,InventoryKey source,InventoryKey destination,
        InventoryComponent a,InventoryComponent b,CancellationToken token)
    {
        if(
            !entityGrids.TryGetValue(gridId,out var grid) ||
            grid.Grid.Entity.TryGet<ConveyorSystemComponent>() is not {} system) return null;
        var graph=system.ConveyorGraph;
        if(!graph.IsInventoryRegistered(a) || !graph.IsInventoryRegistered(b)) return null;
        int start=graph.GetNodeByInventory(a),end=graph.GetNodeByInventory(b);
        if(!graph.GetNode(start).IsEnabled || !graph.GetNode(end).IsEnabled) return null;
        IEnumerable<int> Adjacent(int id)
        {
            var node=graph.GetNode(id);
            if(node.Edges==null) yield break;
            foreach(var edge in node.Edges)
                if(edge.Value.IsEnabledMultiplicity>0 && graph.GetNode(edge.Key).IsEnabled)
                    yield return edge.Key;
        }
        var path=ConveyorSearch.Shortest(start,end,Adjacent,token);
        if(path.Length==0) return null;
        return new(source,destination,path.Select(i=>{
            var node=graph.GetNode(i);
            return new ConveyorHop(i,RayEntity(node.Owner),node.FilterDecoration.HasValue);
        }).ToImmutableArray());
    }
}
