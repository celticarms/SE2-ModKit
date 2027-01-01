namespace SE2ML;

internal sealed partial class ScriptWorld
{
    private async Task SurfaceFlight(long cockpit,WorldPoint destination,double clearance,double speed,bool land,CancellationToken token)
    {
        if(!(clearance>=2 && clearance<=60 && speed>0 && speed<=2))
            throw new ArgumentException("Use 2–60 m hull clearance and up to 2 m/s.");
        if(!flying.TryAdd(grid,0))throw new InvalidOperationException("Grid busy.");
        try { await SurfaceApproach(cockpit,destination,clearance,speed,land,token); }
        finally { flying.TryRemove(grid,out _); }
    }

    private async Task SurfaceApproach(long cockpit,WorldPoint destination,double clearance,double speed,bool land,CancellationToken token)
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
                var from=Guidance.Add(bottom,FlightMath.Scale(up,1));
                var hits=await api.CastRayAsync(from,DistanceVector.Sub(bottom,FlightMath.Scale(up,100)),ct);
                var hit=hits.FirstOrDefault(h=>h.EntityId!=ship.EntityId &&
                    !(h.EntityId is >0 && api.GetBlock(h.EntityId.Value)?.GridId==grid));
                if(hit==null || (hit.EntityId!=planet.EntityId && !(hit.EntityId is long id &&
                    api.GetGrid(id<0?-id:api.GetBlock(id)?.GridId??0)?.IsStatic==true)))
                    throw new InvalidOperationException("No confirmed ground or static pad beneath supports.");
                min=Math.Min(min,hit.Distance-1);
                max=Math.Max(max,hit.Distance-1);
            }
            if(land && max-min>.35)throw new InvalidOperationException("Landing area is uneven.");
            return min;
        }
        for(int i=0;i<(land?64:512);i++)
        {
            var ship=Level();
            var here=Location(cockpit);
            var d=DistanceVector.Sub(destination,here);
            var lateral=DistanceVector.Sub(d,FlightMath.Scale(up,DistanceVector.Dot(d,up)));
            var distance=DistanceVector.Length(lateral);
            if(!(distance<=(land?100:500)))throw new ArgumentException("Limit surface routes to 500 m and landings to 100 m.");
            double gap=await Gap(ship,default);
            if(distance<=.22 && Math.Abs(gap-clearance)<=.22)
            {
                if(!land)return;
                await TouchDown(cockpit,()=>Gap(Level(),default),ct);
                return;
            }
            double length=Math.Min(distance,land?2:Math.Clamp(clearance*.8,2,12));
            var step=FlightMath.Scale(lateral,length/Math.Max(.01,distance));
            double ahead=gap;
            int samples=(int)Math.Ceiling(length/2);
            for(int sample=1;sample<=samples;sample++)
                ahead=Math.Min(ahead,await Gap(ship,FlightMath.Scale(step,(double)sample/samples)));
            double rise=clearance-Math.Min(gap,ahead);
            if(Math.Abs(rise)>.22)step=default;
            else rise=0;
            var point=Guidance.Add(Guidance.Add(here,step),FlightMath.Scale(up,rise));
            await Flight(cockpit,point,speed,ct,surface:true);
        }
        throw new InvalidOperationException("Surface path did not converge.");
    }

    private async Task TouchDown(long cockpit,Func<Task<double>> measure,CancellationToken ct)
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
