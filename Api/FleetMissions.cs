namespace SE2ML;

public sealed record MiningMission(FreightAddress Drill, double Range, double Radius, decimal Kilograms,
    int Seconds, int Remaining, int Priority, WorldPoint? Site = null);
public sealed record MiningSite(Guid Ore, WorldPoint Position, DepositState State, DateTimeOffset Observed, int Passes);
public sealed record RepairSupply(FreightAddress Spares, FreightAddress Source);

public sealed partial class ModContext
{
    private const string SiteKey = "MiningSites.v1";
    public MiningSite[] MiningSites
    {
        get { lock (JobGate) return Settings.Read(SiteKey, Array.Empty<MiningSite>()); }
    }

    internal void RecordSite(Guid ore, WorldPoint point, DepositState state, bool mined = false)
    {
        if (state == DepositState.Outside) return;
        lock (JobGate)
        {
            var sites = MiningSites;
            var previous = sites.FirstOrDefault(s => s.Ore == ore && Near(s.Position, point, 24));
            var next = new MiningSite(ore, point, state, DateTimeOffset.UtcNow, (previous?.Passes ?? 0) + (mined ? 1 : 0));
            Settings.Write(SiteKey, sites.Where(s => s != previous).Prepend(next).Take(256).ToArray());
        }
    }

    private static bool Near(WorldPoint a, WorldPoint b, double radius) =>
        DistanceVector.Length(DistanceVector.Sub(a, b)) <= radius;

    // Choose and persist under the same lock so two panels cannot win one patch.
    internal WorldPoint? ClaimSite(MiningShuttle shuttle, IEnumerable<WorldPoint> candidates)
    {
        lock (JobGate)
        {
            var fleet = MiningShuttles;
            var current = fleet.Single(s => s.Terminal == shuttle.Terminal);
            if (current.Mission is not { } mission || mission != shuttle.Mission)
                throw new InvalidOperationException("Mission changed.");
            foreach (var p in candidates)
            {
                if (fleet.Any(s => s.Terminal != current.Terminal && s.Mission?.Site is { } other &&
                    Near(p, other, mission.Radius + s.Mission.Radius + 12))) continue;
                SaveShuttle(current with { Mission = mission with { Site = p } });
                return p;
            }
            return null;
        }
    }
}

internal sealed partial class ScriptWorld
{
    private sealed class SitesBusyException() : InvalidOperationException("No unclaimed matching site in range.");

    private async Task FleetShift(long drill, double range, double radius, decimal kg, int seconds, int cycles, CancellationToken ct)
    {
        var a = Assignment();
        if (api.ReadDispatch(a.Terminal).Paused) return;
        try
        {
            if (a.Mission == null) await StartShift(drill, range, radius, kg, seconds, cycles, ct);
            else
            {
                var saved = a.Mission;
                if (saved.Drill != Address(drill) || saved.Range != range || saved.Radius != radius ||
                    saved.Kilograms != kg || saved.Seconds != seconds)
                    throw new InvalidOperationException("Resume or reset the saved mission before changing the fleet plan.");
                await ResumeShift(ct);
            }
        }
        catch (SitesBusyException)
        {
            api.Log($"Fleet standby {a.Terminal.Grid}. No free site. Retry on the next scheduled run.");
        }
    }

    private async Task StartShift(long drill, double range, double radius, decimal kg, int seconds, int cycles, CancellationToken ct, bool queue = false)
    {
        Target(drill);
        var a = Assignment();
        if (a.Mission != null) throw new InvalidOperationException("Use ResumeShift or reset the existing mission.");
        if (a.Status != "Ready" || !(range is > 0 and <= 10000) || !(radius is >= 12 and <= 24) ||
            kg is <= 0 or > 1000000 || api.GetDevice(drill)?.Kind != DeviceKind.Drill)
            throw new InvalidOperationException("Check the drill, shift limits and shuttle status.");
        if (api.ReadDispatch(a.Terminal).Paused) return;
        if (queue && a.Duty?.Drill != Address(drill)) throw new InvalidOperationException("Enroll this drill with FleetDuty first.");
        api.SaveShuttle(a with { Mission = new(Address(drill),range,radius,kg,seconds,cycles,priority) });
        if (!queue) await ResumeShift(ct);
    }

    private async Task ResumeShift(CancellationToken ct)
    {
        var a = Assignment();
        var m = a.Mission ?? throw new InvalidOperationException("No interrupted shift.");
        if (m.Remaining is < 1 or > 128 || m.Seconds is < 1 or > 120 || m.Priority is < 0 or > 100)
            throw new InvalidOperationException("Invalid mission checkpoint.");
        if (a.Status == "Review") throw new InvalidOperationException("Inspect inventories before ShuttleResolve.");
        var drill = Locate(m.Drill);
        Target(drill);
        priority = m.Priority;
        await ShuttleRoute(drill,m.Radius,m.Kilograms,m.Seconds,m.Remaining,ct,m.Range);
    }

    private void SetRepairSupply(long spares, long source)
    {
        Target(spares); Target(source);
        if (source == spares || api.GetInventory(new(source,0)) == null || api.GetInventory(new(spares,0)) == null)
            throw new InvalidOperationException("Choose two different onboard inventories.");
        api.SaveShuttle(Assignment() with { Supply = new(Address(spares), Address(source)) });
    }

    private async Task Restock(RepairSupply supply, ConstructionStep quote, CancellationToken ct)
    {
        InventoryKey from = new(Locate(supply.Source),0), to = new(Locate(supply.Spares),0);
        foreach (var cost in quote.Components)
        {
            Target(from.BlockId); Target(to.BlockId);
            var stock = await api.ReadGridLogisticsAsync(grid,ct);
            decimal shortage = cost.Quantity - stock.Bins[to].Items.GetValueOrDefault(cost.Item);
            if (shortage <= 0) continue;
            if (stock.Bins[from].Items.GetValueOrDefault(cost.Item) < shortage)
                throw new InvalidOperationException($"Repair supply short of {cost.Item}. Need {shortage} in source.");
            var result = await stock.TransferCoreAsync(from,to,cost.Item,shortage,true,false,ct);
            api.Log($"Repair supply moved {result.Moved}/{shortage} of {cost.Item}.");
            if (result.Moved != shortage) throw new InvalidOperationException("Check repair conveyor path and free space.");
        }
    }
}
