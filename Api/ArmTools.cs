namespace SE2ML;

/// <summary>Implement this on a tool fitted to a wrist grid. Active requests operation, false requests release.</summary>
public interface IArmTool
{
    Block Mount {get;}
    Task<bool> SetActiveAsync(bool active,long targetGrid,CancellationToken token);
}

/// <summary>Bind a custom end effector to a live wrist and transform its tool centre from local metres.</summary>
public sealed class ToolAttachment
{
    readonly MechanicalRig rig;
    readonly long wrist;
    readonly WorldPoint local;
    readonly IArmTool tool;
    public ToolAttachment(MechanicalRig rig,long wristGrid,IArmTool tool,WorldPoint localMetres)
    {
        this.rig=rig;
        wrist=wristGrid;
        this.tool=tool;
        local=localMetres;
        new MotionBox(local,default).Validate();
        if(!Connected)throw new ArgumentException("Tool must be mounted on a live wrist grid of this rig.");
    }
    public bool Connected=>rig.Assembly.Intact && rig.Grids.Contains(wrist) && tool.Mount.Exists &&
        tool.Mount.Context==rig.Joints[0].Context && tool.Mount.Info.GridId==wrist;
    public WorldPoint Tip{
        get{
            if(!Connected||tool.Mount.Context.GetGrid(wrist) is not {} grid)throw new InvalidOperationException("Tool disconnected");
            return grid.CellToWorld(local.X/GridInfo.CellSize,local.Y/GridInfo.CellSize,local.Z/GridInfo.CellSize);
        }
    }
    public Task<bool> OperateAsync(bool active,long targetGrid,CancellationToken token=default)
    {
        if(!Connected || targetGrid<=0 || rig.Grids.Contains(targetGrid))return Task.FromResult(false);
        return tool.SetActiveAsync(active,targetGrid,token);
    }
}

/// <summary>Native magnetic plate or landing gear. Confirm the requested peer and disable auto-lock before releasing.</summary>
public sealed class MagneticGripper : IArmTool
{
    int busy;
    public Block Mount {get;}
    public ConnectionInfo? State=>Mount.Exists?Mount.Context.GetConnection(Mount.Id):null;
    public long? Payload=>State is {Attached:true} s?s.OtherGridId:null;
    public MagneticGripper(Block mount){
        Mount=mount;
        if(State?.Kind!=ConnectionKind.LandingGear)throw new ArgumentException("Expected a magnetic device.");
    }
    public async Task<bool> SetActiveAsync(bool active,long targetGrid,CancellationToken token=default)
    {
        if(targetGrid<=0||targetGrid==Mount.Info.GridId||Interlocked.Exchange(ref busy,1)!=0)return false;
        try{
            var api=Mount.Context;
            using var stop=CancellationTokenSource.CreateLinkedTokenSource(token,api.WorldStopping);
            stop.Token.ThrowIfCancellationRequested();
            if(State is not {} before)return false;
            if(active && before.Attached)return before.OtherGridId==targetGrid;
            if(active?before.ReadyGridId!=targetGrid:before.OtherGridId!=targetGrid)return false;
            if(!active && before.AutoLock==true){
                if(!await api.RequestConnectionAsync(Mount.Id,ConnectionCommand.DisableAutoLock,stop.Token).ConfigureAwait(false))return false;
                for(int i=0;i<20 && State?.AutoLock!=false;i++)await Task.Delay(50,stop.Token).ConfigureAwait(false);
                if(State?.AutoLock!=false)return false;
            }
            if(!await api.RequestTargetAsync(Mount.Id,active?ConnectionCommand.Lock:ConnectionCommand.Unlock,targetGrid,stop.Token).ConfigureAwait(false))return false;
            for(int i=0;i<40;i++){
                await Task.Delay(50,stop.Token).ConfigureAwait(false);
                if(State is not {} now)return false;
                if(now.Attached==active)return !active||now.OtherGridId==targetGrid;
            }
            return false;
        }finally{Volatile.Write(ref busy,0);}
    }
}
