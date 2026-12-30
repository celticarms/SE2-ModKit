using Keen.Game2.Simulation.GameSystems.Antennas;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks;
using Keen.VRage.DCS.Accessors;
using Keen.VRage.DCS.Components;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private readonly Dictionary<long,AntennaComponent> radios=[];
    private void OpenRadio() => Volatile.Write(ref RadioAccess.Update,UpdateRadio);
    private void CloseRadio()
    {
        if(RadioAccess.Update?.Target==this) Volatile.Write(ref RadioAccess.Update,null);
        radios.Clear();
    }

    private static RadioReading ReadRadio(AntennaComponent radio,FunctionalBlockComponent terminal)
    {
        bool enabled=(terminal as PowerableBlockComponent)?.Enabled ?? !radio.Data.Has<DisabledTag>();
        return new(radio.Definition.MaxBroadcastRange,enabled,enabled && terminal.Working && !radio.Data.Has<DisabledTag>(),
            radio.CustomMessage.ToString(),radio.BroadcastCustomMessage);
    }

    private async Task<bool> UpdateRadio(long id,long viewer,string? text,bool value,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() ||
            ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } session ||
            session.LocalPlayerId!=viewer || !MayUseUnrestricted(id,viewer) ||
            !radios.TryGetValue(id,out var radio) || !powered.TryGetValue(id,out var block) ||
            block.IsDestroyed || block.Entity!=radio.Entity) return false;
        if(text==null)
        {
            block.Enabled=value;
            return block.Enabled==value;
        }
        radio.CustomMessage=text;
        radio.BroadcastCustomMessage=value;
        return true;
    }
}
