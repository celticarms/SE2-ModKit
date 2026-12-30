using System.Collections.Immutable;

namespace SE2ML;

/// <summary>Definition values before armor or other native damage modifiers. A missing channel is null.</summary>
public readonly record struct ProjectileDamage(float? Block,float? Character,float? Critical,float? Npc,float? NpcCritical);

public sealed record SimulatedFlight(float Mass,float Acceleration,float MaxVelocity,TimeSpan Lifetime,float Integrity);

/// <summary>A client-visible SE2 tracer segment. The index is valid only during delivery of a single frame.</summary>
public sealed record ProjectileTrace(int Index,AmmoSpec Ammo,long? SourceId,WorldPoint Origin,
    WorldPoint End,WorldPoint Velocity,bool StartsAtMuzzle);

/// <summary>One native visual impact. TraceIndex is null if there is no unique matching segment in this frame.</summary>
public sealed record ProjectileImpact(Guid Projectile,long? TargetId,WorldPoint Position,
    WorldPoint Direction,WorldPoint Normal,Guid? Material,bool Grid,bool Critical,bool Fatal,bool Ineffective)
{
    public int? TraceIndex { get; internal init; }
}

public sealed partial class ModContext
{
    /// <summary>Runs once per observed tracer, which may represent only part of a shot.</summary>
    public event Action<ProjectileTrace>? ProjectileAdded;
    /// <summary>Reports impacts independently of tracers, after the game resolves the hit.</summary>
    public event Action<ProjectileImpact>? ProjectileHit;
    /// <summary>Ends the observation window. Does not imply a physical projectile was destroyed.</summary>
    public event Action<ProjectileTrace>? ProjectileRemoving;

    internal void Publish(ProjectileFrame frame)
    {
        if(WorldStopping.IsCancellationRequested || Stopping.IsCancellationRequested) return;
        foreach(var trace in frame.Traces) NotifyEach(ProjectileAdded,trace,"Projectile added");
        foreach(var hit in frame.Impacts) NotifyEach(ProjectileHit,hit,"Projectile impact");
        for(int i=frame.Traces.Length-1;i>=0;i--)
            NotifyEach(ProjectileRemoving,frame.Traces[i],"Projectile removed");
    }
}

// The two SE2 signals do not share a projectile ID. Only join an unambiguous pair
// with matching definition and endpoint, never associate hits by delivery order.
internal sealed class ProjectileFrame
{
    internal readonly ImmutableArray<ProjectileTrace> Traces;
    internal readonly ImmutableArray<ProjectileImpact> Impacts;
    internal ProjectileFrame(List<ProjectileTrace> traces,List<ProjectileImpact> impacts)
    {
        Traces=[..traces];
        if(impacts.Count==0 || traces.Count==0) { Impacts=[..impacts]; return; }
        var endpoints=new Dictionary<(Guid,long,long,long),int>();
        for(int i=0;i<traces.Count;i++)
        {
            var trace=traces[i];
            var key=Endpoint(trace.Ammo.Projectile,trace.End);
            if(!endpoints.TryAdd(key,i)) endpoints[key]=-1;
        }
        var unique=new HashSet<(Guid,long,long,long)>();
        foreach(var impact in impacts)
        {
            var key=Endpoint(impact.Projectile,impact.Position);
            if(!unique.Add(key)) endpoints[key]=-1;
        }
        var joined=ImmutableArray.CreateBuilder<ProjectileImpact>(impacts.Count);
        foreach(var hit in impacts)
            joined.Add(endpoints.TryGetValue(Endpoint(hit.Projectile,hit.Position),out int index) && index>=0
                ? hit with { TraceIndex=Traces[index].Index } : hit);
        Impacts=joined.MoveToImmutable();
    }

    // Tracer origins are transmitted as single-precision offsets. Quantize world positions to centimetres.
    private static (Guid,long,long,long) Endpoint(Guid projectile,WorldPoint point) =>
        (projectile,(long)Math.Round(point.X*100),(long)Math.Round(point.Y*100),(long)Math.Round(point.Z*100));
}
