namespace SE2ML;

/// <summary>Normalized initial and current sun directions in world coordinates.</summary>
public readonly record struct SunDirections(WorldPoint Initial,WorldPoint Current);

/// <summary>Native session readings. Durations use TimeSpan, speed limits use m/s.
/// Global PCU usage and the per-player budget are separate measurements.</summary>
public sealed record WorldRules
{
    public bool? SunRotation { get; init; }
    public SunDirections? Sun { get; init; }
    public TimeSpan? SunPeriod { get; init; }
    public bool? Weather { get; init; }
    /// <summary>Whether the server requires station grids to be anchored to terrain.</summary>
    public bool? GridsNeedSupport { get; init; }
    public bool? Autosave { get; init; }
    public TimeSpan? AutosavePeriod { get; init; }
    public TimeSpan? BackpackLifetime { get; init; }
    public TimeSpan? DeadCharacterLifetime { get; init; }
    public int? PcuUsed { get; init; }
    public int? MaxPcuPerPlayer { get; init; }
    public float? MaxSpeed { get; init; }
    public float? MaxCharacterSpeed { get; init; }
    public float? GravityMultiplier { get; init; }
    public long? LocalIdentity { get; init; }
    public bool? PersonalCreative { get; init; }
}

internal static class WorldRuleAccess
{
    internal static volatile WorldRules? Current;
    internal static void Clear() => Current=null;
}

public sealed partial class ModContext
{
    public WorldRules? WorldRules => WorldStopping.IsCancellationRequested ? null : WorldRuleAccess.Current;
}
