using Keen.Game2.Simulation.WorldObjects.CubeGrids.ResourceDistribution.Conveyors;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.Library.Mathematics;
using Keen.VRage.Library.Units;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private async Task<bool> PumpGas(ConnectorPair pair,long receiver,long supplier,long viewer,double target,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(closed)return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS())await scene.MoveToDCS();
        ct.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() ||
           ClientAccess.Current?.Session is not {LocalOnly:true,IsServer:true,IsDedicated:false} session ||
           session.LocalPlayerId!=viewer || !DockMatches(pair,viewer) ||
           ReadConnection(pair.LocalBlock,connections[pair.LocalBlock]).ConveyorConnected!=true ||
           !MayUseUnrestricted(receiver,viewer) || !MayUseUnrestricted(supplier,viewer) ||
           !gasTanks.TryGetValue(receiver,out var to) || !gasTanks.TryGetValue(supplier,out var from) ||
           from.ResourceType.Guid!=to.ResourceType.Guid || from.ResourceType.StorageUnits!=Unit.Liters ||
           from.Mode==ContainerMode.Charge || to.Mode==ContainerMode.Discharge ||
           !(target is >0 and <=100))return false;

        void RequirePipe(long tank,long dock,long grid)
        {
            if(!renderBlocks.TryGetValue(tank,out var a) || !renderBlocks.TryGetValue(dock,out var b) ||
               a.Grid!=b.Grid || !grids.TryGetValue(a.Grid,out var key) || key.Id!=grid ||
               a.Grid.Entity.TryGet<ConveyorSystemComponent>() is not {} system ||
               !instruments.TryGetValue(tank,out var read) || !read().Working)
                throw new InvalidOperationException($"Check tank {tank} power and grid.");
            var graph=system.ConveyorGraph;
            if(!graph.TryGetNodeIndices(a.Entity.Data,out var start))throw new InvalidOperationException($"Tank {tank} conveyor node missing.");
            if(!graph.TryGetNodeIndices(b.Entity.Data,out var end))throw new InvalidOperationException($"Port {dock} conveyor node missing.");
            IEnumerable<int> Adjacent(int index)
            {
                var node=graph.GetNode(index);
                if(node.Edges==null || node.FilterDecoration.HasValue)yield break;
                foreach(var edge in node.Edges)
                    if(edge.Value.IsEnabledMultiplicity>0 && graph.GetNode(edge.Key).IsEnabled)
                        yield return edge.Key;
            }
            foreach(var i in start)foreach(var j in end)
                if(graph.GetNode(i).IsEnabled && graph.GetNode(j).IsEnabled &&
                   ConveyorSearch.Shortest(i,j,Adjacent,ct).Length>0)return;
            throw new InvalidOperationException($"No active path from tank {tank} ({start.Count} nodes) to port {dock} ({end.Count} nodes).");
        }
        RequirePipe(receiver,pair.LocalBlock,pair.LocalGrid);
        RequirePipe(supplier,pair.RemoteBlock,pair.RemoteGrid);
        var src=from.ResourceEntity;
        var dst=to.ResourceEntity;
        if(!src.TryGet(out ResourceContainerComponent.ResourceContainerData a) ||
           !dst.TryGet(out ResourceContainerComponent.ResourceContainerData b))return false;
        var gap=(decimal)b.MaxCapacity*(decimal)target/100-(decimal)b.CurrentChargeValue;
        if(gap<=.001m)return true;
        var amount=(FixedPoint)Math.Min(50m,Math.Min(gap,(decimal)a.CurrentChargeValue));
        if((decimal)amount<=0)throw new InvalidOperationException("Supply tank empty.");
        // Debit and credit in one simulation turn. Never round the two ends independently.
        var before=a;
        a.CurrentChargeValue-=amount;
        b.CurrentChargeValue+=amount;
        if(b.CurrentChargeValue>b.MaxCapacity || (decimal)a.CurrentChargeValue<0)return false;
        src.Set(a);
        try{dst.Set(b);}
        catch{src.Set(before);throw;}
        return (decimal)amount>=gap-.001m;
    }
}
