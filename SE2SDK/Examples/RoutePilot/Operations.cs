using SE2ML;
using System.Collections.Concurrent;
namespace RoutePilot;

internal sealed partial class Actions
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
