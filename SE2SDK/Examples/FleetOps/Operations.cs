using SE2ML;
using System.Collections.Concurrent;
namespace FleetOps;

public sealed record ShuttleCare(FreightAddress Tank, FreightAddress Supply, double Percent, FreightAddress Part, FreightAddress Spares);
public sealed record MiningShuttle(FreightAddress Terminal, FreightAddress Pilot, FreightAddress Port, FreightAddress Hold,
    FreightAddress Dock, FreightAddress Refinery, Guid Ore, double Speed, ShuttleCare? Care = null, FreightPlan? Trip = null, bool Serviced = false, WorldPoint? Origin = null, bool Returning = false)
{
    public FleetDuty? Duty { get; init; }
    public FleetStock? Stock { get; init; }
    public MiningMission? Mission { get; init; }
    public RepairSupply? Supply { get; init; }
    public string Status => Returning ? "Returning" : Trip switch
    {
        null => "Ready",
        { CheckTransfer: true } => "Review",
        { Next: 0 } => "Outbound",
        _ => Serviced ? "Complete" : "Service"
    };
}

internal sealed partial class State
{
    private const string ShuttleKey = "MiningShuttles.v1";
    public MiningShuttle[] MiningShuttles
    {
        get { lock (JobGate) return owner.Settings.Read(ShuttleKey, Array.Empty<MiningShuttle>()); }
    }

    internal void SaveShuttle(MiningShuttle next)
    {
        lock (JobGate)
        {
            var fleet = MiningShuttles.Where(x => x.Terminal != next.Terminal).ToArray();
            if (fleet.Length >= 128 || fleet.Any(x => x.Terminal.Grid == next.Terminal.Grid))
                throw new InvalidOperationException("One panel per shuttle, up to 128 shuttles.");
            owner.Settings.Write(ShuttleKey, fleet.Append(next).ToArray());
        }
    }
}

internal sealed partial class Actions
{
    private MiningShuttle Assignment()
    {
        Check();
        var terminal = Address(host.BlockId);
        return state.MiningShuttles.SingleOrDefault(a => a.Terminal == terminal)
            ?? throw new InvalidOperationException("Configure this panel with ShuttleAssign first.");
    }

    private void AssignShuttle(long pilot, long port, long hold, long peer, long refinery, Guid ore, double speed)
    {
        Target(pilot); Target(port); Target(hold);
        var terminal = Address(host.BlockId);
        if (state.MiningShuttles.Any(a => a.Terminal == terminal && (a.Mission != null || a.Status is not ("Ready" or "Complete"))))
            throw new InvalidOperationException("Finish the current trip before changing assignment.");
        if (!(speed is > 0 and <= 5) || api.GetShipController(pilot) == null ||
           api.GetConnection(port)?.Kind != ConnectionKind.Connector || api.GetInventory(new(hold, 0)) == null ||
           api.GetConnection(peer) is not { Kind: ConnectionKind.Connector } dock || dock.GridId == grid ||
           api.GetBlock(refinery)?.GridId != dock.GridId || api.GetDevice(refinery)?.Kind != DeviceKind.Refinery ||
           api.GetMachineRecipes(refinery)?.InputIndex == null ||
           api.GetGridOwnership(dock.GridId) is not { CanBuild: true } owner || owner.OwnerId != api.Session?.LocalPlayerId || owner.ViewerId != owner.OwnerId)
            throw new InvalidOperationException("Check ship controls, hold, owned remote dock, refinery and cruise speed.");
        state.SaveShuttle(new(terminal, Address(pilot), Address(port), Address(hold), Address(peer), Address(refinery), ore, speed));
    }

    private void SetCare(long tank, long supply, double percent, long part, long spares)
    {
        var shuttle = Assignment();
        Target(tank); Target(part); Target(spares);
        if (!(percent is > 0 and <= 100) || api.ReadTankLevel(tank) is not { } local ||
            api.ReadTankLevel(supply)?.Resource != local.Resource || api.GetBlock(supply)?.GridId != api.GetBlock(Locate(shuttle.Dock))?.GridId ||
            part == spares || api.GetInventory(new(spares, 0)) == null)
            throw new InvalidOperationException("Choose matching ship and station tanks, a service block and separate onboard parts inventory.");
        state.SaveShuttle(shuttle with { Care = new(Address(tank), Address(supply), percent, Address(part), Address(spares)) });
    }

    private async Task MineForShuttle(long drill, double radius, decimal kg, int seconds, CancellationToken ct, bool stageOnly = false)
    {
        var a = Assignment();
        if (a.Status != "Ready") throw new InvalidOperationException("Finish the previous shuttle trip first.");
        long hold = Locate(a.Hold);
        Target(hold);
        InventoryKey cargo = new(hold, 0);
        var source = DrillBin(drill).Key;
        if (source != cargo && await api.FindConveyorPathAsync(grid, source, cargo, ct) == null)
            throw new InvalidOperationException("Connect the drill to the assigned hold.");
        decimal Count(InventoryKey key) => (api.GetInventory(key) ?? throw new InvalidOperationException("Inventory unavailable."))
            .Items.Where(i => i.Definition == a.Ore).Sum(i => i.Amount);
        decimal Mass() => (Count(source) + (source == cargo ? 0 : Count(cargo))) * api.RecipeCatalog.Items[a.Ore].MassPerUnit;
        if (!stageOnly) await Excavate(Locate(a.Pilot), drill, a.Ore.ToString(), radius, kg, seconds, ct, Mass);
        if (source == cargo) return;
        decimal remaining = Count(source);
        if (remaining > 0)
        {
            Target(hold); Target(drill);
            var stock = await api.ReadGridLogisticsAsync(grid, ct);
            var result = await stock.TransferConnectedAsync(source, cargo, a.Ore, remaining, false, ct);
            if (result.Moved != remaining) throw new InvalidOperationException("Check the drill and hold before dispatch.");
        }
        await WaitUntil(() => Count(cargo) > 0 && Count(source) == 0, ct);
    }

    private async Task ReturnShuttle(CancellationToken ct)
    {
        var a = Assignment();
        if (!a.Serviced || a.Origin is not { } origin) throw new InvalidOperationException("Complete a trip from an undocked start first.");
        long pilot = Locate(a.Pilot), port = Locate(a.Port);
        Target(pilot); Target(port);
        if (api.GetGrid(grid) is not { Physics: { Speed: < .1 } } ship ||
           api.GetDevice(pilot) is not { Occupied: false, Controller: { Dampeners: true, CanControlShip: true } } ||
           ScriptVector.Length(ScriptVector.Sub(origin, Location(pilot))) > 5100)
            throw new InvalidOperationException("Check pilot, speed and distance to the launch point.");
        if (api.GetConnectorPair(port) is { } pair)
        {
            if (pair.RemoteBlock != Locate(a.Dock)) throw new InvalidOperationException("Unexpected dock.");
            a = a with { Returning = true };
            state.SaveShuttle(a);
            await Depart(pilot, port, pair, ship, ct);
        }
        else if (!a.Returning) throw new InvalidOperationException("Start return while still docked.");
        for (int i = 0; i < 64; i++)
        {
            Target(pilot);
            var here = Location(pilot);
            var delta = ScriptVector.Sub(origin, here);
            var distance = ScriptVector.Length(delta);
            if (distance < .3)
            {
                // Advance the shift and clear the delivered trip in one settings replacement.
                var next = a.Mission is { Remaining: > 1 } m ? m with { Remaining = m.Remaining - 1 } : null;
                state.SaveShuttle(a with { Trip = null, Origin = null, Serviced = false, Returning = false, Mission = next });
                return;
            }
            var step = ScriptVector.Scale(delta, Math.Min(1, a.Speed * 120 / distance));
            await Flight(pilot, ScriptVector.Add(here, step), a.Speed, ct, cruise: true);
        }
        throw new InvalidOperationException("Resume ShuttleReturn for the next leg.");
    }

    private async Task RunShuttle(CancellationToken ct)
    {
        var shuttle = Assignment();
        if (shuttle.Returning) throw new InvalidOperationException("Use ShuttleReturn to resume the return leg.");
        if (shuttle.Status == "Complete") throw new InvalidOperationException("Completed trip. Reset after departure.");
        if (shuttle.Status == "Review") throw new InvalidOperationException("Inspect both inventories before ShuttleResolve.");
        long pilot = Locate(shuttle.Pilot), port = Locate(shuttle.Port), hold = Locate(shuttle.Hold), peer = Locate(shuttle.Dock), machine = Locate(shuttle.Refinery);
        Target(pilot); Target(port); Target(hold);
        if (api.GetMachineRecipes(machine)?.InputIndex is not int input || api.GetDevice(machine)?.Kind != DeviceKind.Refinery)
            throw new InvalidOperationException("Refinery input unavailable.");
        var terminal = shuttle.Terminal;
        void Save(FreightPlan trip)
        {
            if (Address(host.BlockId) != terminal) throw new InvalidOperationException("Shuttle panel changed.");
            shuttle = shuttle with { Trip = trip };
            state.SaveShuttle(shuttle);
        }
        if (shuttle.Trip == null)
        {
            var amount = api.GetInventory(new(hold, 0))?.Items.Where(i => i.Definition == shuttle.Ore).Sum(i => i.Amount) ?? 0;
            if (amount <= 0) throw new InvalidOperationException("Load the selected ore into inventory zero.");
            if (api.GetConnectorPair(port) is {} current && current.RemoteBlock != peer)
                throw new InvalidOperationException("Undock before starting a trip to another station.");
            if (api.GetConnectorPair(port) == null) shuttle = shuttle with { Origin = Location(pilot) };
            Save(new FreightPlan([new(shuttle.Port, shuttle.Dock, shuttle.Hold, 0, shuttle.Refinery, input, shuttle.Ore, amount)])
            { Pilot = shuttle.Pilot, CruiseSpeed = shuttle.Speed, Priority = priority });
        }
        if (shuttle.Trip!.Next == 0)
        {
            priority = shuttle.Trip.Priority;
            await FreightRun(pilot, shuttle.Speed, ct, shuttle.Trip, Save);
        }
        if (shuttle.Duty != null && shuttle.Stock is { } stockPlan) await Share(shuttle,stockPlan,ct);
        if (shuttle.Care is { } care)
        {
            void Docked()
            {
                Target(port);
                if (api.GetConnectorPair(port)?.RemoteBlock != peer) throw new InvalidOperationException("Return to service dock.");
            }
            Docked();
            long tank = Locate(care.Tank);
            Target(tank);
            if (api.ReadTankLevel(tank) is not {} level) throw new InvalidOperationException("Shuttle tank unavailable.");
            if (level.Percent < care.Percent)
            {
                long supply = Locate(care.Supply);
                if (api.ReadTankLevel(supply) is not { Liters: > 0 })
                    throw new InvalidOperationException("Refill the station supply and resume ShuttleRun. Cargo already delivered.");
                await Service(port, tank, care.Percent, 90, ct, supply);
            }
            Docked();
            long part = Locate(care.Part), spares = Locate(care.Spares);
            Target(spares);
            var block = Target(part);
            var stock = new InventoryKey(spares, 0);
            var step = await block.WeldAsync(stock, 1, true, ct);
            if (step.Status == "MissingComponents" && shuttle.Supply is { } partsSupply && partsSupply.Spares == care.Spares)
            {
                Docked();
                await Restock(partsSupply, step, ct);
                step = await block.WeldAsync(stock, 1, true, ct);
            }
            if (step.Status == "Ready")
            {
                Docked();
                step = await block.WeldAsync(stock, 1, false, ct);
            }
            if (step.Status is not ("Welded" or "Limit") || step.After < .9999f)
                throw new InvalidOperationException($"Service stopped at {step.After:P0}: {step.Status}. Check parts and damage.");
            api.Log($"Shuttle {terminal.Grid} serviced {part}: {step.Status}.");
        }
        state.SaveShuttle(shuttle with { Serviced = true });
    }
}

public enum DepositState { Outside, Available, Depleted }

internal sealed partial class State
{
    /// <summary>Check a local asteroid patch twice before reporting no remaining matching samples.</summary>
    public async Task<DepositState> CheckDepositAsync(WorldPoint point, Guid item, double radius, CancellationToken ct = default)
    {
        if (item == Guid.Empty || !(radius is >= 2 and <= 24)) throw new ArgumentException("Choose an ore and radius 2–24 m.");
        bool inside = true;
        for (int i = 0; i < 2; i++)
        {
            if (i > 0) await Task.Delay(300, ct);
            var maps = owner.VoxelMaps.Where(m => m.PlanetId == null).Select(m => m.Id).ToHashSet();
            var samples = await owner.ScanOreAsync(point, radius, ct);
            if (samples.Any(s => maps.Contains(s.Map) && s.Item == item)) return DepositState.Available;
            // A barren rock can contain no harvestable materials. Verify actual solid contact.
            var hit = false;
            foreach (WorldPoint axis in new WorldPoint[] { new(radius,0,0), new(0,radius,0), new(0,0,radius) })
            {
                var rays = await owner.CastRayAsync(ScriptVector.Sub(point,axis), ScriptVector.Add(point,axis), ct);
                if (rays.Any(h => h.EntityId is long id && maps.Contains(id))) { hit = true; break; }
            }
            inside &= hit || samples.Any(s => maps.Contains(s.Map));
        }
        return inside ? DepositState.Depleted : DepositState.Outside;
    }
}

internal sealed partial class Actions
{
    private async Task ShiftMine(long drill, double range, double radius, decimal kg, int seconds, CancellationToken ct)
    {
        var a = Assignment();
        Target(drill);
        if (!(range is > 0 and <= 10000) || !(radius is >= 12 and <= 24) || kg is <= 0 or > 1000000)
            throw new ArgumentException("Choose range through 10 km, local radius 12–24 m and positive kg through 1 million.");
        var deposit = await state.CheckDepositAsync(Location(drill), a.Ore, radius, ct);
        api.Log($"Deposit {a.Terminal.Grid}: {deposit}.");
        var point = Location(drill);
        state.RecordSite(a.Ore, point, deposit);
        if (deposit != DepositState.Available || state.ClaimSite(a, [point]) == null)
        {
            if (state.ReadDispatch(a.Terminal).Paused) throw new InvalidOperationException("Dispatch paused.");
            await TravelSite(drill, range, ct, radius);
        }
        if (state.ReadDispatch(a.Terminal).Paused) throw new InvalidOperationException("Dispatch paused.");
        var patch = Location(drill);
        await MineForShuttle(drill, radius, kg, seconds, ct);
        state.RecordSite(a.Ore, patch, DepositState.Available, true);
    }
}

internal sealed partial class Actions
{
    private InventorySnapshot DrillBin(long drill)
    {
        Target(drill);
        if (api.GetDevice(drill)?.Kind != DeviceKind.Drill || api.GetInventory(new(drill, 0)) is not { } bin)
            throw new InvalidOperationException("Choose a drill with an inventory.");
        return bin;
    }

    private async Task MineCycles(long pilot, long drill, string? ore, double radius, decimal batch, int seconds,
        int passes, long receiver, long backup, CancellationToken ct, long buffer = 0)
    {
        if (batch is <= 0 or > 1000000 || !(radius is >= 2 and <= 24)) throw new ArgumentException("Check mining batch and radius.");
        Target(pilot);
        for (int pass = 0; pass < passes; pass++)
        {
            ct.ThrowIfCancellationRequested();
            var bin = DrillBin(drill);
            if (ore != null)
            {
                if (batch > bin.MassLimit) throw new InvalidOperationException("Batch exceeds drill capacity.");
                for (int wait = 0; bin.MassLimit - bin.Mass < batch; wait++)
                {
                    if (wait == 20) throw new InvalidOperationException("Drill still full. Empty it before continuing.");
                    if (wait == 0) api.Log($"Drill {drill} waiting for inventory space.");
                    await Task.Delay(500, ct);
                    bin = DrillBin(drill);
                }
                await Excavate(pilot, drill, ore, radius, batch, seconds, ct);
                continue;
            }
            foreach (long id in new[] { receiver, backup })
            {
                Target(id);
                if (api.GetDevice(id)?.Kind != DeviceKind.Refinery || api.GetMachineRecipes(id)?.InputIndex == null)
                    throw new InvalidOperationException("Check both refinery inputs before dispatch.");
            }
            if (bin.Items.Length > 0) await FeedOre(drill, receiver, backup, ct);
            await Survey(drill, radius, ct);
            if (state.ClaimOre(LiveStation.Survey.Select(s => s.Item), batch) is not { } claim) return;
            decimal Stored()
            {
                if (buffer == 0) return 0;
                Target(buffer);
                if (api.GetDevice(buffer)?.Kind != DeviceKind.Cargo || api.GetInventory(new(buffer, 0)) is not { } cargo)
                    throw new InvalidOperationException("Choose a dedicated cargo container.");
                return cargo.Items.Where(i => i.Definition == claim.job.Item).Sum(i => i.Amount);
            }
            decimal Mass() => DrillBin(drill).Items.Where(i => i.Definition == claim.job.Item).Sum(i => i.Amount * i.MassPerUnit)
                + Stored() * api.RecipeCatalog.Items[claim.job.Item].MassPerUnit;
            decimal keep = 0;
            decimal initial = 0;
            bool started = false;
            try
            {
                keep = Stored();
                initial = Mass();
                started = true;
                await Excavate(pilot, drill, claim.job.Item.ToString(), radius, claim.kg, seconds, ct, Mass);
            }
            finally
            {
                decimal gain = 0;
                try { if (started && !ct.IsCancellationRequested) gain = Mass() - initial; }
                finally { state.FinishOre(claim.job, claim.kg, gain); }
            }
            await FeedOre(drill, receiver, backup, ct);
            if (buffer != 0) await FeedOre(buffer, receiver, backup, ct, claim.job.Item, keep);
        }
    }

    private async Task FeedOre(long drill, long receiver, long backup, CancellationToken ct, Guid? buffered = null, decimal keep = 0)
    {
        var receivers = new[] { receiver, backup }.Distinct().ToArray();
        foreach (long id in receivers) Target(id);
        string reason = "No accepting input";
        int waits = 0;
        for (int step = 0; step < 80; step++)
        {
            ct.ThrowIfCancellationRequested();
            Target(drill);
            if (buffered != null && api.GetDevice(drill)?.Kind != DeviceKind.Cargo) throw new InvalidOperationException("Choose a cargo buffer.");
            var bin = buffered == null ? DrillBin(drill) : api.GetInventory(new(drill, 0)) ?? throw new InvalidOperationException("Buffer missing.");
            if (bin.Items.IsEmpty) return;
            var item = buffered ?? bin.Items.First().Definition;
            var amount = bin.Items.Where(i => i.Definition == item).Sum(i => i.Amount) - keep;
            if (amount <= 0) return;
            bool moved = false;
            foreach (long id in receivers)
            {
                Target(id);
                if (api.GetDevice(id)?.Kind != DeviceKind.Refinery || api.GetMachineRecipes(id)?.InputIndex is not int slot)
                    throw new InvalidOperationException("Choose a refinery with a native input.");
                var stock = await api.ReadGridLogisticsAsync(grid, ct);
                InventoryKey input = new(id, slot);
                var preview = await stock.TransferConnectedAsync(bin.Key, input, item, amount, true, ct);
                decimal available = new ConveyorPlan(amount, true, preview.Steps).Allocated;
                if (available <= 0) { reason = preview.Steps.FirstOrDefault()?.Status ?? reason; continue; }
                Target(drill); Target(id);
                var sent = await stock.TransferConnectedAsync(bin.Key, input, item, available, false, ct);
                if (sent.Moved <= 0) { reason = sent.Steps.FirstOrDefault()?.Status ?? reason; continue; }
                await WaitUntil(() => api.GetInventory(bin.Key)?.Items.Where(i => i.Definition == item).Sum(i => i.Amount) == keep + amount - sent.Moved, ct);
                api.Log($"Inventory {drill} sent {sent.Moved} of {item} to refinery {id}.");
                moved = true;
                break;
            }
            if (moved) continue;
            if (++waits > 20) break;
            if (waits == 1) api.Log($"Inventory {drill} waiting for refinery route or capacity ({reason}).");
            await Task.Delay(500, ct);
        }
        throw new InvalidOperationException($"Refinery unavailable ({reason}). Check the remaining drill contents and retry FeedOre.");
    }
}

internal sealed partial class Actions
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
        var planet = api.GetClosestPlanet(Location(cockpit));
        var gravity = ship.Physics.Gravity ?? (await api.GetGravitySourcesAsync(Location(cockpit), token))
            .Where(f => f.Kind == GravitySourceKind.Planet).Aggregate(default(WorldPoint), (sum, f) => ScriptVector.Add(sum, f.Acceleration));
        bool space = ScriptVector.Length(gravity) <= .05;
        var up = space ? ship.Up : ScriptVector.Unit(ScriptVector.Sub(Location(cockpit),
            planet?.Center ?? throw new InvalidOperationException("Planet required.")));
        if (!space && (ScriptVector.Dot(up, ship.Up) < .9999 || api.GetDevice(cockpit)?.Controller?.AirDensity is not > 0))
            throw new InvalidOperationException("Start level in atmosphere.");
        var supports = api.GetBlocks().Where(b => b.GridId == grid && b.Id != drill)
            .Select(b => b.Properties ?? throw new InvalidOperationException("Missing hull geometry.")).ToArray();
        if (supports.Length == 0 || supports.Min(b => b.Min.Y) < tool.Min.Y + 4)
            throw new InvalidOperationException("Extend the drill at least 1 m below the rest of the ship.");
        if (!BeginFlight()) throw new InvalidOperationException("Grid busy.");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(240 + seconds));
            var ct = timeout.Token;
            LiveStation.PublishSurvey([]);
            var origin = Location(drill);
            var hit = await SelectSite(ship, origin, up, space ? null : planet!.Id, ore, radius, ct);
            long surfaceId = space ? hit.Map : planet!.EntityId;
            var delta = ScriptVector.Sub(hit.Position, origin);
            double depth = -ScriptVector.Dot(delta, up);
            var side = ScriptVector.Add(delta, ScriptVector.Scale(up, depth));
            double lateral = ScriptVector.Length(side);
            if (depth < 0 || lateral > 12) throw new InvalidOperationException("Hover within 12 m horizontally above the target.");
            double reach = (tool.Max.Y - tool.Min.Y + 1) * GridInfo.CellSize * .5;
            async Task<double> Surface(WorldPoint from)
            {
                var end = ScriptVector.Sub(from, ScriptVector.Scale(up, 32));
                foreach (var h in (await api.CastRayAsync(from, end, ct)).OrderBy(h => h.Distance))
                {
                    if (h.EntityId == ship.EntityId || h.EntityId is > 0 && api.GetBlock(h.EntityId.Value)?.GridId == grid) continue;
                    if (h.EntityId == surfaceId) return h.Distance;
                    break;
                }
                throw new InvalidOperationException("Drill approach obstructed or terrain unavailable.");
            }
            if (lateral > .35)
            {
                int count = (int)Math.Ceiling(lateral);
                for (int k = 0; k <= count; k++)
                    if (await Surface(ScriptVector.Add(origin, ScriptVector.Scale(side, (double)k / count))) < reach + 1)
                        throw new InvalidOperationException("Insufficient sideways clearance.");
                await Flight(cockpit, ScriptVector.Add(Location(cockpit), side), .6, ct, surface: true);
            }
            var distance = await Surface(Location(drill));
            if (Math.Abs(distance - depth) > 2.5) throw new InvalidOperationException("Selected material is not exposed.");
            var aim = reach + .25;
            if (distance < reach - .1) throw new InvalidOperationException("Drill already touches terrain.");
            if (distance > aim + .21)
                await Flight(cockpit, ScriptVector.Sub(Location(cockpit), ScriptVector.Scale(up, distance - aim)), .45, ct, surface: true);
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
                    var climbed = ScriptVector.Dot(ScriptVector.Sub(origin, Location(drill)), up);
                    var lift = Math.Max(climbed, reach + 2 - distance);
                    if (lift > .21)
                        await Flight(cockpit, ScriptVector.Add(Location(cockpit), ScriptVector.Scale(up, lift)), .75, ct, surface: true);
                }
            }
        }
        finally { EndFlight(); }
    }
}

/// <summary>Ore demand in kg. Progress counts actual new ore in the drill, including batch overshoot.</summary>
public sealed record MiningOrder(string Name, Guid Item, decimal TargetKg, int Priority, decimal MinedKg = 0)
{
    public decimal RemainingKg => Math.Max(0, TargetKg - MinedKg);

    internal static MiningOrder? Choose(IEnumerable<MiningOrder> jobs, IEnumerable<Guid> nearby, Func<string, decimal> reserved)
        => jobs.Where(j => j.RemainingKg > reserved(j.Name) && nearby.Contains(j.Item))
            .OrderByDescending(j => j.Priority).FirstOrDefault();
}

internal sealed partial class State
{
    private const string MiningKey = "MiningOrders.v1";
    private readonly Dictionary<string, decimal> claims = new(StringComparer.Ordinal);

    public MiningOrder[] MiningOrders
    {
        get { lock (JobGate) return owner.Settings.Read(MiningKey, Array.Empty<MiningOrder>()); }
    }

    internal void SetMiningOrder(string name, Guid item, decimal kg, int priority)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || kg is < 0 or > 1000000 || priority is < 0 or > 100)
            throw new ArgumentException("Check order name, total kg and priority.");
        lock (JobGate)
        {
            var jobs = MiningOrders;
            var old = jobs.SingleOrDefault(j => j.Name == name);
            if (old != null && old.Item != item) throw new InvalidOperationException("Use a different order name for another ore.");
            if (old == null && jobs.Length >= 128)
                jobs = jobs.Where(j => j.RemainingKg > 0 || claims.ContainsKey(j.Name)).ToArray();
            if (old == null && jobs.Length >= 128) throw new InvalidOperationException("Mining board full.");
            if (old == null) owner.Settings.Write(MiningKey, jobs.Append(new MiningOrder(name, item, kg, priority)).ToArray());
            else owner.Settings.Write(MiningKey, jobs.Select(j => j == old ? j with { TargetKg = kg, Priority = priority } : j).ToArray());
        }
    }

    internal (MiningOrder job, decimal kg)? ClaimOre(IEnumerable<Guid> nearby, decimal batch)
    {
        lock (JobGate)
        {
            var job = MiningOrder.Choose(MiningOrders, nearby, name => claims.GetValueOrDefault(name));
            if (job == null) return null;
            decimal reserved = claims.GetValueOrDefault(job.Name);
            decimal kg = Math.Min(batch, job.RemainingKg - reserved);
            claims[job.Name] = reserved + kg;
            return (job, kg);
        }
    }

    internal void FinishOre(MiningOrder job, decimal kg, decimal gain)
    {
        lock (JobGate)
        {
            if ((claims[job.Name] -= kg) == 0) claims.Remove(job.Name);
            if (gain > 0) owner.Settings.Write(MiningKey, MiningOrders.Select(j => j.Name == job.Name && j.Item == job.Item ?
                j with { MinedKg = j.MinedKg + gain } : j).ToArray());
        }
    }
}

internal sealed partial class Actions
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
            var delta = ScriptVector.Sub(site.Position, origin);
            double depth = -ScriptVector.Dot(delta, up);
            var side = ScriptVector.Add(delta, ScriptVector.Scale(up, depth));
            if (depth <= 0 || ScriptVector.Length(side) > 12) continue;
            if (++checkedSites > 24) break;
            var start = ScriptVector.Add(origin, side);
            var end = ScriptVector.Sub(start, ScriptVector.Scale(up, 32));
            var hit = (await api.CastRayAsync(start, end, ct)).OrderBy(h => h.Distance)
                .FirstOrDefault(h => h.EntityId != ship.EntityId && !(h.EntityId is > 0 && api.GetBlock(h.EntityId.Value)?.GridId == grid));
            var expected = planet == null ? site.Map : api.GetClosestPlanet(origin)?.EntityId;
            if (hit == null || hit.EntityId != expected || Math.Abs(hit.Distance - depth) > 2.5) continue;
            if (ScriptVector.Length(side) > .35 && await api.PathBlocked(ship, side, null, 0, ct)) continue;
            api.Log($"Selected {site.Name} on {(planet == null ? "asteroid" : "planet")} after checking {checkedSites} sites.");
            return site;
        }
        throw new InvalidOperationException("No exposed matching site under the drill. Check clearance, orientation and scan radius.");
    }
}

internal sealed partial class State
{
    /// <summary>Live per-world shuttle assignments, mining demand and freight progress.</summary>
    public HudWindow CreateFleetDashboard(string id = "fleet")
    {
        string[][] ships = [], ore = [], freight = [];
        var window = owner.CreateHudWindow(id, "Fleet dispatch")
            .Tab("Shuttles").Table(["Ship", "Refinery grid", "State", "Load / fuel"], () => Volatile.Read(ref ships))
            .Tab("Mining").Table(["Order", "Ore", "Priority", "Mined / due kg"], () => Volatile.Read(ref ore))
            .Tab("Sites").Table(["Ore", "State", "Passes", "Last UTC"], () => Volatile.Read(ref freight));
        window.Tab("Dispatch");
        foreach (var ship in MiningShuttles)
        {
            var panel = ship.Terminal;
            var state = ReadDispatch(panel);
            window.Checkbox("Hold " + panel.Grid, state.Paused,
                value => SetDispatch(panel, ReadDispatch(panel) with { Paused = value }));
            window.Slider("Rank " + panel.Grid, 0, 100, state.Priority ?? 50,
                value => SetDispatch(panel, ReadDispatch(panel) with { Priority = (int)Math.Round(value) }));
        }
        window.AttachRefresh(owner.Every(TimeSpan.FromSeconds(1), token =>
        {
            if (!window.IsOpen) return Task.CompletedTask;
            string Item(Guid item) => owner.RecipeCatalog.Items.GetValueOrDefault(item)?.DisplayName ?? item.ToString();
            Volatile.Write(ref ships, MiningShuttles.Select(s => new[]{s.Pilot.Grid,s.Refinery.Grid,(ReadDispatch(s.Terminal).Paused ? "Hold " : s.Duty == null ? "" : "Auto ") + s.Status +
                (s.Mission is { } m ? $" · {m.Remaining} left" : ""),
                $"{s.Trip?.Stops.FirstOrDefault()?.Amount??0} {Item(s.Ore)}"+(s.Care==null?"":$" / {s.Care.Percent}%")}).ToArray());
            Volatile.Write(ref ore, MiningOrders.OrderByDescending(j => j.Priority).Select(j => new[]{
                j.Name,Item(j.Item),j.Priority.ToString(),$"{j.MinedKg} / {j.RemainingKg}"}).ToArray());
            Volatile.Write(ref freight, MiningSites.Select(s => new[]{ Item(s.Ore),s.State.ToString(),s.Passes.ToString(),s.Observed.UtcDateTime.ToString("HH:mm") }).ToArray());
            return Task.CompletedTask;
        }));
        return window;
    }
}

internal sealed partial class Actions
{
    private static readonly SemaphoreSlim stockGate = new(1,1);

    private void SetDuty(long block, int seconds)
    {
        Target(block);
        var s = Assignment();
        bool serviceOnly = block == Locate(s.Port);
        if (!serviceOnly && api.GetDevice(block)?.Kind != DeviceKind.Drill)
            throw new InvalidOperationException("Choose an onboard drill or the assigned port for service only.");
        var drill = serviceOnly ? null : Address(block);
        if (s.Mission != null && drill != s.Mission.Drill) throw new InvalidOperationException("Use the assigned drill.");
        state.SaveShuttle(s with { Duty = new(drill,seconds) });
    }

    private void SetStock(long bin, long depot, Guid item, decimal target, decimal reserve)
    {
        var s = Assignment();
        Target(bin);
        if (target is <= 0 or > 1000000 || reserve is < 0 or > 1000000 ||
            api.GetInventory(new(bin,0)) == null || api.GetInventory(new(depot,0)) == null ||
            api.GetBlock(depot)?.GridId != api.GetBlock(Locate(s.Dock))?.GridId)
            throw new InvalidOperationException("Use an onboard bin and a station depot with valid stock limits.");
        state.SaveShuttle(s with { Stock = new(Address(depot),Address(bin),item,target,reserve) });
    }

    private async Task Share(MiningShuttle s, FleetStock stock, CancellationToken ct)
    {
        await stockGate.WaitAsync(ct);
        try
        {
            var port = Locate(s.Port);
            Target(port);
            var dock = Locate(s.Dock);
            if (api.GetConnectorPair(dock) is not { } pair || pair.RemoteBlock != port) return;
            if (api.GetGridOwnership(pair.LocalGrid) is not { CanBuild:true } owner ||
                owner.OwnerId != api.Session?.LocalPlayerId || owner.ViewerId != owner.OwnerId)
                throw new InvalidOperationException("Use your own station.");
            InventoryKey from = new(Locate(stock.Depot),0), to = new(Locate(stock.Bin),0);
            Target(to.BlockId);
            decimal Count(InventoryKey key) => (api.GetInventory(key) ?? throw new InvalidOperationException("Missing bin."))
                .Items.Where(i => i.Definition == stock.Item).Sum(i => i.Amount);
            var reserve = state.MiningShuttles.Where(x => x.Stock?.Depot == stock.Depot && x.Stock.Item == stock.Item)
                .Max(x => x.Stock!.Reserve);
            decimal before = Count(from), held = Count(to);
            var move = Math.Min(before-reserve,stock.Target-held);
            if (move <= 0) return;
            var receipt = await api.RouteConnectorAsync(pair,from,to,stock.Item,move,false,ct);
            if (receipt.Moved > 0)
                await WaitUntil(() => Count(from) == before-receipt.Moved && Count(to) == held+receipt.Moved,ct);
            api.Log($"Fleet depot supplied {s.Terminal.Grid} {receipt.Moved}/{move}, remaining {Count(from)}.");
        }
        finally { stockGate.Release(); }
    }

    internal async Task PerformDuty(MiningShuttle scheduled, CancellationToken ct)
    {
        var s = Assignment();
        if (s.Duty == null || s.Duty != scheduled.Duty || s.Status == "Review" || state.ReadDispatch(s.Terminal).Paused) return;
        Target(Locate(s.Pilot));
        if (api.GetGrid(grid)?.Physics is not { Speed: < .1 } || api.GetDevice(Locate(s.Pilot)) is not { Occupied:false }) return;
        if (s.Stock != null) await Share(s,s.Stock,ct);
        if ((s.Supply?.Spares ?? s.Care?.Spares) is { } spares)
            await AutoRepair(Locate(spares),16,ct);
        if (s.Mission != null && s.Mission.Drill == s.Duty.Drill)
        {
            if (s.Status == "Ready" && api.GetDevice(Locate(s.Mission.Drill))?.Working != true) return;
            await ResumeShift(ct);
        }
    }
}

public sealed record MiningMission(FreightAddress Drill, double Range, double Radius, decimal Kilograms,
    int Seconds, int Remaining, int Priority, WorldPoint? Site = null);
public sealed record MiningSite(Guid Ore, WorldPoint Position, DepositState State, DateTimeOffset Observed, int Passes);
public sealed record RepairSupply(FreightAddress Spares, FreightAddress Source);

internal sealed partial class State
{
    private const string SiteKey = "MiningSites.v1";
    public MiningSite[] MiningSites
    {
        get { lock (JobGate) return owner.Settings.Read(SiteKey, Array.Empty<MiningSite>()); }
    }

    internal void RecordSite(Guid ore, WorldPoint point, DepositState state, bool mined = false)
    {
        if (state == DepositState.Outside) return;
        lock (JobGate)
        {
            var sites = MiningSites;
            var previous = sites.FirstOrDefault(s => s.Ore == ore && Near(s.Position, point, 24));
            var next = new MiningSite(ore, point, state, DateTimeOffset.UtcNow, (previous?.Passes ?? 0) + (mined ? 1 : 0));
            owner.Settings.Write(SiteKey, sites.Where(s => s != previous).Prepend(next).Take(256).ToArray());
        }
    }

    private static bool Near(WorldPoint a, WorldPoint b, double radius) =>
        ScriptVector.Length(ScriptVector.Sub(a, b)) <= radius;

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

internal sealed partial class Actions
{
    private sealed class SitesBusyException() : InvalidOperationException("No unclaimed matching site in range.");

    private async Task FleetShift(long drill, double range, double radius, decimal kg, int seconds, int cycles, CancellationToken ct)
    {
        var a = Assignment();
        if (state.ReadDispatch(a.Terminal).Paused) return;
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
        if (state.ReadDispatch(a.Terminal).Paused) return;
        if (queue && a.Duty?.Drill != Address(drill)) throw new InvalidOperationException("Enroll this drill with FleetDuty first.");
        state.SaveShuttle(a with { Mission = new(Address(drill),range,radius,kg,seconds,cycles,priority) });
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
        state.SaveShuttle(Assignment() with { Supply = new(Address(spares), Address(source)) });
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
            var result = await stock.TransferConnectedAsync(from,to,cost.Item,shortage,false,ct);
            api.Log($"Repair supply moved {result.Moved}/{shortage} of {cost.Item}.");
            if (result.Moved != shortage) throw new InvalidOperationException("Check repair conveyor path and free space.");
        }
    }
}

public sealed record FleetDuty(FreightAddress? Drill, int Seconds);
public sealed record FleetStock(FreightAddress Depot, FreightAddress Bin, Guid Item, decimal Target, decimal Reserve);

internal sealed partial class State
{
    internal readonly ConcurrentDictionary<long, ScriptStation> FleetStations = new();
    private readonly ConcurrentDictionary<FreightAddress, long> nextDuty = new();
    private readonly ConcurrentDictionary<FreightAddress, byte> runningDuty = new();

    internal long ResolveFleetBlock(FreightAddress address)
    {
        var blocks = owner.GetBlocks().Where(b => b.GridName == address.Grid).ToArray();
        var match = blocks.Where(b => b.Properties?.Min == address.Cell && b.DefinitionId == address.Definition).ToArray();
        return match.Length == 1 && blocks.All(b => b.GridId == match[0].GridId) ? match[0].Id : 0;
    }

    private bool CanRelieve(MiningShuttle s, bool standby)
    {
        if (s.Duty?.Drill is not { } tool || s.Status != "Ready" || ReadDispatch(s.Terminal).Paused ||
            (s.Mission == null) != standby || runningDuty.ContainsKey(s.Terminal)) return false;
        var port = ResolveFleetBlock(s.Port);
        var drill = ResolveFleetBlock(tool);
        var pilot = ResolveFleetBlock(s.Pilot);
        var panel = ResolveFleetBlock(s.Terminal);
        if (port == 0 || drill == 0 || pilot == 0 || panel == 0 || !owner.CanProgramBlock(panel) ||
            owner.GetConnection(port) is not { Attached:false } plug ||
            owner.GetGrid(plug.GridId)?.Physics is not { Speed: < .1 } ||
            owner.GetDevice(pilot) is not { Occupied:false } ||
            owner.GetInventory(new(ResolveFleetBlock(s.Hold),0)) is not { Mass: 0 } ||
            owner.GetInventory(new(drill,0)) is not { Mass: 0 } ||
            owner.TryGetScriptStation(panel,out var station) && !station!.IsIdle) return false;
        return owner.GetDevice(drill) is { Kind: DeviceKind.Drill } device &&
            (standby ? device.Working && owner.GetDevice(panel)?.Working == true :
                !device.Working || owner.GetDevice(panel)?.Working == false);
    }

    internal void Handoff(MiningShuttle from, MiningShuttle to)
    {
        lock (JobGate)
        {
            var fleet = MiningShuttles;
            if (from.Mission == null || from.Status != "Ready" || to.Status != "Ready" || to.Mission != null ||
                from.Duty?.Drill != from.Mission.Drill || to.Duty?.Drill is not { } drill ||
                from.Dock != to.Dock || from.Refinery != to.Refinery || from.Ore != to.Ore ||
                from.Terminal == to.Terminal || !fleet.Contains(from) || !fleet.Contains(to))
                throw new InvalidOperationException("Fleet handoff changed.");
            // One file replacement moves the claim and the outstanding cycles together.
            owner.Settings.Write(ShuttleKey, fleet.Select(s => s.Terminal == from.Terminal ? s with { Mission = null } :
                s.Terminal == to.Terminal ? s with { Mission = from.Mission with { Drill = drill } } : s).ToArray());
        }
    }

    /// <summary>Run once per loaded world. Only explicitly enrolled panels participate.</summary>
    public IDisposable StartFleetService()
    {
        bool restored = false;
        return owner.Every(TimeSpan.FromSeconds(5), ct =>
        {
            if (owner.World?.StorageId == null || owner.Session is not { LocalOnly:true, IsServer:true }) return Task.CompletedTask;
            if (!restored)
            {
                lock (JobGate)
                    foreach (var panel in owner.Settings.Read("FleetHolds.v1",Array.Empty<FreightAddress>()))
                        controls.TryAdd(panel,new(true));
                restored = true;
            }
            var ships = MiningShuttles.Where(s => s.Duty != null).ToArray();
            foreach (var lost in ships.Where(s => s.Mission != null).OrderByDescending(s => s.Mission!.Priority))
            {
                if (!CanRelieve(lost,false)) continue;
                var spare = ships.FirstOrDefault(s => s.Dock == lost.Dock && s.Refinery == lost.Refinery &&
                    s.Ore == lost.Ore && CanRelieve(s,true));
                if (spare == null) continue;
                Handoff(lost,spare);
                owner.Log($"Fleet handoff {lost.Terminal.Grid} to {spare.Terminal.Grid}.");
                nextDuty.TryRemove(spare.Terminal,out _);
                break;
            }
            foreach (var ship in MiningShuttles.Where(s => s.Duty != null))
            {
                var key = ship.Terminal;
                if (ReadDispatch(key).Paused || nextDuty.GetValueOrDefault(key) > Environment.TickCount64 ||
                    !runningDuty.TryAdd(key,0)) continue;
                _ = RunDuty(ship,ct);
            }
            return Task.CompletedTask;
        });
    }

    private async Task RunDuty(MiningShuttle ship, CancellationToken ct)
    {
        var key = ship.Terminal;
        try
        {
            var panel = ResolveFleetBlock(key);
            if (panel == 0 || !owner.CanProgramBlock(panel) || owner.GetDevice(panel)?.Working != true) return;
            owner.TryGetScriptStation(panel,out var existing);
            using var transient = existing == null ? owner.InstallScriptStation(panel) : null;
            await (existing ?? transient!).RunExclusiveAsync((call,token)=>new Actions(call,this).PerformDuty(ship,token),ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) { owner.Log($"Fleet {key.Grid} waiting: {e.Message}"); }
        finally
        {
            nextDuty[key] = Environment.TickCount64 + ship.Duty!.Seconds * 1000L;
            runningDuty.TryRemove(key,out _);
        }
    }
}



public sealed record ShuttleControl(bool Paused = false, int? Priority = null);

internal sealed partial class State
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
                var holds = owner.Settings.Read("FleetHolds.v1",Array.Empty<FreightAddress>()).ToHashSet();
                if (control.Paused) holds.Add(panel); else holds.Remove(panel);
                owner.Settings.Write("FleetHolds.v1",holds.ToArray());
            }
            controls[panel] = control;
        }
    }
}

internal sealed partial class Actions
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
            if (step.Status == "MissingComponents" && state.MiningShuttles.FirstOrDefault(s =>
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
        var control = state.ReadDispatch(a.Terminal);
        if (control.Paused && a.Status == "Ready") throw new InvalidOperationException("Dispatch paused.");
        priority = control.Priority ?? priority;
        var ship = api.GetGrid(grid) ?? throw new InvalidOperationException("Missing shuttle.");
        var extent = ScriptVector.Length(ship.Bounds.SizeMetres) + 1;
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
                if (state.ReadDispatch(a.Terminal).Paused && a.Status == "Ready")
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
                if (state.ReadDispatch(a.Terminal).Paused) return;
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

internal sealed partial class Actions
{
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
            .Where(f => f.Kind == GravitySourceKind.Planet).Aggregate(default(WorldPoint), (sum, f) => ScriptVector.Add(sum, f.Acceleration));
        if (ScriptVector.Length(gravity) > .05) throw new InvalidOperationException("Use asteroid travel in space.");
        await Prospect(drill, range, ct);
        var dock = Location(Locate(a.Dock));
        var candidates = LiveStation.Survey.Where(s => s.Item == a.Ore && (skipRadius == 0 ||
            s.Distance > skipRadius && ScriptVector.Length(ScriptVector.Sub(s.Position, dock)) < 4900)).ToArray();
        if (skipRadius > 0)
        {
            var history = state.MiningSites.Where(s => s.Ore == a.Ore).ToArray();
            var ranked = candidates.OrderByDescending(s => a.Mission?.Site is { } old &&
                ScriptVector.Length(ScriptVector.Sub(old,s.Position)) < 24)
                .ThenBy(s => history.Any(h => h.State == DepositState.Depleted &&
                    ScriptVector.Length(ScriptVector.Sub(h.Position,s.Position)) < 24));
            var claim = state.ClaimSite(a, ranked.Select(s => s.Position));
            if (claim == null) throw new SitesBusyException();
            candidates = candidates.Where(s => s.Position == claim).ToArray();
        }
        var site = candidates.FirstOrDefault() ?? throw new InvalidOperationException("No unclaimed matching site in range.");
        WorldPoint Above(double clearance) => ScriptVector.Add(site.Position, ScriptVector.Scale(ship.Up, clearance));
        var here = Location(drill);
        var rise = ScriptVector.Dot(ScriptVector.Sub(Above(16), here), ship.Up);
        WorldPoint? via = rise > 1 && site.Distance > 24 ? ScriptVector.Add(here, ScriptVector.Scale(ship.Up, rise)) : null;
        async Task Approach(WorldPoint point)
        {
            for (int i = 0; i < 128; i++)
            {
                Target(drill); Target(pilot);
                var delta = ScriptVector.Sub(point, Location(drill));
                double distance = ScriptVector.Length(delta);
                if (distance < .35) return;
                var step = ScriptVector.Scale(delta, Math.Min(1, a.Speed * 120 / distance));
                await Flight(pilot, ScriptVector.Add(Location(pilot), step), a.Speed, ct, cruise: true);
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
            state.RecordSite(a.Ore, site.Position, DepositState.Available);
        }, ct, via);
    }
}
