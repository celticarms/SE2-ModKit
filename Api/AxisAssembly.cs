namespace SE2ML;

/// <summary>A piston, hinge or rotor drive. Speed is m/s for pistons and rad/s for rotary joints.</summary>
public readonly record struct AxisDrive(Block Axis,float Speed);

/// <summary>Connected physical axes, including serial subgrids. Rebuild after a change in topology.</summary>
public sealed class AxisAssembly
{
    readonly Block[] axes;
    readonly ConnectionInfo[] links;
    int active;
    public AxisAssembly(params Block[] members)
    {
        if(members is not {Length:>=1 and <=16} || members.Any(b=>b==null || !b.Exists || b.Context!=members[0].Context) ||
            members.DistinctBy(b=>b.Id).Count()!=members.Length)throw new ArgumentException("Select distinct live axes in one context.");
        axes=members.ToArray();
        links=axes.Select(b=>b.Context.GetConnection(b.Id) is {Attached:true,OtherGridId:not null,OtherBlockId:not null,
            Kind:ConnectionKind.Hinge or ConnectionKind.Piston} link ? link : throw new ArgumentException("Missing joint or head.")).ToArray();
        var grids=new HashSet<long>{links[0].GridId};
        for(int i=0;i<links.Length;i++)
            foreach(var l in links)
                if(grids.Contains(l.GridId)||grids.Contains(l.OtherGridId!.Value)){
                    grids.Add(l.GridId);
                    grids.Add(l.OtherGridId!.Value);
                }
        if(links.Any(l=>!grids.Contains(l.GridId)))throw new ArgumentException("Axes must form one connected mechanism.");
    }

    internal bool Contains(Block axis)=>axes.Contains(axis);
    public bool Intact=>axes.Select((a,i)=>a.Exists && a.Context.GetConnection(a.Id) is {Attached:true} current &&
        current.GridId==links[i].GridId && current.OtherGridId==links[i].OtherGridId &&
        current.OtherBlockId==links[i].OtherBlockId).All(x=>x);

    /// <summary>True only for distinct attached heads on one moving grid driven from one or more bases.</summary>
    public bool SharedPlatform=>Intact && axes.Length>=2 && links[0].GridId!=links[0].OtherGridId &&
        links.All(l=>l.GridId!=l.OtherGridId && l.OtherGridId==links[0].OtherGridId) &&
        links.DistinctBy(l=>l.OtherBlockId).Count()==axes.Length;

    /// <summary>Run a subset of axes together. Cancel all leases on disconnect, refusal or failed interlock.</summary>
    public async Task<bool> DriveAsync(IEnumerable<AxisDrive> commands,TimeSpan duration,
        Func<bool>? interlock=null,CancellationToken token=default)
    {
        var moves=commands.Take(17).ToArray();
        if(moves.Length==0 || moves.Any(m=>m.Axis==null) || moves.DistinctBy(m=>m.Axis.Id).Count()!=moves.Length ||
           moves.Any(m=>!axes.Contains(m.Axis)||m.Speed==0||!m.Axis.AllowsSpeed(m.Speed)) ||
           Interlocked.Exchange(ref active,1)!=0)return false;
        try{
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(token);
            bool Ready()=>Intact && (interlock?.Invoke()??true);
            if(!Ready())return false;
            async Task<bool> Drive(AxisDrive m){
                bool ok=false;
                try{return ok=await m.Axis.DriveJointAsync(m.Speed,duration,stop.Token).ConfigureAwait(false);}
                catch(OperationCanceledException) when(stop.IsCancellationRequested && !token.IsCancellationRequested){return false;}
                finally{if(!ok)stop.Cancel();}
            }
            var jobs=Task.WhenAll(moves.Select(Drive));
            try{
                while(!jobs.IsCompleted){
                    await Task.WhenAny(jobs,Task.Delay(50)).ConfigureAwait(false);
                    if(!Ready()){stop.Cancel();break;}
                }
            }catch{stop.Cancel();try{await jobs.ConfigureAwait(false);}catch(OperationCanceledException){}throw;}
            return (await jobs.ConfigureAwait(false)).All(ok=>ok) && !stop.IsCancellationRequested && Ready();
        }finally{Volatile.Write(ref active,0);}
    }
}
