using Keen.Game2.Simulation.WorldObjects.Movement;
using Keen.Game2.Simulation.WorldObjects.CubeBlocks.Pilotable;
using Keen.VRage.DCS.Components;
using Keen.VRage.Library.Mathematics;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    // A short lease prevents abandoned flight input when scripts stop.
    private async Task<bool> PilotPulse(long id,long player,WorldPoint movement,WorldPoint turn,CancellationToken ct)
    {
        if(closed)return false;
        var scene=Session.Scene;
        await scene.MoveToDCS();
        ct.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() || !CanWrite(id,player) ||
           !renderBlocks.TryGetValue(id,out var block) || block.Entity.TryGet<SeatComponent>() is not {HasPilot:false,IsFunctional:true,IsEnabled:true})return false;
        var entity=block.Grid.Entity;
        var data=entity.Data;
        bool existed=data.TryGet(out ControlData old);
        if(old.Movement!=Vector3.Zero || old.Rotation!=Vector3.Zero)return false;
        static Vector3 Vec(WorldPoint v)=>new((float)v.X,(float)v.Y,(float)v.Z);
        var input=new ControlData{Movement=Vec(movement),Rotation=Vec(turn)};
        bool rotate=turn!=default;
        bool hadSpin=data.TryGet(out AngularControlData prior);
        if(rotate)
        {
            if(hadSpin && prior.TargetAngularVelocity!=Vector3.Zero)return false;
            data.Set(new AngularControlData{TargetAngularVelocity=input.Rotation});
        }
        data.Set(input);
        try{await Task.Delay(rotate?350:100,ct).ConfigureAwait(false);}
        finally
        {
            if(!closed && !Session.IsUnloading)
            {
                await scene.MoveToDCS();
                if(!closed && !Session.IsUnloading && scene.IsCurrentThreadDCS() &&
                    renderBlocks.TryGetValue(id,out var current) && current.Grid.Entity==entity)
                {
                    if(entity.Data.TryGet(out ControlData live) && live.Movement==input.Movement && live.Rotation==input.Rotation)
                    {
                        if(existed)entity.Data.Set(old);
                        else entity.Data.TryRemove<ControlData>();
                    }
                    if(rotate && entity.Data.TryGet(out AngularControlData spin) && spin.TargetAngularVelocity==input.Rotation)
                    {
                        entity.Data.Set(new AngularControlData());
                        await Task.Delay(400).ConfigureAwait(false);
                        if(!hadSpin && !closed && !Session.IsUnloading)
                        {
                            await scene.MoveToDCS();
                            if(!closed && scene.IsCurrentThreadDCS() && renderBlocks.TryGetValue(id,out var seat) &&
                               seat.Grid.Entity==entity && entity.Data.TryGet(out AngularControlData zero) &&
                               zero.TargetAngularVelocity==Vector3.Zero)entity.Data.TryRemove<AngularControlData>();
                        }
                    }
                }
            }
        }
        return true;
    }
}
