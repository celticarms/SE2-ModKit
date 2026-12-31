namespace SE2ML;

/// <summary>Three-dimensional A* with 26 neighbours. All segments sweep a fixed axis-aligned tool box.</summary>
public static class SpatialPlanner
{
    public static WorldPoint[] Plan(WorldPoint start,WorldPoint goal,WorldPoint half,MotionBox space,
        IEnumerable<MotionBox> obstacles,int resolution=14,CancellationToken token=default)
    {
        if(resolution is <2 or >32)throw new ArgumentOutOfRangeException(nameof(resolution));
        space.Validate();new MotionBox(start,half).Validate();new MotionBox(goal,half).Validate();
        var boxes=obstacles.Take(257).ToArray();
        if(boxes.Length>256)throw new ArgumentException("Narrow the workspace to 256 obstacles or fewer.");
        foreach(var b in boxes)b.Validate();
        double w=space.Half.X-half.X,h=space.Half.Y-half.Y,d=space.Half.Z-half.Z;
        var c=space.Center;
        bool Inside(WorldPoint p)=>Math.Abs(p.X-c.X)<=w && Math.Abs(p.Y-c.Y)<=h && Math.Abs(p.Z-c.Z)<=d;
        bool Clear(WorldPoint a,WorldPoint b){
            var tool=new MotionBox(a,half);
            foreach(var box in boxes)if(tool.Contact(b,box,box.Center)!=null)return false;
            return true;
        }
        token.ThrowIfCancellationRequested();
        if(w<=0||h<=0||d<=0||!Inside(start)||!Inside(goal)||!Clear(start,start)||!Clear(goal,goal))
            throw new InvalidOperationException("Invalid or blocked spatial endpoint");
        if(Clear(start,goal))return [goal];
        int n=resolution+1,total=n*n*n;
        WorldPoint Point(int i)=>new(c.X+w*(2d*(i%n)/resolution-1),c.Y+h*(2d*(i/n%n)/resolution-1),
            c.Z+d*(2d*(i/n/n)/resolution-1));
        double Distance(WorldPoint a,WorldPoint b)=>double.Hypot(double.Hypot(a.X-b.X,a.Y-b.Y),a.Z-b.Z);
        var queue=new PriorityQueue<int,double>();
        var costs=Enumerable.Repeat(double.PositiveInfinity,total).ToArray();
        var parents=new int[total];
        var done=new bool[total];
        void Offer(int i,int parent,WorldPoint from,double cost){
            if(done[i])return;
            var to=Point(i);
            double next=cost+Distance(from,to);
            if(next>=costs[i]||!Clear(from,to))return;
            costs[i]=next;parents[i]=parent;
            queue.Enqueue(i,next+Distance(to,goal));
        }
        for(int i=0;i<total;i++){
            var p=Point(i);
            if(Math.Abs(p.X-start.X)<=2.01*w/resolution && Math.Abs(p.Y-start.Y)<=2.01*h/resolution &&
               Math.Abs(p.Z-start.Z)<=2.01*d/resolution)Offer(i,-1,start,0);
        }
        while(queue.TryDequeue(out int i,out _)){
            token.ThrowIfCancellationRequested();
            if(done[i])continue;
            done[i]=true;
            var p=Point(i);
            if(Clear(p,goal)){
                var path=new List<WorldPoint>{goal};
                for(int j=i;j>=0;j=parents[j])path.Add(Point(j));
                path.Reverse();
                var result=new List<WorldPoint>();
                var anchor=start;
                for(int j=0;j<path.Count;j++){
                    while(j+1<path.Count && Clear(anchor,path[j+1]))j++;
                    result.Add(anchor=path[j]);
                }
                return result.ToArray();
            }
            int ix=i%n,iy=i/n%n,iz=i/n/n;
            for(int z=Math.Max(0,iz-1);z<=Math.Min(n-1,iz+1);z++)
                for(int y=Math.Max(0,iy-1);y<=Math.Min(n-1,iy+1);y++)
                    for(int x=Math.Max(0,ix-1);x<=Math.Min(n-1,ix+1);x++)
                        Offer((z*n+y)*n+x,i,p,costs[i]);
        }
        throw new InvalidOperationException("No spatial route at this resolution.");
    }
}
