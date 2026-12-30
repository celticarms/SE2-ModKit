using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace SE2ML;

/// <summary>Positive rates use the character stat's native units per second.</summary>
public sealed record MedicalRate(Guid StatId,float MaxRate,string? Resource,bool Health);
public sealed record MedicalRoomSpec(Guid ComponentId,bool Respawn,ImmutableArray<MedicalRate> Rates)
    : BlockSpecialization(ComponentId)
{
    public bool Healing=>Rates.Any(r=>r.Health);
    public bool Refuel=>Rates.Any(r=>r.Resource is "Hydrogen" or "Oxygen" or "Electricity");
}
public sealed record MedicalRoomReading(string? SpawnName,bool HasRespawnPoint,bool HasStatInteraction);
public sealed record LandingGearSpec(Guid ComponentId,float? MaxAlignmentAngle) : BlockSpecialization(ComponentId);

/// <summary>Server-observed sphere. Its ID is a world-local handle, independent of any block or grid ID.</summary>
public sealed record SafeZoneInfo(long Id,string Name,WorldPoint Center,double RadiusMeters)
{
    public bool Contains(WorldPoint point)
    {
        double x=point.X-Center.X,y=point.Y-Center.Y,z=point.Z-Center.Z;
        return x*x+y*y+z*z<=RadiusMeters*RadiusMeters;
    }
}

internal static class SafeZoneAccess
{
    internal static readonly ConcurrentDictionary<long,SafeZoneInfo> Current=[];
    internal static ImmutableHashSet<long> Outside=ImmutableHashSet<long>.Empty;
}

/// <summary>Configuration metadata supplied by a mod that manages a zone. Power is in kW.</summary>
public sealed record ZoneLimits(float MinRadiusMeters,float MaxRadiusMeters,float DefaultRadiusMeters,
    float MinimumKW=0,float MaximumKW=0,uint ActivationSeconds=0,uint UpkeepItems=0,
    uint UpkeepMinutes=0,uint PullPerRequest=0,float FillRatio=0);

/// <summary>A terminal can point to an existing native zone. A request never creates a sphere by itself.</summary>
public sealed class SafeZoneController : BlockService
{
    private Func<long?>? read;
    private Func<bool,bool>? request;
    private int requesting;
    public ZoneLimits Limits { get; }
    internal SafeZoneController(ModContext owner,long id,ZoneLimits limits,Func<long?> readZone,Func<bool,bool>? activate)
        : base(owner,id,DeviceKind.SafeZone) => (Limits,read,request)=(limits,readZone,activate);
    public SafeZoneInfo? Zone
    {
        get
        {
            DemandAccess();
            var id=Volatile.Read(ref read)?.Invoke();
            DemandAccess();
            return id.HasValue ? Owner.GetSafeZone(id.Value) : null;
        }
    }
    public bool TrySetEnabled(bool enabled)
    {
        if(!Allowed || (enabled && !Operational) || Volatile.Read(ref request) is not { } handler ||
            Interlocked.Exchange(ref requesting,1)!=0) return false;
        try { return Allowed && handler(enabled); }
        finally { Volatile.Write(ref requesting,0); }
    }
    internal override void Release()
    {
        Interlocked.Exchange(ref read,null);
        Interlocked.Exchange(ref request,null);
    }
}

public sealed partial class ModContext
{
    /// <summary>Conservative local preview. Requires an explicit build grant and a separate
    /// server sample confirming the whole grid is outside every observed protected volume.</summary>
    public bool CanBuildOutsideSafeZones(long gridId) =>
        !JobStopping.IsCancellationRequested && Session is { LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long viewer } &&
        viewer!=0 && GetGrid(gridId)!=null && GetGridOwnership(gridId) is { CanBuild:true } grant &&
        grant.ViewerId==viewer && Volatile.Read(ref SafeZoneAccess.Outside).Contains(gridId);
    public ImmutableArray<SafeZoneInfo> SafeZones => JobStopping.IsCancellationRequested ? [] :
        SafeZoneAccess.Current.Values.OrderBy(zone=>zone.Id).ToImmutableArray();
    public SafeZoneInfo? GetSafeZone(long zoneId)=>JobStopping.IsCancellationRequested ? null :
        SafeZoneAccess.Current.GetValueOrDefault(zoneId);
    public SafeZoneController? GetSafeZoneController(long id)=>JobStopping.IsCancellationRequested ? null :
        BlockSystems.Find(id) as SafeZoneController;
    public SafeZoneController RegisterSafeZoneController(long id,ZoneLimits limits,Func<long?> readZoneId,
        Func<bool,bool>? request=null)
    {
        ArgumentNullException.ThrowIfNull(readZoneId);
        ArgumentNullException.ThrowIfNull(limits);
        if(!float.IsFinite(limits.MinRadiusMeters) || !float.IsFinite(limits.MaxRadiusMeters) ||
            !float.IsFinite(limits.DefaultRadiusMeters) || limits.MinRadiusMeters<=0 ||
            limits.DefaultRadiusMeters<limits.MinRadiusMeters || limits.DefaultRadiusMeters>limits.MaxRadiusMeters ||
            !float.IsFinite(limits.MinimumKW) || !float.IsFinite(limits.MaximumKW) || limits.MinimumKW<0 ||
            limits.MaximumKW<limits.MinimumKW || !float.IsFinite(limits.FillRatio) || limits.FillRatio is <0 or >1)
            throw new ArgumentOutOfRangeException(nameof(limits));
        return BlockSystems.Install(new SafeZoneController(this,id,limits,readZoneId,request));
    }
}
