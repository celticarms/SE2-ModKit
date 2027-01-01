namespace SE2ML;

internal sealed partial class GameplayWorld
{
    internal override WorldPoint Location(long id)=>api.GetEntity(id)?.Position??throw new InvalidOperationException("Missing position.");
    internal override async Task Flight(long cockpit,WorldPoint goal,double speed,CancellationToken token,
        long port=0,long peer=0,WorldPoint turn=default,bool brake=false,FlightAttitude? align=null,long track=0,int seconds=0,bool combined=false,bool moving=false,bool surface=false,bool automatic=false,ConnectorPair? departing=null,bool cruise=false)
    {
        if(!surface && !flying.TryAdd(grid,0))throw new InvalidOperationException("Grid is already under script control.");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(cruise?240:120));
        var ct=limit.Token;
        try
        {
            Target(cockpit);
            var fields=await api.GetGravitySourcesAsync(Location(cockpit),ct).ConfigureAwait(false);
            if(api.Planets.Length>0 && !fields.Any(x=>x.Kind==GravitySourceKind.Planet))
                throw new InvalidOperationException("Gravity unavailable.");
            var natural=fields.Where(x=>x.Kind==GravitySourceKind.Planet).Aggregate(default(WorldPoint),(sum,f)=>Guidance.Add(sum,f.Acceleration));
            var legs=new Queue<WorldPoint>();
            var offsetGoal=goal;
            long until=Environment.TickCount64+seconds*1000L;
            bool detoured=false;
            long progress=Environment.TickCount64;
            int holds=0;
            async Task Hold()
            {
                if(++holds>20)throw new InvalidOperationException("Route still blocked. Clear the path before resuming.");
                if(holds==1)api.Log($"Grid {grid} waiting for route clearance.");
                await api.PulseAsync(cockpit,default,default,ct);
                await Task.Delay(500,ct);
                progress=Environment.TickCount64;
            }
            var engines=Match("Thrust");
            var gears=Match("LandingGear");
            double closest=double.PositiveInfinity;

            while(true)
            {
                ct.ThrowIfCancellationRequested();
                Target(cockpit);
                if(api.GetDevice(cockpit) is not {Occupied:false,Controller:{Parked:false,Dampeners:true,CanControlShip:true,AirDensity:{} density}} ||
                   api.GetGrid(grid) is not {Physics:{Motion:RigidBodyMotion.Dynamic,TotalMass:>0} body} ship ||
                   body.Speed>6 || gears.Any(i=>Gear(i).Attached) || DistanceVector.Length(body.AngularVelocity)>.1 || Match("Connector").Any(i=>api.GetConnection(i)?.Attached==true))
                    throw new InvalidOperationException("Requires an empty, undocked, stable cockpit with dampeners.");
                if(surface && DistanceVector.Length(natural)>.05 && DistanceVector.Dot(ship.Up,Guidance.Unit(FlightMath.Scale(natural,-1)))<.9999)
                    throw new InvalidOperationException("Lost level attitude during surface flight.");
                var gravity=Guidance.Local(ship,body.Gravity??natural);
                var a=Acceleration(engines,body.TotalMass.Value);
                if(DistanceVector.Length(gravity)>.05 &&
                    (density<=0 || !(Guidance.GravityMargin(gravity,a)>=1.15) || turn!=default || align!=null || port!=0))
                    throw new InvalidOperationException("Requires 15% spare lift in atmosphere. Rotate and dock in low gravity.");
                if(align!=null)
                {
                    if(!combined && body.Speed>.1)throw new InvalidOperationException("Stop before alignment.");
                    var error=Guidance.Error(ship,align);
                    double angle=DistanceVector.Length(error);
                    if(angle<=.012 && !combined)return;
                    turn=angle<=.012?default:FlightMath.Scale(error,Math.Min((combined?.18:.45)/angle,2.0));
                }
                if(turn!=default)
                {
                    if(DistanceVector.Length(turn)>.5 || !Match("Gyroscope").Any(i=>api.GetDevice(i)?.Working==true))
                        throw new InvalidOperationException("Working gyroscope and rate up to 0.5 rad/s required.");
                    if(!combined)
                    {
                        await api.PulseAsync(cockpit,default,turn,ct);
                        if(align==null)return;
                        continue;
                    }
                }
                CheckReserve();
                long? destination=departing?.RemoteGrid;
                bool ready=false;
                double? approachDistance=null;
                WorldPoint drift=default;
                if(port!=0)
                {
                    Target(port);
                    if(api.GetDockReservation(peer) is {} reserved && reserved.Port!=port)
                        throw new InvalidOperationException("Approach reserved by another ship.");
                    var link=api.GetConnection(port);
                    if(api.DockGuidance(port,peer) is not {} guide || guide.Range>25 ||
                       api.GetConnection(peer) is not {Attached:false} target ||
                       api.GetGrid(target.GridId)?.Physics is not {} peerBody ||
                       peerBody.Speed>(moving?.25:.08) ||
                       (moving && (DistanceVector.Length(peerBody.AngularVelocity)>(automatic?.05:.01) ||
                           api.GetGridOwnership(target.GridId)?.OwnerId!=api.Session?.LocalPlayerId)) ||
                       link is not {Attached:false} || (link.ReadyBlockId is {} other && other!=peer))
                        throw new InvalidOperationException("Requires free compatible ports within 25 m. Check ownership and peer speed and rotation.");
                    destination=target.GridId;
                    if(moving)drift=Guidance.Local(ship,peerBody.GetVelocityAtPoint(Location(peer)));
                    ready=link.Ready && link.ReadyBlockId==peer && guide.Range<=1.095;
                    var offset=guide.LocalOffset;
                    if(automatic)
                    {
                        if(api.GetBlockGeometry(port)?.Forward!=new GridCell(0,0,-1) ||
                           api.GetBlockGeometry(peer) is not {} geometry || api.GetGrid(target.GridId) is not {} remote ||
                           !Match("Gyroscope").Any(i=>api.GetDevice(i)?.Working==true))
                            throw new InvalidOperationException("Use a forward connector and working gyro.");
                        var outward=Guidance.WorldAxis(remote,geometry.Forward);
                        var up=Guidance.WorldAxis(remote,geometry.Up);
                        var error=Guidance.Error(ship,new(FlightMath.Scale(outward,-1),up));
                        var angle=DistanceVector.Length(error);
                        if(angle>.035)
                        {
                            if(guide.Range<1.7 && angle>.1)throw new InvalidOperationException("Insufficient room for rotation.");
                            var lead=Guidance.Local(ship,peerBody.AngularVelocity);
                            var spin=Guidance.Add(FlightMath.Scale(error,Math.Min(.2/angle,2.4)),FlightMath.Scale(lead,1.7));
                            await api.PulseAsync(cockpit,default,spin,ct);
                            progress=Environment.TickCount64;
                            continue;
                        }
                        var correction=Guidance.Approach(DistanceVector.Sub(Location(peer),Location(port)),outward,1.055);
                        // Switching from lateral alignment to closure changes the aim point.
                        // Monitor the actual ports instead of the distance to that temporary point.
                        approachDistance=guide.Range+DistanceVector.Length(Guidance.Cross(
                            DistanceVector.Sub(Location(peer),Location(port)),outward));
                        goal=Guidance.Add(Location(port),correction);
                        var velocity=peerBody.GetVelocityAtPoint(Guidance.Add(Location(peer),FlightMath.Scale(outward,1.055)));
                        if(DistanceVector.Length(velocity)>.5)throw new InvalidOperationException("Port moving too quickly.");
                        drift=Guidance.Local(ship,velocity);
                    }
                    else if(Math.Sqrt(offset.X*offset.X+offset.Y*offset.Y)>.18 || offset.Z>=0)
                        throw new InvalidOperationException("Align the connector along grid forward first.");
                    if(!automatic)goal=Location(peer);
                }
                var origin=Location(port==0?cockpit:port);
                if(track!=0)
                {
                    if(Environment.TickCount64>=until){brake=true;track=0;}
                    else
                    {
                        if(api.GetEntity(track) is not {Block:not null,Grid:{} tracked,Position:{} position} ||
                           tracked.Id==grid || tracked.Physics is not {Speed:<=5} ||
                           api.GetGridOwnership(tracked.Id)?.OwnerId!=api.Session?.LocalPlayerId)
                            throw new InvalidOperationException("Tracking requires another owned slow grid.");
                        goal=Guidance.Add(position,offsetGoal);
                    }
                }
                var delta=brake?default:DistanceVector.Sub(goal,origin);
                double range=DistanceVector.Length(delta);
                if(!double.IsFinite(range) || range>1000 || speed is <=0 or >5)throw new ArgumentException("Choose up to 1 km and 5 m/s.");
                bool stopping=brake || (port==0?range<=(surface?.21:.18):ready);
                if(stopping && turn==default && (moving?DistanceVector.Length(DistanceVector.Sub(body.LinearVelocityLocal,drift))<=.065:body.Speed<=.035))
                {
                    if(track!=0){await api.PulseAsync(cockpit,default,default,ct);continue;}
                    if(legs.TryDequeue(out var next))
                    {
                        goal=next;closest=double.PositiveInfinity;progress=Environment.TickCount64;
                        continue;
                    }
                    if(port!=0)
                    {
                        if(api.Session?.LocalPlayerId is not long viewer || Volatile.Read(ref FactoryAccess.Latch) is not {} latch ||
                           !await latch(port,peer,viewer,ct))
                            throw new InvalidOperationException("Docking refused.");
                        await WaitUntil(()=>api.GetConnection(port) is {Attached:true} now && now.OtherBlockId==peer,ct);
                    }
                    return;
                }
                var remainingDistance=approachDistance??range;
                if(remainingDistance<closest-(surface?.005:.025)){closest=remainingDistance;progress=Environment.TickCount64;}
                if(!brake && track==0 && Environment.TickCount64-progress>5000)throw new InvalidOperationException("No progress toward goal.");
                var motion=default(WorldPoint);
                if(!stopping || moving)
                {
                    if(port!=0 && !automatic && !ready && range<1.02)throw new InvalidOperationException("Connector did not become ready.");
                    var path=automatic?FlightMath.Scale(delta,Math.Max(0,range-.16)/Math.Max(.001,range)):port==0?delta:FlightMath.Scale(delta,Math.Max(0,range-1.21)/range);
                    if(!brake && api.Crossing(ship,FlightMath.Scale(delta,Math.Min(1,4*speed/Math.Max(range,.001))/4),destination))
                    {
                        await api.PulseAsync(cockpit,default,default,ct);
                        if(surface || cruise || automatic){await Hold();continue;}
                        throw new InvalidOperationException("Crossing traffic within four seconds. Braking and cancelling leg.");
                    }
                    if(await api.PathBlocked(ship,path,destination,departing?.RemoteBlock??peer,ct))
                    {
                        if(surface || automatic || cruise && detoured){await Hold();continue;}
                        if(port!=0 || track!=0 || detoured || surface || combined)throw new InvalidOperationException("Approach blocked.");
                        if(body.Speed>.035){await api.PulseAsync(cockpit,default,default,ct);continue;}
                        WorldPoint[] bypass;
                        try{bypass=await Detour(ship,delta,ct);}
                        catch(NoDetourException) when(cruise){await Hold();continue;}
                        detoured=true;
                        legs.Enqueue(Guidance.Add(origin,bypass[1]));legs.Enqueue(goal);
                        goal=Guidance.Add(origin,bypass[0]);closest=double.PositiveInfinity;
                        progress=Environment.TickCount64;
                        continue;
                    }
                    var local=Guidance.Local(ship,delta);
                    double Control(int i)
                    {
                        double gap=Guidance.Component(local,i);
                        if(!moving && Math.Abs(gap)<(port==0?.09:.04))return 0;
                        double g=Guidance.Component(gravity,i);
                        double capacity=Math.Min(a[i*2]+g,a[i*2+1]-g);
                        if(!(capacity>0))throw new InvalidOperationException("Missing thrust or braking axis.");
                        double remaining=port==0 || automatic?Math.Abs(gap):Math.Max(.025,range-1.05);
                        double wanted=FlightMath.ApproachSpeed(speed*Math.Abs(gap)/Math.Max(.001,range),capacity,remaining);
                        if(moving)
                        {
                            double targetSpeed=Guidance.Component(drift,i)+(ready || Math.Abs(gap)<.015?0:Math.CopySign(wanted,gap));
                            double error=targetSpeed-Guidance.Component(body.LinearVelocityLocal,i);
                            return Math.Abs(error)<.01?0:Math.Clamp(error/(.12*capacity),-1,1);
                        }
                        double closing=Guidance.Component(body.LinearVelocityLocal,i)*Math.Sign(gap);
                        return closing<wanted-.01?Math.CopySign(Math.Min(1,(wanted-closing)/((turn==default?.12:.4)*capacity)),gap):0;
                    }
                    motion=new(Control(0),Control(1),Control(2));
                }
                await api.PulseAsync(cockpit,motion,turn,ct);
            }
        }
        finally{if(!surface)flying.TryRemove(grid,out _);}
    }
}
