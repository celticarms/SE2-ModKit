namespace SE2ML;

internal sealed partial class ScriptWorld
{
    private async Task<OreSample> SelectSite(GridInfo ship, WorldPoint origin, WorldPoint up, Guid? planet, string ore, double radius, CancellationToken ct)
    {
        var candidates = await api.ScanSitesAsync(origin, radius, ship, ct);
        LiveStation.PublishSurvey([.. candidates.DistinctBy(s => s.Item)]);
        var maps = api.VoxelMaps.Where(m => m.PlanetId == planet).Select(m => m.Id).ToHashSet();
        int checkedSites = 0;
        foreach (var site in candidates)
        {
            if (!maps.Contains(site.Map) || !(ore == "*" || site.Name.Equals(ore, StringComparison.OrdinalIgnoreCase) ||
                site.Material.Equals(ore, StringComparison.OrdinalIgnoreCase) || site.Item.ToString().Equals(ore, StringComparison.OrdinalIgnoreCase))) continue;
            var delta = DistanceVector.Sub(site.Position, origin);
            double depth = -DistanceVector.Dot(delta, up);
            var side = Guidance.Add(delta, FlightMath.Scale(up, depth));
            if (depth <= 0 || DistanceVector.Length(side) > 12) continue;
            if (++checkedSites > 24) break;
            var start = Guidance.Add(origin, side);
            var end = DistanceVector.Sub(start, FlightMath.Scale(up, 32));
            var hit = (await api.CastRayAsync(start, end, ct)).OrderBy(h => h.Distance)
                .FirstOrDefault(h => h.EntityId != ship.EntityId && !(h.EntityId is > 0 && api.GetBlock(h.EntityId.Value)?.GridId == grid));
            var expected = planet == null ? site.Map : api.GetClosestPlanet(origin)?.EntityId;
            if (hit == null || hit.EntityId != expected || Math.Abs(hit.Distance - depth) > 2.5) continue;
            if (DistanceVector.Length(side) > .35 && await api.PathBlocked(ship, side, null, 0, ct)) continue;
            api.Log($"Selected {site.Name} on {(planet == null ? "asteroid" : "planet")} after checking {checkedSites} sites.");
            return site;
        }
        throw new InvalidOperationException("No exposed matching site under the drill. Check clearance, orientation and scan radius.");
    }
}
