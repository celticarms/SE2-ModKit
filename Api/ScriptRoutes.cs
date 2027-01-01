namespace SE2ML;

public sealed record ScriptWaypoint(WorldPoint Position,double Speed);
public sealed record ScriptRoute(ScriptWaypoint[] Points,int Next=0)
{
    public GridCell? CockpitCell {get;init;}
    public Guid? CockpitDefinition {get;init;}
    public ScriptRoute Validate()
    {
        if(Points==null || Points.Length>32 || Next<0 || Next>Points.Length ||
           Points.Any(p=>p==null || !double.IsFinite(DistanceVector.Length(p.Position)) ||
                !double.IsFinite(p.Speed) || p.Speed is <=0 or >5))
            throw new ArgumentException("Use up to 32 finite waypoints at speeds above zero through 5 m/s.");
        return this;
    }
}

public sealed partial class ScriptStation
{
    private const string RouteKey="BlockRoute.v1";
    public ScriptRoute Route
    {
        get{lock(gate){Program.DemandAccess();return settings.Read(RouteKey,new ScriptRoute([])).Validate();}}
    }

    public void SetRoute(IEnumerable<ScriptWaypoint> points)
    {
        var route=new ScriptRoute(points.Take(33).ToArray()).Validate();
        lock(gate)
        {
            if(busy)throw new InvalidOperationException("Wait for the active run.");
            SaveRoute(route);
        }
    }
    public void SaveRoute(ScriptRoute route)
    {
        lock(gate){Program.DemandAccess();settings.Write(RouteKey,route.Validate());}
    }
}
