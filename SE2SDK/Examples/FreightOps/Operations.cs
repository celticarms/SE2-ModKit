using SE2ML;
using System.Collections.Concurrent;
namespace FreightOps;

public sealed record FleetJob(string Name, FreightAddress Peer, FreightAddress Destination, int Index, Guid Item,
    decimal Amount, int Priority, FreightAddress? Terminal = null, FreightPlan? Mission = null)
{
    internal static FleetJob? Select(IEnumerable<FleetJob> jobs, string ship, Func<Guid, decimal> stock, Func<FleetJob, bool> available)
        => jobs.Where(j => j.Mission == null && j.Peer.Grid != ship && stock(j.Item) >= j.Amount)
            .OrderByDescending(j => j.Priority).FirstOrDefault(available);

    public string Status => Mission switch
    {
        null => "Open",
        { CheckTransfer: true } => "Review",
        { Next: 1 } => "Delivered",
        _ => "Assigned"
    };
}

internal sealed partial class State
{
    internal static readonly object JobGate = new();
    public FleetJob[] FleetJobs
    {
        get { lock (JobGate) return owner.Settings.Read("FleetJobs.v1", Array.Empty<FleetJob>()); }
    }
    internal void SaveJobs(FleetJob[] jobs) => owner.Settings.Write("FleetJobs.v1", jobs);
}

internal sealed partial class Actions
{
    private void PostJob(string name, long peer, long destination, int index, Guid item, decimal amount, int rank)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || amount is <= 0 or > 1000000 ||
           api.GetConnection(peer) is not { Kind: ConnectionKind.Connector } dock ||
           api.GetBlock(destination)?.GridId != dock.GridId || api.GetInventory(new(destination, index)) == null ||
           api.GetGridOwnership(dock.GridId) is not { CanBuild: true } owner || owner.OwnerId != api.Session?.LocalPlayerId)
            throw new InvalidOperationException("Use a job name, positive cargo quantity and owned receiving dock.");
        var job = new FleetJob(name, Address(peer), Address(destination), index, item, amount, rank);
        lock (State.JobGate)
        {
            var jobs = state.FleetJobs;
            if (jobs.Any(j => j.Name == name)) throw new InvalidOperationException("Job already posted.");
            if (jobs.Length >= 128) jobs = jobs.Where(j => j.Status != "Delivered").ToArray();
            if (jobs.Length >= 128) throw new InvalidOperationException("Job board full.");
            state.SaveJobs([.. jobs, job]);
        }
    }

    private void EditJob(string name, int? priority)
    {
        Check();
        lock (State.JobGate)
        {
            var jobs = state.FleetJobs;
            var job = jobs.SingleOrDefault(j => j.Name == name && j.Mission == null)
                ?? throw new InvalidOperationException("Only open orders can be changed.");
            state.SaveJobs(priority is int rank ? jobs.Select(j => j==job ? j with { Priority=rank } : j).ToArray()
                : jobs.Where(j => j!=job).ToArray());
        }
    }

    private void ResolveJob(string name, bool delivered)
    {
        Check();
        var terminal = Address(host.BlockId);
        lock (State.JobGate)
        {
            var jobs = state.FleetJobs;
            var job = jobs.SingleOrDefault(j => j.Name == name && j.Terminal == terminal && j.Status is "Review" or "Assigned")
                ?? throw new InvalidOperationException("Choose an unfinished job assigned to this panel.");
            if (delivered && job.Status != "Review") throw new InvalidOperationException("No transfer to confirm.");
            state.SaveJobs(jobs.Select(j => j != job ? j : delivered ?
                j with { Mission = j.Mission! with { Next = 1, CheckTransfer = false } } : j with { Terminal = null, Mission = null }).ToArray());
        }
    }

    private async Task Dispatch(long cockpit, long port, InventoryKey from, double speed, bool resume, CancellationToken ct)
    {
        var terminal = Address(host.BlockId);
        FleetJob job;
        lock (State.JobGate)
        {
            var jobs = state.FleetJobs;
            var active = jobs.SingleOrDefault(j => j.Terminal == terminal && j.Status is "Assigned" or "Review");
            if (resume) job = active ?? throw new InvalidOperationException("No unfinished job on this terminal.");
            else
            {
                Target(cockpit); Target(port); Target(from.BlockId);
                if (active != null || jobs.Any(j => j.Terminal?.Grid == terminal.Grid && j.Status is "Assigned" or "Review"))
                    throw new InvalidOperationException("Ship already assigned. Resume on its original terminal.");
                if (api.GetShipController(cockpit) == null || api.GetConnection(port) is not { Kind: ConnectionKind.Connector, Attached: false } ||
                   api.GetInventory(from) is not { } cargo || !(speed is > 0 and <= 5))
                    throw new InvalidOperationException("Check cockpit, undocked port, inventory and speed.");
                bool Available(FleetJob order)
                {
                    try
                    {
                        long peer = Locate(order.Peer);
                        return api.GetConnection(peer) is { Attached: false, Kind: ConnectionKind.Connector } dock &&
                            api.GetGridOwnership(dock.GridId) is { CanBuild: true } owner &&
                            owner.OwnerId == api.Session?.LocalPlayerId && owner.OwnerId == owner.ViewerId &&
                            (api.GetDockReservation(peer) is not { } lease || lease.Port == port) &&
                            api.DockGuidance(port, peer) is { Range: <= 5000 } &&
                            api.GetInventory(new(Locate(order.Destination), order.Index)) != null;
                    }
                    catch (InvalidOperationException) { return false; } // A saved grid can be unloaded or renamed.
                }
                var stock = cargo.Items.GroupBy(i => i.Definition).ToDictionary(g => g.Key, g => g.Sum(i => i.Amount));
                var candidate = FleetJob.Select(jobs, terminal.Grid, item => stock.GetValueOrDefault(item), Available)
                    ?? throw new InvalidOperationException("No eligible freight job.");
                var stop = new FreightStop(Address(port), candidate.Peer, Address(from.BlockId), from.Index, candidate.Destination,
                    candidate.Index, candidate.Item, candidate.Amount);
                job = candidate with
                {
                    Terminal = terminal,
                    Mission = new FreightPlan([stop])
                    {
                        Pilot = Address(cockpit),
                        CruiseSpeed = speed,
                        Priority = candidate.Priority
                    }
                };
                state.SaveJobs(jobs.Select(j => j == candidate ? job : j).ToArray());
            }
        }
        var mission = job.Mission!.Validate();
        if (mission.CheckTransfer) throw new InvalidOperationException("Inspect both inventories before JobResolve.");
        priority = job.Priority;
        await FreightRun(Locate(mission.Pilot!), mission.CruiseSpeed, ct, mission, progress =>
        {
            lock (State.JobGate)
            {
                var current = state.FleetJobs;
                if (!current.Any(j => j.Name == job.Name && j.Terminal == terminal && j.Status is "Assigned" or "Review"))
                    throw new InvalidOperationException("Job assignment changed.");
                state.SaveJobs(current.Select(j => j.Name == job.Name ? j with { Mission = progress } : j).ToArray());
            }
        });
    }

    private async Task Unload(long cockpit, long port, InventoryKey from, InventoryKey to, CancellationToken ct)
    {
        Target(cockpit); Target(port); Target(from.BlockId);
        var pair = api.GetConnectorPair(port) ?? throw new InvalidOperationException("Dock first.");
        var cargo = api.GetInventory(from) ?? throw new InvalidOperationException("No cargo inventory.");
        var groups = cargo.Items.GroupBy(i => i.Definition).ToArray();
        if (groups.Length > 64) throw new InvalidOperationException("Limit unloading to 64 item types.");
        foreach (var group in groups)
        {
            ct.ThrowIfCancellationRequested();
            if (api.GetConnectorPair(port) != pair) throw new InvalidOperationException("Dock changed.");
            await Deliver(cockpit, port, pair.RemoteBlock, from, to, group.Key, group.Sum(i => i.Amount), ct, dockedOnly: true);
        }
    }
}
