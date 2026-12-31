using System.Numerics;

namespace SE2ML;

/// <summary>Box with local centre relative to a pivot. Metres, right-handed rotation.</summary>
public sealed record RotatingBox(WorldPoint Offset,WorldPoint Half)
{
    public MotionBox Bounds(WorldPoint pivot,Quaternion rotation)
    {
        new MotionBox(Offset,Half).Validate();
        if(!float.IsFinite(rotation.LengthSquared())||rotation.LengthSquared()<1e-12f)
            throw new ArgumentException("Invalid rotation");
        var m=Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation));
        double Shift(float x,float y,float z)=>Offset.X*x+Offset.Y*y+Offset.Z*z;
        double Extent(float x,float y,float z)=>Half.X*Math.Abs(x)+Half.Y*Math.Abs(y)+Half.Z*Math.Abs(z);
        var box=new MotionBox(new(pivot.X+Shift(m.M11,m.M21,m.M31),pivot.Y+Shift(m.M12,m.M22,m.M32),pivot.Z+Shift(m.M13,m.M23,m.M33)),
            new(Extent(m.M11,m.M21,m.M31),Extent(m.M12,m.M22,m.M32),Extent(m.M13,m.M23,m.M33)));
        box.Validate();
        return box;
    }

    /// <summary>Conservative swept envelopes along a linear pivot track with shortest-arc rotation.</summary>
    public bool Sweeps(WorldPoint start,Quaternion from,WorldPoint end,Quaternion to,MotionBox obstacle)
    {
        Bounds(start,from);Bounds(end,to);obstacle.Validate();
        from=Quaternion.Normalize(from);to=Quaternion.Normalize(to);
        double angle=2*Math.Acos(Math.Clamp(Math.Abs(Quaternion.Dot(from,to)),0,1));
        int steps=Math.Max(1,(int)Math.Ceiling(angle/(Math.PI/36)));
        double radius=double.Hypot(double.Hypot(Math.Abs(Offset.X)+Half.X,Math.Abs(Offset.Y)+Half.Y),Math.Abs(Offset.Z)+Half.Z);
        double pad=radius*(2*Math.Sin(angle/(4*steps))+.001);
        WorldPoint At(double t)=>new(start.X+(end.X-start.X)*t,start.Y+(end.Y-start.Y)*t,start.Z+(end.Z-start.Z)*t);
        for(int i=0;i<steps;i++){
            var rotation=Quaternion.Slerp(from,to,(i+.5f)/steps);
            var first=Bounds(At((double)i/steps),rotation);
            var h=first.Half;
            var padded=new MotionBox(first.Center,new(h.X+pad,h.Y+pad,h.Z+pad));
            if(padded.Contact(Bounds(At((i+1d)/steps),rotation).Center,obstacle,obstacle.Center)!=null)return true;
        }
        return false;
    }
}

public sealed record WorldObstacle(long GridId,long BlockId,MotionBox Bounds);

public sealed partial class ModContext
{
    /// <summary>Snapshot streamed block envelopes intersecting a world-space region. Exclude the machine's own grids.</summary>
    public WorldObstacle[] ScanObstacles(MotionBox region,IEnumerable<long>? exclude=null)
    {
        region.Validate();
        var skip=exclude?.ToHashSet()??[];
        var result=new List<WorldObstacle>();
        var grids=new Dictionary<long,GridInfo>();
        foreach(var b in GetBlocks()){
            if(skip.Contains(b.GridId)||b.Properties is not {} p)continue;
            if(!grids.TryGetValue(b.GridId,out var g)){
                g=GetGrid(b.GridId)??throw new InvalidOperationException("Grid no longer available");
                grids.Add(b.GridId,g);
            }
            var size=new CellBounds(p.Min,p.Max).SizeMetres;
            var center=g.CellToWorld(((double)p.Min.X+p.Max.X)/2,((double)p.Min.Y+p.Max.Y)/2,((double)p.Min.Z+p.Max.Z)/2);
            double Span(double r,double u,double z)=>(Math.Abs(r)*size.X+Math.Abs(u)*size.Y+Math.Abs(z)*size.Z)*.5;
            var box=new MotionBox(center,new(Span(g.Right.X,g.Up.X,g.Backward.X),Span(g.Right.Y,g.Up.Y,g.Backward.Y),Span(g.Right.Z,g.Up.Z,g.Backward.Z)));
            if(box.Contact(center,region,region.Center)!=null)result.Add(new(g.Id,b.Id,box));
        }
        return result.ToArray();
    }
}
