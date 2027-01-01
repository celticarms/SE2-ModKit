using System.Collections.Immutable;

namespace SE2ML;

public enum SoundGroup
{
    Other, Engines, Atmospheric, Hydrogen, Ion, Wheels, Tools, HandWelder, HandGrinder, HandDrill,
    ShipWelder, ShipGrinder, ShipDrill, Machinery, Refinery, Assembler, Ambience, CustomEffects, Voice
}

public sealed record AudioCapabilities(bool NativePlayback, bool SpatialEvents, bool BlockPairing, bool WaveOutput,
    bool NativeLoopMetadata = false, bool RawPcmThroughGame = false);
public sealed record SoundSource(string Path, SoundGroup Group, long? BlockId, Guid? DefinitionId, float OriginalVolume, float AppliedVolume);

public sealed partial class ModContext
{
    public AudioCapabilities Audio => WorldStopping.IsCancellationRequested ? new(false, false, false, false) : SoundRequests.Capabilities;
    public ImmutableArray<SoundSource> ActiveSounds => WorldStopping.IsCancellationRequested ? [] : SoundRequests.Snapshot.Sources;
    public ImmutableArray<string> SoundEvents => WorldStopping.IsCancellationRequested ? [] : SoundRequests.Snapshot.Paths;

    /// <summary>Reduce accessible instances of an SE2 effect. Concurrent controls use the lowest multiplier.</summary>
    public IDisposable ScaleSound(string eventPath, float gain)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(eventPath);
        if (!SoundRequests.Allowed(eventPath)) throw new ArgumentException("Expected an SE2 effect, ambience or block UI event.", nameof(eventPath));
        return SoundRequests.Add(new(Path: eventPath), gain, WorldStopping);
    }

    public IDisposable ScaleSoundGroup(SoundGroup group, float gain)
    {
        if (!Enum.IsDefined(group)) throw new ArgumentOutOfRangeException(nameof(group));
        return SoundRequests.Add(new(Group: group), gain, WorldStopping);
    }
    public IDisposable ScaleBlockSound(long blockId, float gain)
    {
        if (GetBlock(blockId) == null) throw new ArgumentException("Expected a loaded block.", nameof(blockId));
        return SoundRequests.Add(new(Block: blockId), gain, WorldStopping);
    }
    public IDisposable ScaleDefinitionSound(Guid definitionId, float gain)
    {
        if (definitionId == Guid.Empty) throw new ArgumentException("Expected a block definition.", nameof(definitionId));
        return SoundRequests.Add(new(Definition: definitionId), gain, WorldStopping);
    }
}

internal readonly record struct SoundRule(string? Path = null, SoundGroup? Group = null, long? Block = null, Guid? Definition = null);
internal sealed record AudioSnapshot(ImmutableArray<string> Paths, ImmutableArray<SoundSource> Sources);

internal static class SoundRequests
{
    internal static volatile AudioCapabilities Capabilities = new(false, false, false, false);
    internal static volatile AudioSnapshot Snapshot = new([], []);
    private static readonly Dictionary<Request, (SoundRule Rule, float Gain)> active = [];
    internal static volatile Dictionary<SoundRule, float> Current = [];

    internal static bool Allowed(string path) => path.Length <= 256 && !path.Any(char.IsControl) &&
        (path.StartsWith("event:/SFX/", StringComparison.Ordinal) || path.StartsWith("event:/Ambience/", StringComparison.Ordinal)
        || path.StartsWith("event:/UI/Block/", StringComparison.Ordinal));

    internal static IDisposable Add(SoundRule rule, float gain, CancellationToken token)
    {
        if (!float.IsFinite(gain) || gain < 0 || gain > 1) throw new ArgumentOutOfRangeException(nameof(gain));
        token.ThrowIfCancellationRequested();
        var request = new Request();
        lock (active) { active.Add(request, (rule, gain)); Publish(); }
        request.Registration = token.UnsafeRegister(static r => ((Request)r!).Dispose(), request);
        return request;
    }

    internal static float Gain(string path, SoundGroup group, long? block = null, Guid? definition = null)
    {
        var rules = Current;
        float gain = 1;
        foreach (var (key, value) in rules)
            if (key.Path == path || key.Group == group || key.Block != null && key.Block == block ||
               key.Definition != null && key.Definition == definition || key.Group == Parent(group)) gain = Math.Min(gain, value);
        return gain;
    }

    private static SoundGroup Parent(SoundGroup group) => group switch
    {
        >= SoundGroup.Atmospheric and <= SoundGroup.Wheels => SoundGroup.Engines,
        >= SoundGroup.HandWelder and <= SoundGroup.ShipDrill => SoundGroup.Tools,
        SoundGroup.Refinery or SoundGroup.Assembler => SoundGroup.Machinery,
        _ => group
    };

    internal static SoundGroup Classify(string path, string? block = null)
    {
        var name = (block + " " + path).ToLowerInvariant();
        if (path.StartsWith("event:/SFX/Explosions/", StringComparison.Ordinal) ||
            path.StartsWith("event:/SFX/Particle/", StringComparison.Ordinal)) return SoundGroup.Other;
        if (name.Contains("thrust"))
        {
            if (name.Contains("atmo") || name.Contains("thrusteratm")) return SoundGroup.Atmospheric;
            if (name.Contains("hydro")) return SoundGroup.Hydrogen;
            if (name.Contains("ionthr") || name.Contains("ion_") || name.Contains("/ion") || name.Contains("thrusterion")) return SoundGroup.Ion;
            return SoundGroup.Engines;
        }
        if (name.Contains("wheel") && name.Contains("engine")) return SoundGroup.Wheels;
        bool ship = block != null || name.Contains("ship") || name.Contains("/block/");
        if (name.Contains("weld")) return ship ? SoundGroup.ShipWelder : SoundGroup.HandWelder;
        if (name.Contains("grind")) return ship ? SoundGroup.ShipGrinder : SoundGroup.HandGrinder;
        if (name.Contains("drill")) return ship ? SoundGroup.ShipDrill : SoundGroup.HandDrill;
        if (name.Contains("refiner")) return SoundGroup.Refinery;
        if (name.Contains("assembler")) return SoundGroup.Assembler;
        if (name.Contains("ambien")) return SoundGroup.Ambience;
        return block != null || name.Contains("/block/") ? SoundGroup.Machinery : SoundGroup.Other;
    }

    private static void Publish()
    {
        var mix = new Dictionary<SoundRule, float>();
        foreach (var (rule, gain) in active.Values) mix[rule] = Math.Min(gain, mix.GetValueOrDefault(rule, 1f));
        Current = mix;
    }
    private sealed class Request : IDisposable
    {
        internal CancellationTokenRegistration Registration;
        public void Dispose()
        {
            lock (active) if (active.Remove(this)) Publish();
            Registration.Unregister();
        }
    }
}
