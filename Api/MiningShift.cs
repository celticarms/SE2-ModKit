namespace SE2ML;

public enum DepositState { Outside, Available, Depleted }

public sealed partial class ModContext
{
    /// <summary>Check a local asteroid patch twice before reporting no remaining matching samples.</summary>
    public async Task<DepositState> CheckDepositAsync(WorldPoint point, Guid item, double radius, CancellationToken ct = default)
    {
        if (item == Guid.Empty || !(radius is >= 2 and <= 24)) throw new ArgumentException("Choose an ore and radius 2–24 m.");
        bool inside = true;
        for (int i = 0; i < 2; i++)
        {
            if (i > 0) await Task.Delay(300, ct);
            var maps = VoxelMaps.Where(m => m.PlanetId == null).Select(m => m.Id).ToHashSet();
            var samples = await ScanOreAsync(point, radius, ct);
            if (samples.Any(s => maps.Contains(s.Map) && s.Item == item)) return DepositState.Available;
            // A barren rock can contain no harvestable materials. Verify actual solid contact.
            var hit = false;
            foreach (WorldPoint axis in new WorldPoint[] { new(radius,0,0), new(0,radius,0), new(0,0,radius) })
            {
                var rays = await CastRayAsync(DistanceVector.Sub(point,axis), Guidance.Add(point,axis), ct);
                if (rays.Any(h => h.EntityId is long id && maps.Contains(id))) { hit = true; break; }
            }
            inside &= hit || samples.Any(s => maps.Contains(s.Map));
        }
        return inside ? DepositState.Depleted : DepositState.Outside;
    }
}

internal sealed partial class ScriptWorld
{
    private async Task ShiftMine(long drill, double range, double radius, decimal kg, int seconds, CancellationToken ct)
    {
        var a = Assignment();
        Target(drill);
        if (!(range is > 0 and <= 10000) || !(radius is >= 12 and <= 24) || kg is <= 0 or > 1000000)
            throw new ArgumentException("Choose range through 10 km, local radius 12–24 m and positive kg through 1 million.");
        var state = await api.CheckDepositAsync(Location(drill), a.Ore, radius, ct);
        api.Log($"Deposit {a.Terminal.Grid}: {state}.");
        var point = Location(drill);
        api.RecordSite(a.Ore, point, state);
        if (state != DepositState.Available || api.ClaimSite(a, [point]) == null)
        {
            if (api.ReadDispatch(a.Terminal).Paused) throw new InvalidOperationException("Dispatch paused.");
            await TravelSite(drill, range, ct, radius);
        }
        if (api.ReadDispatch(a.Terminal).Paused) throw new InvalidOperationException("Dispatch paused.");
        var patch = Location(drill);
        await MineForShuttle(drill, radius, kg, seconds, ct);
        api.RecordSite(a.Ore, patch, DepositState.Available, true);
    }
}
