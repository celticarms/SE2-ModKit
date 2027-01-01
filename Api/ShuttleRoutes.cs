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
        controls[panel] = control;
    }
}

internal sealed partial class ScriptWorld
{
    private sealed record RequestTicket(long Dock, int Rank);
    private static readonly List<RequestTicket> waiting = [];
    private static readonly HashSet<long> busyDocks = [];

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
            if (step.Status == "Ready") step = await block.WeldAsync(stock, 1, false, ct);
            api.Log($"AutoRepair {b.Id}: {step.Status} {step.After:P1}");
            if (step.Status is not ("Limit" or "Welded") || step.After < .9999f)
                throw new InvalidOperationException($"Repair stopped at {b.Id}: {step.Status}.");
        }
    }

    private async Task ShuttleCycle(CancellationToken ct)
    {
        var a = Assignment();
        var port = Locate(a.Port);
        var dock = Locate(a.Dock);
        var control = api.ReadDispatch(a.Terminal);
        if (control.Paused && a.Status == "Ready") throw new InvalidOperationException("Dispatch paused.");
        priority = control.Priority ?? priority;
        var ticket = new RequestTicket(dock, priority);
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
                bool resident = api.GetConnectorPair(port)?.RemoteBlock == dock;
                if (!resident && api.GetConnection(dock) is not { Attached: false }) continue;
                lock (waiting)
                {
                    if (resident || ReferenceEquals(waiting.Where(t => t.Dock == dock).OrderByDescending(t => t.Rank).First(), ticket))
                        acquired = busyDocks.Add(dock);
                }
            } while (!acquired);
            var current = Assignment();
            if (current.Dock != a.Dock || current.Port != a.Port || current.Status != a.Status)
                throw new InvalidOperationException("Assignment changed.");
            if (!a.Serviced) await RunShuttle(ct);
            await ReturnShuttle(ct);
        }
        finally
        {
            lock (waiting)
            {
                waiting.RemoveAll(t => ReferenceEquals(t, ticket));
                if (acquired) busyDocks.Remove(dock);
            }
        }
    }

    private async Task ShuttleRoute(long drill, double radius, decimal kg, int seconds, int cycles, CancellationToken ct)
    {
        for (int i = 0; i < cycles; i++)
        {
            var a = Assignment();
            if (a.Status == "Ready")
            {
                if (api.ReadDispatch(a.Terminal).Paused) return;
                if (a.Care != null) await AutoRepair(Locate(a.Care.Spares), 16, ct);
                var hold = api.GetInventory(new(Locate(a.Hold), 0)) ?? throw new InvalidOperationException("Missing hold.");
                if (!hold.Items.Any(item => item.Definition == a.Ore && item.Amount > 0))
                    await MineForShuttle(drill, radius, kg, seconds, ct);
            }
            await ShuttleCycle(ct);
            api.Log($"Shuttle route {a.Terminal.Grid} completed {i+1}/{cycles}.");
        }
    }
}
