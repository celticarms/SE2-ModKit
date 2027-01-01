using Keen.Game2.Simulation.WorldObjects.CubeBlocks.ResourceDistribution.Resources;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.Library.Units;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private readonly Dictionary<long,ResourceContainerComponent> gasTanks=[];
    private void OpenGasTanks()=>Volatile.Write(ref GasTankAccess.SetStockpile,SetStockpile);
    private void CloseGasTanks()
    {
        if(GasTankAccess.SetStockpile?.Target==this) Volatile.Write(ref GasTankAccess.SetStockpile,null);
        gasTanks.Clear();
    }

    private async Task<bool> SetStockpile(long id,long viewer,bool stockpile,bool discharge,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() ||
            ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } session ||
            session.LocalPlayerId!=viewer || !MayUseUnrestricted(id,viewer) ||
            !gasTanks.TryGetValue(id,out var tank) || tank.ResourceType.StorageUnits!=Unit.Liters ||
            !permissionBlocks.TryGetValue(id,out var tracked) || tracked.Block.Entity!=tank.Entity ||
            !instruments.TryGetValue(id,out var read)) return false;

        if(discharge)
        {
            if(tank.Mode==ContainerMode.Charge)return false;
            tank.Mode=stockpile?ContainerMode.Discharge:ContainerMode.Auto;
        }
        else if(stockpile!=(tank.Mode==ContainerMode.Charge))
            tank.Mode=stockpile ? ContainerMode.Charge : ContainerMode.Auto;
        if(!gasTanks.TryGetValue(id,out var current) || current!=tank || closed) return false;
        var actual=read();
        DeviceAccess.Current[id]=actual;
        return discharge?actual.GasDischargeOnly==(stockpile):actual.Stockpile==stockpile;
    }
}
