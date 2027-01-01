namespace SE2ML;

internal sealed partial class ScriptWorld
{
    private async Task Excavate(long cockpit, long drill, string ore, double radius, decimal kg, int seconds, CancellationToken token, Func<decimal>? measure = null)
    {
        Target(cockpit); Target(drill);
        if (kg is <= 0 or > 1000000 || string.IsNullOrWhiteSpace(ore) || !(radius is >= 2 and <= 24) ||
           api.GetDevice(drill) is not { Kind: DeviceKind.Drill, Working: true } ||
           api.GetBlockGeometry(drill)?.Forward != new GridCell(0, -1, 0) ||
           api.GetBlock(drill)?.Properties is not { } tool || api.GetInventory(new(drill, 0)) is not { } bin ||
           bin.MassLimit - bin.Mass < kg || api.GetGrid(grid) is not { IsStatic: false, Physics: { Speed: < .1 } } ship)
            throw new InvalidOperationException("Use a hovering ship, a powered downward drill, spare capacity and a 2–24 m survey radius.");
        if (api.GetDevice(cockpit) is not { Occupied: false, Controller: { Dampeners: true, CanControlShip: true, Parked: false } })
            throw new InvalidOperationException("Use an unoccupied flight controller with dampeners on and parking off.");
        var planet = api.GetClosestPlanet(Location(cockpit)) ?? throw new InvalidOperationException("Planet required.");
        var up = Guidance.Unit(DistanceVector.Sub(Location(cockpit), planet.Center));
        if (DistanceVector.Dot(up, ship.Up) < .9999 || api.GetDevice(cockpit)?.Controller?.AirDensity is not > 0)
            throw new InvalidOperationException("Start level in atmosphere.");
        var supports = api.GetBlocks().Where(b => b.GridId == grid && b.Id != drill)
            .Select(b => b.Properties ?? throw new InvalidOperationException("Missing hull geometry.")).ToArray();
        if (supports.Length == 0 || supports.Min(b => b.Min.Y) < tool.Min.Y + 4)
            throw new InvalidOperationException("Extend the drill at least 1 m below the rest of the ship.");
        if (!flying.TryAdd(grid, 0)) throw new InvalidOperationException("Grid busy.");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(240 + seconds));
            var ct = timeout.Token;
            await Survey(drill, radius, ct);
            var hit = LiveStation.Survey.FirstOrDefault(s => ore == "*" || s.Name.Equals(ore, StringComparison.OrdinalIgnoreCase) ||
                s.Material.Equals(ore, StringComparison.OrdinalIgnoreCase) || s.Item.ToString().Equals(ore, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("No matching harvestable material in scan.");
            if (!api.VoxelMaps.Any(m => m.Id == hit.Map && m.PlanetId == planet.Id))
                throw new InvalidOperationException("Select a planetary deposit.");
            var origin = Location(drill);
            var delta = DistanceVector.Sub(hit.Position, origin);
            double depth = -DistanceVector.Dot(delta, up);
            var side = Guidance.Add(delta, FlightMath.Scale(up, depth));
            double lateral = DistanceVector.Length(side);
            if (depth < 0 || lateral > 12) throw new InvalidOperationException("Hover within 12 m horizontally above the target.");
            double reach = (tool.Max.Y - tool.Min.Y + 1) * GridInfo.CellSize * .5;
            async Task<double> Surface(WorldPoint from)
            {
                var end = DistanceVector.Sub(from, FlightMath.Scale(up, 32));
                foreach (var h in (await api.CastRayAsync(from, end, ct)).OrderBy(h => h.Distance))
                {
                    if (h.EntityId == ship.EntityId || h.EntityId is > 0 && api.GetBlock(h.EntityId.Value)?.GridId == grid) continue;
                    if (h.EntityId == planet.EntityId) return h.Distance;
                    break;
                }
                throw new InvalidOperationException("Drill approach obstructed or terrain unavailable.");
            }
            if (lateral > .35)
            {
                int count = (int)Math.Ceiling(lateral);
                for (int k = 0; k <= count; k++)
                    if (await Surface(Guidance.Add(origin, FlightMath.Scale(side, (double)k / count))) < reach + 1)
                        throw new InvalidOperationException("Insufficient sideways clearance.");
                await Flight(cockpit, Guidance.Add(Location(cockpit), side), .6, ct, surface: true);
            }
            var distance = await Surface(Location(drill));
            if (Math.Abs(distance - depth) > 2.5) throw new InvalidOperationException("Selected material is not exposed.");
            var aim = reach + .25;
            if (distance < reach - .1) throw new InvalidOperationException("Drill already touches terrain.");
            if (distance > aim + .21)
                await Flight(cockpit, DistanceVector.Sub(Location(cockpit), FlightMath.Scale(up, distance - aim)), .45, ct, surface: true);
            distance = await Surface(Location(drill));
            if (distance < reach - .1 || distance > aim + .35 || api.GetDevice(cockpit) is not { Occupied: false, Controller: { Dampeners: true } })
                throw new InvalidOperationException("Unable to confirm safe drill reach.");
            CheckReserve();
            try
            {
                var gained = await api.MineMeasuredAsync(drill, kg, seconds, measure, ct);
                api.Log($"Excavation at {hit.Material} collected {gained} kg.");
            }
            finally
            {
                if (!ct.IsCancellationRequested)
                {
                    // Rise vertically before a new survey can request sideways travel.
                    Target(cockpit);
                    var climbed = DistanceVector.Dot(DistanceVector.Sub(origin, Location(drill)), up);
                    var lift = Math.Max(climbed, reach + 2 - distance);
                    if (lift > .21)
                        await Flight(cockpit, Guidance.Add(Location(cockpit), FlightMath.Scale(up, lift)), .75, ct, surface: true);
                }
            }
        }
        finally { flying.TryRemove(grid, out _); }
    }
}
