namespace SE2ML;

public sealed partial record AmmoSpec
{
    /// <summary>Effective weapon recoil when sampled on a specific weapon. Empty for stand-alone ammunition.</summary>
    public float? Recoil { get; init; }
    /// <summary>Native projectile visual definition, if configured.</summary>
    public Guid? VisualsId { get; init; }
    /// <summary>The client tracer effect, if present. Particle emitters can use multiple materials and colors.</summary>
    public Guid? TracerEffectId { get; init; }
}

public sealed partial record ProjectileWeaponSpec
{
    public TurretLimits? Turret { get; init; }
    public string? BarrelType { get; init; }
    /// <summary>Full reload capacity in shots for a supported magazine. Partial reloads may yield less.</summary>
    public int? ShotsPerReload(AmmoSpec ammo)
    {
        ArgumentNullException.ThrowIfNull(ammo);
        if(AmmoTypes.IsDefaultOrEmpty || !AmmoTypes.Contains(ammo.Item) || Capacity<=0 ||
            ammo.Capacity<=0 || ConsumedAmmoPerRound<=0) return null;
        var shots=(long)Capacity*ammo.Capacity/ConsumedAmmoPerRound;
        return shots>int.MaxValue ? null : (int)shots;
    }
}

/// <summary>The loaded magazine and projectile may be absent. LoadedProjectile includes weapon-specific overrides.</summary>
public sealed record WeaponReading(bool IsShooting,bool ConstantShooting,bool IsReloading,bool IsOnLastShot,
    Guid? LoadedItem,AmmoSpec? LoadedProjectile,int? InventoryIndex,DateTime? LastShotGameTime)
{
    public CameraMatrix? MuzzleLocal { get; init; }
    public CameraMatrix? MuzzleWorld { get; init; }
    /// <summary>Raw projectile count in the active clip. Zero and unavailable are distinct.</summary>
    public int? LoadedRounds { get; init; }
    public bool? UnlimitedAmmo { get; init; }
}

public enum WeaponEventKind { ShotFired,ReloadStarted,ReloadEnded,OutOfAmmunition,ShootingStarted,ShootingStopped }
public sealed record WeaponEvent(long BlockId,WeaponEventKind Kind,WeaponReading State);

public sealed partial class ModContext
{
    public WeaponReading? GetWeapon(long blockId) => GetDevice(blockId)?.Weapon;
    /// <summary>Raised from SE2 weapon signals after refreshing the device snapshot, once per native signal.</summary>
    public event Action<WeaponEvent>? WeaponChanged;
    internal void Publish(WeaponEvent change) => NotifyEach(WeaponChanged,change,"Weapon");
}
