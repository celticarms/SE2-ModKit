namespace SE2ML;

internal static class JointAccess
{
    internal static Func<long,long,float,float,CancellationToken,Task<bool>>? Limits;
    internal static Func<long,long,float,int,CancellationToken,Task<bool>>? Drive;
}

public sealed partial class Block
{
    /// <summary>Set local travel bounds in metres or radians on an idle attached joint.</summary>
    public async Task<bool> SetJointLimitsAsync(float min,float max,CancellationToken token=default)
    {
        if(!float.IsFinite(min)||!float.IsFinite(max)||min>=max)throw new ArgumentException("Supply increasing finite limits.");
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        linked.Token.ThrowIfCancellationRequested();
        return Exists && context.Session is {LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long viewer} &&
            Volatile.Read(ref JointAccess.Limits) is {} set &&
            await set(Id,viewer,min,max,linked.Token).ConfigureAwait(false);
    }

    /// <summary>Drive an attached physical joint in m/s or rad/s. A zero speed stops it immediately.</summary>
    public async Task<bool> DriveJointAsync(float velocity,TimeSpan duration,CancellationToken token=default)
    {
        if(!float.IsFinite(velocity))throw new ArgumentOutOfRangeException(nameof(velocity));
        if(duration<TimeSpan.Zero || duration>TimeSpan.FromSeconds(30) ||
           velocity!=0 && duration.TotalMilliseconds<100)throw new ArgumentOutOfRangeException(nameof(duration));
        using var active=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        active.Token.ThrowIfCancellationRequested();
        if(!Exists || context.Session is not {LocalOnly:true,IsServer:true,IsDedicated:false,LocalPlayerId:long viewer} ||
            context.GetConnection(Id) is not {Attached:true,Kind:ConnectionKind.Piston or ConnectionKind.Hinge} ||
            Volatile.Read(ref JointAccess.Drive) is not {} drive)return false;
        if(velocity!=0 && !AllowsSpeed(velocity))return false;
        if(!await drive(Id,viewer,velocity,(int)duration.TotalMilliseconds,active.Token).ConfigureAwait(false))return false;
        return true;
    }

    internal bool AllowsSpeed(float speed)=>float.IsFinite(speed) && context.Specializations.GetValueOrDefault(Info.DefinitionId) switch {
        PistonSpec p=>speed>=p.MinVelocity && speed<=p.MaxVelocity,
        MotorStatorSpec h=>speed>=h.MinVelocity && speed<=h.MaxVelocity,
        _=>false
    };

    /// <summary>Cast against the attached rigid head only. Grid IDs use the negative physics convention.</summary>
    public async Task<FaceProbe[]> ProbeHeadAsync(CancellationToken token=default)
    {
        if(!Exists || context.GetConnection(Id) is not {Attached:true,OtherBlockId:long peer,OtherGridId:long grid,
            Kind:ConnectionKind.Hinge or ConnectionKind.Piston} ||
            context.Blocks().FirstOrDefault(x=>x.Id==peer && x.Info.GridId==grid) is not {} head)return [];
        var probes=await head.ProbeCollisionAsync(token).ConfigureAwait(false);
        if(context.GetConnection(Id)?.OtherBlockId!=peer)return [];
        return probes.Where(p=>p.Hit?.EntityId==peer || p.Hit?.EntityId==-grid).ToArray();
    }
}

/// <summary>Named blocks sharing one base grid. A split or removal invalidates the assembly.</summary>
public sealed class MachineAssembly
{
    private readonly Dictionary<string,Block> parts=new(StringComparer.OrdinalIgnoreCase);
    public Block Root { get; }
    public MachineAssembly(Block root,params (string Role,Block Part)[] members)
    {
        Root=root;
        var ids=new HashSet<long>{root.Id};
        foreach(var (role,part) in members){
            if(string.IsNullOrWhiteSpace(role) || part.Context!=root.Context || !ids.Add(part.Id) || !parts.TryAdd(role,part))
                throw new ArgumentException("Choose distinct roles and blocks from one mod.");
        }
        if(!Intact)throw new ArgumentException("Use live blocks on one grid.");
    }
    public bool Intact=>Root.Exists && parts.Values.All(b=>b.Exists &&
        Root.Context.GetBlock(b.Id)?.GridId==Root.Context.GetBlock(Root.Id)?.GridId);
    public Block this[string role]=>Intact?parts[role]:throw new InvalidOperationException("Assembly changed.");

    /// <summary>Run a coordinated stroke. If any drive refuses, signal the others to stop. Movement cannot be rolled back.</summary>
    public async Task<bool> StrokeAsync(TimeSpan duration,IReadOnlyDictionary<string,float> speeds,CancellationToken token=default)
    {
        var axes=speeds.Select(p=>(Axis:this[p.Key],Speed:p.Value)).ToArray();
        if(axes.Length==0 || axes.DistinctBy(x=>x.Axis.Id).Count()!=axes.Length ||
            axes.Any(a=>a.Speed==0 || !a.Axis.AllowsSpeed(a.Speed) ||
              Root.Context.GetConnection(a.Axis.Id) is not {Attached:true,Kind:ConnectionKind.Piston or ConnectionKind.Hinge}))return false;
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
        async Task<bool> Move(Block axis,float speed){
            try{
                if(await axis.DriveJointAsync(speed,duration,stop.Token).ConfigureAwait(false))return true;
                stop.Cancel();
                return false;
            }catch(OperationCanceledException) when(stop.IsCancellationRequested && !token.IsCancellationRequested){return false;}
            catch{stop.Cancel();throw;}
        }
        var running=Task.WhenAll(axes.Select(a=>Move(a.Axis,a.Speed)));
        while(!running.IsCompleted){
            if(!Intact)stop.Cancel();
            await Task.WhenAny(running,Task.Delay(50)).ConfigureAwait(false);
        }
        return (await running.ConfigureAwait(false)).All(x=>x) && Intact;
    }
}
