using System.Collections.Concurrent;

namespace SE2ML;

public sealed record ShuttleControl(bool Paused = false, int? Priority = null);

public sealed partial class ModContext
{
    private readonly ConcurrentDictionary<FreightAddress, ShuttleControl> controls = new();
    public ShuttleControl ReadDispatch(FreightAddress panel) => controls.GetValueOrDefault(panel) ?? new();
    public void SetDispatch(FreightAddress panel, ShuttleControl control)
    {
        if (control.Priority is < 0 or > 100 || !MiningShuttles.Any(s => s.Terminal == panel))
            throw new ArgumentException("Choose a registered panel and priority 0–100.");
        lock (JobGate)
        {
            if (MiningShuttles.Any(s => s.Terminal == panel && s.Duty != null))
            {
                var holds = Settings.Read("FleetHolds.v1",Array.Empty<FreightAddress>()).ToHashSet();
                if (control.Paused) holds.Add(panel); else holds.Remove(panel);
                Settings.Write("FleetHolds.v1",holds.ToArray());
            }
            controls[panel] = control;
        }
    }
}

internal sealed partial class ScriptWorld
{
    private sealed class RequestTicket(long dock, int rank, TransitLane[] lanes)
    {
        internal readonly int Rank = rank;
        internal readonly long Dock = dock;
        internal readonly TransitLane[] Lanes = lanes;
        internal bool Conflicts(RequestTicket other) => (Dock != 0 && Dock == other.Dock) ||
            Lanes.Any(lane => other.Lanes.Any(lane.Conflicts));
    }
    private static readonly List<RequestTicket> waiting = [];
    private static readonly HashSet<RequestTicket> inTransit = [];

    private async Task AutoRepair(long spares, int limit, CancellationToken ct)
    {
        Target(spares);
        InventoryKey stock = new(spares, 0);
        if (api.GetInventory(stock) == null) throw new InvalidOperationException("Onboard spares required.");
        var candidates = api.GetBlocks().Where(b => b.GridId == grid && b.Id != spares)
            .Select(b => (b.Id, State: api.GetBlockCondition(b.Id)))
            .Where(b => b.State is { BuildProgress: < 1 } or { HealthIntegrity: < 1 })
            .OrderBy(b => b.State!.Value.BuildProgress).ThenBy(b => b.Id).Take(limit);
        foreach (var b in candidates)
        {
            ct.ThrowIfCancellationRequested();
            Target(spares);
            var block = Target(b.Id);
            var step = await block.WeldAsync(stock, 1, true, ct);
            if (step.Status == "MissingComponents" && api.MiningShuttles.FirstOrDefault(s =>
                s.Terminal == Address(host.BlockId))?.Supply is { } supply && Locate(supply.Spares) == spares)
            {
                await Restock(supply, step, ct);
                step = await block.WeldAsync(stock, 1, true, ct);
            }
            if (step.Status == "Ready") step = await block.WeldAsync(stock, 1, false, ct);
            api.Log($"AutoRepair {b.Id}: {step.Status} {step.After:P1}");
            if (step.Status is not ("Limit" or "Welded") || step.After < .9999f)
                throw new InvalidOperationException($"Repair stopped at {b.Id}: {step.Status}.");
        }
    }

    private Task ShuttleCycle(CancellationToken ct)
    {
        var a = Assignment();
        return WithLane(a, null, async () =>
        {
            if (!a.Serviced) await RunShuttle(ct);
            await ReturnShuttle(ct);
        }, ct);
    }

    private async Task WithLane(MiningShuttle a, WorldPoint? site, Func<Task> fly, CancellationToken ct, WorldPoint? via = null)
    {
        var port = Locate(a.Port);
        var dock = Locate(a.Dock);
        var control = api.ReadDispatch(a.Terminal);
        if (control.Paused && a.Status == "Ready") throw new InvalidOperationException("Dispatch paused.");
        priority = control.Priority ?? priority;
        var ship = api.GetGrid(grid) ?? throw new InvalidOperationException("Missing shuttle.");
        var extent = DistanceVector.Length(ship.Bounds.SizeMetres) + 1;
        var start = a.Origin ?? Location(Locate(a.Pilot));
        var end = site ?? Location(dock);
        var ticket = new RequestTicket(site.HasValue ? 0 : dock, priority, via is { } turn
            ? [new(start, turn, extent), new(turn, end, extent)]
            : [new(start, end, extent)]);
        var acquired = false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        lock (waiting) waiting.Add(ticket);
        try
        {
            do
            {
                await Task.Delay(200, timeout.Token);
                Target(port);
                if (api.ReadDispatch(a.Terminal).Paused && a.Status == "Ready")
                    throw new InvalidOperationException("Dispatch paused.");
                bool resident = site == null && api.GetConnectorPair(port)?.RemoteBlock == dock;
                if (site == null && !resident && api.GetConnection(dock) is not { Attached: false }) continue;
                lock (waiting)
                {
                    if (!inTransit.Any(ticket.Conflicts) && (resident || a.Returning ||
                        waiting.Where(ticket.Conflicts).OrderByDescending(t => t.Rank).First() == ticket))
                    {
                        waiting.Remove(ticket);
                        acquired = inTransit.Add(ticket);
                    }
                }
            } while (!acquired);
            var current = Assignment();
            if (current.Dock != a.Dock || current.Port != a.Port || current.Status != a.Status)
                throw new InvalidOperationException("Assignment changed.");
            ct.ThrowIfCancellationRequested();
            await fly();
        }
        finally
        {
            lock (waiting)
            {
                waiting.Remove(ticket);
                if (acquired) inTransit.Remove(ticket);
            }
        }
    }

    private async Task ShuttleRoute(long drill, double radius, decimal kg, int seconds, int cycles, CancellationToken ct, double? search = null)
    {
        for (int i = 0; i < cycles; i++)
        {
            var a = Assignment();
            if (search == null && a.Mission != null) throw new InvalidOperationException("Use ResumeShift for the saved mission.");
            if (a.Status == "Ready")
            {
                if (api.ReadDispatch(a.Terminal).Paused) return;
                if ((a.Supply?.Spares ?? a.Care?.Spares) is { } spares) await AutoRepair(Locate(spares), 16, ct);
                // A cancelled drill pass can leave ore in its input before cargo staging.
                if (a.Mission != null && DrillBin(drill).Items.Any(item => item.Definition == a.Ore && item.Amount > 0))
                    await MineForShuttle(drill, radius, kg, seconds, ct, stageOnly: true);
                var hold = api.GetInventory(new(Locate(a.Hold), 0)) ?? throw new InvalidOperationException("Missing hold.");
                if (!hold.Items.Any(item => item.Definition == a.Ore && item.Amount > 0))
                {
                    if (search is double range) await ShiftMine(drill, range, radius, kg, seconds, ct);
                    else await MineForShuttle(drill, radius, kg, seconds, ct);
                }
            }
            await ShuttleCycle(ct);
            api.Log($"Shuttle route {a.Terminal.Grid} completed {i+1}/{cycles}.");
        }
    }
}
