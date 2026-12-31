namespace SE2ML;

public sealed record ScriptWaypoint(WorldPoint Position,double Speed);
public sealed record ScriptRoute(ScriptWaypoint[] Points,int Next=0)
{
    public GridCell? CockpitCell {get;init;}
    public Guid? CockpitDefinition {get;init;}
    internal ScriptRoute Validate()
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
    internal void SaveRoute(ScriptRoute route)
    {
        lock(gate){Program.DemandAccess();settings.Write(RouteKey,route.Validate());}
    }
}

internal sealed partial class ScriptWorld
{
    private Task ResumeRoute(long panel,CancellationToken ct)
    {
        if(panel!=host.BlockId || station==null || station.Route is not {CockpitCell:{} cell,CockpitDefinition:{} definition} route ||
           route.Next>=route.Points.Length)throw new InvalidOperationException("No pending route for this station.");
        var cockpit=api.GetBlocks().Single(b=>b.GridId==grid && b.DefinitionId==definition && b.Properties?.Min==cell);
        Target(cockpit.Id);
        if(api.GetShipController(cockpit.Id)==null)throw new InvalidOperationException("Saved cockpit unavailable.");
        return FollowRoute(cockpit.Id,ct);
    }

    private async Task FollowRoute(long cockpit,CancellationToken ct)
    {
        var route=station!.Route;
        if(route.Points.Length==0)throw new InvalidOperationException("Route is empty.");
        Target(cockpit);
        if(api.GetBlock(cockpit) is not {Properties:{} props} block || api.GetShipController(cockpit)==null)
            throw new InvalidOperationException("Live cockpit required.");
        route=route with {CockpitCell=props.Min,CockpitDefinition=block.DefinitionId};
        station.SaveRoute(route);
        while(route.Next<route.Points.Length)
        {
            var leg=route.Points[route.Next];
            await Flight(cockpit,leg.Position,leg.Speed,ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            Target(cockpit);
            route=route with {Next=route.Next+1};
            station.SaveRoute(route);
        }
    }
}
