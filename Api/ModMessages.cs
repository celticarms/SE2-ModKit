namespace SE2ML;

/// <summary>One mutable reply shared by synchronous listeners in this process.
/// Use the same payload type in both mods. A mod-private class is not shared.</summary>
public sealed class MessageRef<T>
{
    public T Value = default!;
}

public static class MessageRef
{
    public static MessageRef<T> Create<T>(T value)=>new() { Value=value };
}

public sealed partial class ModContext
{
    // Local to this SE2ML process. A snapshot permits registration or disposal
    // inside callbacks, with no user code running under the registry lock.
    private readonly record struct Channel(long Id,bool Packet=false);
    private static readonly Dictionary<Channel,List<Subscription>> channels = new();

    /// <summary>Subscribe for the lifetime of the current world or until disposed.</summary>
    public IDisposable ListenForModMessage(long channel, Action<object> handler) => Listen(new(channel),handler);

    private IDisposable Listen(Channel channel, Action<object> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        var scope = session ?? throw new InvalidOperationException("Register from a loaded world.");
        scope.Token.ThrowIfCancellationRequested();
        var sub = new Subscription(this, scope, channel, handler);
        lock (channels)
        {
            if (!channels.TryGetValue(channel, out var listeners))
                channels.Add(channel, listeners = new());
            listeners.Add(sub);
        }
        sub.Registration = scope.Token.UnsafeRegister(static s => ((Subscription)s!).Dispose(), sub);
        return sub;
    }

    /// <summary>Synchronous local delivery. Payloads are not queued or networked.</summary>
    public int SendModMessage(long channel, object payload) => Send(new(channel),payload);

    private int Send(Channel channel, object payload)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var scope = session ?? throw new InvalidOperationException("Send from a loaded world.");
        scope.Token.ThrowIfCancellationRequested();
        Subscription[] targets;
        lock (channels)
        {
            if (!channels.TryGetValue(channel, out var listeners)) return 0;
            targets = listeners.ToArray();
        }
        int delivered = 0;
        foreach (var target in targets)
        {
            if (scope.Token.IsCancellationRequested) break;
            if (target.TryDeliver(scope.World.Id, payload)) delivered++;
        }
        return delivered;
    }

    private sealed class Subscription(ModContext owner, SessionScope scope, Channel channel, Action<object> handler) : IDisposable
    {
        private Action<object>? callback = handler;
        internal CancellationTokenRegistration Registration;

        internal bool TryDeliver(long worldId, object payload)
        {
            var send = Volatile.Read(ref callback);
            if (send == null || scope.World.Id != worldId || scope.Token.IsCancellationRequested) return false;
            try { send(payload); return true; }
            catch (Exception ex) { owner.Log($"Message handler on {channel.Id} failed: {ex}"); return false; }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref callback, null) == null) return;
            lock (channels)
            {
                var listeners = channels[channel];
                listeners.Remove(this);
                if (listeners.Count == 0) channels.Remove(channel);
            }
            Registration.Unregister();
        }
    }
}
