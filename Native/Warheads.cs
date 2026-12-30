using Keen.Game2.Simulation.WorldObjects.Weapons;
using Keen.VRage.DCS.Accessors;

namespace SE2ML.Native;

public sealed partial class BlockObserver
{
    private readonly Dictionary<long,TimerExplosiveBlockComponent> warheads=[];

    private static WarheadReading SampleWarhead(TimerExplosiveBlockComponent timer) =>
        new(timer.Armed,timer.CountdownActive,timer.IsPowered,(float)timer.CountdownTime.TotalSeconds,
            timer.CountdownActive ? Math.Max(0,(float)timer.GetCountdownTime().TotalSeconds) : null);

    private async Task<bool> ControlWarhead(long id,long viewer,WarheadCommand action,float seconds,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(closed) return false;
        var scene=Session.Scene;
        if(!scene.IsCurrentThreadDCS()) await scene.MoveToDCS();
        token.ThrowIfCancellationRequested();
        if(closed || Session.IsUnloading || !scene.IsCurrentThreadDCS() ||
            ClientAccess.Current?.Session is not { LocalOnly:true,IsServer:true,IsDedicated:false } session ||
            session.LocalPlayerId!=viewer || !MayUseUnrestricted(id,viewer) ||
            !warheads.TryGetValue(id,out var timer) || !WarheadAccess.Allows(SampleWarhead(timer),action,seconds))
            return false;
        switch(action)
        {
            case WarheadCommand.Arm: timer.Arm(); break;
            case WarheadCommand.Disarm: timer.StopCountdown(); timer.Disarm(); break;
            case WarheadCommand.Start: timer.StartCountdown(); break;
            case WarheadCommand.Stop: timer.StopCountdown(); break;
            case WarheadCommand.SetTime: timer.SetNewCountdownTime(TimeSpan.FromSeconds(seconds)); break;
            case WarheadCommand.Detonate:
                // The public timer owns the explosion path. Never auto-arm or synthesize damage.
                timer.SetNewCountdownTime(TimeSpan.FromMilliseconds(1));
                if(!timer.CountdownActive) timer.StartCountdown();
                break;
            default: return false;
        }
        if(instruments.TryGetValue(id,out var read)) DeviceAccess.Current[id]=read();
        return action switch
        {
            WarheadCommand.Arm => timer.Armed,
            WarheadCommand.Disarm => !timer.Armed,
            WarheadCommand.Start or WarheadCommand.Detonate => timer.CountdownActive,
            WarheadCommand.Stop => !timer.CountdownActive,
            _=>true
        };
    }
}
