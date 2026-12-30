using System.Collections.Immutable;

namespace SE2ML;

public sealed record EventControllerSpec(Guid ComponentId) : BlockSpecialization(ComponentId);
public enum EventComparison { Equal,NotEqual,Greater,AtLeast,Less,AtMost }
public sealed record EventControllerReading(string? Parameter,EventComparison Comparison,float? Threshold,
    bool RequireAll,bool? Result,ImmutableArray<long> SelectedBlocks);
public readonly record struct EventControllerAction(long BlockId,int Branch);
internal static class EventControllerAccess
{
    internal static Func<long,long,int,CancellationToken,Task<bool>>? Trigger;
}

public sealed record TurretLimits(float RangeMeters,float MinElevationDegrees,float MaxElevationDegrees,
    float AzimuthRadiansPerSecond,float ElevationRadiansPerSecond,bool IdleRotation);
public sealed record TurretReading(bool Powered,bool UnderControl)
{
    /// <summary>Null when the server target reference could not be sampled.</summary>
    public bool? HasTarget { get; init; }
    /// <summary>The selected subsystem if available, otherwise the tracked grid or block. A target can be unmapped.</summary>
    public long? TargetEntityId { get; init; }
    public bool? Aligned { get; init; }
}
public enum CombatPriority { Closest,Largest,Smallest }

/// <summary>Only the provider decides hostility. Search is restricted to live, non-local grids in range.</summary>
public sealed class CombatController : ToolbarController
{
    private Func<GridInfo,bool>? hostile;
    private Func<bool>? flee;
    private int searching;
    private readonly object gate=new();
    private long? target;
    private object? searchLock;
    private bool fleeing;
    private CombatPriority priority;
    public bool Defensive=>Kind==DeviceKind.DefensiveCombat;
    public float RangeMeters { get; }
    public bool IsFleeing { get { lock(gate) return Operational && fleeing; } }
    public CombatPriority Priority
    {
        get { lock(gate) return priority; }
        set
        {
            DemandAccess();
            if(!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            lock(gate) priority=value;
        }
    }
    public long? TargetEntityId
    {
        get
        {
            lock(gate) return Operational && target is long id && Owner.GetGrid(-id)!=null ? id : null;
        }
    }
    internal CombatController(ModContext owner,long id,bool defensive,float range,Func<GridInfo,bool> predicate,Func<bool>? request)
        : base(owner,id,defensive ? DeviceKind.DefensiveCombat : DeviceKind.OffensiveCombat)
        => (RangeMeters,hostile,flee)=(range,predicate,request);

    public bool SetSearchLocked(bool locked,object key)
    {
        DemandAccess();
        ArgumentNullException.ThrowIfNull(key);
        lock(gate)
        {
            if(searchLock!=null && !ReferenceEquals(searchLock,key)) return false;
            searchLock=locked ? key : null;
            return true;
        }
    }
    public bool TrySearch()
    {
        if(!Operational || Interlocked.Exchange(ref searching,1)!=0) return false;
        try
        {
            lock(gate) if(searchLock!=null) return false;
            if(Volatile.Read(ref hostile) is not { } accept || Owner.GetEntity(BlockId) is not { Position:{ } here } self) return false;
            var rule=Priority;
            var found=Owner.GetEntities(false).Where(e=>e.IsGrid && e.GridId!=self.GridId && e.Grid!=null)
                .Select(e=>(Grid:e.Grid!,Distance:AutomationMath.Distance(here,e.Grid!.CellToWorld(
                    ((double)e.Grid.Bounds.Min.X+e.Grid.Bounds.Max.X)/2,
                    ((double)e.Grid.Bounds.Min.Y+e.Grid.Bounds.Max.Y)/2,
                    ((double)e.Grid.Bounds.Min.Z+e.Grid.Bounds.Max.Z)/2))))
                .Where(p=>p.Distance<=RangeMeters && accept(p.Grid))
                .OrderBy(p=>rule switch { CombatPriority.Largest=>-p.Grid.BlockCount,CombatPriority.Smallest=>p.Grid.BlockCount,_=>0 })
                .ThenBy(p=>p.Distance).ThenBy(p=>p.Grid.Id).FirstOrDefault().Grid;
            lock(gate)
            {
                if(!Operational || searchLock!=null) return false;
                target=found?.EntityId;
                return true;
            }
        }
        finally { Volatile.Write(ref searching,0); }
    }
    public bool TryFlee()
    {
        if(!Defensive || !Operational || Volatile.Read(ref flee)?.Invoke()!=true || !Operational) return false;
        lock(gate) fleeing=true;
        return true;
    }
    public void FinishFlee() { DemandAccess(); lock(gate) fleeing=false; }
    internal override void Release()
    {
        base.Release();
        Interlocked.Exchange(ref hostile,null);
        Interlocked.Exchange(ref flee,null);
        lock(gate) { target=null; searchLock=null; fleeing=false; }
    }
}

internal static class AutomationMath
{
    internal static double Distance(WorldPoint a,WorldPoint b)
    {
        double x=a.X-b.X,y=a.Y-b.Y,z=a.Z-b.Z;
        return Math.Sqrt(x*x+y*y+z*z);
    }
}
public readonly record struct TurretOrder(long BlockId,long? EntityId,bool Track);
/// <summary>The provider moves the joint. A rejected order never changes the requested target.</summary>
public sealed class TurretController : ToolbarController
{
    private Func<TurretOrder,bool>? aim;
    private Func<bool>? aligned;
    private int changing;
    private long target;
    public float RangeMeters { get; }
    public long? TargetEntityId=>Operational && Interlocked.Read(ref target) is long id && id!=0 &&
        Owner.GetEntity(id)!=null ? id : null;
    public bool IsAimed=>TargetEntityId.HasValue && Volatile.Read(ref aligned)?.Invoke()==true;
    public bool Tracking { get; private set; }
    internal TurretController(ModContext owner,long id,float range,Func<TurretOrder,bool> handler,Func<bool> isAligned)
        : base(owner,id,DeviceKind.TurretController) => (RangeMeters,aim,aligned)=(range,handler,isAligned);
    public bool TryTarget(long? entityId,bool track)
    {
        if(!Operational || Interlocked.Exchange(ref changing,1)!=0) return false;
        try
        {
            if(entityId.HasValue && (Owner.GetEntity(BlockId) is not { Position:{ } origin } own ||
                Owner.GetEntity(entityId.Value) is not { Position:{ } pos } other || own.GridId==other.GridId ||
                !(AutomationMath.Distance(origin,pos)<=RangeMeters))) return false;
            if(Volatile.Read(ref aim)?.Invoke(new(BlockId,entityId,track && entityId.HasValue))!=true || !Operational) return false;
            Tracking=track && entityId.HasValue;
            Interlocked.Exchange(ref target,entityId??0);
            return true;
        }
        finally { Volatile.Write(ref changing,0); }
    }
    internal override void Release()
    {
        base.Release();
        Interlocked.Exchange(ref aim,null);
        Interlocked.Exchange(ref aligned,null);
        Interlocked.Exchange(ref target,0);
    }
}

public sealed record LaserLimits(float MaximumRangeMeters,bool RequireLineOfSight=false,
    float IdleMW=0,float TurningMW=0,float LasingMW=0);
public enum LaserState { Idle,Searching,Connected,OutOfRange }
/// <summary>Local point-to-point link between registered endpoints. Both ranges and clearance policies apply.</summary>
public sealed class LaserLink : BlockService
{
    private static readonly object links=new();
    private Func<WorldPoint,WorldPoint,bool>? clear;
    private Action<long,string>? receive;
    private LaserLink? peer;
    private float range;
    private WorldPoint? target;
    public LaserLimits Limits { get; }
    public float RangeMeters
    {
        get=>Volatile.Read(ref range);
        set
        {
            DemandAccess();
            if(!float.IsFinite(value) || value<=0 || value>Limits.MaximumRangeMeters) throw new ArgumentOutOfRangeException(nameof(value));
            Volatile.Write(ref range,value);
        }
    }
    public WorldPoint? Target { get { lock(links) return target; } }
    public long? OtherId=>ConnectedPeer()?.BlockId;
    public LaserState Status => OtherId.HasValue ? LaserState.Connected : Target is not { } pos ? LaserState.Idle :
        Position is { } here && AutomationMath.Distance(here,pos)>RangeMeters ? LaserState.OutOfRange : LaserState.Searching;
    internal LaserLink(ModContext owner,long id,LaserLimits limits,Func<WorldPoint,WorldPoint,bool>? clearance,Action<long,string>? handler)
        : base(owner,id,DeviceKind.LaserAntenna) => (Limits,range,clear,receive)=(limits,limits.MaximumRangeMeters,clearance,handler);
    private WorldPoint? Position=>Operational ? Owner.GetEntity(BlockId)?.Position : null;
    public bool InRange(LaserLink other)=>this!=other && Position is { } a && other.Position is { } b &&
        AutomationMath.Distance(a,b)<=Math.Min(RangeMeters,other.RangeMeters);
    private bool Available(LaserLink other)=>InRange(other) && Position is { } a && other.Position is { } b &&
        (!Limits.RequireLineOfSight || Volatile.Read(ref clear)?.Invoke(a,b)==true) &&
        (!other.Limits.RequireLineOfSight || Volatile.Read(ref other.clear)?.Invoke(b,a)==true);
    private LaserLink? ConnectedPeer()
    {
        var other=Volatile.Read(ref peer);
        if(other==null || !Available(other)) return null;
        lock(links) return peer==other && other.peer==this && Operational && other.Operational ? other : null;
    }
    public void SetTarget(WorldPoint pos)
    {
        DemandAccess();
        if(!double.IsFinite(pos.X) || !double.IsFinite(pos.Y) || !double.IsFinite(pos.Z)) throw new ArgumentOutOfRangeException(nameof(pos));
        lock(links) { Disconnect(); target=pos; }
    }
    public bool TryConnect()
    {
        if(Target is not { } requested || Position is not { } here) return false;
        var candidates=Owner.GetBlocks().Select(b=>BlockSystems.Find(b.Id)).OfType<LaserLink>()
            .Where(b=>b!=this && b.Position is { } p && AutomationMath.Distance(p,requested)<=.25).Take(2).ToArray();
        if(candidates.Length!=1 || !Available(candidates[0])) return false;
        var other=candidates[0];
        lock(links)
        {
            if(!Operational || !other.Operational || Target!=requested || other.peer!=null && other.peer!=this ||
                other.target is { } expected && AutomationMath.Distance(expected,here)>.25) return false;
            peer=other;
            other.peer=this;
            return true;
        }
    }
    public bool TrySend(string message)
    {
        if(message==null || message.Length>4096 || ConnectedPeer() is not { } other ||
            Volatile.Read(ref other.receive) is not { } handler) return false;
        handler(BlockId,message);
        return true;
    }
    public void Disconnect()
    {
        lock(links)
        {
            if(peer is { } other && other.peer==this) other.peer=null;
            peer=null;
            target=null;
        }
    }
    internal override void Release()
    {
        Disconnect();
        Interlocked.Exchange(ref clear,null);
        Interlocked.Exchange(ref receive,null);
    }
}

public sealed partial class ModContext
{
    public CombatController RegisterCombatController(long id,bool defensive,float rangeMeters,
        Func<GridInfo,bool> isEnemy,Func<bool>? requestFlee=null)
    {
        ArgumentNullException.ThrowIfNull(isEnemy);
        CheckRange(rangeMeters);
        return BlockSystems.Install(new CombatController(this,id,defensive,rangeMeters,isEnemy,requestFlee));
    }
    public LaserLink RegisterLaserLink(long id,LaserLimits limits,Func<WorldPoint,WorldPoint,bool>? hasLineOfSight=null,
        Action<long,string>? receive=null)
    {
        ArgumentNullException.ThrowIfNull(limits);
        CheckRange(limits.MaximumRangeMeters);
        if(limits.RequireLineOfSight) ArgumentNullException.ThrowIfNull(hasLineOfSight);
        if(new[]{limits.IdleMW,limits.TurningMW,limits.LasingMW}.Any(p=>p<0 || !float.IsFinite(p)))
            throw new ArgumentOutOfRangeException(nameof(limits));
        return BlockSystems.Install(new LaserLink(this,id,limits,hasLineOfSight,receive));
    }
    public TurretController RegisterTurretController(long id,float rangeMeters,Func<TurretOrder,bool> aim,Func<bool> aligned)
    {
        CheckRange(rangeMeters);
        ArgumentNullException.ThrowIfNull(aim);
        ArgumentNullException.ThrowIfNull(aligned);
        return BlockSystems.Install(new TurretController(this,id,rangeMeters,aim,aligned));
    }
    private static void CheckRange(float range)
    {
        if(!float.IsFinite(range) || range<=0) throw new ArgumentOutOfRangeException(nameof(range));
    }
    public BlockService? GetAutomation(long id)=>!JobStopping.IsCancellationRequested &&
        BlockSystems.Find(id) is { } service && service is CombatController or TurretController or LaserLink ? service : null;
    public event Action<EventControllerAction>? EventControllerTriggered;
    internal void Publish(EventControllerAction action)
    {
        if(!JobStopping.IsCancellationRequested) NotifyEach(EventControllerTriggered,action,"Event controller");
    }
    public async Task<bool> TriggerEventControllerAsync(long id,int branch,CancellationToken cancel=default)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,cancel);
        linked.Token.ThrowIfCancellationRequested();
        if(branch is not (0 or 1) || !BlockSystems.CanEdit(this,id) || Session?.LocalPlayerId is not long viewer ||
            GetDevice(id) is not { Working:true,Kind:DeviceKind.EventController } ||
            Volatile.Read(ref EventControllerAccess.Trigger) is not { } handler) return false;
        return await handler(id,viewer,branch,linked.Token).ConfigureAwait(false);
    }
}
