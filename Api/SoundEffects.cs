namespace SE2ML;

public sealed partial class ModContext
{
    /// <summary>Reduce a client sound effect in this world. Dispose to release the request.
    /// Concurrent requests for one event use the lowest gain.</summary>
    public IDisposable ScaleSound(string eventPath, float gain)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventPath);
        if (!(eventPath.StartsWith("event:/SFX/", StringComparison.Ordinal) ||
              eventPath.StartsWith("event:/Ambience/", StringComparison.Ordinal) ||
              eventPath.StartsWith("event:/UI/Block/", StringComparison.Ordinal)) ||
            eventPath.Length > 256 || eventPath.Any(char.IsControl))
            throw new ArgumentException("Expected an SE2 effect, ambience or block UI event.", nameof(eventPath));
        if (!float.IsFinite(gain) || gain < 0 || gain > 1) throw new ArgumentOutOfRangeException(nameof(gain));
        var token = WorldStopping;
        token.ThrowIfCancellationRequested();
        return SoundRequests.Add(eventPath, gain, token);
    }
}

// Mods can load on the server before the client session exists. Keep requests
// independent of FMOD and publish a snapshot only when the mix changes.
internal static class SoundRequests
{
    private static readonly Dictionary<Request,(string Path,float Gain)> active = new();
    internal static volatile IReadOnlyDictionary<string,float> Current = new Dictionary<string,float>();

    internal static IDisposable Add(string path, float gain, CancellationToken token)
    {
        var request = new Request();
        lock (active)
        {
            active.Add(request,(path,gain));
            Publish();
        }
        request.Registration = token.UnsafeRegister(static r => ((Request)r!).Dispose(),request);
        return request;
    }

    private static void Publish()
    {
        var mix = new Dictionary<string,float>(StringComparer.Ordinal);
        foreach (var (path,gain) in active.Values)
            mix[path] = Math.Min(gain,mix.GetValueOrDefault(path,1f));
        Current = mix;
    }

    private sealed class Request : IDisposable
    {
        internal CancellationTokenRegistration Registration;
        public void Dispose()
        {
            lock (active)
                if (active.Remove(this)) Publish();
            Registration.Unregister();
        }
    }
}
