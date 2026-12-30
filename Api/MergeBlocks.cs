namespace SE2ML;

public enum MergeBlockState { Unset, None, Working, Constrained, Locked }
public readonly record struct MergeContact(MergeBlockState State,long? OtherBlockId,int GridCount);
public readonly record struct MergeRequest(long BlockId,long GridId,long OtherBlockId,long OtherGridId);

/// <summary>Explicit merge faces on local terminals. A provider pairs the faces and may supply
/// a merge actuator. A successful request is never taken as evidence of a physical grid merge.</summary>
public sealed class MergeBlock : BlockService
{
    private static readonly object gate=new();
    private MergeBlock? peer;
    private bool requesting;
    private Func<MergeRequest,bool>? actuator;
    public GridCell Face { get; }
    public float Strength { get; }
    public event Action? BeforeMerge;

    internal MergeBlock(ModContext owner,long id,GridCell face,float strength,Func<MergeRequest,bool>? request)
        : base(owner,id,DeviceKind.MergeBlock) => (Face,Strength,actuator)=(face,strength,request);

    private readonly record struct Surface(long Grid,WorldPoint Center,WorldPoint Normal,WorldPoint Tangent);
    private Surface? ReadFace()
    {
        if(!Operational || Owner.GetBlock(BlockId) is not { Properties:{ } p } block ||
            Owner.GetGrid(block.GridId) is not { } grid) return null;
        static double Plane(int a,int b,int sign)=>sign<0 ? a-.5 : sign>0 ? b+.5 : ((double)a+b)*.5;
        var center=grid.CellToWorld(Plane(p.Min.X,p.Max.X,Face.X),Plane(p.Min.Y,p.Max.Y,Face.Y),
            Plane(p.Min.Z,p.Max.Z,Face.Z));
        var axis=Face.X!=0 ? grid.Right : Face.Y!=0 ? grid.Up : grid.Backward;
        if(Face.X+Face.Y+Face.Z<0) axis=new(-axis.X,-axis.Y,-axis.Z);
        return new(grid.Id,center,axis,Face.X==0 ? grid.Right : grid.Up);
    }

    private bool ContactWith(MergeBlock other,out MergeRequest request)
    {
        request=default;
        if(other==this || ReadFace() is not { } a || other.ReadFace() is not { } b) return false;
        static double Dot(WorldPoint x,WorldPoint y)=>x.X*y.X+x.Y*y.Y+x.Z*y.Z;
        // Contact centres must coincide, normals oppose, and the grids agree up to quarter turns.
        var tangent=Math.Abs(Dot(a.Tangent,b.Tangent));
        if(!(AutomationMath.Distance(a.Center,b.Center)<=.015 && Dot(a.Normal,b.Normal)<=-.999999 &&
            (tangent<=.001 || tangent>=.999999))) return false;
        request=new(BlockId,a.Grid,other.BlockId,b.Grid);
        return true;
    }

    /// <summary>Declare an aligned pair. Does not move the blocks or join the grids.</summary>
    public bool TryPair(MergeBlock other)
    {
        ArgumentNullException.ThrowIfNull(other);
        lock(gate)
        {
            if((peer!=null && peer!=other) || (other.peer!=null && other.peer!=this) ||
                !ContactWith(other,out _)) return false;
            peer=other;
            other.peer=this;
            return true;
        }
    }
    public MergeContact Contact
    {
        get
        {
            lock(gate)
            {
                if(peer!=null && ContactWith(peer,out var contact))
                    return contact.GridId==contact.OtherGridId ?
                        new(MergeBlockState.Locked,peer.BlockId,1) : new(MergeBlockState.Constrained,peer.BlockId,2);
                return new(Operational ? MergeBlockState.Working : MergeBlockState.None,null,Live ? 1 : 0);
            }
        }
    }
    public void Disconnect()
    {
        lock(gate)
        {
            if(peer is { } other && other.peer==this) other.peer=null;
            peer=null;
        }
    }

    public bool TryRequestMerge()
    {
        MergeRequest request;
        MergeBlock other;
        Func<MergeRequest,bool> perform;
        lock(gate)
        {
            if(requesting || peer is not { requesting:false } current || actuator==null ||
                !ContactWith(current,out request) || request.GridId==request.OtherGridId) return false;
            other=current;
            perform=actuator;
            requesting=other.requesting=true;
        }
        try
        {
            // Never call mod code under the pairing lock. Observers may cancel by disconnecting.
            NotifyBefore();
            other.NotifyBefore();
            lock(gate)
                if(peer!=other || !ContactWith(other,out var confirmed) || confirmed!=request) return false;
            return perform(request);
        }
        finally { lock(gate) requesting=other.requesting=false; }
    }
    private void NotifyBefore()
    {
        if(BeforeMerge is not { } handlers) return;
        foreach(Action notify in handlers.GetInvocationList())
            try { notify(); }
            catch(Exception e) { Owner.Log($"Merge callback failed: {e.Message}"); }
    }
    internal override void Release()
    {
        lock(gate)
        {
            Disconnect();
            actuator=null;
            BeforeMerge=null;
        }
    }
}

public sealed partial class ModContext
{
    /// <summary>Face is an outward unit axis in grid coordinates. Strength is provider metadata.</summary>
    public MergeBlock RegisterMergeBlock(long id,GridCell face,float strength,Func<MergeRequest,bool>? request=null)
    {
        if(Math.Abs((long)face.X)+Math.Abs((long)face.Y)+Math.Abs((long)face.Z)!=1)
            throw new ArgumentOutOfRangeException(nameof(face));
        if(!float.IsFinite(strength) || strength<=0) throw new ArgumentOutOfRangeException(nameof(strength));
        return BlockSystems.Install(new MergeBlock(this,id,face,strength,request));
    }
    public MergeBlock? GetMergeBlock(long id)=>JobStopping.IsCancellationRequested ? null : BlockSystems.Find(id) as MergeBlock;
}
