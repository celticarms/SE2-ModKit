namespace SE2ML;

public enum GridMergeEvidence { EntityIdentity, MatchingGeometry }

/// <summary>A whole grid disappeared and its blocks were observed on an existing grid.
/// Geometry matches are inferred and may include an exact cut and paste.</summary>
public sealed record GridMerge(long SurvivingGridId,long RemovedGridId,int BlockCount,GridMergeEvidence Evidence);

public sealed partial class ModContext
{
    public event Action<GridMerge>? GridMerged;
    internal void Publish(GridMerge merge)
    {
        if(!WorldStopping.IsCancellationRequested && merge.RemovedGridId!=merge.SurvivingGridId && merge.BlockCount>0)
        {
            Invalidate(new(merge.RemovedGridId,merge.SurvivingGridId,merge.Evidence));
            NotifyEach(GridMerged,merge,"Grid merge");
        }
    }
}

// Server-thread only. Changes are matched in short batches, never across worlds.
// A connector, rotor, conveyor link or visiting a grid at the same position isn't evidence.
internal sealed class GridMergeDetector
{
    internal readonly record struct Piece(long Block,long Grid,Guid Definition,object Identity,
        WorldPoint? Center,WorldPoint Forward,WorldPoint Up)
    {
        internal static Piece Capture(BlockInfo block,object identity,GridInfo? grid,BlockGeometry? geometry)
        {
            if(grid==null || grid.Id!=block.GridId || block.Properties is not { } p || geometry==null)
                return new(block.Id,block.GridId,block.DefinitionId,identity,null,default,default);
            WorldPoint Axis(GridCell a)=>new(
                a.X*grid.Right.X+a.Y*grid.Up.X+a.Z*grid.Backward.X,
                a.X*grid.Right.Y+a.Y*grid.Up.Y+a.Z*grid.Backward.Y,
                a.X*grid.Right.Z+a.Y*grid.Up.Z+a.Z*grid.Backward.Z);
            var center=grid.CellToWorld(((double)p.Min.X+p.Max.X)*.5,((double)p.Min.Y+p.Max.Y)*.5,
                ((double)p.Min.Z+p.Max.Z)*.5);
            return new(block.Id,block.GridId,block.DefinitionId,identity,center,Axis(geometry.Forward),Axis(geometry.Up));
        }
    }
    private sealed class Changes(int before)
    {
        internal readonly int Initial=before;
        internal readonly Dictionary<long,Piece> Incoming=[];
        internal readonly List<Piece> Outgoing=[];
    }
    private const int Limit=65536;
    private readonly Dictionary<long,Changes> changes=[];
    private long first,last;
    private int size;
    internal void Record(Piece piece,int countBefore,bool added,long now)
    {
        // Invalidate a whole oversized batch rather than treating a truncated list as a transfer.
        if(size==0) first=now;
        last=now;
        if(size>Limit) return;
        if(++size>Limit) { changes.Clear(); return; }
        if(!changes.TryGetValue(piece.Grid,out var row)) changes[piece.Grid]=row=new(countBefore);
        if(added) row.Incoming[piece.Block]=piece;
        else if(!row.Incoming.Remove(piece.Block)) row.Outgoing.Add(piece);
    }

    internal void Clear()
    {
        changes.Clear();
        size=0;
    }
    internal GridMerge[] Sample(long now,Func<long,int> currentCount)
    {
        if(size==0 || (now-last<100 && now-first<400)) return [];
        try
        {
            if(size>Limit || now-first>1000 || changes.Count<2) return [];
            return Resolve(currentCount);
        }
        finally { Clear(); }
    }

    private readonly record struct Bucket(Guid Definition,long X,long Y,long Z)
    {
        internal static Bucket At(Guid id,WorldPoint p)=>new(id,(long)Math.Floor(p.X*4),
            (long)Math.Floor(p.Y*4),(long)Math.Floor(p.Z*4));
    }
    private static bool Near(WorldPoint a,WorldPoint b,double tolerance) =>
        Math.Abs(a.X-b.X)<=tolerance && Math.Abs(a.Y-b.Y)<=tolerance && Math.Abs(a.Z-b.Z)<=tolerance;

    private GridMerge[] Resolve(Func<long,int> currentCount)
    {
        var departed=new List<(long Id,Changes Row)>();
        var receivers=new List<Changes>();
        foreach(var (id,row) in changes)
        {
            int count=currentCount(id);
            if(row.Initial<=0 || count!=row.Initial+row.Incoming.Count-row.Outgoing.Count) continue;
            if(count==0 && row.Outgoing.Count==row.Initial) departed.Add((id,row));
            else if(row.Incoming.Count>0 && row.Initial>row.Outgoing.Count) receivers.Add(row);
        }
        if(departed.Count==0 || receivers.Count==0) return [];

        var identities=new Dictionary<object,Piece>(ReferenceEqualityComparer.Instance);
        var space=new Dictionary<Bucket,List<Piece>>();
        foreach(var target in receivers)
        foreach(var piece in target.Incoming.Values)
        {
            if(!identities.TryAdd(piece.Identity,piece)) return [];
            if(piece.Center is not { } position) continue;
            var key=Bucket.At(piece.Definition,position);
            if(!space.TryGetValue(key,out var list)) space.Add(key,list=[]);
            list.Add(piece);
        }
        Piece? ByPose(Piece source)
        {
            if(source.Center is not { } center || source.Definition==Guid.Empty) return null;
            var key=Bucket.At(source.Definition,center);
            Piece? found=null;
            for(int x=-1;x<=1;x++)
            for(int y=-1;y<=1;y++)
            for(int z=-1;z<=1;z++)
            {
                if(!space.TryGetValue(new(key.Definition,key.X+x,key.Y+y,key.Z+z),out var list)) continue;
                foreach(var test in list)
                    if(Near(center,test.Center!.Value,.015) && Near(source.Forward,test.Forward,.001) && Near(source.Up,test.Up,.001))
                    {
                        if(found.HasValue) return null;
                        found=test;
                    }
            }
            return found;
        }
        var matches=new List<(GridMerge Merge,HashSet<long> Targets)>();
        var claims=new Dictionary<long,int>();
        foreach(var (id,row) in departed)
        {
            var targets=new HashSet<long>();
            var evidence=GridMergeEvidence.EntityIdentity;
            long? survivor=null;
            foreach(var source in row.Outgoing)
            {
                if(!identities.TryGetValue(source.Identity,out var candidate))
                {
                    // A single replacement block can easily be an ordinary grind and rebuild.
                    if(row.Initial<2 || ByPose(source) is not { } replacement) break;
                    candidate=replacement;
                    evidence=GridMergeEvidence.MatchingGeometry;
                }
                survivor??=candidate.Grid;
                if(candidate.Grid!=survivor || source.Definition!=candidate.Definition || !targets.Add(candidate.Block)) break;
            }
            if(survivor==null || targets.Count!=row.Initial) continue;
            foreach(var target in targets) claims[target]=claims.GetValueOrDefault(target)+1;
            matches.Add((new(survivor.Value,id,row.Initial,evidence),targets));
        }
        return matches.Where(m=>m.Targets.All(id=>claims[id]==1)).Select(m=>m.Merge).ToArray();
    }
}
