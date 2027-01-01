using System.Collections.Concurrent;

namespace SE2ML;

public sealed record FleetDuty(FreightAddress? Drill, int Seconds);
public sealed record FleetStock(FreightAddress Depot, FreightAddress Bin, Guid Item, decimal Target, decimal Reserve);

public sealed partial class ModContext
{
    internal readonly ConcurrentDictionary<long, ScriptStation> FleetStations = new();
    private readonly ConcurrentDictionary<FreightAddress, long> nextDuty = new();
    private readonly ConcurrentDictionary<FreightAddress, byte> runningDuty = new();

    internal long ResolveFleetBlock(FreightAddress address)
    {
        var blocks = GetBlocks().Where(b => b.GridName == address.Grid).ToArray();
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
        if (port == 0 || drill == 0 || pilot == 0 || panel == 0 || !CanProgramBlock(panel) ||
            GetConnection(port) is not { Attached:false } plug ||
            GetGrid(plug.GridId)?.Physics is not { Speed: < .1 } ||
            GetDevice(pilot) is not { Occupied:false } ||
            GetInventory(new(ResolveFleetBlock(s.Hold),0)) is not { Mass: 0 } ||
            GetInventory(new(drill,0)) is not { Mass: 0 } ||
            FleetStations.TryGetValue(panel,out var station) && !station.DutyIdle) return false;
        return GetDevice(drill) is { Kind: DeviceKind.Drill } device &&
            (standby ? device.Working && GetDevice(panel)?.Working == true :
                !device.Working || GetDevice(panel)?.Working == false);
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
            Settings.Write(ShuttleKey, fleet.Select(s => s.Terminal == from.Terminal ? s with { Mission = null } :
                s.Terminal == to.Terminal ? s with { Mission = from.Mission with { Drill = drill } } : s).ToArray());
        }
    }

    /// <summary>Run once per loaded world. Only explicitly enrolled panels participate.</summary>
    public IDisposable StartFleetService()
    {
        bool restored = false;
        return Every(TimeSpan.FromSeconds(5), ct =>
        {
            if (World?.StorageId == null || Session is not { LocalOnly:true, IsServer:true }) return Task.CompletedTask;
            if (!restored)
            {
                lock (JobGate)
                    foreach (var panel in Settings.Read("FleetHolds.v1",Array.Empty<FreightAddress>()))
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
                Log($"Fleet handoff {lost.Terminal.Grid} to {spare.Terminal.Grid}.");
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
            if (panel == 0 || !CanProgramBlock(panel) || GetDevice(panel)?.Working != true) return;
            FleetStations.TryGetValue(panel,out var existing);
            using var transient = existing == null ? InstallScriptStation(panel) : null;
            await (existing ?? transient!).RunDuty(ship,ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) { Log($"Fleet {key.Grid} waiting: {e.Message}"); }
        finally
        {
            nextDuty[key] = Environment.TickCount64 + ship.Duty!.Seconds * 1000L;
            runningDuty.TryRemove(key,out _);
        }
    }
}

public sealed partial class ScriptStation
{
    internal bool DutyIdle { get { lock(gate) return !busy && !disposed && schedule == null; } }

    internal async Task RunDuty(MiningShuttle ship, CancellationToken ct)
    {
        lock (gate)
        {
            if (!DutyIdle || !Program.Operational) return;
            busy = true;
        }
        try
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct,shutdown.Token,Program.Lifetime);
            var grid = api.GetBlock(Program.BlockId)!.GridId;
            await new ScriptWorld(api,Program,grid,true,this).PerformDuty(ship,stop.Token);
        }
        finally { lock (gate) busy = false; }
    }
}
