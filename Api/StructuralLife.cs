namespace SE2ML;

/// <summary>Axial rod model. ReferenceCycles is the rated cycle count at ReferenceRangeMPa.
/// WearMetres is sliding life at RatedPressureMPa. Ratings must come from the mod author.</summary>
public sealed record RodRating(double DiameterMm,double YieldMPa,double ReferenceRangeMPa,
    double ReferenceCycles,double WearMetres,double RatedPressureMPa,double FatigueExponent=3);

/// <summary>Persist these fractions with the individual actuator. One means exhausted.</summary>
public readonly record struct RodLife(double Fatigue,double Wear,double TravelMetres);
public readonly record struct StressReading(double ForceN,double AxialMPa,double YieldRatio,RodLife Life)
{
    public MachineFault Fault=>YieldRatio>=1?MachineFault.Yield:
        Life.Fatigue>=1?MachineFault.Fatigue:Life.Wear>=1?MachineFault.Wear:MachineFault.None;
}

/// <summary>Pure, per-support engineering estimate. No game damage or implicit persistence.
/// Use Evaluate for interlocks and Advance once per measured segment.</summary>
public sealed class StructuralLife
{
    readonly RodRating rating;
    readonly double area;
    public StructuralLife(RodRating rating)
    {
        ArgumentNullException.ThrowIfNull(rating);
        if(new[]{rating.DiameterMm,rating.YieldMPa,rating.ReferenceRangeMPa,rating.ReferenceCycles,
            rating.WearMetres,rating.RatedPressureMPa,rating.FatigueExponent}.Any(x=>!double.IsFinite(x)||x<=0))
            throw new ArgumentOutOfRangeException(nameof(rating));
        this.rating=rating;
        area=Math.PI*rating.DiameterMm*rating.DiameterMm/4;
        if(!double.IsFinite(area)||area==0)throw new ArgumentOutOfRangeException(nameof(rating));
    }

    public StressReading Evaluate(RodLife life,double forceN)
    {
        if(!double.IsFinite(forceN) || !double.IsFinite(life.Fatigue+life.Wear+life.TravelMetres) ||
           life.Fatigue<0 || life.Wear<0 || life.TravelMetres<0)throw new ArgumentOutOfRangeException();
        double stress=Math.Abs(forceN)/area;
        return new(forceN,stress,stress/rating.YieldMPa,life);
    }

    /// <summary>Linear damage accumulation from the signed force range and pressure-weighted travel.
    /// Use half a cycle per reversal or zero cycles to record sliding wear alone.</summary>
    public StressReading Advance(RodLife life,double lowN,double highN,double cycles,double metres,double pressureMPa)
    {
        if(!double.IsFinite(lowN)||!double.IsFinite(highN)||lowN>highN ||
           !double.IsFinite(cycles+metres+pressureMPa)||cycles<0||metres<0||pressureMPa<0)
            throw new ArgumentOutOfRangeException();
        Evaluate(life,lowN);
        double range=(highN-lowN)/area;
        double fatigue=cycles==0?0:cycles/rating.ReferenceCycles*Math.Pow(range/rating.ReferenceRangeMPa,rating.FatigueExponent);
        double wear=metres/rating.WearMetres*pressureMPa/rating.RatedPressureMPa;
        return Evaluate(new(life.Fatigue+fatigue,life.Wear+wear,life.TravelMetres+metres),
            Math.Abs(lowN)>Math.Abs(highN)?lowN:highN);
    }
}
