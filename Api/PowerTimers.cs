namespace SE2ML;

/// <summary>Allowed flow direction. Actual battery flow can still be zero in any mode.</summary>
public enum BatteryChargeMode { Auto, Recharge, Discharge }

public enum TimerState { Stopped, Paused, Running }

/// <summary>The native timer fired. Restarted indicates a restart during the activation.</summary>
public readonly record struct TimerActivation(long BlockId,bool Restarted);

/// <summary>The configured duration is DeviceInfo.TriggerSeconds. Missing optional values are unavailable.</summary>
public sealed record TimerReading(TimerState State,bool? Silent,double? RemainingSeconds);

internal readonly record struct PowerTimerEdit(BatteryChargeMode? Mode=null,TimeSpan? Delay=null,bool? Silent=null);
internal static class PowerTimerAccess
{
    internal static Func<long,long,PowerTimerEdit,CancellationToken,Task<bool>>? Apply;
    internal static bool Allowed(TimerSpec spec,TimeSpan delay) =>
        delay>=TimeSpan.Zero && delay>=spec.MinDuration && delay<=spec.MaxDuration;
}

public sealed partial class ModContext
{
    /// <summary>Raised on the native activation signal, not when a request is queued.</summary>
    public event Action<TimerActivation>? TimerActivated;
    /// <summary>Attach an action to one timer for the current world. Dispose to detach early.</summary>
    public IDisposable OnTimer(long id,Action<TimerActivation> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if(GetDevice(id)?.Kind!=DeviceKind.Timer)throw new ArgumentException("Expected a timer.",nameof(id));
        var token=JobStopping;
        token.ThrowIfCancellationRequested();
        void Run(TimerActivation hit){if(hit.BlockId==id && !token.IsCancellationRequested)action(hit);}
        TimerActivated+=Run;
        return new TimerBinding(this,Run,token.Register(()=>TimerActivated-=Run));
    }
    private sealed class TimerBinding(ModContext context,Action<TimerActivation> handler,CancellationTokenRegistration registration):IDisposable
    {
        public void Dispose(){context.TimerActivated-=handler;registration.Dispose();}
    }

    internal void Publish(TimerActivation activation)
    {
        if(JobStopping.IsCancellationRequested || GetDevice(activation.BlockId)?.Kind!=DeviceKind.Timer) return;
        var stack=activatingTimers??=[];
        if(!stack.Add(activation.BlockId)) return;
        try { NotifyEach(TimerActivated,activation,"Timer activation"); }
        finally { stack.Remove(activation.BlockId); }
    }

    // The engine can fire the signal synchronously from Trigger(). Break direct and chained
    // feedback loops on this thread without preventing a callback from starting a new countdown.
    [ThreadStatic] private static HashSet<long>? activatingTimers;

    /// <summary>Select the native battery's flow mode without creating or consuming energy.</summary>
    public Task<bool> SetBatteryChargeModeAsync(long id,BatteryChargeMode mode,CancellationToken cancellationToken=default)
    {
        if(!Enum.IsDefined(mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        return ConfigurePowerTimer(id,new(Mode:mode),cancellationToken);
    }

    /// <summary>Set the configured interval within the block definition limits. Does not restart a countdown.</summary>
    public Task<bool> SetTimerDelayAsync(long id,TimeSpan delay,CancellationToken cancellationToken=default) =>
        ConfigurePowerTimer(id,new(Delay:delay),cancellationToken);

    /// <summary>Change only the timer's native silent-mode component.</summary>
    public Task<bool> SetTimerSilentAsync(long id,bool silent,CancellationToken cancellationToken=default) =>
        ConfigurePowerTimer(id,new(Silent:silent),cancellationToken);

    private async Task<bool> ConfigurePowerTimer(long id,PowerTimerEdit edit,CancellationToken cancel)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,cancel);
        linked.Token.ThrowIfCancellationRequested();
        if(Session?.LocalPlayerId is not long viewer || (!BlockSystems.CanEdit(this,id) &&
            !(Session is {LocalOnly:true,IsServer:true,IsDedicated:false} && edit.Mode==null && OwnsTimerGrid(id,viewer))) ||
            Volatile.Read(ref PowerTimerAccess.Apply) is not { } apply || GetBlock(id) is not { } block) return false;
        var device=GetDevice(id);
        bool canEdit=edit switch
        {
            { Mode:not null }=>device is { Kind:DeviceKind.Battery,Battery.ChargeMode:not null },
            { Silent:not null }=>device is { Kind:DeviceKind.Timer,Timer.Silent:not null },
            { Delay:TimeSpan delay }=>device is { Kind:DeviceKind.Timer,TriggerSeconds:not null } &&
                Specializations.GetValueOrDefault(block.DefinitionId) is TimerSpec spec && PowerTimerAccess.Allowed(spec,delay),
            _=>false
        };
        return canEdit && await apply(id,viewer,edit,linked.Token).ConfigureAwait(false);
    }
}
