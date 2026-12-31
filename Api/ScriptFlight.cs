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
    internal static WorldPoint Correction(WorldPoint delta,WorldPoint velocity,double speed)
    {
        double distance=Length(delta);
        if(!double.IsFinite(distance) || distance>1000 || !double.IsFinite(speed) || speed is <=0 or >5)
            throw new ArgumentException("Waypoint within 1 km and speed up to 5 m/s required.");
        double k=distance<=.5?0:Math.Min(.5,speed/distance);
        return Sub(new(delta.X*k,delta.Y*k,delta.Z*k),velocity);
    }
}

internal sealed partial class ScriptWorld
{
    private WorldPoint Location(long id)=>api.GetEntity(id)?.Position??throw new InvalidOperationException("Missing position.");
    private async Task Navigate(long cockpit,WorldPoint goal,double speed,CancellationToken ct)
    {
        Target(cockpit);
        if(api.GetShipController(cockpit) is not {Parked:false,Dampeners:true,CanControlShip:true} pilot ||
           api.GetGrid(grid) is not {Physics:{Motion:RigidBodyMotion.Dynamic,TotalMass:>0} body} ship ||
           body.Speed>6 || pilot.AirDensity!=0 ||
           DistanceVector.Length(body.AngularVelocity)>.1 || Match("Connector").Any(i=>api.GetConnection(i)?.Attached==true))
            throw new InvalidOperationException("Requires free, slow, stable ship in low gravity with dampeners.");
        var fields=await api.GetGravitySourcesAsync(Location(cockpit),ct).ConfigureAwait(false);
        if((api.Planets.Length>0 && !fields.Any(x=>x.Kind==GravitySourceKind.Planet)) ||
            !(fields.Where(x=>x.Kind==GravitySourceKind.Planet).Sum(x=>DistanceVector.Length(x.Acceleration))<=.05) ||
            (body.Gravity is {} actual && !(DistanceVector.Length(actual)<=.05)))
            throw new InvalidOperationException("Requires confirmed low gravity.");
        Target(cockpit);
        var correction=DistanceVector.Correction(DistanceVector.Sub(goal,Location(cockpit)),body.LinearVelocity,speed);
        if(DistanceVector.Length(correction)<.05)return;
        double Axis(WorldPoint axis)=>DistanceVector.Dot(correction,axis);
        var local=new WorldPoint(Axis(ship.Right),Axis(ship.Up),Axis(ship.Backward));
        double best=.02;
        long selected=0;
        WorldPoint impulse=default;
        foreach(var id in Match("Thrust"))
        {
            if(api.GetDevice(id) is not {Working:true,ThrustOverride:0,Thruster:{Direction:var d,EffectiveForce:>0} thrust})continue;
            double score=d.X*local.X+d.Y*local.Y+d.Z*local.Z;
            if(score<=best)continue;
            best=score;selected=id;
            double magnitude=Math.Min(.15*.2*thrust.EffectiveForce.Value,Math.Min(.25,score)*body.Mass.GetValueOrDefault());
            var end=ship.CellToWorld(4*d.X,4*d.Y,4*d.Z);
            var axis=DistanceVector.Sub(end,ship.Origin);
            impulse=new(axis.X*magnitude,axis.Y*magnitude,axis.Z*magnitude);
        }
        if(selected==0 || impulse==default)throw new InvalidOperationException("No available thruster or mass for this correction.");
        Target(selected);
        if(station==null || !station.AllowCorrection())throw new InvalidOperationException("Wait 250 ms between corrections.");
        if(!await api.ApplyGridForceAsync(new(grid,GridForceKind.WorldImpulse,impulse,MaxSpeed:6),ct))
            throw new InvalidOperationException("Physics correction refused.");
    }
}

public sealed partial class ScriptStation
{
    private long nextCorrection;
    internal bool AllowCorrection()
    {
        lock(gate)
        {
            long now=Environment.TickCount64;
            if(now<nextCorrection)return false;
            nextCorrection=now+250;
            return true;
        }
    }
}
