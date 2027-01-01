namespace SE2ML;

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

public sealed partial class ModContext
{
    private const string ShuttleKey = "MiningShuttles.v1";
    public MiningShuttle[] MiningShuttles
    {
        get { lock (JobGate) return Settings.Read(ShuttleKey, Array.Empty<MiningShuttle>()); }
    }

    internal void SaveShuttle(MiningShuttle next)
    {
        lock (JobGate)
        {
            var fleet = MiningShuttles.Where(x => x.Terminal != next.Terminal).ToArray();
            if (fleet.Length >= 128 || fleet.Any(x => x.Terminal.Grid == next.Terminal.Grid))
                throw new InvalidOperationException("One panel per shuttle, up to 128 shuttles.");
            Settings.Write(ShuttleKey, fleet.Append(next).ToArray());
        }
    }
}

internal sealed partial class ScriptWorld
{
    private MiningShuttle Assignment()
    {
        Check();
        var terminal = Address(host.BlockId);
        return api.MiningShuttles.SingleOrDefault(a => a.Terminal == terminal)
            ?? throw new InvalidOperationException("Configure this panel with ShuttleAssign first.");
    }

    private void AssignShuttle(long pilot, long port, long hold, long peer, long refinery, Guid ore, double speed)
    {
        Target(pilot); Target(port); Target(hold);
        var terminal = Address(host.BlockId);
        if (api.MiningShuttles.Any(a => a.Terminal == terminal && (a.Mission != null || a.Status is not ("Ready" or "Complete"))))
            throw new InvalidOperationException("Finish the current trip before changing assignment.");
        if (!(speed is > 0 and <= 5) || api.GetShipController(pilot) == null ||
           api.GetConnection(port)?.Kind != ConnectionKind.Connector || api.GetInventory(new(hold, 0)) == null ||
           api.GetConnection(peer) is not { Kind: ConnectionKind.Connector } dock || dock.GridId == grid ||
           api.GetBlock(refinery)?.GridId != dock.GridId || api.GetDevice(refinery)?.Kind != DeviceKind.Refinery ||
           api.GetMachineRecipes(refinery)?.InputIndex == null ||
           api.GetGridOwnership(dock.GridId) is not { CanBuild: true } owner || owner.OwnerId != api.Session?.LocalPlayerId || owner.ViewerId != owner.OwnerId)
            throw new InvalidOperationException("Check ship controls, hold, owned remote dock, refinery and cruise speed.");
        api.SaveShuttle(new(terminal, Address(pilot), Address(port), Address(hold), Address(peer), Address(refinery), ore, speed));
    }

    private void SetCare(long tank, long supply, double percent, long part, long spares)
    {
        var shuttle = Assignment();
        Target(tank); Target(part); Target(spares);
        if (!(percent is > 0 and <= 100) || api.ReadTankLevel(tank) is not { } local ||
            api.ReadTankLevel(supply)?.Resource != local.Resource || api.GetBlock(supply)?.GridId != api.GetBlock(Locate(shuttle.Dock))?.GridId ||
            part == spares || api.GetInventory(new(spares, 0)) == null)
            throw new InvalidOperationException("Choose matching ship and station tanks, a service block and separate onboard parts inventory.");
        api.SaveShuttle(shuttle with { Care = new(Address(tank), Address(supply), percent, Address(part), Address(spares)) });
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
            var result = await stock.TransferCoreAsync(source, cargo, a.Ore, remaining, true, false, ct);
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
           DistanceVector.Length(DistanceVector.Sub(origin, Location(pilot))) > 5100)
            throw new InvalidOperationException("Check pilot, speed and distance to the launch point.");
        if (api.GetConnectorPair(port) is { } pair)
        {
            if (pair.RemoteBlock != Locate(a.Dock)) throw new InvalidOperationException("Unexpected dock.");
            a = a with { Returning = true };
            api.SaveShuttle(a);
            await Depart(pilot, port, pair, ship, ct);
        }
        else if (!a.Returning) throw new InvalidOperationException("Start return while still docked.");
        for (int i = 0; i < 64; i++)
        {
            Target(pilot);
            var here = Location(pilot);
            var delta = DistanceVector.Sub(origin, here);
            var distance = DistanceVector.Length(delta);
            if (distance < .3)
            {
                // Advance the shift and clear the delivered trip in one settings replacement.
                var next = a.Mission is { Remaining: > 1 } m ? m with { Remaining = m.Remaining - 1 } : null;
                api.SaveShuttle(a with { Trip = null, Origin = null, Serviced = false, Returning = false, Mission = next });
                return;
            }
            var step = FlightMath.Scale(delta, Math.Min(1, a.Speed * 120 / distance));
            await Flight(pilot, Guidance.Add(here, step), a.Speed, ct, cruise: true);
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
            api.SaveShuttle(shuttle);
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
        api.SaveShuttle(shuttle with { Serviced = true });
    }
}
