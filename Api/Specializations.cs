using System.Collections.Frozen;
using System.Collections.Immutable;

namespace SE2ML;

/// <summary>Per-definition values, independent of placement, current load, and upgrades.</summary>
public abstract record BlockSpecialization(Guid ComponentId)
{
    public string? KindKey { get; init; }
    public float? BasePowerInputMW { get; init; }
}

public sealed record FunctionalSpec(Guid ComponentId) : BlockSpecialization(ComponentId);
public sealed record OreDetectorSpec(Guid ComponentId,float MaximumRange) : BlockSpecialization(ComponentId);
public sealed record DoorSpec(Guid ComponentId,TimeSpan OpeningDuration) : BlockSpecialization(ComponentId);
public sealed record SensorSpec(Guid ComponentId,WorldPoint InitialSize,WorldPoint MaxSize) : BlockSpecialization(ComponentId);
public sealed record TimerSpec(Guid ComponentId,TimeSpan MinDuration,TimeSpan MaxDuration) : BlockSpecialization(ComponentId);
public sealed record CockpitSpec(Guid ComponentId,string SeatType,bool HasInventory) : BlockSpecialization(ComponentId);
public sealed record ConnectorSpec(Guid ComponentId,Guid SizeId) : BlockSpecialization(ComponentId);
public sealed record PistonSpec(Guid ComponentId,float MinDistance,float MaxDistance,float MinVelocity,
    float MaxVelocity,float MaxForce) : BlockSpecialization(ComponentId);
public sealed record GyroSpec(Guid ComponentId,float MaxTorque) : BlockSpecialization(ComponentId);
public sealed record ThrustSpec(Guid ComponentId,float ForceNewtons,string ThrustClass,
    decimal? RequiredResource) : BlockSpecialization(ComponentId);
public sealed record GravitySpec(Guid ComponentId,float MinAcceleration,float MaxAcceleration) : BlockSpecialization(ComponentId);
public sealed record SolarSpec(Guid ComponentId,float MaxOutputMW,decimal Efficiency) : BlockSpecialization(ComponentId);
public sealed record WindSpec(Guid ComponentId,float MaxOutputMW,float OptimalHeight,float OptimalAirDensity,
    int ProbingRayCount) : BlockSpecialization(ComponentId);
public sealed record BatterySpec(Guid ComponentId,float CapacityMWh,float MaxInputMW,float MaxOutputMW) : BlockSpecialization(ComponentId)
{
    /// <summary>Capacity-weighted starting charge of a prefab's installed cells, before creative overrides.</summary>
    public float? InitialStoredPowerRatio { get; init; }
    /// <summary>SE2 credits accepted electrical flow directly. Rate limiting is accounted for by MaxInputMW.</summary>
    public float RechargeMultiplier=>1f;
}
public sealed record GasTankSpec(Guid ComponentId,Guid ResourceId,float CapacityLiters) : BlockSpecialization(ComponentId);
public sealed record CargoSpec(Guid ComponentId,decimal MaxMassKg,int? MaxStacks) : BlockSpecialization(ComponentId);
/// <summary>Default projectile for a magazine. Weapon-specific overrides may change its effective trajectory.</summary>
public sealed partial record AmmoSpec(Guid Item,Guid Projectile,int Capacity,float Range,float? Velocity,bool Hitscan)
{
    public float? HitImpulse { get; init; }
    public float? ExplosionRadius { get; init; }
    public ProjectileDamage DirectDamage { get; init; }=default;
    public ProjectileDamage BlastDamage { get; init; }=default;
    public bool AffectedByGravity { get; init; }
    public SimulatedFlight? Flight { get; init; }
    public bool IsMissile=>Item!=Guid.Empty && Flight!=null && ExplosionRadius>0;
}
public sealed partial record ProjectileWeaponSpec(Guid ComponentId,float RoundsPerMinute,TimeSpan Cooldown,
    TimeSpan ReloadTime,float MaxAngleDeviation,int Capacity,int ConsumedAmmoPerRound,
    ImmutableArray<Guid> AmmoTypes) : BlockSpecialization(ComponentId)
{
    public ImmutableArray<AmmoSpec> Ammunition { get; init; }=[];
    /// <summary>Magazine projectiles after the weapon definition's native overrides.</summary>
    public ImmutableArray<AmmoSpec> EffectiveAmmunition { get; init; }=[];
}
public sealed record WarheadSpec(Guid ComponentId,TimeSpan DefaultTimeToExplosion) : BlockSpecialization(ComponentId)
{
    public float ExplosionRadius { get; init; }
    public float Damage { get; init; }
}

public sealed partial record SessionInfo
{
    public FrozenDictionary<Guid,BlockSpecialization> Specializations { get; init; }=FrozenDictionary<Guid,BlockSpecialization>.Empty;
}

public sealed partial class ModContext
{
    /// <summary>Keyed by BlockInfo.DefinitionId. Missing or ambiguous capabilities are omitted.</summary>
    public FrozenDictionary<Guid,BlockSpecialization> Specializations =>
        Session?.Specializations ?? FrozenDictionary<Guid,BlockSpecialization>.Empty;
}
