namespace SE2ML;

/// <summary>Which live pose supplied the logical weapon origin.</summary>
public enum WeaponPositionSource { ProjectileMuzzle, Tool, Eyes }

/// <summary>One local character's aim. World units are metres. An optional crosshair point
/// can be a range endpoint instead of a hit. Only AimPoint represents native convergence.</summary>
public readonly record struct CharacterWeaponPosition(WeaponPositionSource Source,WorldPoint PositionWorld,
    WorldPoint PositionLocal,WorldPoint DirectionWorld,WorldPoint? GraphicalPositionWorld,
    WorldPoint? AimPoint,WorldPoint? CrosshairPoint,bool IsShooting,bool IsInIronSight)
{
    private static bool Valid(WorldPoint p)=>double.IsFinite(p.X) && double.IsFinite(p.Y) && double.IsFinite(p.Z);
    private static WorldPoint Offset(WorldPoint a,WorldPoint b)=>new(a.X-b.X,a.Y-b.Y,a.Z-b.Z);
    private static WorldPoint? Normalize(WorldPoint p)
    {
        var d=Math.Sqrt(p.X*p.X+p.Y*p.Y+p.Z*p.Z);
        return d>1e-9 && double.IsFinite(d) ? new(p.X/d,p.Y/d,p.Z/d) : null;
    }
    private static WorldPoint? Forward(CameraMatrix m)=>Normalize(new(-m.M31,-m.M32,-m.M33));

    internal static CharacterWeaponPosition? Read(CharacterInfo body,CameraInfo? camera)
    {
        if(body.IsAlive==false || body.Motion is CharacterMotion.Sitting or CharacterMotion.Dead) return null;
        var tool=body.EquippedTool;
        var gun=tool?.Gun;
        var muzzle=gun?.MuzzleWorld;
        var pose=muzzle ?? tool?.World;
        var source=muzzle!=null ? WeaponPositionSource.ProjectileMuzzle :
            pose!=null ? WeaponPositionSource.Tool : WeaponPositionSource.Eyes;
        var origin=pose is { } m ? new WorldPoint(m.M41,m.M42,m.M43) : body.EyePosition;
        if(!Valid(origin)) return null;

        var view=camera?.Controller is { Controlled:true,Mode:CameraControlMode.FirstPerson } control &&
            control.EntityId==body.EntityId ? camera : null;
        WorldPoint? target=null, direction=null;
        if(tool?.AimPoint is { } aim && Valid(aim) && Normalize(Offset(aim,origin)) is { } unit)
        {
            target=aim;
            direction=unit;
        }
        if(direction==null && pose is { } toolWorld) direction=Forward(toolWorld);
        if(direction==null && view!=null) direction=Forward(view.World);
        direction??=Forward(body.World);
        if(direction is not { } forward) return null;

        // The character pose is rigid. Subtract the world origin before the inverse
        // rotation to retain sub-metre offsets far from the world's coordinate origin.
        var delta=Offset(origin,body.Position);
        var b=body.World;
        var local=new WorldPoint(delta.X*b.M11+delta.Y*b.M12+delta.Z*b.M13,
            delta.X*b.M21+delta.Y*b.M22+delta.Z*b.M23,delta.X*b.M31+delta.Y*b.M32+delta.Z*b.M33);
        if(!Valid(local)) return null;
        var graphical=tool?.AnimatedMuzzleWorld ?? tool?.Position;
        if(graphical is { } p && !Valid(p)) graphical=null;
        var end=target;
        if(end==null && (gun?.LoadedProjectile?.Range ?? tool?.InteractionDistance ?? view?.FarPlane)
            is float range && range>0 && float.IsFinite(range))
            end=new(origin.X+range*forward.X,origin.Y+range*forward.Y,origin.Z+range*forward.Z);
        return new(source,origin,local,forward,graphical,target,end,gun?.IsShooting ?? tool?.Active==true,
            tool?.AimingDownSights==true);
    }
}

public sealed partial record SessionInfo
{
    public CharacterWeaponPosition? WeaponPosition=>Character is { } body &&
        LocalPlayerId==body.IdentityId ? CharacterWeaponPosition.Read(body,Camera) : null;
}

public sealed partial class ModContext
{
    /// <summary>Current unseated local player's aim. Null while dead, seated or unavailable.</summary>
    public CharacterWeaponPosition? WeaponPosition=>Session?.WeaponPosition;
}
