using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace SE2ML;

/// <summary>Positive grid IDs for a split whose two grids have entered the block index.</summary>
public sealed record GridSplit(long OriginalGridId,long NewGridId);
public sealed record GridStaticChange(long GridId,bool IsStatic);

public enum GridLinkKind { Logical, Physical, Mechanical, Electrical }
public enum ConnectionKind { Piston, Hinge, Connector, LandingGear, PistonHead, RotorHead, MechanicalHead }
public enum ConnectionCommand { Attach, Detach, Reverse, Extend, Retract, Connect, Disconnect, Lock, Unlock,
    EnableAutoLock, DisableAutoLock, EnableParking, DisableParking }

/// <summary>SE2 hinge and rotor limits. Definition angles are degrees, speeds radians per second, displacement metres.</summary>
public sealed record MotorStatorSpec(Guid ComponentId,bool Advanced,float MaxForce,float MinVelocity,float MaxVelocity,
    float MinOffset,float MaxOffset,float? MinAngleDeg,float? MaxAngleDeg,ImmutableArray<Guid> TopTypes)
    : BlockSpecialization(ComponentId);
public sealed record MotorHeadSpec(Guid ComponentId,bool Advanced,Guid TopType) : BlockSpecialization(ComponentId);

/// <summary>Angles and angular speeds are in radians and radians per second. Offset is in metres.</summary>
public sealed record HingeReading(float Angle,float Velocity,float Minimum,float Maximum,bool Limited,
    float Force,float Offset,bool Locked);

/// <summary>Positive grid and block IDs are session handles. A connected peer may be outside the index.
/// Magnetic locks can also point to terrain, which does not join a grid group.</summary>
public sealed record ConnectionInfo(long BlockId,long GridId,ConnectionKind Kind,bool Attached,
    long? OtherBlockId=null,long? OtherGridId=null)
{
    public long? VoxelMapId { get; init; }
    public bool? ConveyorConnected { get; init; }
    public bool Ready { get; init; }
    public long? ReadyBlockId { get; init; }
    public long? ReadyGridId { get; init; }
    public bool? AutoLock { get; init; }
    public bool? Parking { get; init; }
    public HingeReading? Hinge { get; init; }
    public float? MinDistance { get; init; }
    public float? MaxDistance { get; init; }

    internal bool Accepts(ConnectionCommand command) => (Kind,command) switch
    {
        (ConnectionKind.Connector,ConnectionCommand.Connect) or
        (ConnectionKind.LandingGear,ConnectionCommand.Lock) => !Attached && Ready,
        (ConnectionKind.LandingGear,ConnectionCommand.EnableAutoLock or ConnectionCommand.DisableAutoLock) => AutoLock.HasValue,
        (ConnectionKind.LandingGear,ConnectionCommand.EnableParking or ConnectionCommand.DisableParking) => Parking.HasValue,
        (ConnectionKind.Connector,ConnectionCommand.Disconnect) or
        (ConnectionKind.LandingGear,ConnectionCommand.Unlock) => Attached,
        (ConnectionKind.Piston or ConnectionKind.Hinge,ConnectionCommand.Attach) => !Attached,
        (ConnectionKind.Piston or ConnectionKind.Hinge,ConnectionCommand.Detach) => Attached,
        (ConnectionKind.Piston,ConnectionCommand.Reverse or ConnectionCommand.Extend or ConnectionCommand.Retract) => true,
        _ => false
    };
}

internal sealed class ConnectionSnapshot
{
    private static long counter;
    internal readonly long Version=Interlocked.Increment(ref counter);
    internal readonly Dictionary<long,ConnectionInfo> Devices;
    private readonly Dictionary<(long,GridLinkKind),ImmutableArray<long>> groups=[];
    internal ImmutableArray<long> Group(long id,GridLinkKind kind) =>
        groups.TryGetValue((id,kind),out var result) ? result : [];

    internal ConnectionSnapshot(Dictionary<long,ConnectionInfo> devices,IEnumerable<long> gridIds,
        IEnumerable<(long,long,GridLinkKind)> links)
    {
        Devices=devices;
        var ids=gridIds.Where(id=>id>0).Distinct().ToArray();
        var edges=links.ToLookup(edge=>edge.Item3);
        foreach(var kind in Enum.GetValues<GridLinkKind>())
        {
            var parent=ids.ToDictionary(id=>id);
            long Root(long id)
            {
                while(parent[id]!=id) id=parent[id]=parent[parent[id]];
                return id;
            }
            void Join(long first,long second)
            {
                if(!parent.ContainsKey(first) || !parent.ContainsKey(second)) return;
                var a=Root(first);
                var b=Root(second);
                if(a!=b) parent[Math.Max(a,b)]=Math.Min(a,b);
            }
            foreach(var (first,second,_) in edges[kind]) Join(first,second);
            if(kind is GridLinkKind.Mechanical or GridLinkKind.Physical)
                foreach(var link in devices.Values)
                    if(link.Attached && link.OtherGridId is long grid &&
                        (kind==GridLinkKind.Physical || link.Kind is ConnectionKind.Piston or ConnectionKind.Hinge))
                        Join(link.GridId,grid);
            foreach(var component in ids.GroupBy(Root))
            {
                var members=component.Order().ToImmutableArray();
                foreach(var id in members) groups[(id,kind)]=members;
            }
        }
    }
}

internal static class ConnectionAccess
{
    internal static volatile ConnectionSnapshot Current=new([],[],[]);
    internal static readonly ConcurrentDictionary<long,ConnectionKind> Kinds=[];
    internal static Func<long,long,ConnectionCommand,long?,CancellationToken,Task<bool>>? Request;
    internal static void Reset()
    {
        Volatile.Write(ref Request,null);
        Kinds.Clear();
        Current=new([],[],[]);
    }
}

public sealed partial class ModContext
{
    public event Action<GridSplit>? GridSplit;
    public event Action<GridStaticChange>? GridStaticChanged;
    internal void Publish(GridSplit split)
    {
        Invalidate(new(split.OriginalGridId,split.NewGridId,null));
        NotifyEach(GridSplit,split,"Grid split");
    }
    internal void Publish(GridStaticChange change) => NotifyEach(GridStaticChanged,change,"Grid motion");

    public long GridConnectionVersion => JobStopping.IsCancellationRequested ? 0 : ConnectionAccess.Current.Version;
    /// <summary>The group includes the requested grid. Missing or unloaded grids return an empty result.</summary>
    public ImmutableArray<long> GetGridGroup(long gridId,GridLinkKind kind=GridLinkKind.Logical) =>
        JobStopping.IsCancellationRequested ? [] : ConnectionAccess.Current.Group(gridId,kind);
    public ConnectionInfo? GetConnection(long blockId) =>
        JobStopping.IsCancellationRequested ? null : ConnectionAccess.Current.Devices.GetValueOrDefault(blockId);
    public ConnectionKind? GetConnectionKind(long blockId) =>
        !JobStopping.IsCancellationRequested && ConnectionAccess.Kinds.TryGetValue(blockId,out var kind) ?
            kind : GetConnection(blockId)?.Kind;

    public bool CanRequestConnection(long blockId,ConnectionCommand command) =>
        Session is { LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long viewer } &&
        GetConnection(blockId) is {} link && link.Accepts(command) &&
        (OwnershipAccess.CanEdit(blockId) || link.Kind==ConnectionKind.LandingGear &&
         GetGridOwnership(link.GridId) is {CanBuild:true} grid && grid.OwnerId==viewer && grid.ViewerId==viewer) &&
        Volatile.Read(ref ConnectionAccess.Request)!=null;

    /// <summary>True means the native command was issued. Sample the endpoint again to confirm the outcome.</summary>
    public Task<bool> RequestConnectionAsync(long blockId,ConnectionCommand command,CancellationToken cancellationToken=default)=>
        RequestTargetAsync(blockId,command,null,cancellationToken);

    internal async Task<bool> RequestTargetAsync(long blockId,ConnectionCommand command,long? target,CancellationToken cancellationToken)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(JobStopping,cancellationToken);
        linked.Token.ThrowIfCancellationRequested();
        if(Session is not { LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long identity } ||
            GetConnection(blockId) is not {} link || !link.Accepts(command) ||
            !OwnershipAccess.CanEdit(blockId) && !(link.Kind==ConnectionKind.LandingGear &&
                GetGridOwnership(link.GridId) is {CanBuild:true} grid && grid.OwnerId==identity && grid.ViewerId==identity) ||
            Volatile.Read(ref ConnectionAccess.Request) is not { } request) return false;
        return await request(blockId,identity,command,target,linked.Token).ConfigureAwait(false);
    }

    /// <summary>Queue without blocking the client thread. Later refusals are logged.</summary>
    public bool RequestConnection(long blockId,ConnectionCommand command)
    {
        var task=RequestConnectionAsync(blockId,command);
        if(task.IsCompletedSuccessfully) return task.Result;
        async Task Observe()
        {
            try
            {
                if(!await task.ConfigureAwait(false)) Log($"Connection command {command} refused on {blockId}.");
            }
            catch(OperationCanceledException) { }
            catch(Exception ex) { Log($"Connection command {command} failed on {blockId}: {ex.Message}"); }
        }
        _=Observe();
        return !task.IsCanceled && !task.IsFaulted;
    }
}
