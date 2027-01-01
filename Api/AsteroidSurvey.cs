using System.Collections.Immutable;

namespace SE2ML;

public sealed partial class ModContext
{
    /// <summary>Sample the most exposed crown of each nearby loaded asteroid along the chosen up axis.</summary>
    public async Task<ImmutableArray<OreSample>> ProspectAsync(WorldPoint origin, WorldPoint up, double radius,
        CancellationToken ct = default)
    {
        if (!(radius is > 0 and <= 10000) || !double.IsFinite(DistanceVector.Length(origin)) ||
            !(DistanceVector.Length(up) is > .99 and < 1.01)) throw new ArgumentException("Check survey origin, unit up and range through 10 km.");
        var materials = VoxelMaterials.Where(m => m.Harvestable).ToLookup(m => m.Index);
        var items = RecipeCatalog.Items;
        var sites = new List<OreSample>();
        double Range(WorldPoint p) => DistanceVector.Length(DistanceVector.Sub(p, origin));
        var maps = VoxelMaps.Where(m => m.PlanetId == null && m.Size is { X: > 0 and <= 512, Y: > 0 and <= 512, Z: > 0 and <= 512 })
            .OrderBy(m => Range(m.ToWorld(m.Size.X / 2, m.Size.Y / 2, m.Size.Z / 2))).Take(32).ToArray();
        foreach (var map in maps)
        {
            var size = map.Size;
            if (Range(map.ToWorld(size.X / 2, size.Y / 2, size.Z / 2)) > radius + map.VoxelSize * Math.Max(size.X, Math.Max(size.Y, size.Z))) continue;
            await Task.Delay(15, ct);
            int lod = 0;
            while ((Math.Max(size.X, Math.Max(size.Y, size.Z)) >> lod) > 64) lod++;
            GridCell last = new((size.X >> lod) - 1, (size.Y >> lod) - 1, (size.Z >> lod) - 1);
            if (Math.Min(last.X, Math.Min(last.Y, last.Z)) < 0) continue;
            var region = await ReadVoxelsAsync(map.Id, default, last, lod, ct);
            double peak = double.NegativeInfinity;
            WorldPoint top = default;
            int material = -1;
            for (int x = 0; x <= last.X; x++)
            {
                ct.ThrowIfCancellationRequested();
                for (int y = 0; y <= last.Y; y++)
                    for (int z = 0; z <= last.Z; z++)
                    {
                        var sample = region[x, y, z];
                        if (sample.Content < 128) continue;
                        var p = map.ToWorld(x << lod, y << lod, z << lod);
                        var height = DistanceVector.Dot(up, p);
                        if (height <= peak) continue;
                        peak = height;
                        top = p;
                        material = sample.Material;
                    }
            }
            if (material < 0 || Range(top) > radius || materials[(byte)material].FirstOrDefault() is not { YieldItem: Guid item } m) continue;
            sites.Add(new(map.Id, top, item, items.GetValueOrDefault(item)?.DisplayName ?? m.Name, m.Subtype, Range(top), 1));
        }
        return sites.OrderBy(s => s.Distance).ToImmutableArray();
    }
}

internal sealed partial class ScriptWorld
{
    private async Task Prospect(long drill, double radius, CancellationToken ct)
    {
        Target(drill);
        LiveStation.PublishSurvey([]);
        var ship = api.GetGrid(grid) ?? throw new InvalidOperationException("Missing ship.");
        var sites = await api.ProspectAsync(Location(drill), ship.Up, radius, ct);
        Target(drill);
        LiveStation.PublishSurvey(sites);
        api.Log($"Prospect {drill}: " + string.Join(", ", sites.Select(s => $"{s.Name} {s.Distance:F1} m")));
    }

    private async Task TravelSite(long drill, double range, CancellationToken ct, double skipRadius = 0)
    {
        var a = Assignment();
        var pilot = Locate(a.Pilot);
        Target(pilot); Target(drill);
        if (a.Status != "Ready" || api.GetConnectorPair(Locate(a.Port)) != null ||
            api.GetGrid(grid) is not { Physics: { Speed: < .1 } } ship ||
            api.GetDevice(drill) is not { Kind: DeviceKind.Drill, Working: true } ||
            api.GetBlockGeometry(drill)?.Forward != new GridCell(0,-1,0))
            throw new InvalidOperationException("Start undocked and stationary with a powered downward drill.");
        var gravity = ship.Physics.Gravity ?? (await api.GetGravitySourcesAsync(Location(pilot), ct))
            .Where(f => f.Kind == GravitySourceKind.Planet).Aggregate(default(WorldPoint), (sum, f) => Guidance.Add(sum, f.Acceleration));
        if (DistanceVector.Length(gravity) > .05) throw new InvalidOperationException("Use asteroid travel in space.");
        await Prospect(drill, range, ct);
        var dock = Location(Locate(a.Dock));
        var candidates = LiveStation.Survey.Where(s => s.Item == a.Ore && (skipRadius == 0 ||
            s.Distance > skipRadius && DistanceVector.Length(DistanceVector.Sub(s.Position, dock)) < 4900)).ToArray();
        if (skipRadius > 0)
        {
            var history = api.MiningSites.Where(s => s.Ore == a.Ore).ToArray();
            var ranked = candidates.OrderByDescending(s => a.Mission?.Site is { } old &&
                DistanceVector.Length(DistanceVector.Sub(old,s.Position)) < 24)
                .ThenBy(s => history.Any(h => h.State == DepositState.Depleted &&
                    DistanceVector.Length(DistanceVector.Sub(h.Position,s.Position)) < 24));
            var claim = api.ClaimSite(a, ranked.Select(s => s.Position));
            if (claim == null) throw new SitesBusyException();
            candidates = candidates.Where(s => s.Position == claim).ToArray();
        }
        var site = candidates.FirstOrDefault() ?? throw new InvalidOperationException("No unclaimed matching site in range.");
        WorldPoint Above(double clearance) => Guidance.Add(site.Position, FlightMath.Scale(ship.Up, clearance));
        var here = Location(drill);
        var rise = DistanceVector.Dot(DistanceVector.Sub(Above(16), here), ship.Up);
        WorldPoint? via = rise > 1 && site.Distance > 24 ? Guidance.Add(here, FlightMath.Scale(ship.Up, rise)) : null;
        async Task Approach(WorldPoint point)
        {
            for (int i = 0; i < 128; i++)
            {
                Target(drill); Target(pilot);
                var delta = DistanceVector.Sub(point, Location(drill));
                double distance = DistanceVector.Length(delta);
                if (distance < .35) return;
                var step = FlightMath.Scale(delta, Math.Min(1, a.Speed * 120 / distance));
                await Flight(pilot, Guidance.Add(Location(pilot), step), a.Speed, ct, cruise: true);
            }
            throw new InvalidOperationException("Site approach leg budget exhausted.");
        }
        await WithLane(a, site.Position, async () =>
        {
            if (api.GetConnectorPair(Locate(a.Port)) != null || api.GetGrid(grid)?.Physics is not { Speed: < .1 })
                throw new InvalidOperationException("Ship moved while awaiting clearance.");
            if (via is { } lift) await Approach(lift);
            if (site.Distance > 24) await Approach(Above(16));
            await Approach(Above(8));
            if (!(await api.ScanOreAsync(Location(drill), 18, ct)).Any(s => s.Item == a.Ore && s.Map == site.Map))
                throw new InvalidOperationException("Local survey could not verify the asteroid.");
            api.RecordSite(a.Ore, site.Position, DepositState.Available);
        }, ct, via);
    }
}
