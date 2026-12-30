namespace SE2ML;

public sealed record PowerState(bool Enabled, bool Working, bool Supplied);
public sealed record PowerCycle(PowerState Before, PowerState Off, PowerState Restored);

internal static class PowerAccess
{
    internal static Func<long,long,bool,bool,CancellationToken,Task<bool>>? Edit;
    internal static Func<long,Func<Func<PowerState>,Action<bool>,object>,Task<object>>? Dispatch;

    private static async Task<T> Run<T>(long id, Func<Func<PowerState>,Action<bool>,T> action) where T : class
    {
        var dispatch = Volatile.Read(ref Dispatch) ??
            throw new InvalidOperationException("Power access requires an active native server session.");
        return (T)await dispatch(id, action).ConfigureAwait(false);
    }

    internal static Task<PowerState> Read(long id) => Run(id,(read,_) => read());
    internal static Task<PowerState> Set(long id, bool enabled) => Run(id,(read,set) => {
        set(enabled);
        var state = read();
        if (state.Enabled != enabled) throw new InvalidOperationException("Power setting was not applied.");
        return state;
    });

    internal static Task<PowerCycle> Cycle(long id) => Run(id,(read,set) => {
        var before = read();
        if (!before.Enabled) throw new InvalidOperationException("Power test requires an enabled block.");
        PowerState off;
        try
        {
            set(false);
            off = read();
        }
        finally { set(before.Enabled); }
        var restored = read();
        if (!restored.Enabled || off.Enabled) throw new InvalidOperationException("Power cycle verification failed.");
        return new PowerCycle(before,off,restored);
    });
}
