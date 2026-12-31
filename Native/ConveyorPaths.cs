using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.Items;
using System.Collections.Immutable;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private Task<ConveyorPath?> FindPath(long gridId,InventoryKey source,InventoryKey destination,ConnectorPair? dock,CancellationToken token)
        => WithInventories<ConveyorPath?>(map=>
            map.TryGetValue(source,out var a) && map.TryGetValue(destination,out var b)
                ? PhysicalPath(gridId,source,destination,a,b,token,dock) : null,gridId==0?null:gridId,token);

    private bool DockMatches(ConnectorPair dock,long player) =>
        connections.TryGetValue(dock.LocalBlock,out var local) &&
        connections.TryGetValue(dock.RemoteBlock,out var remote) &&
        CanWrite(dock.LocalBlock,player) && CanWrite(dock.RemoteBlock,player) &&
        ConnectorPair.Match(ReadConnection(dock.LocalBlock,local),ReadConnection(dock.RemoteBlock,remote))==dock;

    private readonly record struct Vertex(ConveyorSystemComponent System,int Index);

    private ConveyorPath? PhysicalPath(long gridId,InventoryKey source,InventoryKey destination,
        InventoryComponent a,InventoryComponent b,CancellationToken token,ConnectorPair? dock=null)
    {
        var systems=new Dictionary<ConveyorSystemComponent,long>();
        ConveyorSystemComponent? SystemFor(long blockId)
        {
            if(!renderBlocks.TryGetValue(blockId,out var block) ||
                !grids.TryGetValue(block.Grid,out var key) || gridId!=0 && key.Id!=gridId ||
                block.Grid.Entity.TryGet<ConveyorSystemComponent>() is not {} system) return null;
            systems[system]=key.Id;
            return system;
        }
        var first=SystemFor(source.BlockId);
        var last=SystemFor(destination.BlockId);
        if(first==null || last==null || !first.ConveyorGraph.IsInventoryRegistered(a) ||
            !last.ConveyorGraph.IsInventoryRegistered(b)) return null;
        if(dock!=null && (systems[first]!=dock.LocalGrid || systems[last]!=dock.RemoteGrid)) return null;
        var start=new Vertex(first,first.ConveyorGraph.GetNodeByInventory(a));
        var end=new Vertex(last,last.ConveyorGraph.GetNodeByInventory(b));
        if(!first.ConveyorGraph.GetNode(start.Index).IsEnabled || !last.ConveyorGraph.GetNode(end.Index).IsEnabled) return null;

        IEnumerable<Vertex> Adjacent(Vertex current)
        {
            var graph=current.System.ConveyorGraph;
            var node=graph.GetNode(current.Index);
            if(node.Edges!=null)
                foreach(var edge in node.Edges)
                    if(edge.Value.IsEnabledMultiplicity>0 && graph.GetNode(edge.Key).IsEnabled)
                        yield return new(current.System,edge.Key);
            if(gridId!=0 || node.LinkDecoration is not int index) yield break;
            var link=graph.GetLink(index);
            var other=link.OtherSystem;
            if(other==null || other.Entity.TryGet<Keen.Game2.Simulation.WorldObjects.CubeGrids.CubeGridComponent>() is not {} grid ||
                !grids.TryGetValue(grid,out var key)) yield break;
            var peer=other.ConveyorGraph.GetNode(link.OtherNodeId);
            if(!peer.IsEnabled || peer.LinkDecoration is not int reverse) yield break;
            var back=other.ConveyorGraph.GetLink(reverse);
            if(back.OtherSystem!=current.System || back.OtherNodeId!=current.Index) yield break;
            if(dock!=null && (RayEntity(node.Owner)!=dock.LocalBlock || RayEntity(peer.Owner)!=dock.RemoteBlock))
                yield break;
            systems[other]=key.Id;
            yield return new(other,link.OtherNodeId);
        }
        var path=ConveyorSearch.Shortest(start,end,Adjacent,token);
        if(path.Length==0) return null;
        return new(source,destination,path.Select(v=>{
            var node=v.System.ConveyorGraph.GetNode(v.Index);
            return new ConveyorHop(v.Index,RayEntity(node.Owner),node.FilterDecoration.HasValue){GridId=systems[v.System]};
        }).ToImmutableArray());
    }
}
