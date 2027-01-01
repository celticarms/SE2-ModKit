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
    internal async Task Prospect(long drill, double radius, CancellationToken ct)
    {
        Target(drill);
        LiveStation.PublishSurvey([]);
        var ship = api.GetGrid(grid) ?? throw new InvalidOperationException("Missing ship.");
        var sites = await api.ProspectAsync(Location(drill), ship.Up, radius, ct);
        Target(drill);
        LiveStation.PublishSurvey(sites);
        api.Log($"Prospect {drill}: " + string.Join(", ", sites.Select(s => $"{s.Name} {s.Distance:F1} m")));
    }

}
