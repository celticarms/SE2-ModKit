namespace SE2ML;

/// <summary>Request one additional projectile from a block weapon. Origin identifies its sampled
/// muzzle in world coordinates, direction is a world unit vector. The live muzzle follows the ship.</summary>
public readonly record struct ProjectileLaunch(long WeaponId,Guid Magazine,Guid Projectile,
    WorldPoint Origin,WorldPoint Direction)
{
    internal bool Matches(WeaponReading gun)
    {
        if(WeaponId<=0 || Magazine==Guid.Empty || Projectile==Guid.Empty ||
            gun.LoadedItem!=Magazine || gun.LoadedProjectile is not { } ammo ||
            ammo.Item!=Magazine || ammo.Projectile!=Projectile || gun.MuzzleWorld is not { } muzzle)
            return false;
        var d=Direction;
        double x=Origin.X-muzzle.M41,y=Origin.Y-muzzle.M42,z=Origin.Z-muzzle.M43;
        // The positive tests also reject non-finite input. Never accept an arbitrary world origin.
        return Math.Abs(d.X*d.X+d.Y*d.Y+d.Z*d.Z-1)<=.0001 && x*x+y*y+z*z<=.25;
    }
}

internal static class ProjectileAccess
{
    internal static Func<ProjectileLaunch,long,CancellationToken,Task<bool>>? Shoot;
}

public sealed partial class ModContext
{
    /// <summary>Preflight against the current sample. Authorization and ammunition are checked again
    /// on the server before shooting.</summary>
    public bool CanShootProjectile(ProjectileLaunch request) =>
        !JobStopping.IsCancellationRequested &&
        Session is { LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long viewer } &&
        viewer!=0 && OwnershipAccess.CanEdit(request.WeaponId) &&
        GetDevice(request.WeaponId) is { Working:true,Weapon:{ } gun } && request.Matches(gun) &&
        Volatile.Read(ref ProjectileAccess.Shoot)!=null;

    /// <summary>Emit a native projectile with the currently loaded definition and native velocity.
    /// This is a mod-created shot, independent of the weapon trigger, cooldown and ammo consumption.
    /// True means submitted to the simulator. A hit is never guaranteed.</summary>
    public async Task<bool> ShootProjectileAsync(ProjectileLaunch request,CancellationToken cancellationToken=default)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,cancellationToken);
        linked.Token.ThrowIfCancellationRequested();
        if(!CanShootProjectile(request) || Session?.LocalPlayerId is not long viewer ||
            Volatile.Read(ref ProjectileAccess.Shoot) is not { } shoot) return false;
        return await shoot(request,viewer,linked.Token).ConfigureAwait(false);
    }
}
