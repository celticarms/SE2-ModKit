namespace SE2ML;

public sealed record FlightBase(WorldPoint Position,double Clearance)
{
    internal FlightBase Validate()
    {
        if(!double.IsFinite(DistanceVector.Length(Position)) ||
           !(Clearance==0 || Clearance is >=2 and <=60))
            throw new ArgumentException("Use zero for space or 2–60 m of surface clearance.");
        return this;
    }
}

public sealed partial class ScriptStation
{
    private const string HomeKey="FlightBase.v1";
    public FlightBase? Home
    {
        get { lock(gate){Program.DemandAccess();return settings.Read<FlightBase?>(HomeKey,null)?.Validate();} }
    }
    public void SetHome(FlightBase home)
    {
        lock(gate)
        {
            if(busy)throw new InvalidOperationException("Wait for the active run.");
            SaveHome(home);
        }
    }
    internal void SaveHome(FlightBase home)
    {
        lock(gate){Program.DemandAccess();settings.Write(HomeKey,home.Validate());}
    }
}

internal static partial class Guidance
{
    internal static WorldPoint WorldAxis(GridInfo g,GridCell v)=>Add(FlightMath.Scale(g.Right,v.X),
        Add(FlightMath.Scale(g.Up,v.Y),FlightMath.Scale(g.Backward,v.Z)));

    internal static WorldPoint Approach(WorldPoint delta,WorldPoint outward,double separation)
    {
        var depth=-DistanceVector.Dot(delta,outward);
        if(depth<.95)throw new InvalidOperationException("Approach from the front of the target connector.");
        var lateral=Add(delta,FlightMath.Scale(outward,depth));
        // Remove lateral error before crossing the final approach corridor.
        double standOff=DistanceVector.Length(lateral)>.1?Math.Min(3,depth):separation;
        return Add(delta,FlightMath.Scale(outward,standOff));
    }
}
