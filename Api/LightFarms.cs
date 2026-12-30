namespace SE2ML;

/// <summary>Brightness uses the SE2 light component units. Radius is the estimated attenuation range in metres.</summary>
public sealed record LightSpec(Guid ComponentId,bool Reflector,float MaximumBrightness,float FalloffMultiplier,
    float MaximumRadiusMeters,float? ConeDegrees) : BlockSpecialization(ComponentId)
{
    public float? InitialBrightness { get; init; }
    public float? InitialRadiusMeters { get; init; }
}
public sealed record LightReading(HudColor Color,float Brightness,float RadiusMeters,LightSpec Spec);
/// <summary>Only supplied fields change. Radius is an alternative way of requesting brightness.</summary>
public sealed record LightChange(HudColor? Color=null,float? Brightness=null,float? RadiusMeters=null);

internal static class LightAccess
{
    internal static Func<long,long,LightChange,CancellationToken,Task<bool>>? Write;
    internal static bool Valid(LightChange change,LightSpec spec)
    {
        if(change.Brightness is float value)
            return change.RadiusMeters==null && float.IsFinite(value) && value>=0 && value<=spec.MaximumBrightness;
        if(change.RadiusMeters is float radius)
            return float.IsFinite(radius) && radius>=0 && radius<=spec.MaximumRadiusMeters;
        return change.Color.HasValue;
    }
}

/// <summary>A provider measures actual oxygen production in litres per second. Panel normal is in block space.</summary>
public sealed record OxygenFarmLimits(float LitersPerSecond,float OperationalMW,WorldPoint PanelNormal,
    bool TwoSided=false,float PanelOffset=0);
public sealed record OxygenFarmReading(float LitersPerSecond,bool CanProduce,bool Occluded);

public sealed class OxygenFarm : BlockService
{
    private Func<OxygenFarmReading>? read;
    public OxygenFarmLimits Limits { get; }
    internal OxygenFarm(ModContext owner,long id,OxygenFarmLimits limits,Func<OxygenFarmReading> sample)
        : base(owner,id,DeviceKind.OxygenFarm) => (Limits,read)=(limits,sample);

    public OxygenFarmReading Reading
    {
        get
        {
            DemandAccess();
            var sample=Volatile.Read(ref read)?.Invoke() ?? throw new InvalidOperationException("Farm provider unavailable.");
            DemandAccess();
            if(!float.IsFinite(sample.LitersPerSecond) || sample.LitersPerSecond<0 || sample.LitersPerSecond>Limits.LitersPerSecond)
                throw new InvalidOperationException("Farm output must be between zero and the rated capacity.");
            return !Operational || sample.Occluded || !sample.CanProduce
                ? sample with { LitersPerSecond=0,CanProduce=false } : sample;
        }
    }
    internal override void Release()=>Interlocked.Exchange(ref read,null);
}

public sealed partial class ModContext
{
    public async Task<bool> SetLightAsync(long id,LightChange change,CancellationToken cancellationToken=default)
    {
        ArgumentNullException.ThrowIfNull(change);
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,cancellationToken);
        linked.Token.ThrowIfCancellationRequested();
        if(Session is not { LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long viewer } ||
            (!BlockSystems.CanEdit(this,id) && !OwnsUnrestrictedDeviceGrid(id,viewer)) || GetDevice(id)?.Light is not { } light ||
            !LightAccess.Valid(change,light.Spec) || Volatile.Read(ref LightAccess.Write) is not { } write) return false;
        return await write(id,viewer,change,linked.Token).ConfigureAwait(false);
    }

    /// <summary>Expose an existing provider's production on an editable terminal. This registers no gas source.</summary>
    public OxygenFarm RegisterOxygenFarm(long id,OxygenFarmLimits limits,Func<OxygenFarmReading> sample)
    {
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(sample);
        var n=limits.PanelNormal;
        double lengthSquared=n.X*n.X+n.Y*n.Y+n.Z*n.Z;
        if(!(lengthSquared is >.99999 and <1.00001) || !float.IsFinite(limits.PanelOffset) ||
            !float.IsFinite(limits.LitersPerSecond) || limits.LitersPerSecond<=0 ||
            !float.IsFinite(limits.OperationalMW) || limits.OperationalMW<0)
            throw new ArgumentOutOfRangeException(nameof(limits));
        return BlockSystems.Install(new OxygenFarm(this,id,limits,sample));
    }
    public OxygenFarm? GetOxygenFarm(long id)=>JobStopping.IsCancellationRequested ? null : BlockSystems.Find(id) as OxygenFarm;
}
