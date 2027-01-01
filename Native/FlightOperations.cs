using Keen.Game2.Simulation.WorldObjects.Tools.Voxels;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.VRage.DCS.Accessors;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private async Task<double> FlightDevice(long id,long viewer,bool? mine,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(closed)return double.NaN;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS())await scene.MoveToDCS();
        ct.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() ||
           ClientAccess.Current?.Session is not {LocalOnly:true,IsServer:true,IsDedicated:false} session ||
           session.LocalPlayerId!=viewer || !MayUseUnrestricted(id,viewer) ||
           !permissionBlocks.TryGetValue(id,out var target))return double.NaN;
        var entity=target.Block.Entity;
        if(mine is bool start)
        {
            if(entity.Components.OfType<DrillComponent>().Take(2).ToArray() is not [var drill] ||
               !instruments.TryGetValue(id,out var read) || read().Kind!=DeviceKind.Drill)return double.NaN;
            if(start && (!read().Working || drill.IsPrimaryActionEnabled || drill.IsSecondaryActionEnabled))return 0;
            drill.TrySetPrimaryAction(start,true);
            return drill.IsPrimaryActionEnabled==start?1:0;
        }
        if(entity.Components.OfType<ResourceContainerComponent>().Take(2).ToArray() is not [var store])return double.NaN;
        return 100d*(double)store.CurrentChargeLevel;
    }
}
