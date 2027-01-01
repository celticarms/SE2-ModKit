namespace SE2ML;

internal sealed partial class GameplayWorld
{
    private async Task SurfaceFlight(long cockpit,WorldPoint destination,double clearance,double speed,bool land,CancellationToken token,double? maxClimb=null,bool emergency=false,bool near=false)
    {
        if(maxClimb.HasValue && !(maxClimb is >=0 and <=60))throw new ArgumentException("Maximum climb must be 0–60 m.");
        if(!(clearance>=2 && clearance<=60 && speed>0 && speed<=2))
            throw new ArgumentException("Use 2–60 m hull clearance and up to 2 m/s.");
        if(!flying.TryAdd(grid,0))throw new InvalidOperationException("Grid busy.");
        try { await SurfaceApproach(cockpit,destination,clearance,speed,land,token,maxClimb,emergency,near); }
        finally { flying.TryRemove(grid,out _); }
    }

    private async Task SurfaceApproach(long cockpit,WorldPoint destination,double clearance,double speed,bool land,CancellationToken token,double? maxClimb,bool emergency,bool near)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(land?120:900));
        var ct=limit.Token;
        Target(cockpit);
        var start=Location(cockpit);
        var planet=api.GetClosestPlanet(start)??throw new InvalidOperationException("Planet required.");
        var up=Guidance.Unit(DistanceVector.Sub(start,planet.Center));
        var blocks=api.GetBlocks().Where(b=>b.GridId==grid).Select(b=>b.Properties??
            throw new InvalidOperationException("Hull geometry unavailable.")).ToArray();
        int lowest=blocks.Min(p=>p.Min.Y);
        var feet=blocks.Where(b=>b.Min.Y==lowest).ToArray();
        if(feet.Length is <1 or >32)throw new InvalidOperationException("Use 1–32 bottom supports.");
        GridInfo Level()
        {
            Target(cockpit);
            if(api.GetGrid(grid) is not {Physics:{} body} ship || DistanceVector.Dot(ship.Up,up)<.9999 ||
               api.GetDevice(cockpit)?.Controller?.AirDensity is not >0 || body.Speed>3)
                throw new InvalidOperationException("Level the ship in atmosphere first.");
            return ship;
        }
        async Task<double> Gap(GridInfo ship,WorldPoint offset)
        {
            double min=double.PositiveInfinity,max=double.NegativeInfinity;
            foreach(var foot in feet)
            {
                var bottom=Guidance.Add(offset,ship.CellToWorld((foot.Min.X+foot.Max.X)*.5,foot.Min.Y-.5,(foot.Min.Z+foot.Max.Z)*.5));
                double sample=await api.SurfaceGapAsync(ship,planet,bottom,up,land,ct);
                min=Math.Min(min,sample);
                max=Math.Max(max,sample);
            }
            if(land && max-min>.35)throw new InvalidOperationException("Landing area is uneven.");
            return min;
        }
        var bypass=new Queue<WorldPoint>();
        if(emergency || near)
        {
            var ship=Level();
            bool found=false;
            var relative=DistanceVector.Sub(destination,start);
            var center=DistanceVector.Sub(relative,FlightMath.Scale(up,DistanceVector.Dot(relative,up)));
            if(DistanceVector.Length(center)>24)throw new ArgumentException("Choose a nearby site within 24 m.");
            foreach(var site in Guidance.LandingSites(ship))
            {
                var offset=Guidance.Add(center,site);
                if(DistanceVector.Length(offset)>24)continue;
                if(near && DistanceVector.Length(offset)>.22)
                {
                    bool clear=true;
                    int count=(int)Math.Ceiling(DistanceVector.Length(offset)/2);
                    for(int k=0;k<=count && clear;k++)
                    foreach(var foot in feet)
                    {
                        var bottom=ship.CellToWorld((foot.Min.X+foot.Max.X)*.5,foot.Min.Y-.5,(foot.Min.Z+foot.Max.Z)*.5);
                        if(await api.SurfaceGapAsync(ship,planet,Guidance.Add(bottom,FlightMath.Scale(offset,(double)k/count)),up,false,ct)<1)
                        {clear=false;break;}
                    }
                    if(!clear)continue;
                }
                ct.ThrowIfCancellationRequested();
                double gap;
                try { gap=await Gap(ship,offset); }
                catch(InvalidOperationException){continue;}
                if(gap<.15 || await api.PathBlocked(ship,offset,null,0,ct))continue;
                destination=Guidance.Add(start,offset);
                found=true;
                break;
            }
            if(!found)throw new InvalidOperationException("No accessible landing site within 12 m of the target.");
        }
        for(int i=0;i<(land?64:512);i++)
        {
            var ship=Level();
            var here=Location(cockpit);
            var d=DistanceVector.Sub(destination,here);
            var lateral=DistanceVector.Sub(d,FlightMath.Scale(up,DistanceVector.Dot(d,up)));
            var distance=DistanceVector.Length(lateral);
            if(!(distance<=(land?100:500)))throw new ArgumentException("Limit surface routes to 500 m and landings to 100 m.");
            if(bypass.Count>0 && distance<=.22){destination=bypass.Dequeue();continue;}
            if((emergency || near) && distance>.22)
            {
                // The starting terrain may be unsuitable for landing. Recheck the transit path instead.
                var shift=FlightMath.Scale(lateral,Math.Min(1,2/distance));
                if(await api.PathBlocked(ship,shift,null,0,ct))
                    throw new InvalidOperationException("Emergency approach obstructed.");
                await Flight(cockpit,Guidance.Add(here,shift),speed,ct,surface:true);
                continue;
            }
            double gap=await Gap(ship,default);
            if(distance<=.22 && (Math.Abs(gap-clearance)<=.22 || (emergency || near) && gap<clearance))
            {
                if(!land)return;
                await TouchDown(cockpit,()=>Gap(Level(),default),ct,emergency || near);
                return;
            }
            double length=Math.Min(distance,land?2:Math.Clamp(clearance*.8,2,12));
            var step=FlightMath.Scale(lateral,length/Math.Max(.01,distance));
            double ahead=gap;
            int samples=(int)Math.Ceiling(length/2);
            for(int sample=1;sample<=samples;sample++)
                ahead=Math.Min(ahead,await Gap(ship,FlightMath.Scale(step,(double)sample/samples)));
            double rise=clearance-Math.Min(gap,ahead);
            if(!land && distance>.22)
            {
                if(maxClimb is double budget && bypass.Count==0 &&
                   (rise+DistanceVector.Dot(DistanceVector.Sub(here,start),up)>budget+.22 ||
                    await api.PathBlocked(ship,step,null,0,ct)))
                {
                    var forward=FlightMath.Scale(lateral,Math.Min(1,36/distance));
                    var axis=Guidance.Unit(Guidance.Cross(forward,up));
                    foreach(int width in new[]{6,-6,12,-12,24,-24})
                    {
                        var side=FlightMath.Scale(axis,width);
                        var far=Guidance.Add(side,forward);
                        GridInfo Shift(WorldPoint v)=>ship with {Origin=Guidance.Add(ship.Origin,v)};
                        if(await api.PathBlocked(ship,side,null,0,ct) ||
                           await api.PathBlocked(Shift(side),forward,null,0,ct) ||
                           await api.PathBlocked(Shift(far),FlightMath.Scale(side,-1),null,0,ct))continue;
                        bypass.Enqueue(Guidance.Add(here,far));
                        bypass.Enqueue(Guidance.Add(here,forward));
                        bypass.Enqueue(destination);
                        destination=Guidance.Add(here,side);
                        break;
                    }
                    if(bypass.Count>0)continue;
                }
                // Check the entire grid envelope before descending or crossing a ridge.
                double lift=0;
                while(await api.PathBlocked(ship with {Origin=Guidance.Add(ship.Origin,FlightMath.Scale(up,lift))},step,null,0,ct))
                {
                    lift+=3;
                    if(lift>45)throw new InvalidOperationException("No clear overhead path.");
                }
                if(lift>0)rise=Math.Max(lift,rise);
                else if(rise<-.22 && await api.PathBlocked(ship with {
                    Origin=Guidance.Add(ship.Origin,FlightMath.Scale(up,rise))},step,null,0,ct))rise=0;
            }
            // Stay above the departure altitude while crossing a gap beside a ridge.
            if(bypass.Count>0 && rise<0)rise=0;
            if(Math.Abs(rise)>.22)step=default;
            else rise=0;
            if(maxClimb is double ceiling && DistanceVector.Dot(DistanceVector.Sub(here,start),up)+rise>ceiling+.22)
                throw new InvalidOperationException("Corridor ceiling reached. Holding position.");
            var point=Guidance.Add(Guidance.Add(here,step),FlightMath.Scale(up,rise));
            await Flight(cockpit,point,speed,ct,surface:true);
        }
        throw new InvalidOperationException("Surface path did not converge.");
    }

    private async Task TouchDown(long cockpit,Func<Task<double>> measure,CancellationToken ct,bool emergency)
    {
        var engines=Match("Thrust");
        int still=0;
        for(int i=0;i<240;i++)
        {
            var gap=await measure();
            if(api.GetGrid(grid)?.Physics is not {TotalMass:>0} p || api.GetDevice(cockpit) is not
               {Occupied:false,Controller:{Parked:false,Dampeners:true,CanControlShip:true}} ||
               Match("Connector").Any(id=>api.GetConnection(id)?.Attached==true) || p.Speed>1)
                throw new InvalidOperationException("Descent interrupted.");
            var a=Acceleration(engines,p.TotalMass.Value);
            var gravity=DistanceVector.Length(p.Gravity??api.GetGravityAt(Location(cockpit))?.Natural??default);
            if(!(gravity>.1 && a[2]>=1.15*gravity && a[3]>0))throw new InvalidOperationException("Insufficient lift for landing.");
            // Arrest a slow settling tilt before repeated downward pulses tip a loaded hull.
            if(emergency && gap is >=-.15 and <.30 && p.Speed<.10)
            {
                foreach(var block in api.GetBlocks().Where(b=>b.GridId==grid))
                {
                    if(api.GetConnection(block.Id) is not {Kind:ConnectionKind.LandingGear} gear)continue;
                    if(gear.Attached)return;
                    if(gear.Ready && gear.ReadyGridId is long pad && api.GetGrid(pad)?.IsStatic==true)
                    {
                        await SetGear(block.Id,true,ct);
                        return;
                    }
                }
            }
            if(gap is >=-.15 and <.12 && p.Speed<.025 && ++still>=4)return;
            if(gap<-.15)throw new InvalidOperationException("Unexpected contact below hull.");
            if(p.Speed>=.025 || gap>=.12)still=0;
            var desired=Math.Clamp(gap*.6,.09,.45);
            var down=Math.Clamp((desired+p.LinearVelocityLocal.Y)/(.12*(a[3]+gravity)),0,.15);
            await api.PulseAsync(cockpit,new(0,-down,0),default,ct);
        }
        throw new InvalidOperationException("Touchdown unconfirmed.");
    }
}
