using System.Collections.Immutable;

namespace SE2ML;

/// <summary>A segment crossing an occupied grid cell. Normal is zero when starting strictly inside.</summary>
public sealed record BlockRayHit(long BlockId,long GridId,GridCell Cell,WorldPoint Position,
    WorldPoint Normal,double Fraction,double Distance);

/// <summary>A native collision. An unindexed body still has a valid hit point, even without an entity ID.</summary>
public sealed record CollisionHit(long? EntityId,WorldPoint Position,WorldPoint Normal,
    double Fraction,double Distance,string? Layer);

public sealed partial class ModContext
{
    /// <summary>Nearest occupied block, in metres. Does not test model triangles or terrain.</summary>
    public BlockRayHit? RaycastBlocks(WorldPoint from,WorldPoint to,long? gridId=null) =>
        WorldStopping.IsCancellationRequested ? null : RayIndex.Cast(from,to,gridId,null);

    /// <summary>One entry per block in increasing distance order.</summary>
    public ImmutableArray<BlockRayHit> RaycastAllBlocks(WorldPoint from,WorldPoint to,long? gridId=null)
    {
        if(WorldStopping.IsCancellationRequested) return [];
        var hits=new List<BlockRayHit>();
        RayIndex.Cast(from,to,gridId,hits);
        return [..hits];
    }

    /// <summary>Native server collision query. Await without blocking a simulation thread.</summary>
    public async Task<ImmutableArray<CollisionHit>> CastRayAsync(WorldPoint from,WorldPoint to,
        CancellationToken cancellationToken=default)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(WorldStopping,cancellationToken);
        linked.Token.ThrowIfCancellationRequested();
        if(RayIndex.Length(from,to)==0) throw new ArgumentException("Expected distinct, finite ray endpoints.");
        var query=Volatile.Read(ref RayIndex.Query) ?? throw new NotSupportedException("Native collision queries unavailable.");
        var hits=await query(from,to,linked.Token).WaitAsync(linked.Token).ConfigureAwait(false);
        linked.Token.ThrowIfCancellationRequested();
        return hits;
    }
}

internal static class RayIndex
{
    internal static Func<WorldPoint,WorldPoint,CancellationToken,Task<ImmutableArray<CollisionHit>>>? Query;
    // Each occupied box is kept only once. Buckets use the start cell for grouping,
    // but their bounds include the entire span of every member, even over a bucket edge.
    private sealed class Bucket
    {
        internal readonly Dictionary<long,List<CellBounds>> Boxes=[];
        internal CellBounds Bounds;
        internal void Add(long id,CellBounds box)
        {
            var min=Bounds.Min; var max=Bounds.Max;
            Bounds=Boxes.Count==0 ? box : new(
                new(Math.Min(min.X,box.Min.X),Math.Min(min.Y,box.Min.Y),Math.Min(min.Z,box.Min.Z)),
                new(Math.Max(max.X,box.Max.X),Math.Max(max.Y,box.Max.Y),Math.Max(max.Z,box.Max.Z)));
            if(!Boxes.TryGetValue(id,out var boxes)) Boxes[id]=boxes=[];
            boxes.Add(box);
        }
    }
    private static readonly Dictionary<long,Dictionary<GridCell,Bucket>> buckets=[];
    private static readonly Dictionary<long,(long Grid,BlockGeometry Geometry)> members=[];
    private static GridCell Key(GridCell low) => new(low.X>>5,low.Y>>5,low.Z>>5);

    internal static void Track(long id,long gridId,BlockGeometry geometry)
    {
        lock(buckets)
        {
            Forget(id);
            if(geometry.Occupied.IsDefaultOrEmpty) return;
            if(!buckets.TryGetValue(gridId,out var grid)) buckets[gridId]=grid=[];
            foreach(var part in geometry.Occupied)
            {
                var key=Key(part.Min);
                if(!grid.TryGetValue(key,out var group)) grid[key]=group=new();
                group.Add(id,part);
            }
            members[id]=(gridId,geometry);
        }
    }

    internal static void Forget(long id)
    {
        lock(buckets)
        {
            if(!members.Remove(id,out var member)) return;
            var grid=buckets[member.Grid];
            foreach(var part in member.Geometry.Occupied)
            {
                var key=Key(part.Min);
                if(!grid.TryGetValue(key,out var group)) continue;
                group.Boxes.Remove(id);
                if(group.Boxes.Count==0) grid.Remove(key);
                // A surviving bucket can be conservatively oversized until the next world.
            }
            if(grid.Count==0) buckets.Remove(member.Grid);
        }
    }

    internal static void Clear()
    {
        lock(buckets) { buckets.Clear(); members.Clear(); }
    }

    internal static double Length(WorldPoint from,WorldPoint to)
    {
        double x=to.X-from.X, y=to.Y-from.Y, z=to.Z-from.Z;
        double length=Math.Sqrt(x*x+y*y+z*z);
        return double.IsFinite(length) ? length : 0;
    }

    internal static WorldPoint Local(GridInfo grid,WorldPoint p)
    {
        double Along(WorldPoint axis) => ((p.X-grid.Origin.X)*axis.X+(p.Y-grid.Origin.Y)*axis.Y+
            (p.Z-grid.Origin.Z)*axis.Z)/GridInfo.CellSize;
        return new(Along(grid.Right),Along(grid.Up),Along(grid.Backward));
    }

    internal static bool Clip(CellBounds b,WorldPoint a,WorldPoint d,out double start,out double end,out int face)
    {
        double enter=0,leave=1;
        int normal=0;
        bool Axis(double low,double high,double p,double v,int axis)
        {
            low-=.5; high+=.5;
            if(Math.Abs(v)<1e-12) return p>=low && p<=high;
            double first=(low-p)/v,last=(high-p)/v;
            if(v<0) (first,last)=(last,first);
            if(first>enter || (first==enter && normal==0))
            {
                enter=first;
                normal=v>0 ? -axis : axis;
            }
            leave=Math.Min(leave,last);
            return enter<=leave;
        }
        bool hit=Axis(b.Min.X,b.Max.X,a.X,d.X,1) && Axis(b.Min.Y,b.Max.Y,a.Y,d.Y,2) &&
            Axis(b.Min.Z,b.Max.Z,a.Z,d.Z,3);
        start=enter; end=leave; face=normal;
        return hit;
    }

    internal static BlockRayHit? Cast(WorldPoint from,WorldPoint to,long? only,List<BlockRayHit>? hits)
    {
        double length=Length(from,to);
        if(length==0) return null;
        BlockRayHit? best=null;
        Dictionary<long,BlockRayHit>? unique=hits==null ? null : [];
        lock(buckets)
        foreach(var (gridId,groups) in buckets)
        {
            if((only.HasValue && only!=gridId) || !EntityAccess.Grids.TryGetValue(gridId,out var grid)) continue;
            var a=Local(grid,from);
            var b=Local(grid,to);
            WorldPoint d=new(b.X-a.X,b.Y-a.Y,b.Z-a.Z);
            foreach(var group in groups.Values)
            {
                if(!Clip(group.Bounds,a,d,out double near,out _,out _) ||
                    (hits==null && best!=null && near>best.Fraction)) continue;
                foreach(var (id,boxes) in group.Boxes)
                foreach(var box in boxes)
                {
                    if(!Clip(box,a,d,out double t,out double exit,out int face) || exit<=0) continue;
                    bool closer=best==null || t<best.Fraction || (t==best.Fraction && id<best.BlockId);
                    if(!closer && hits==null) continue;
                    if(unique!=null && unique.TryGetValue(id,out var prior) && t>=prior.Fraction) continue;
                    static int Coord(double x,int min,int max) => (int)Math.Clamp(Math.Floor(x+.5),min,max);
                    GridCell cell=new(Coord(a.X+t*d.X,box.Min.X,box.Max.X),Coord(a.Y+t*d.Y,box.Min.Y,box.Max.Y),
                        Coord(a.Z+t*d.Z,box.Min.Z,box.Max.Z));
                    WorldPoint point=new(from.X+t*(to.X-from.X),from.Y+t*(to.Y-from.Y),from.Z+t*(to.Z-from.Z));
                    var axis=Math.Abs(face) switch { 1=>grid.Right, 2=>grid.Up, 3=>grid.Backward, _=>default };
                    var normal=face<0 ? new WorldPoint(-axis.X,-axis.Y,-axis.Z) : axis;
                    var hit=new BlockRayHit(id,gridId,cell,point,normal,t,t*length);
                    if(closer) best=hit;
                    if(unique!=null) unique[id]=hit;
                }
            }
        }
        if(hits!=null) hits.AddRange(unique!.Values.OrderBy(h=>h.Fraction).ThenBy(h=>h.BlockId));
        return best;
    }
}

public sealed partial record GridInfo
{
    /// <summary>Walk crossed cells within the grid bounds. Includes empty cells and optionally extra boundary cells.</summary>
    public IEnumerable<GridCell> RayCells(WorldPoint from,WorldPoint to,GridCell padding=default)
    {
        if(padding.X<0 || padding.Y<0 || padding.Z<0) throw new ArgumentOutOfRangeException(nameof(padding));
        if(RayIndex.Length(from,to)==0) yield break;
        var a=RayIndex.Local(this,from);
        var b=RayIndex.Local(this,to);
        WorldPoint d=new(b.X-a.X,b.Y-a.Y,b.Z-a.Z);
        var min=Bounds.Min;
        var max=Bounds.Max;
        CellBounds limits;
        checked
        {
            limits=new(new(min.X-padding.X,min.Y-padding.Y,min.Z-padding.Z),
                new(max.X+padding.X,max.Y+padding.Y,max.Z+padding.Z));
        }
        if(!RayIndex.Clip(limits,a,d,out double t,out double exit,out _) || exit<=t) yield break;
        int First(double p,double v,int low,int high)
        {
            double s=p+v*t;
            return (int)Math.Clamp(v<0 ? Math.Ceiling(s-.5) : Math.Floor(s+.5),low,high);
        }
        int x=First(a.X,d.X,limits.Min.X,limits.Max.X), y=First(a.Y,d.Y,limits.Min.Y,limits.Max.Y),
            z=First(a.Z,d.Z,limits.Min.Z,limits.Max.Z);
        static double Next(double p,double v,int i) =>
            Math.Abs(v)<1e-12 ? double.PositiveInfinity : (i+(v>0 ? .5 : -.5)-p)/v;
        while(limits.Contains(new(x,y,z)))
        {
            yield return new(x,y,z);
            double tx=Next(a.X,d.X,x),ty=Next(a.Y,d.Y,y),tz=Next(a.Z,d.Z,z);
            var crossing=Math.Min(tx,Math.Min(ty,tz));
            if(crossing>=exit) yield break;
            if(tx==crossing) x=checked(x+Math.Sign(d.X));
            if(ty==crossing) y=checked(y+Math.Sign(d.Y));
            if(tz==crossing) z=checked(z+Math.Sign(d.Z));
        }
    }
}
