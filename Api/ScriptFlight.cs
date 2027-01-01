namespace SE2ML;

public sealed record PlanetEnvelope(string Planet,double MeanAltitude);
public sealed record DockVector(long Peer,WorldPoint LocalOffset,double Range,double ClosingSpeed);

public sealed partial class ModContext
{
    public PlanetEnvelope? PlanetAltitudeAt(WorldPoint position)
    {
        if(GetClosestPlanet(position) is not {} planet)return null;
        double radius=DistanceVector.Length(DistanceVector.Sub(position,planet.Center));
        return new(planet.Name,radius-planet.AverageRadius);
    }

    public DockVector? DockGuidance(long connector,long peer)
    {
        if(GetConnection(connector) is not {Kind:ConnectionKind.Connector} a ||
           GetConnection(peer) is not {Kind:ConnectionKind.Connector} b || a.GridId==b.GridId ||
           GetEntity(connector) is not {Position:{} from,Grid:{} grid} ||
           GetEntity(peer) is not {Position:{} to,Grid:{} other})return null;
        var delta=DistanceVector.Sub(to,from);
        var range=DistanceVector.Length(delta);
        double Axis(WorldPoint axis)=>DistanceVector.Dot(delta,axis);
        static WorldPoint Velocity(GridInfo g,WorldPoint point)=>g.Physics is not {} p?
            throw new InvalidOperationException("Physics unavailable."):p.IsStatic?default:p.GetVelocityAtPoint(point);
        var approach=DistanceVector.Sub(Velocity(grid,from),Velocity(other,to));
        return new(peer,new(Axis(grid.Right),Axis(grid.Up),Axis(grid.Backward)),range,
            range>0?DistanceVector.Dot(approach,delta)/range:0);
    }
}

internal static class DistanceVector
{
    internal static WorldPoint Sub(WorldPoint a,WorldPoint b)=>new(a.X-b.X,a.Y-b.Y,a.Z-b.Z);
    internal static double Dot(WorldPoint a,WorldPoint b)=>a.X*b.X+a.Y*b.Y+a.Z*b.Z;
    internal static double Length(WorldPoint a)=>Math.Sqrt(Dot(a,a));
}



internal static class FlightMath
{
    internal static double ApproachSpeed(double speed,double capacity,double remaining)=>
        Math.Min(speed,Math.Min(Math.Sqrt(capacity*remaining),Math.Max(.06,remaining*.8)));

    internal static WorldPoint Scale(WorldPoint v,double factor)=>new(v.X*factor,v.Y*factor,v.Z*factor);
    internal static bool Sweep(WorldPoint offset,WorldPoint travel,WorldPoint half)
    {
        double start=0,end=1;
        bool Axis(double p,double d,double h)
        {
            if(Math.Abs(d)<1e-8)return Math.Abs(p)<=h;
            double a=(p-h)/d,b=(p+h)/d;
            start=Math.Max(start,Math.Min(a,b));end=Math.Min(end,Math.Max(a,b));
            return start<=end;
        }
        return Axis(offset.X,travel.X,half.X) && Axis(offset.Y,travel.Y,half.Y) && Axis(offset.Z,travel.Z,half.Z);
    }
}

public sealed partial class ModContext
{
    internal async Task PulseAsync(long id,WorldPoint move,WorldPoint spin,CancellationToken token)
    {
        if(Session?.LocalPlayerId is not long player || Volatile.Read(ref FactoryAccess.Pilot) is not {} send ||
           !await send(id,player,move,spin,token))throw new InvalidOperationException("Cockpit input refused.");
    }

    private static GridInfo Tight(GridInfo g,ILookup<long,BlockInfo> blocks)
    {
        var lo=new GridCell(int.MaxValue,int.MaxValue,int.MaxValue);
        var hi=new GridCell(int.MinValue,int.MinValue,int.MinValue);
        foreach(var b in blocks[g.Id])
        {
            if(b.Properties is not {} p)return g;
            lo=new(Math.Min(lo.X,p.Min.X),Math.Min(lo.Y,p.Min.Y),Math.Min(lo.Z,p.Min.Z));
            hi=new(Math.Max(hi.X,p.Max.X),Math.Max(hi.Y,p.Max.Y),Math.Max(hi.Z,p.Max.Z));
        }
        return lo.X<=hi.X?g with {Bounds=new(lo,hi)}:g;
    }

    public async Task<bool> PathBlocked(GridInfo ship,WorldPoint travel,long? destination,long peer,CancellationToken ct)
    {
        if(DistanceVector.Length(travel)<.001)return false;
        static WorldPoint Center(GridInfo g)=>g.CellToWorld(((double)g.Bounds.Min.X+g.Bounds.Max.X)/2,
            ((double)g.Bounds.Min.Y+g.Bounds.Max.Y)/2,((double)g.Bounds.Min.Z+g.Bounds.Max.Z)/2);
        var blocks=GetBlocks().ToLookup(b=>b.GridId);
        ship=Tight(ship,blocks);
        var center=Center(ship);
        WorldPoint Local(WorldPoint v)=>new(DistanceVector.Dot(v,ship.Right),DistanceVector.Dot(v,ship.Up),DistanceVector.Dot(v,ship.Backward));
        bool Overlap(GridInfo other)
        {
            var size=other.Bounds.SizeMetres;
            double Half(WorldPoint axis,double own)=>.15+.5*(own+size.X*Math.Abs(DistanceVector.Dot(axis,other.Right))+
                size.Y*Math.Abs(DistanceVector.Dot(axis,other.Up))+size.Z*Math.Abs(DistanceVector.Dot(axis,other.Backward)));
            var self=ship.Bounds.SizeMetres;
            return FlightMath.Sweep(Local(DistanceVector.Sub(Center(other),center)),Local(travel),
                new(Half(ship.Right,self.X),Half(ship.Up,self.Y),Half(ship.Backward,self.Z)));
        }
        foreach(var other in EntityAccess.Grids.Values)
        {
            if(other.Id==ship.Id || !Overlap(other))continue;
            if(other.Id!=destination)
            {
                if(Overlap(Tight(other,blocks)))return true;
                continue;
            }
            foreach(var b in blocks[other.Id])
            {
                if(b.Id==peer)continue;
                if(b.Properties is not {} p || Overlap(other with {Bounds=new(p.Min,p.Max)}))return true;
            }
        }
        var end=new WorldPoint(center.X+travel.X,center.Y+travel.Y,center.Z+travel.Z);
        foreach(var hit in await CastRayAsync(center,end,ct))
        {
            long? id=hit.EntityId is long value?(value<0?-value:GetBlock(value)?.GridId):null;
            if(id!=ship.Id && (!destination.HasValue || id!=destination))return true;
        }
        return false;
    }
}
