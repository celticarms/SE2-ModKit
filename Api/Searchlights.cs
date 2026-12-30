namespace SE2ML;

/// <summary>Mechanical limits in degrees. Rates and field of view use radians per second and radians.</summary>
public sealed record SearchlightLimits(float MaxRangeMeters,int MinAzimuthDegrees=-180,int MaxAzimuthDegrees=180,
    int MinElevationDegrees=-90,int MaxElevationDegrees=90,float RotationRadiansPerSecond=0,float ElevationRadiansPerSecond=0,
    bool Automatic=false,bool IdleRotation=false,float MinFov=0,float MaxFov=0,float ForwardCameraOffset=0,float UpCameraOffset=0);

[Flags]
public enum SearchlightTargets
{
    None=0, Meteors=1, Rockets=2, SmallShips=4, LargeShips=8, Characters=16, Stations=32,
    Neutrals=64, Friends=128, Enemies=256, LockedEnemy=512
}
public enum SearchlightGroup { Default, Weapons, Propulsion, Power }

/// <summary>Aim requested of the provider. Angles are radians. Range is independent of light attenuation.</summary>
public sealed record SearchlightAim(float RadiusMeters,float Azimuth=0,float Elevation=0,bool Idle=false,
    SearchlightTargets Targets=SearchlightTargets.None,SearchlightGroup Group=SearchlightGroup.Default);

/// <summary>An articulated spotlight. The native reflector supplies illumination and the provider drives the mount.</summary>
public sealed class Searchlight : BlockService
{
    private Func<SearchlightAim,bool>? apply;
    private SearchlightAim aim;
    private int sending;
    public SearchlightLimits Limits { get; }
    public LightSpec Spec { get; }
    public SearchlightAim Aim=>Volatile.Read(ref aim);
    internal Searchlight(ModContext owner,long id,LightSpec spec,SearchlightLimits limits,Func<SearchlightAim,bool> handler)
        :base(owner,id,DeviceKind.Searchlight)
    {
        Limits=limits;
        Spec=spec;
        apply=handler;
        aim=new(limits.MaxRangeMeters,Math.Clamp(0,limits.MinAzimuthDegrees,limits.MaxAzimuthDegrees)*(MathF.PI/180),
            Math.Clamp(0,limits.MinElevationDegrees,limits.MaxElevationDegrees)*(MathF.PI/180),limits.IdleRotation);
    }

    public bool TryAim(SearchlightAim request)
    {
        ArgumentNullException.ThrowIfNull(request);
        const float rad=MathF.PI/180;
        if(!Operational || !(request.RadiusMeters>=0 && request.RadiusMeters<=Limits.MaxRangeMeters) ||
            !(request.Azimuth>=Limits.MinAzimuthDegrees*rad && request.Azimuth<=Limits.MaxAzimuthDegrees*rad) ||
            !(request.Elevation>=Limits.MinElevationDegrees*rad && request.Elevation<=Limits.MaxElevationDegrees*rad) ||
            (uint)request.Targets>1023 || !Enum.IsDefined(request.Group) ||
            (!Limits.Automatic && (request.Targets!=0 || request.Group!=0)) ||
            Interlocked.Exchange(ref sending,1)!=0) return false;
        try
        {
            if(Volatile.Read(ref apply)?.Invoke(request)!=true || !Operational) return false;
            Volatile.Write(ref aim,request);
            return true;
        }
        finally { Volatile.Write(ref sending,0); }
    }
    internal override void Release()=>Interlocked.Exchange(ref apply,null);
}

public sealed partial class ModContext
{
    public Searchlight RegisterSearchlight(long id,SearchlightLimits limits,Func<SearchlightAim,bool> apply)
    {
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(apply);
        if(!(limits.MaxRangeMeters>0 && float.IsFinite(limits.MaxRangeMeters)) ||
            limits.MinAzimuthDegrees < -360 || limits.MaxAzimuthDegrees>360 || limits.MinAzimuthDegrees>limits.MaxAzimuthDegrees ||
            limits.MinElevationDegrees < -180 || limits.MaxElevationDegrees>180 || limits.MinElevationDegrees>limits.MaxElevationDegrees ||
            !(limits.MinFov>=0 && limits.MaxFov>=limits.MinFov && limits.MaxFov<=MathF.PI) ||
            !(limits.RotationRadiansPerSecond>=0 && float.IsFinite(limits.RotationRadiansPerSecond)) ||
            !(limits.ElevationRadiansPerSecond>=0 && float.IsFinite(limits.ElevationRadiansPerSecond)) ||
            !float.IsFinite(limits.ForwardCameraOffset) || !float.IsFinite(limits.UpCameraOffset))
            throw new ArgumentOutOfRangeException(nameof(limits));
        if(GetDevice(id) is not { Kind:DeviceKind.ReflectorLight,Light.Spec:{ Reflector:true } spec })
            throw new InvalidOperationException("Searchlight needs a native spotlight.");
        return BlockSystems.Install(new Searchlight(this,id,spec,limits,apply));
    }
    public Searchlight? GetSearchlight(long id)=>JobStopping.IsCancellationRequested ? null : BlockSystems.Find(id) as Searchlight;
}
