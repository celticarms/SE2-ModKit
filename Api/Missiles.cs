using System.Collections.Immutable;

namespace SE2ML;

/// <summary>Observed simulated explosive projectile. Origin is the first observed position.
/// EntityId belongs to this observation only. A visual-only segment ends within one frame.</summary>
public sealed record MissileReading(long EntityId,AmmoSpec Ammo,long? LauncherId,long? Owner,
    WorldPoint Origin,WorldPoint Position,WorldPoint Velocity,float Integrity,TimeSpan FlightTime,bool VisualOnly);

/// <summary>An impact uniquely associated with an observed missile, after the simulation resolved it.</summary>
public sealed record MissileCollision(MissileReading Missile,ProjectileImpact Impact);

public sealed partial class ModContext
{
    public event Action<MissileReading>? MissileAdded;
    public event Action<MissileReading>? MissileMoved;
    public event Action<MissileCollision>? MissileCollided;
    /// <summary>An observation ended. This does not necessarily imply detonation.</summary>
    public event Action<MissileReading>? MissileRemoved;

    private volatile MissileFrame? missileFrame;
    /// <summary>Current read-only observations. A remote client may only see transient visual segments.</summary>
    public IReadOnlyDictionary<long,MissileReading> Missiles =>
        WorldStopping.IsCancellationRequested || missileWorld!=WorldStopping ? MissileFrame.Empty.Active :
            missileFrame?.Active ?? MissileFrame.Empty.Active;
    private CancellationToken missileWorld;

    internal void Publish(MissileFrame frame)
    {
        var token=WorldStopping;
        if(token.IsCancellationRequested || Stopping.IsCancellationRequested) return;
        var previous=Missiles;
        missileFrame=frame;
        missileWorld=token;
        foreach(var shot in frame.Active.Values)
        {
            if(!previous.ContainsKey(shot.EntityId)) NotifyEach(MissileAdded,shot,"Missile added");
            NotifyEach(MissileMoved,shot,"Missile moved");
        }
        foreach(var collision in frame.Collisions)
            if(previous.ContainsKey(collision.Missile.EntityId) || frame.Active.ContainsKey(collision.Missile.EntityId))
                NotifyEach(MissileCollided,collision,"Missile collision");
        foreach(var shot in previous.Values)
            if(!frame.Active.ContainsKey(shot.EntityId)) NotifyEach(MissileRemoved,shot,"Missile removed");
        if(frame.VisualOnly)
        {
            missileFrame=MissileFrame.Empty;
            foreach(var shot in frame.Active.Values) NotifyEach(MissileRemoved,shot,"Missile segment ended");
        }
    }
}

internal sealed record MissileFrame(ImmutableDictionary<long,MissileReading> Active,
    ImmutableArray<MissileCollision> Collisions,bool VisualOnly=false)
{
    internal static readonly MissileFrame Empty=new(ImmutableDictionary<long,MissileReading>.Empty,[]);
}

// SE2 exposes flight age and position, but no serializable projectile ID. Continue a track only
// for a one-to-one match. Ambiguous volleys start fresh observations rather than swapping identities.
internal sealed class MissileTracker
{
    // SE2 meteors also have flight and an explosion definition. Require a real magazine.
    // A projectile shared by multiple magazine types cannot identify its own magazine.
    internal static Dictionary<Guid,AmmoSpec> WeaponCatalog(IEnumerable<BlockSpecialization> definitions) =>
        definitions.OfType<ProjectileWeaponSpec>()
            .SelectMany(weapon=>weapon.Ammunition.Concat(weapon.EffectiveAmmunition))
            .Where(ammo=>ammo.IsMissile).GroupBy(ammo=>ammo.Projectile)
            .Where(group=>group.All(ammo=>ammo.Item==group.First().Item))
            .ToDictionary(group=>group.Key,group=>group.First());

    private static long nextId=1L<<58;
    private static long NextId()=>Interlocked.Increment(ref nextId);
    private MissileFrame previous=MissileFrame.Empty;
    private TimeSpan? sampledAt;

    private static double SquaredDistance(WorldPoint a,WorldPoint b) =>
        (a.X-b.X)*(a.X-b.X)+(a.Y-b.Y)*(a.Y-b.Y)+(a.Z-b.Z)*(a.Z-b.Z);

    private static bool Near(MissileReading shot,WorldPoint point,double dt)
    {
        var v=shot.Velocity;
        double radius=.25+Math.Max(shot.Ammo.Flight!.MaxVelocity,Math.Sqrt(v.X*v.X+v.Y*v.Y+v.Z*v.Z))*dt;
        return SquaredDistance(shot.Position,point)<=radius*radius;
    }

    internal MissileFrame Advance(TimeSpan now,IReadOnlyList<MissileReading> readings,
        IReadOnlyList<ProjectileImpact> impacts)
    {
        var elapsed=sampledAt.HasValue ? now-sampledAt.Value : TimeSpan.Zero;
        sampledAt=now;
        if(readings.Count==0 && previous.Active.Count==0) return MissileFrame.Empty;
        var current=ImmutableDictionary.CreateBuilder<long,MissileReading>();
        var matches=new Dictionary<int,MissileReading>();
        var used=new HashSet<long>();
        var ambiguous=new HashSet<long>();
        for(int i=0;i<readings.Count;i++)
        {
            var shot=readings[i];
            if(!shot.Ammo.IsMissile) continue;
            foreach(var last in previous.Active.Values)
            {
                var dt=shot.FlightTime-last.FlightTime;
                if(dt<TimeSpan.Zero || Math.Abs((dt-elapsed).TotalMilliseconds)>2 ||
                    last.Ammo.Projectile!=shot.Ammo.Projectile || last.LauncherId!=shot.LauncherId ||
                    last.Owner!=shot.Owner || !Near(last,shot.Position,dt.TotalSeconds)) continue;
                if(!used.Add(last.EntityId)) ambiguous.Add(last.EntityId);
                if(!matches.TryAdd(i,last))
                {
                    ambiguous.Add(last.EntityId);
                    ambiguous.Add(matches[i].EntityId);
                }
            }
        }
        for(int i=0;i<readings.Count;i++)
        {
            var shot=readings[i];
            if(!shot.Ammo.IsMissile) continue;
            shot=matches.TryGetValue(i,out var last) && !ambiguous.Contains(last.EntityId) ?
                shot with { EntityId=last.EntityId,Origin=last.Origin } :
                shot with { EntityId=NextId(),Origin=shot.Position };
            current.Add(shot.EntityId,shot);
        }
        // SE2 impact signals have no source ID. Only pair a unique nearby, disappearing
        // shot of the same type. Ignore late, duplicate or otherwise ambiguous effects.
        var collisions=new Dictionary<long,MissileCollision>();
        ambiguous.Clear();
        foreach(var hit in impacts)
        {
            MissileReading? candidate=null;
            foreach(var last in previous.Active.Values)
            {
                if(last.Ammo.Projectile!=hit.Projectile || !Near(last,hit.Position,
                    Math.Clamp(elapsed.TotalSeconds,0,.1)+.017)) continue;
                if(candidate!=null) { candidate=null; break; }
                candidate=last;
            }
            if(candidate==null || current.ContainsKey(candidate.EntityId)) continue;
            if(!collisions.TryAdd(candidate.EntityId,new(candidate,hit))) ambiguous.Add(candidate.EntityId);
        }
        return previous=new(current.ToImmutable(),[..collisions.Values.Where(c=>!ambiguous.Contains(c.Missile.EntityId))]);
    }

    internal static MissileFrame Segments(ProjectileFrame frame)
    {
        var active=ImmutableDictionary.CreateBuilder<long,MissileReading>();
        var collisions=ImmutableArray.CreateBuilder<MissileCollision>();
        foreach(var trace in frame.Traces)
        {
            if(!trace.Ammo.IsMissile) continue;
            var shot=new MissileReading(NextId(),trace.Ammo,trace.SourceId,null,trace.Origin,trace.End,
                trace.Velocity,trace.Ammo.Flight!.Integrity,TimeSpan.Zero,true);
            active.Add(shot.EntityId,shot);
            foreach(var hit in frame.Impacts)
                if(hit.TraceIndex==trace.Index) collisions.Add(new(shot,hit));
        }
        return new(active.ToImmutable(),collisions.ToImmutable(),true);
    }
}
