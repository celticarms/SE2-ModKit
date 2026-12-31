namespace SE2ML;

/// <summary>Ideal positive displacement pump with relief pressure and maximum shaft power.</summary>
public readonly record struct HydraulicPump(double ReliefMPa,double FlowLpm,double PowerKW)
{
    public double AvailableFlow(double pressureMPa)
    {
        if(!(ReliefMPa is >0 and <=100 && FlowLpm is >0 and <=100000 &&
            PowerKW is >0 and <=1000000 && pressureMPa>=0 && pressureMPa<=ReliefMPa))
            throw new ArgumentOutOfRangeException(nameof(pressureMPa));
        return pressureMPa==0 ? FlowLpm : Math.Min(FlowLpm,60*PowerKW/pressureMPa);
    }
}

/// <summary>Usable tank volume and current fill, both in litres.</summary>
public readonly record struct HydraulicReservoir(double Capacity,double Litres);
public readonly record struct HydraulicBranch(HydraulicCylinder Cylinder,double TravelMetres,double LoadNewtons);
public readonly record struct HydraulicOutput(double FlowLpm,double Velocity,double ForceLimit);
public sealed record HydraulicStroke(double PressureMPa,double Seconds,double SupplyLitres,double ReturnLitres,
    HydraulicReservoir TankAfter,IReadOnlyList<HydraulicOutput> Outputs);

/// <summary>Parallel pumps feeding proportionally metered cylinders through one return tank.
/// Plans one synchronized stroke. Commit TankAfter only after measuring full travel.</summary>
public sealed class HydraulicNetwork
{
    readonly HydraulicPump[] pumps;
    public HydraulicNetwork(params HydraulicPump[] sources)
    {
        if(sources is not {Length:>=1 and <=16})throw new ArgumentException("Use 1 to 16 pumps.");
        pumps=sources.ToArray();
        foreach(var p in pumps)p.AvailableFlow(0);
    }

    public HydraulicStroke Plan(HydraulicReservoir tank,params HydraulicBranch[] branches)
    {
        if(branches is not {Length:>=1 and <=16} || !double.IsFinite(tank.Capacity) ||
            !(tank.Capacity>0 && tank.Litres>=0 && tank.Litres<=tank.Capacity))
            throw new ArgumentException("Check branch count and tank fill.");
        double pressure=0,supply=0,returned=0,seconds=0;
        var volumes=new double[branches.Length];
        var areas=new double[branches.Length];
        for(int i=0;i<branches.Length;i++){
            var (c,d,n)=branches[i];
            c.Stroke(false);
            c.Stroke(true);
            if(!double.IsFinite(d)||d==0||Math.Abs(d)>1000||!double.IsFinite(n)||n<0)
                throw new ArgumentOutOfRangeException(nameof(branches));
            double bore=Math.PI*c.BoreMm*c.BoreMm/4;
            double annulus=bore-Math.PI*c.RodMm*c.RodMm/4;
            areas[i]=d>0?bore:annulus;
            volumes[i]=areas[i]*Math.Abs(d)/1000;
            supply+=volumes[i];
            returned+=(d>0?annulus:bore)*Math.Abs(d)/1000;
            pressure=Math.Max(pressure,n/areas[i]);
            seconds=Math.Max(seconds,60*volumes[i]/c.FlowLpm);
        }
        double limit=Math.Min(pumps.Min(p=>p.ReliefMPa),branches.Min(b=>(double)b.Cylinder.PressureMPa));
        if(pressure>limit)throw new InvalidOperationException("Required pressure exceeds the circuit limit.");
        double fill=tank.Litres+(returned-supply);
        if(fill < -1e-8 || fill>tank.Capacity+1e-8 || tank.Litres==0)
            throw new InvalidOperationException("Insufficient fluid or tank headroom.");
        seconds=Math.Max(seconds,60*supply/pumps.Sum(p=>p.AvailableFlow(pressure)));
        var outputs=branches.Select((b,i)=>new HydraulicOutput(60*volumes[i]/seconds,
            b.TravelMetres/seconds,areas[i]*limit)).ToArray();
        return new(pressure,seconds,supply,returned,new(tank.Capacity,Math.Clamp(fill,0,tank.Capacity)),Array.AsReadOnly(outputs));
    }
}
