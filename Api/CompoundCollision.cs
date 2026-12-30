using System.Collections.Immutable;

namespace SE2ML;

/// <summary>Axis-aligned collider in grid metres relative to the block centre. Size is full extent.</summary>
public readonly record struct ColliderBox(WorldPoint Center, WorldPoint Size);
public sealed record ColliderProbe(int Index, string Face, double ExpectedDistance, CollisionHit? Hit, string Status);

public sealed partial class Block
{
    // Select a face with clear approach and no other shape at the sample point.
    internal static (int axis,int sign,double[] point)? Approach(ColliderBox[] boxes,int index)
    {
        static double[] V(WorldPoint p)=>[p.X,p.Y,p.Z];
        var center=V(boxes[index].Center);
        var size=V(boxes[index].Size);
        foreach(int axis in Enumerable.Range(0,3).OrderBy(i=>size[i]))
        foreach(int sign in new[]{-1,1}){
            var p=(double[])center.Clone();
            p[axis]+=sign*size[axis]/2;
            bool clear=true;
            for(int j=0;j<boxes.Length;j++){
                if(j==index)continue;
                var c=V(boxes[j].Center);
                var s=V(boxes[j].Size);
                if(Enumerable.Range(0,3).All(k=>Math.Abs(c[k]-p[k])<=s[k]/2+(k==axis?.12:.01))){
                    clear=false;
                    break;
                }
            }
            if(clear)return (axis,sign,p);
        }
        return null;
    }

    /// <summary>Test one exposed face per box on a standalone block. Indices are zero based.</summary>
    public async Task<ImmutableArray<ColliderProbe>> ProbeCompoundAsync(IEnumerable<ColliderBox> shapes,CancellationToken token=default)
    {
        var boxes=shapes.Take(129).ToArray();
        if(boxes.Length is 0 or >128 || boxes.Any(b=>new[]{b.Center.X,b.Center.Y,b.Center.Z}.Any(v=>!double.IsFinite(v)||Math.Abs(v)>100)
            ||new[]{b.Size.X,b.Size.Y,b.Size.Z}.Any(v=>!(v is >=.025 and <=100))))
            throw new ArgumentException("Expected 1–128 finite boxes in metres.",nameof(shapes));
        using var active=CancellationTokenSource.CreateLinkedTokenSource(world,token);
        var p=Info.Properties??throw new InvalidOperationException("Missing bounds.");
        var result=ImmutableArray.CreateBuilder<ColliderProbe>();
        string[] faces=["Left","Right","Bottom","Top","Front","Back"];
        for(int i=0;i<boxes.Length;i++){
            active.Token.ThrowIfCancellationRequested();
            if(!Exists || context.GetGrid(Info.GridId) is not {BlockCount:1} grid)
                throw new InvalidOperationException("Isolate the block on a single-block grid.");
            if(Approach(boxes,i) is not {} path){result.Add(new(i,"",0,null,"Occluded"));continue;}
            var (axis,sign,v)=path;
            WorldPoint Point(double d){
                var q=(double[])v.Clone();
                q[axis]+=sign*d;
                return grid.CellToWorld(((double)p.Min.X+p.Max.X)/2+q[0]/GridInfo.CellSize,
                    ((double)p.Min.Y+p.Max.Y)/2+q[1]/GridInfo.CellSize,
                    ((double)p.Min.Z+p.Max.Z)/2+q[2]/GridInfo.CellSize);
            }
            var hits=await context.CastRayAsync(Point(.1),Point(-.1),active.Token).ConfigureAwait(false);
            var hit=hits.FirstOrDefault(h=>h.EntityId==Id || h.EntityId==grid.EntityId);
            result.Add(new(i,faces[axis*2+(sign>0?1:0)],.1,hit,
                hit==null?"Miss":Math.Abs(hit.Distance-.1)<=.01?"Hit":"Offset"));
        }
        return result.ToImmutable();
    }
}
