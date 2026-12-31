namespace SE2ML;

/// <summary>Centred box in a common coordinate frame. Half extents stay constant over each sweep.</summary>
public readonly record struct MotionBox(WorldPoint Center,WorldPoint Half)
{
    internal void Validate()
    {
        if(!(Half.X>=0 && Half.Y>=0 && Half.Z>=0 && double.IsFinite(Half.X+Half.Y+Half.Z) &&
            double.IsFinite(Center.X)&&double.IsFinite(Center.Y)&&double.IsFinite(Center.Z)))
            throw new ArgumentOutOfRangeException(nameof(MotionBox));
    }
    /// <summary>First time of contact in [0,1] for two linearly translating boxes, including initial overlap.</summary>
    public double? Contact(WorldPoint end,MotionBox other,WorldPoint otherEnd)
    {
        Validate(); other.Validate();
        double enter=0,exit=1;
        bool Clip(double a,double b,double h){
            double velocity=b-a;
            if(!double.IsFinite(velocity)||!double.IsFinite(h))throw new ArgumentException("Invalid sweep");
            if(velocity==0)return Math.Abs(a)<=h;
            double lo=(-h-a)/velocity,hi=(h-a)/velocity;
            enter=Math.Max(enter,Math.Min(lo,hi));
            exit=Math.Min(exit,Math.Max(lo,hi));
            return enter<=exit;
        }
        if(!Clip(Center.X-other.Center.X,end.X-otherEnd.X,Half.X+other.Half.X) ||
           !Clip(Center.Y-other.Center.Y,end.Y-otherEnd.Y,Half.Y+other.Half.Y) ||
           !Clip(Center.Z-other.Center.Z,end.Z-otherEnd.Z,Half.Z+other.Half.Z))return null;
        return enter;
    }
}

/// <summary>Sample from a machine interlock. One guard per pair. Reset after correcting an obstruction.</summary>
public sealed class SweepGuard
{
    (MotionBox A,MotionBox B)? previous;
    public bool Blocked {get;private set;}
    public int Samples {get;private set;}
    public bool Check(MotionBox a,MotionBox b)
    {
        var last=previous??(a,b);
        if(last.A.Half!=a.Half || last.B.Half!=b.Half)throw new InvalidOperationException("Reset after resizing.");
        previous=(a,b);
        Samples++;
        Blocked|=last.A.Contact(a.Center,last.B,b.Center).HasValue;
        return !Blocked;
    }
    /// <summary>Also test the predicted displacement for the braking interval supplied by the caller.</summary>
    public bool CheckAhead(MotionBox a,MotionBox b,WorldPoint predictedA,WorldPoint predictedB)
    {
        if(!Check(a,b))return false;
        Blocked=a.Contact(predictedA,b,predictedB).HasValue;
        return !Blocked;
    }
    public void Reset(){previous=null;Blocked=false;Samples=0;}
}

/// <summary>Plan in any bounded XY plane. Z is fixed. Obstacles are expanded by the tool half extents.</summary>
public static class MotionPlanner
{
    public static WorldPoint[] Plan(WorldPoint start,WorldPoint goal,WorldPoint half,MotionBox workspace,
        IEnumerable<MotionBox> obstacles,int resolution=24,CancellationToken token=default)
    {
        if(resolution is <2 or >64 || start.Z!=goal.Z)throw new ArgumentException("Invalid lattice or plane");
        workspace.Validate();
        new MotionBox(start,half).Validate();new MotionBox(goal,half).Validate();
        var boxes=obstacles.Take(129).ToArray();
        if(boxes.Length>128)throw new ArgumentException("Too many obstacles");
        foreach(var b in boxes)b.Validate();
        var c=workspace.Center;
        double w=workspace.Half.X-half.X,h=workspace.Half.Y-half.Y;
        bool Inside(WorldPoint p)=>Math.Abs(p.X-c.X)<=w+1e-10 && Math.Abs(p.Y-c.Y)<=h+1e-10 &&
            Math.Abs(p.Z-c.Z)+half.Z<=workspace.Half.Z;
        bool Clear(WorldPoint a,WorldPoint b){
            var tool=new MotionBox(a,half);
            foreach(var box in boxes)if(tool.Contact(b,box,box.Center)!=null)return false;
            return true;
        }
        token.ThrowIfCancellationRequested();
        if(w<=0||h<=0||!Inside(start)||!Inside(goal)||!Clear(start,start)||!Clear(goal,goal))
            throw new InvalidOperationException("Invalid or obstructed endpoint.");
        if(Clear(start,goal))return [goal];
        int n=resolution+1;
        WorldPoint Point(int i)=>new(c.X+w*(2d*(i%n)/resolution-1),c.Y+h*(2d*(i/n)/resolution-1),start.Z);
        double Distance(WorldPoint a,WorldPoint b)=>double.Hypot(a.X-b.X,a.Y-b.Y);
        var queue=new PriorityQueue<int,double>();
        var costs=Enumerable.Repeat(double.PositiveInfinity,n*n).ToArray();
        var parents=new int[n*n];
        var done=new bool[n*n];
        void Offer(int i,int parent,WorldPoint from,double cost){
            var to=Point(i);
            double next=cost+Distance(from,to);
            if(done[i]||next>=costs[i]||!Clear(from,to))return;
            costs[i]=next;parents[i]=parent;
            queue.Enqueue(i,next+Distance(to,goal));
        }
        for(int i=0;i<n*n;i++){
            token.ThrowIfCancellationRequested();
            var p=Point(i);
            if(Math.Abs(p.X-start.X)<=2.01*w/resolution && Math.Abs(p.Y-start.Y)<=2.01*h/resolution)
                Offer(i,-1,start,0);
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
            for(int y=Math.Max(0,i/n-1);y<=Math.Min(n-1,i/n+1);y++)
                for(int x=Math.Max(0,i%n-1);x<=Math.Min(n-1,i%n+1);x++)Offer(y*n+x,i,p,costs[i]);
        }
        throw new InvalidOperationException("No path at this resolution.");
    }
}
