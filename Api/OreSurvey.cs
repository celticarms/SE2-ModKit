using System.Collections.Immutable;

namespace SE2ML;

public sealed record OreSample(long Map, WorldPoint Position, Guid Item, string Name, string Material, double Distance, int Cells);

public sealed partial class ModContext
{
    /// <summary>Nearest solid sample per harvestable yield in a local sphere. Cell counts are not a resource estimate.</summary>
    public async Task<ImmutableArray<OreSample>> ScanOreAsync(WorldPoint origin, double radius, CancellationToken token = default)
        => await ScanSitesAsync(origin, radius, null, token);

    internal async Task<ImmutableArray<OreSample>> ScanSitesAsync(WorldPoint origin, double radius, GridInfo? ship, CancellationToken token)
    {
        if (!double.IsFinite(DistanceVector.Length(origin)) || !(radius is > 0 and <= 24))
            throw new ArgumentException("Choose a finite point and a search radius through 24 m.");
        var names = RecipeCatalog.Items.Values.GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First().DisplayName);
        var materials = VoxelMaterials.Where(m => m.Harvestable).GroupBy(m => m.Index).ToDictionary(g => g.Key, g => g.First());
        var nearest = new Dictionary<(Guid, long, int, int), OreSample>();
        var counts = new Dictionary<Guid, int>();
        long cells = 0;
        foreach (var map in VoxelMaps)
        {
            token.ThrowIfCancellationRequested();
            if (!(map.VoxelSize > 0)) continue;
            var pos = map.ToStorage(origin);
            int lod = 0;
            while (lod < 15 && radius / (map.VoxelSize * (1 << lod)) > 30) lod++;
            int stride = 1 << lod;
            int r = (int)Math.Ceiling(radius / (map.VoxelSize * stride)) + 1;
            pos = FlightMath.Scale(pos, 1d / stride);
            if (pos.X < -r || pos.Y < -r || pos.Z < -r ||
               pos.X >= map.Size.X / (double)stride + r || pos.Y >= map.Size.Y / (double)stride + r || pos.Z >= map.Size.Z / (double)stride + r) continue;
            GridCell c = new((int)Math.Floor(pos.X), (int)Math.Floor(pos.Y), (int)Math.Floor(pos.Z));
            GridCell lo = new(Math.Max(0, c.X - r), Math.Max(0, c.Y - r), Math.Max(0, c.Z - r));
            GridCell hi = new(Math.Min((map.Size.X - 1) >> lod, c.X + r), Math.Min((map.Size.Y - 1) >> lod, c.Y + r), Math.Min((map.Size.Z - 1) >> lod, c.Z + r));
            if (lo.X > hi.X || lo.Y > hi.Y || lo.Z > hi.Z) continue;
            cells += (long)(hi.X - lo.X + 1) * (hi.Y - lo.Y + 1) * (hi.Z - lo.Z + 1);
            if (cells > 524288) throw new ArgumentException("Reduce scan radius for this voxel resolution.");
            for (int z = lo.Z; z <= hi.Z; z += 48)
                for (int y = lo.Y; y <= hi.Y; y += 48)
                    for (int x = lo.X; x <= hi.X; x += 48)
                    {
                        GridCell top = new(Math.Min(hi.X, x + 47), Math.Min(hi.Y, y + 47), Math.Min(hi.Z, z + 47));
                        var region = await ReadVoxelsAsync(map.Id, new(x, y, z), top, lod, token);
                        for (int k = z; k <= top.Z; k++)
                        {
                            token.ThrowIfCancellationRequested();
                            for (int j = y; j <= top.Y; j++)
                                for (int i = x; i <= top.X; i++)
                                {
                                    var v = region[i, j, k];
                                    if (v.Content < 128 || !materials.TryGetValue(v.Material, out var m) || m.YieldItem is not Guid item) continue;
                                    var p = map.ToWorld(i * stride, j * stride, k * stride);
                                    double distance = DistanceVector.Length(DistanceVector.Sub(p, origin));
                                    if (distance > radius) continue;
                                    counts[item] = counts.GetValueOrDefault(item) + 1;
                                    var delta = DistanceVector.Sub(p, origin);
                                    int Tile(WorldPoint axis) => (int)Math.Round(DistanceVector.Dot(delta, axis) / 3);
                                    var key = ship == null ? (item, 0L, 0, 0) : (item, map.Id, Tile(ship.Right), Tile(ship.Backward));
                                    if (!nearest.TryGetValue(key, out var old) || distance < old.Distance)
                                        nearest[key] = new(map.Id, p, item, names.GetValueOrDefault(item) ?? m.Name, m.Subtype, distance, 0);
                                }
                        }
                    }
        }
        return nearest.Values.OrderBy(s => s.Distance).Select(s => s with { Cells = counts[s.Item] }).ToImmutableArray();
    }
}

public sealed partial class ScriptStation
{
    private ImmutableArray<OreSample> survey = [];
    public ImmutableArray<OreSample> Survey { get { lock (gate) return survey; } }
    internal void PublishSurvey(ImmutableArray<OreSample> samples) { lock (gate) survey = samples; }
}

internal sealed partial class ScriptWorld
{
    private async Task Survey(long block, double range, CancellationToken ct)
    {
        Target(block);
        LiveStation.PublishSurvey([]);
        var samples = await api.ScanOreAsync(Location(block), range, ct);
        LiveStation.PublishSurvey(samples);
        api.Log($"Survey {block}: " + string.Join(", ", samples.Take(12).Select(s => $"{s.Name} {s.Distance:F2} m")));
    }
}
