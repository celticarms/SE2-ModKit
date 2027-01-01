# SE2ML 0.36.3 scripting guide

## Audio in 0.36.3

See [the audio guide](AUDIO.md) for native sound discovery, relative gain requests, WAV playback, the AudioDesk example and tested limitations.

## Mission events, trade and save data in 0.36.2

Call this from OnWorldLoaded and dispose the returned watcher on world unload. The first sample includes existing contracts. Later samples report additions, changes and removals, including changes in board availability. A missing offer does not prove that a contract was completed.

```csharp
private IDisposable? observer;

protected override void OnWorldLoaded(WorldInfo world)
{
    observer = Api.WatchMission(
        mission => Api.Log($"Objectives {mission.Objectives.Length}, sectors {mission.Progress?.Sectors.Length}"),
        change => {
            if (change.After is { } current)
                Api.Log($"Contract {current.Id}, advertised credits {current.Reward?.Credits}");
        });
}

protected override void OnWorldUnloaded(WorldInfo world) => observer?.Dispose();
```

WatchMission samples once per second by default with a minimum interval of 500 ms. Brief transitions between samples can be missed. Compare Before and After to distinguish progress from an initial snapshot. Reward includes defined credits and items plus the player's native block groups and stage reward. Use the Completed flag for completion. These fields do not confirm receipt of items or credits.

### Native trade

ReadTraderCatalogAsync returns station templates, tiers, base credits, item prices and stock targets. ReadTradeWindowAsync returns null outside a connected native trade screen. While it is open, read Balance, TraderBalance and Lines. Buying is true for trader inventory. Amount describes the stack. RequestTradeAsync takes the original TradeLine object for the player's chosen row. It checks the screen, item, direction, amount and price again before handing the interaction to Keen. Re-read after each request. The game controls quantity selection and confirmation. Only TradeCompleted reports a completed transaction. Subscribe once on mod load and unsubscribe on unload. Test live transactions on a backup world.

OwnershipRequestChanged forwards Created, Removed and Transferred signals for tracked grids. Removed does not say why the request disappeared. From and To are absent for removal. Use GetGridOwnership for the latest owner.

### Save checkpoints

```csharp
// After storage attaches, stage a JSON-serializable snapshot.
Api.StageSaveData("jobs", new[] { "A", "B" });
// In an async command, wait for the next native save with a caller timeout.
var saved = await Api.WaitForSaveAsync(token);
var committed = Api.ReadSaveData("jobs", Array.Empty<string>(), saved);
```

StageSaveData serializes immediately in memory. Each subsequent completed save writes one atomic JSON document per mod and destination, plus a backup-specific copy when Keen provides an ID. Stage updates before saving. Changes made in WorldSaved apply to the next save. ReadSaveData without a save argument reads the active slot's latest committed sidecar. Pass the completion record to read a Save As destination or backup. Unloading discards uncommitted changes. Immediate Settings remain independent. Sidecars live outside the game archive. Restoring an older game archive alone cannot roll back a sidecar. Check the log for write failures.

## Native session queries in 0.36.1

The Player and SDK now include SE2ML.ScriptRuntime.dll. Upgrade the whole folder together. Mods still reference only SE2ML.dll. The runtime executes flight, cargo, docking, service and other script commands. ScriptDesk and the three gameplay libraries remain independent downloads.

```csharp
// From an async mod command, with a caller cancellation token.
using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
limit.CancelAfter(TimeSpan.FromMinutes(2));
var mission = await Api.ReadMissionAsync(limit.Token);
if (mission != null)
    foreach (var contract in mission.Contracts)
        Api.Log($"{contract.Id} offered at {contract.OfferedAt.Length} boards");

var save = await Api.WaitForSaveAsync(limit.Token);
Api.Log($"Saved {save.Destination} at {save.SavedAt:O}");
```

WaitForSaveAsync waits for a new native completion. It never starts a save. LastWorldSave reads the latest observed completion and resets on unload. The WorldSaved event uses the same callback. Save As can change Destination while World.StorageId still identifies the active mod settings scope. Settings are stored separately from the game archive. A cancelled wait leaves the game save alone.

ReadMissionAsync snapshots the local player's current objectives, contract history and offers from loaded boards. IDs are session values. Definition is a GUID when available. Name and TitleKey are internal identifiers. Read on demand and avoid polling every frame.

Call `await Api.ReadGridPermissionsAsync(firstGrid, secondGrid, jointBlock, token)` with distinct grid IDs. CanMerge checks the two grids. CanLink uses the first grid's actual mechanical connection groups. A missing or unsuitable joint yields null for CanLink. Permission alone does not establish alignment, clearance or build access.

`await Api.RequestOwnershipAsync(grid, recipient)` checks eligibility only. Pass OwnershipRequest.Create explicitly to submit, OwnershipRequest.Cancel with peer zero to cancel as owner, or OwnershipRequest.Accept with the expected owner's ID as recipient. Use identity IDs, including signed IDs. A successful request does not prove ownership changed. Observe GetGridOwnership or OnOwnershipChanged. These calls require a local, non-dedicated single-player server. Multiplayer and successful two-player transfers are unverified.


## Optional script libraries in 0.36.0

Install ScriptDesk 2.0.0 first. It supplies the editor, script stations and built-in commands. Add only the libraries your scripts use. All three can run together. Each package requires ScriptDesk 2.0.0 or later.

| Example | Commands supplied |
| --- | --- |
| [RoutePilot](https://github.com/celticarms/RoutePilot/releases/download/v1.0.0/RoutePilot-1.0.0.se2mod) | RouteResume, RouteCount, RouteNext, RouteAdd, RouteClear, RouteReset, RouteRun |
| [FreightOps](https://github.com/celticarms/FreightOps/releases/download/v1.0.0/FreightOps-1.0.0.se2mod) | DispatchResume, PostJob, JobPriority, JobCancel, JobStatus, JobResolve, Dispatch, Unload |
| [FleetOps](https://github.com/celticarms/FleetOps/releases/download/v1.0.0/FleetOps-1.0.0.se2mod) | DutyOff, ResumeShift, ShuttleCycle, ShuttleReturn, ShuttleRun, TravelSite, AutoRepair, ShiftLeft, RepairSupply, FleetDuty, FleetStock, QueueShift, FleetShift, MineShift, ShuttleRoute, ShuttleMine, ShuttleAssign, ShuttleCare, ShuttleStatus, ShuttleResolve, ShuttleReset, MineOrder, OreDue, MineLoop, MineBuffered, MineFleet, FeedBuffer, FeedOre, Excavate |

When upgrading from 0.35.17, back up your save and update the Player and ScriptDesk together. Keep existing panel scripts. Install the relevant libraries before running them. A missing command will fail compilation. FleetOps uses the host's saved assignments, so enrolled ships can launch when you load a world. Use DutyOff before upgrading if you want them grounded. The fleet console command is now `FleetOps`. FreightOps reports deliveries through JobStatus.

## Write a script library

This example adds a numeric function to opted-in script stations. Build it as a separate SDK project. Set the manifest's requires field to `{"ScriptDesk":"2.0.0"}` when targeting ScriptDesk.

```csharp
using System;
using SE2ML;

public sealed class Entry : SE2Mod
{
    private IDisposable? commands;
    protected override void OnLoad()
    {
        commands = Api.RegisterScriptLibrary(
            [new ScriptSignature("DoubleValue", "n", 'n')],
            call => 2.0 * (double)call.Arguments[0]);
    }
    protected override void OnUnload() => commands?.Dispose();
}
```

Run `Echo(DoubleValue(21));` in the C# profile. Parameters and return types use n for double, s for string and b for bool. Omit the result for an action. Names are shared across hosts. Duplicate names and built-in overrides are rejected. Only trusted DLLs should register commands. Keep queries side-effect free. Check targets with call.Target(call.Id(0)) and queue writes with call.Defer, passing its cancellation token through to native calls. Dispose registrations on unload. Recompile after changing signatures.

Custom hosts call ModContext.OpenScriptHost and dispose the returned handle on world unload. The optional attach callback can return a per-host disposable service. ScriptCall.Api belongs to the host. Use your own mod context for private settings.

### Migration from 0.35.17

The fleet board, mining orders, saved sites, shuttle assignments, maintenance service and dashboard have moved out of ModContext. Rebuild C# callers against 0.36.0. See [FleetOps](https://github.com/celticarms/FleetOps) and [FreightOps](https://github.com/celticarms/FreightOps) for the state and workflows. Use [RoutePilot](https://github.com/celticarms/RoutePilot) for waypoint execution. The core still supplies flight control, station storage, cargo service, surveying, drills, repair primitives and docking reservations. This release covers selected workflows, with more separation planned.

## Factory services in 0.34.1

```csharp
api.RecipeChanged += e => api.Log($"Machine {e.BlockId} started={e.Started} recipe={e.Recipe}");
api.ResourcesChanged += e => api.Log($"Block {e.After.BlockId} changed");
var route = await api.DiagnoseConveyorAsync(source, destination, itemGuid, ct);
var result = await api.RequestItemsAsync(new(destination, itemGuid, 40, TimeSpan.FromSeconds(8)), ct);
```

RecipeChanged reports native start and stop transitions. A stop can follow cancellation. ProductionCompleted remains an inference from matching inventory changes. ResourcesChanged compares consecutive native samples, usually about 200 ms apart. Changes between samples can be missed. Keep callbacks short and filter by block. Avoid waiting synchronously on game work from a callback.

DiagnoseConveyorAsync checks the given pair, reports enabled graph nodes, the destination item filter, and native pull and push permissions. It distinguishes missing endpoints, denied access, unknown items, disconnected graphs, filters, direction, mass limits and missing stock. Connected is a snapshot. Item-specific capacity can still reject an operation.

RequestItemsAsync asks Keen's persistent request processor to pull a quantity into an inventory. Keen chooses the source. A diagnostic check does not constrain this request to that source. Use RouteConnectorAsync for a particular bridge. The amount is additional units, not a stock target. Supply a positive game-representable quantity up to one million and a timeout from 200 ms to 60 s. Check Status, Remaining and NativeState. Cancellation disposes the outstanding request on the simulation thread. Delivered items remain. Overlapping requests for the same destination and item return AlreadyRequested. A session permits up to 64 pending pulls.

```csharp
if (await api.MountUpgradeAsync(machineId, moduleBlockId, new(UpgradeSlot.Speed, 1.5m), ct))
    api.SaveUpgrade("press-speed", machineId, UpgradeSlot.Speed);
```

Use a distinct, enabled, functional powerable block on the same grid. Occupied cells must share a face. This uses the existing block as an attachment and leaves its original function in place. One physical block can back one slot. The adapter checks mounts during resource sampling. Disabling, destroying or separating the mount releases the upgrade. The saved profile survives. Call RestoreUpgradeAsync after StorageReady and device indexing. It resolves the named grid, definition and cell for both blocks. A missing or ambiguous match refuses restoration. ForgetUpgrade deletes the profile. RemoveUpgradeAsync clears the live slot. For permanent removal use both. Profiles are local to this mod and world.

Block.TryToggleAsync uses a checked power write. Block.TrySetThrustOverrideAsync compares the expected live fraction before setting a 0 to 1 value. Thrusters without individual permissions require local grid ownership and build permission. Block.TrySetCockpitOptionsAsync compares both current options before changing target-based gyro or the stall warning. Read DeviceInfo.CockpitOptions for the expected snapshot. Test changes on a secured grid.

## Production upgrades and resource flows

```csharp
var installed = await api.InstallUpgradeAsync(id, new(UpgradeSlot.Speed, 1.5m), ct);
if (installed)
{
    try { api.Log((await api.ReadProductionAsync(id)).ToString()); }
    finally { await api.RemoveUpgradeAsync(id, UpgradeSlot.Speed); }
}
foreach (var type in api.GetResourceKinds()) api.Log($"{type.Name} {type.RateUnit}");
var watch = api.WatchResources(id, TimeSpan.FromMilliseconds(500),
    change => api.Log(string.Join(", ", change.After.Inputs)));
```

Dispose the watch when done. GetResourceReadings returns the latest input and output sample or null. GetResourceOutputs lists producer nodes. GetResourceSupply reads the distributor. Electricity uses MW and fluid rates use litres per second. The older ProductionState fields RequestedPower and CurrentFlow are raw kW. Polling can miss short transitions. Flow may lag a demand change. Treat wall-clock integration as an estimate.

GetProductionUpgrades lists slot owners. Install requires a local authorized converter. Speed and Yield factors must exceed 1 and cannot exceed 10. Power accepts 0.1 up to but excluding 1. Power scales the active rated request at sampling time. It does not cap the instantaneous peak. Reinstalling the same slot replaces its factor relative to baseline. Another mod cannot take the slot. Removal and cleanup on owner cancellation restore the converter settings. Avoid direct production writes while modules are installed.

Stock targets, fleets and production schedules include the installed yield factor when estimating batches. A batch already underway can change output when a module changes. Base recipes, external overrides and indivisible output rounding can differ from observed totals. Recheck inventories after completion.

## Live docking and recovery

```csharp
var monitor = api.WatchDocks(factoryGridId, TimeSpan.FromMilliseconds(500),
    change => api.Log($"Supplier {change.Pair.LocalGrid} connected={change.Connected}"));
var checks = await api.ValidateProductionPathsAsync(plan, ct);
foreach (var leg in checks.Where(p => !p.Connected))
    api.Log($"Missing {leg.Leg} at {leg.BlockId} on grid {leg.GridId}");
```

Keep the monitor alive for the session. Dispose it when no longer needed. The first snapshot is the baseline. Sampling can miss a complete cycle between ticks. A disappearing grid also removes its dock from the snapshot. Read GetInboundDocks for current pairs.

RequestDockAsync(connector, peer, connect, ct) requests a real latch or release from the local single-player server. Pass the observed ReadyBlockId to connect or OtherBlockId to release. A true result means the request was issued. Confirm with GetConnectorPair or WatchDocks. This does not pilot a ship. Secure both grids before releasing.

FindDockPathAsync(pair, source, destination, ct) restricts the native graph search to one directed bridge. ValidateProductionPathsAsync checks the configured stages even when the order is satisfied. Filters, access, stock and capacity still apply at transfer time. With RequirePhysicalPath enabled, NoInputPath and NoOutputPath hold the stage before it requests more ingredients. NoDockPath means a physical route is missing. DockChanged means no eligible supplier was found. SupplierOffline reports an unresolved saved supplier or a changed automatic grid.

## Multiple suppliers

Call `api.GetInboundDocks(factoryGridId)` to list reciprocal connections directed into the factory. Choose one pair for each permitted source. The grid IDs must be distinct.

```csharp
var line = plan with {
    RequirePhysicalPath = true,
    Supplier = null,
    Suppliers = [
        new ProductionSupplier(pairA, cargoA, [steel], [stageA], 1) { AutoDetect = true },
        new ProductionSupplier(pairB, cargoB, [steel], [stageB], 1) { AutoDetect = true }
    ]
};
var preview = await api.RunScheduleAsync(line, token: ct);
```

The legacy Supplier and Suppliers share a limit of eight grids. AutoDetect permits a replacement dock between the same two grids. It never attaches hardware. A disconnected, loaded supplier can rejoin on the next pass. A missing saved block, grid split or merge still requires inspection. Balance favors available material, ready output and staged inputs. It subtracts pending production and shares remaining batches among idle producers. The starting grid rotates after queue or resupply. Each tick issues at most one action. Batch counts and material quantities can differ.

CreateProductionControls returns a disposable panel controller. Call TryOpen on request, check HasCursor and call Close to release input. DwellEnabled is optional. Use a single panel per active HUD.

## Cross-grid production

A ProductionSupplier adds one upstream grid to an existing ProductionSchedule. Use the connector on the supplier side. The other end must be on the schedule's grid. SupplyDesk shows the complete [example](SE2SDK/Examples/SupplyDesk.cs).

```csharp
var pair = api.GetConnectorPair(outboundId)
    ?? throw new InvalidOperationException("Dock the supplier first");
var linked = plan with {
    Supplier = new ProductionSupplier(pair, new(supplyCargoId, 0),
        [steelPlate], [new(smelterId, steelRecipe, steelPlate, 4)], ReserveMW: 1)
};
var preview = await api.RunScheduleAsync(linked, token: ct);
// Save only after StorageReady and explicit opt-in.
api.SaveSchedule("line", linked, paused: true);
var job = api.ResumeSchedule("line", TimeSpan.FromSeconds(1),
    report => Volatile.Write(ref latest, report));
api.PauseSchedule("line", false);
```

Declare the steel plate stage on the supplier only. The home stages consume that import. The scheduler sends available stock first and makes missing stock on the supplier if configured. An empty supplier stage list allows stock transfers alone. Only listed imports can cross the chosen physical path. A changed dock holds imports. Each tick can act on one grid or transfer one item type across grids. Other orders can proceed while a machine waits. The dashboard power reading is for the home grid.

On future StorageReady events call LoadSchedule and start one ResumeSchedule worker for each saved plan. Dispose the worker before replacing its plan. RemoveSchedule forgets the order. Pausing previews future actions and leaves in-flight transfers and existing queues alone. Stable addresses require a unique grid name, cell and block definition combination. Missing or ambiguous factory and pinned addresses show Unbound at startup. A changed factory or pinned binding stops the job with TopologyChanged. Automatic suppliers are resolved independently. A missing one can join later. A replacement with different runtime IDs or a changed grid revision is excluded for the rest of that worker's lifetime. After a world reload, the worker rebinds saved addresses to new handles and recalculates deficits from live inventories and queues. Inspect and rebind it explicitly.

In WorldLoaded use `api.AddProductionDashboard(() => latest, () => paused, Pause)`. The callback receives the desired pause state. Write it with PauseSchedule and update the local flag. The read-only single-argument overload remains available.

## Production scheduling

Call `api.GetConnectorPair(localConnectorId)` to inspect an attached, reciprocal pair. Pass it to `await api.RouteConnectorAsync(pair, source, destination, item, amount, preview: true, token: ct)`. Repeat with preview false to move. Both grids must be editable. The simulation checks the pair again and looks for a directed physical path through those exact blocks. Reacquire the pair after undocking. A changed pair can return DockChanged, lost endpoints can be unavailable and a lost source can throw InvalidOperationException. This API leaves connector state alone.

```csharp
ProductionSchedule plan = new(gridId, buffer, destination,
    [new(smelterId, steelRecipe, steelPlate, 8),
     new(assemblerId, heavyRecipe, heavyPlate, 2)],
    [new("Heavy plate", heavyPlate, 6, 80)], ReserveMW: 1);
var preview = await api.RunScheduleAsync(plan, token: ct);
// Inside WorldLoaded, with a ProductionReport? field named latest
var hud = api.AddProductionDashboard(() => Volatile.Read(ref latest));
var job = api.ScheduleProduction(plan, TimeSpan.FromSeconds(2),
    report => Volatile.Write(ref latest, report));
```

Use item and recipe GUIDs from RecipeCatalog. Bind one recipe per product and up to 64 stages and 64 distinct orders on one grid. The buffer holds raw materials and intermediate stock. Supply imported ore separately via connector routing. Set RequirePhysicalPath for strict conveyor checks. Each pass follows missing inputs down to the first actionable stage. Higher numbers run first, ties follow declaration order, and a blocked order yields to other work. The scheduler performs at most one feed, enqueue or delivery per pass. Preview reports that next action. A busy machine keeps its queue. Outputs can drain while power is low.

ReserveMW protects measured electrical headroom after allowing for the selected machine's additional demand. Missing samples, unmet required inputs and insufficient headroom hold new work. This is a snapshot, with no exclusive claim over power or stock. Monitor OrderReport for the selected machine, missing item and shortage. The HUD shows the first five orders. Dispose the job and HUD when finished. Rebind after a topology change or world load. See [ProductionDesk](SE2SDK/Examples/ProductionDesk.cs) for command handling.

## Production fleets and network routes

`FindNetworkPathAsync` traverses enabled edges and reciprocal native links. Identify each hop by both GridId and Node. The graph is a snapshot. `RouteNetworkAsync` rechecks a path, permissions, inventory relationship, capacity and item filters. It defaults to preview. Use the live result's Moved value.

```csharp
var route = await Api.FindNetworkPathAsync(source, destination, token);
if (route != null)
{
    using var claim = await Api.ReserveInventoryAsync(source, item, 10, TimeSpan.FromSeconds(15), token);
    if (claim != null)
    {
        var plan = await claim.TransferAsync(destination, 10, token: token);
        if (approved && plan.Steps[0].MassLimitedAmount >= 10)
        {
            var moved = await claim.TransferAsync(destination, 10, preview: false, token: token);
            Api.Log($"Transferred {moved.Moved}, reserved balance {claim.Remaining}");
        }
    }
}
```

Claims cover source units only for up to five minutes. RouteAsync, GridStock transfers, stock automation and network routes respect them. Player actions, native machines and direct inventory edits or legacy transfers can still consume stock. Release unused units with Dispose. Claims expire on world or mod shutdown. Re-read on refusal. Never persist claims or runtime IDs.

`Api.PlanIngredients(product, quantity, available, recipeByProduct)` takes item GUIDs mapped to available quantities and a second dictionary mapping each craftable product to its chosen recipe GUID. Use RecipeCatalog.Producing to inspect alternatives. Include the final product's recipe. Unmapped deficits appear in Missing. Runs are in dependency order and include the whole plan even if supplies are short. The planner consumes existing stock and credits byproducts. Cycles, unsupported recipes and excessive expansion fail. It assumes base recipe yields and never edits queues.

For one named grid call `await Api.BalanceStockAsync(rule, machineIds, token: token)` to preview. Pass preview false for one live pass. Use a shared supply slot, a dedicated destination slot and one to 32 compatible machines. The scheduler counts ready output and active and waiting batches for the selected recipe, prioritizes delivery, then divides remaining batches among idle machines in input order up to the per-machine cap. It stages one ingredient or submits work per machine per pass. Stock and queues are sampled separately. Other writers, recipe bonuses and incomplete deliveries can affect the result. Avoid competing rules.

After explicit opt-in call `Api.SaveProductionProfile("line", rule, machineIds)`. Start a live worker with `Api.ResumeProduction("line", TimeSpan.FromSeconds(2))`. Keep its IDisposable handle and dispose before replacing it. On subsequent loads use StorageReady, check LoadProductionProfile and resume once. Quick Start must acquire a save ID first. Blocks resolve by exact grid name, minimum cell and definition. An ambiguous or missing address waits for streaming. A change after binding stops the worker. RemoveProductionProfile forgets the saved configuration. Dispose the worker separately. See Examples/FleetManager.

## Conveyor paths, events and automatic stock

Use `await Api.FindConveyorPathAsync(gridId, source, destination, token)` to search one native conveyor graph. The search uses breadth-first traversal. Paths count nodes, including the endpoints. A filter marker identifies a node with filtering. Check item eligibility and capacity separately through a transfer preview. Related inventories can exchange items even when the graph exposes no physical edges.

`InventoryBatchChanged` groups slot changes from one native block signal. It includes grid ID, block ID and signed per-item deltas. A transfer can emit separate source and destination signals. Avoid counting both batch and individual InventoryChanged events. Keep callbacks short and schedule work outside the signal.

```csharp
var target = new StockTarget(recipeGuid, productGuid, 20, BatchLimit: 2);
machine.SaveStockTarget("plates", target);
var rule = new StockRule(machine.Info.GridId, supply, destination, target);
var next = await machine.RunStockRuleAsync(rule, token: token);
Api.Log(next.Status);
```

Set `RequirePhysicalPath = true` on a StockRule to require an enabled path before feeding or delivering. The default follows the game’s inventory permissions. A machine at a unique location on a named grid in a saved world can use `machine.LoadStockTarget("plates")`. Rebind inventory keys every session. The target counts the destination slot only. Use dedicated storage for each product. One pass can deliver available output, stage one missing ingredient, or enqueue work on an idle machine. The calculation uses base recipe amounts and installed yield upgrades. Byproducts, capacity and external changes can affect subsequent steps. A pass is not a transaction across inventories. Staged materials remain if stopped.

After player approval call `machine.AutomateStock(rule, TimeSpan.FromSeconds(3), step => Api.Log(step.Status))`. Keep and dispose the returned handle. Each pass waits for the previous one. Choose one rule per machine to avoid contention. A detected split or merge invalidates both grid revisions and stops affected jobs on their next pass. Handle `Api.LogisticsChanged` to rescan both IDs and ask before rebinding. IsSplit distinguishes a split from a merge. MatchingGeometry is inferred and can also describe an exact cut and paste. GridStock.IsCurrentGrid checks the world and observed grid revisions only. Live counts and connections still require rechecking.

## Grid logistics

Use a current grid ID from `Api.GetBlocks()`. Read a fresh snapshot before each decision. This example assumes the player has chosen different source and target blocks, an item GUID and a positive amount.

```csharp
var stock = await Api.ReadGridLogisticsAsync(gridId, token);
if (stock.Bins.TryGetValue(source, out var bin) && bin.Peers.Contains(target)
    && bin.Items.GetValueOrDefault(item) >= amount)
{
    var plan = await stock.TransferAsync(source, target, item, amount, token: token);
    if (confirmed && plan.Steps[0].MassLimitedAmount >= amount)
    {
        var result = await stock.TransferAsync(source, target, item, amount, false, token);
        Api.Log($"{result.Steps[0].Status}, moved {result.Moved}");
    }
}
```

Totals cover all scanned inventories on that grid, including isolated slots. Peers indicate mutual native reachability within the grid. Filters, access and capacity still apply. Use RouteAsync for cross-grid routes. Preview reserves nothing. The checked write compares both counts of the chosen item on the simulation thread. Stale means neither inventory was changed by this request. Rescan after a move or refusal. A route may move less than requested. Missing sources or lost access can throw. Cancel work on unload.

For an assembler, call `await block.EnsureQueuedAsync(recipeId, 3, token: token)` to plan a minimum of three batches. Pass `preview: false` to read again and append the deficit using an optimistic queue edit. Active and repeated waiting entries count toward the minimum (1-100). Ready means no addition was needed. Refused requires review. This targets pending work, so repeating after completion can create more products.

Poll `Api.GetGridResources(gridId)` with the scheduler. Electricity is in MW and fluid rates are in L/s. Headroom is available minus consumed. Shortfall is tracked demand above consumption, which can include battery charging. UnderfedBlocks lists local unsupplied consumers. Electricity can cover a connected group. Missing samples are unknown. Resource and queue reads are independent of the inventory tick.

## Native terminal groups

Use `Api.GetTerminalGroups(gridId)` to inspect groups. Names can repeat. Identify a group by grid ID and group GUID within the active world. The list refreshes about twice a second. Each entry includes the parent GUID, visibility, whether there are subgroups and all indexed block IDs including descendants.

```csharp
// gridId and memberIds come from the player's selection in the current world.
var created = await Api.CreateTerminalGroupAsync(gridId, "Dock lights", memberIds);
if (created is null) return;
var hidden = await Api.EditTerminalGroupAsync(created, "Port lights", visible: false);
if (hidden is null) return;
// For a temporary group only. The blocks remain on the grid.
bool removed = await Api.UngroupAsync(hidden);
```

Use 1 to 256 distinct, ungrouped, functional block IDs on one grid. Choose a nonblank name up to 64 characters without control characters. Writes require a local single-player owner with build permission. Blocks with individual permissions also require unrestricted access. The game thread verifies the current membership, name and visibility before changing or removing a root group without subgroups. Nested groups are read-only. A false or null result means the operation was refused or could not be confirmed. Re-read before retrying. A canceled token can throw OperationCanceledException. Never retain a snapshot across worlds.

Hiding a group changes terminal visibility only. Check `Api.CanApplyTerminalOperation` for each member before requesting an action. Group membership grants no permissions.

## Pick and place with native joints

RobotArm.Scara binds two parallel rotary joints and a vertical slide. X and Y describe the local arm plane in metres. Z is the slide position in metres. Use the same handles that belong to the controller's MechanicalRig.

```csharp
var arm = RobotArm.Scara(shoulder, elbow, lift, 5, 2.5, 4);
var grip = new MagneticGripper(plate);
var tool = new ToolAttachment(rig, plate.Info.GridId, grip, localTip);
if (!await tool.OperateAsync(true, payloadGrid, ct)) return;
var program = new MachineProgram()
    .Move("raise", arm.Reach(new WorldPoint(7.5, 0, 1.5)))
    .Move("carry", arm.Reach(new WorldPoint(6, 3, 1.5)))
    .Move("lower", arm.Reach(new WorldPoint(6, 3, .05)));
var result = await controller.ExecuteAsync(program, ct);
if (result.Completed && CanDeposit() && grip.Payload == payloadGrid)
    await tool.OperateAsync(false, payloadGrid, ct);
```

Provide a controller interlock checking grip, load, clearance and tool connection throughout motion. Confirm the pad is clear and the payload supported before release. Verify the release result and settled position before retreat. Commands can time out or be cancelled after reaching the game. Re-read the live connection before retrying. The magnetic device disables auto-lock before release if enabled. The local server checks the requested peer again before issuing a command. Plates without individual permission data require the local grid owner and build permission.

Implement IArmTool on a mod-defined end effector. Mount must be a live block on the selected wrist grid. The local tip offset is relative to the wrist grid origin in metres. ToolAttachment binds behavior to installed hardware. It does not spawn or exchange physical equipment. See the custom RangeProbe and ArmTransfer in StudioDiagnostics.cs.txt.

## Moving obstacles

ScanMovingObstacles returns current streamed bounds with grid velocity and a rotation allowance. MovingObstacle.Forecast expands the swept envelope for a chosen horizon up to five seconds. DynamicAvoidance.Replan searches for a route around those predicted bounds. Refresh from current measurements and stop if no route exists. Scan beyond the workspace to catch approaching objects. Acceleration, changing rotation rates, terrain and unstreamed objects require separate handling. The demo monitors tool clearance and plans a separate crossing path using the rising payload as an obstacle. It excludes its own grids and designated contact surfaces.

## Scanning and planning in three dimensions

```csharp
var region = new MotionBox(center, new WorldPoint(8, 8, 8));
var obstacles = api.ScanObstacles(region, rig.Grids);
var half = new WorldPoint(.15, .15, .15);
var route = SpatialPlanner.Plan(start, goal, half, region,
    obstacles.Select(o => o.Bounds), resolution: 14, token: ct);
```

All coordinates are world metres. ScanObstacles takes a snapshot of loaded blocks with known properties, using the world-aligned envelope of each rotated cell range. Exclude the machine's own grids. Re-scan when the scene moves. Terrain, characters, unloaded blocks and loose bodies are outside this index. Check relevant native physics rays separately. A clear scan cannot guarantee a clear scene.

SpatialPlanner searches a 26-neighbour lattice with 2–32 subdivisions per axis and at most 256 obstacles. The tool keeps its orientation and each straight segment sweeps the supplied box. Returned points include the goal and omit the start. A blocked endpoint, invalid region or missing route throws. Use a cancellation token and keep larger searches off the simulation thread. A route for the tool may still be unreachable or cause a link collision.

RotatingBox takes the local centre offset from a pivot and local half extents. Sweeps tests against a stationary MotionBox between two world pivot positions and System.Numerics quaternions. It uses linear pivot motion and shortest-arc rotation with at most 5° per interval. Conservative bounds can reject near misses. Sample frequently enough to represent curved pivot paths and rotations beyond 180°. Apply one guard per moving component.

## Custom graph actions

```csharp
var nodes = new NodeLibrary();
nodes.Register("Line.Ready", (node, token) => {
    token.ThrowIfCancellationRequested();
    return Task.FromResult(node.Argument == "deck" && deckReady.Read());
});
bool result = await graph.RunNodesAsync(nodes, ct);
```

Register every action ID used by the graph. Handlers receive the current node and a cancellation token. Validate the argument before using it. The editor supplies up to 128 characters. The loader treats action IDs as case-sensitive. Unknown IDs fail graph validation. See Examples/SpatialWatch for a read-only command and StudioDiagnostics.cs.txt for the physical ArmPick demonstration.

## Mechanical rigs and robotic arms

Discover a connected component once per topology. MechanicalRig traverses attached piston, hinge and rotor links in either direction, including loops, branches and parallel supports. Pass a block predicate as the second argument to restrict the traversal. Rebuild after detachment. This preview supports 1–16 native drive joints. Use the block handles returned by the rig when constructing axes.

```csharp
var rig = new MechanicalRig(baseBlock);
var shoulder = new MachineAxis("shoulder", rig[shoulderId], .3f);
var elbow = new MachineAxis("elbow", rig[elbowId], .4f);
var arm = RobotArm.Planar(shoulder, elbow, 2, 1);
var machine = new ProtectedMachine(rig.Assembly, 5000, ReadMassKg, Inspect);
var targets = arm.Reach(new WorldPoint(1.5, .75, 0));
var result = await machine.ExecuteAsync(new MachineProgram().Move("place", targets), ct);
```

Planar assumes parallel revolute joints and zero angles along +X. LiftTurn accepts multiple parallel lifts and a turntable. Supply a custom RobotArm inverse function for other arrangements. Check the entire linkage, joint limits, units and calibration before movement.

## Swept contact and path planning

MotionBox.Contact returns the earliest normalized contact time for two translating axis-aligned boxes. SweepGuard.Check tests between successive samples and latches on contact. Call it inside the controller's Inspect callback and return MachineFault.Obstruction on false. CheckAhead also tests caller-supplied predicted endpoints. Reserve space for sensing latency and braking. Reset the guard only after clearing the hazard. The test rig temporarily bypasses its synthetic zone for supervised recovery.

MotionPlanner.Plan takes start, goal, moving half extents, a bounding box and obstacle boxes, all in one frame. It checks direct visibility, then uses an eight-neighbour A* grid and shortcuts clear segments. It returns targets including the goal and excluding the start. It throws for obstructed endpoints or no route at the selected resolution. Use a fixed Z, 2–64 subdivisions and at most 128 obstacles. Supply conservative extents and replan for changed obstacles. This is a bounded XY planner. Rotations, curved paths and whole-machine collision geometry need separate bounds. The diagnostic plans in angle and height coordinates, with separate margins for each axis.

## Node graphs

ControlGraph.RunAsync accepts a dictionary of named asynchronous actions. Each action receives a cancellation token and returns a boolean. True follows Next and false follows Otherwise. An unwired output returns that boolean. Validate rejects cycles, dangling edges, duplicate IDs, unknown actions and disconnected nodes before execution. Graphs are limited to 64 nodes. Route every physical action through one ProtectedMachine and check its result. See SE2SDK/StudioDiagnostics.cs.txt for the four editor bindings.

## Sensors, conditions and collision checks

```csharp
var loaded = MachineSensor.Threshold("load", ReadMassKg, 800, 900);
var gate = new MachineSensor("closed", ReadGateClosed);
var ready = loaded.And(gate);
var sequence = new MachineProgram()
    .WaitFor("ready", ready.Read, TimeSpan.FromSeconds(5))
    .RequireClear("path", ReadWorldBeams)
    .MoveIf("advance", ready, slide.At(.5));
var result = await controller.ExecuteAsync(sequence, ct);
```

Threshold starts false, rises at 900 kg and stays true until 800 kg or lower. Reuse the instance. Combine fast synchronous sensors with And, Or and Not. MoveIf evaluates once on entry. False skips that step and can still yield a completed program. All targets undergo preflight, even conditional ones. Supply continuous safety conditions through the ProtectedMachine interlock.

ReadWorldBeams returns 1–32 CollisionBeam segments in world metres. DetectCollisionAsync returns the nearest native hit measured from each beam's origin. RequireClear latches Obstruction for any hit, including the machine itself. Place beams outside the moving body. Sampling is sequential and runs once per clearance step. Gaps between rays and obstacles entering later can be missed.

## Inverse kinematics

Kinematics.SolveArm(2, 1, 1.5, .75) returns shoulder and relative elbow angles for two links in a local XY plane. Pass reverse set to true for the opposite elbow. Kinematics.SolveLift(1, 4, x, y, z) maps a target on a one-metre radius to height and angle with positive rotation from +X toward +Z. Supply your own frame conversion and check joint limits. Both solvers reject unreachable targets. MachineWaypoint.Resolve uses a unit reference circle to specify heading for the editor. This does not require a physical arm of that length.

## Coordinated mechanical programs

Use live blocks from the same world. Bind one controller per connected mechanism and share it with all commands, controls and interlocks. For example, given two pistons driving the same platform and a rotary joint mounted on it, the mod can define the following sequence.

```csharp
var assembly = new AxisAssembly(left, right, table);
var machine = new ProtectedMachine(assembly, 20000, ReadDeckMassKg, CheckInterlocks);
var a = new MachineAxis("left", left, .35f, .006);
var b = new MachineAxis("right", right, .35f, .006);
var turn = new MachineAxis("index", table, .4f, .004);
var cycle = new MachineProgram()
    .Move("present", a.At(.5), b.At(.5), turn.At(Math.PI / 9))
    .WaitFor("clear", IsClear, TimeSpan.FromSeconds(2))
    .Move("park", a.At(0), b.At(0), turn.At(0));
var result = await machine.ExecuteAsync(cycle, ct);
if (!result.Completed) api.Log($"Stopped at {result.Step} with {result.Fault}");
```

Supply fast thread-safe callbacks returning measured kg, a MachineFault and a boolean sensor state. Use metres for piston targets and radians for rotary joints. Speed caps use the same units per second. The last constructor argument is absolute tolerance. Each move preplans a common duration, reads feedback between bursts of up to two seconds and requires two readings in tolerance. Unrestricted rotary joints use shortest travel. Each step has a 32-pass correction budget. Keep coupled axes together and monitor skew in your interlock.

Programs support 1–16 connected joints and up to 128 unique steps. Include at least one move. Finish building before execution. The controller preflights all targets, monitors interlocks and rejects overlapping commands. A sensor timeout latches SensorTimeout. Fix the cause and call TryReset before retrying. EmergencyStop interrupts a running sequence. Caller or world cancellation can throw OperationCanceledException. Stopping leaves the axes where they stopped. Rebind on topology changes. No collision planning, hydraulic accounting or wear calculation is implied by a move.

## Serviceable machinery

Keep one ServiceDamage instance per component. Supply a stable, nonempty service serial and call RestoreAsync once when binding the owned block. The saved command is replayed only on a clean shape. Read HitPoints on the returned DeformationReading for the live native health sample.

```csharp
var rod = new ServiceDamage(piston, serial);
await rod.RestoreAsync(ct);
// Run this part for each load sample from your machine.
var hit = await rod.ObserveAsync(stressMPa, yieldMPa, .03f, .02f, ct);
if (hit != null) api.Log($"Overload requested {hit.HitPoints} HP damage");
```

The first sample at or above yield requests a dent (up to 50 mm) and optionally up to 10% of current health. Actual health loss depends on the game and damage filters. A recorded dent suppresses repeat hits until RepairAsync confirms residual displacement within 0.01 mm. Straightening does not replace lost HP. Inspect a mismatched shape before continuing. Serialize calls on each instance.

Create `new LeakSpray(pipe, leak.AreaMm2)` during discharge. Dispose it when the leak ends. The animated client overlay draws through geometry. Fluid loss comes from a separate call to HydraulicStation.LeakAsync.

Register `new MaintenanceTerminal(lead, journal, station, pipeDamage, controller, stock, spareId, rod)` for the selected lead block. The optional rod takes priority for straightening. Refresh readings after a repair. Keep the registration until teardown and dispose it on world unload. See the working bindings in SE2SDK/StudioDiagnostics.cs.txt.

## Deformation, service history and leaks

Use one MaintenanceLog per machine in a saved world. Supply a stable serial when two builds might occupy the same location. Storage is scoped by mod, world, grid name, minimum cell, definition and serial. Renaming or moving a grid's block can change its key. Save rollback does not roll back the external journal. Keep the settings folder with your save backups.

```csharp
var log = new MaintenanceLog(lead, serial);
var prior = log.Read();
var life = prior.Life;
var leak = new HydraulicLeak(10); // opening in mm²
var lost = await station.LeakAsync(leak, 20, TimeSpan.FromSeconds(1), token);
if (lost > 0) log.Record(ServiceAction.Leak, litres: lost);
```

Call LeakAsync for each simulated interval while a fault is active. It consumes measured reservoir stock. Use the scheduler, account for elapsed time, and combine small increments before rounding to millilitres. Inspect the station and the journal's Leaking flag before moving. After isolating the machine, repair the component and use ReplaceSealAsync with a stocked inventory and spare item ID. A successful call consumes one spare and records the replacement. RefillAsync draws from connected stock. Verify the balance before resetting a controller. Inventory edits and journal writes are separate. Reconcile both after interruption.

Log completed strokes with `log.Record(ServiceAction.Stroke, sample.Life)`. Values must be cumulative. Record RodReplaced only after a real replacement. This archives the retired rod and clears its counters. The journal keeps the most recent 128 entries and cumulative fluid loss.

DentAsync moves interior grid bones down the grid's Y axis by at most 50 mm. Use InspectDeformationAsync to read the centroid shift. StraightenAsync reverses a matching recorded dent in the same session or requests the native block reset. Always check residual offset after simulation updates. Native reset may leave deformation behind. Shared bones can affect neighbouring geometry. Use GrindAsync and WeldAsync separately for construction changes. Straightening does not restore hit points.

## Dedicated hydraulic parts and rod service life

Each new lift project exposes Parts, Rod, Tank and Circuit on its generated machine class. Replace CargoLiftMachine with your project's class. Supply the four blocks of a single station on the same grid, including its pipe. Fill the reservoir using Parts.Fluid and keep the chamber empty initially. The generated fluid is a divisible inventory item. The native pump consumes its configured power even at idle while enabled.

```csharp
var station = CargoLiftMachine.Parts.Bind(stationBlocks, (decimal)CargoLiftMachine.Tank.Capacity);
if (station.Inspect() != MachineFault.None) return;
var model = CargoLiftMachine.Rod;
RodLife life = default; // Load the previous value for an existing rod.
var sample = model.Advance(life, 50_000, 86_000, 1, 4, 8.71);
life = sample.Life;
if (sample.Fault != MachineFault.None) controller.Trip(sample.Fault);
```

Keep a separate RodLife per actuator. Save that value with your mod's per-block settings if it should survive reloads. StructuralLife has no automatic damage or repair side effects. Use Evaluate(life, forceN) during motion. Call Advance once for each measured segment with minimum and maximum signed axial force in N, cycle count, absolute sliding distance in m and pressure in MPa. Pass zero cycles when measuring wear alone.

Axial stress is absolute force divided by cross-sectional area in mm². Fatigue accumulates cycle count divided by reference life, multiplied by the stress range ratio raised to the fatigue exponent (default 3). Wear accumulates distance divided by rated travel, multiplied by pressure divided by rated pressure. Fractions reaching one trip the controller when returned by the inspection callback. Ratings are illustrative mod parameters. This model omits buckling, bending, heat, impact and uneven load sharing.

## Protected machinery

Keep one controller for each mechanism. Use the same instance from your stop button, command handlers and motion code. These are software interlocks for the simulation. Raw joint commands bypass them.

```csharp
var group = new AxisAssembly(left, right, rotor);
var station = new HydraulicStation(motor, reservoir, chamber, iceId, 100m);
var machine = new ProtectedMachine(group, 20_000,
    () => api.GetGrid(deckId)?.Physics?.Mass ?? double.NaN, station.Inspect);
bool reached = await machine.PositionAsync(rotor, Math.PI / 3, .00025, token: token);
if (!reached) api.Log($"Position failed with {machine.Fault}");
```

Bind motor and two connected cargo vessels on the same grid. Fill the first with 100 units of a divisible commodity and leave the second empty. Check station.Inspect before planning. Call station.CommitAsync(stroke, token) only after measuring a complete stroke. It transfers the net displacement to 0.001 units and waits for inventory confirmation. Stop and reconcile both vessels after an interrupted transfer. Reserve these inventories for one controller.

PositionAsync uses absolute radians and checks two settled samples. Unlimited rotors take the shortest route. Limited joints respect their bounds. Feedback uses bounded pulses and can fail to converge. No position hold is applied after success. Use machine.DriveAsync for timed coordinated motion. The kg limit applies to the measurement you provide, so include every moving payload you want protected.

Call machine.EmergencyStop() to cancel all active leases on that controller. Await the move and check the joint readings before recovery. Motion cancellation takes effect on simulation updates and cannot brake free bodies. The first fault stays latched. After resolving it, call TryReset while idle, remeasure and issue a new command. Rebuild the assembly if the original grid or head identities change. A custom inspection callback can return MechanicalFailure on excessive skew or other detected damage. Keep it fast and synchronous.

## 0.32 shared platforms and hydraulic networks

Use AxisAssembly for connected pistons, hinges and rotors across grids. SharedPlatform checks for separate heads on the same moving grid. Construct the assembly after the heads are indexed. Intact detects changed peers, detachments and grid changes. A lift with a rotor uses one assembly for the supporting pair and a second including the rotor to coordinate the complete mechanism.

```csharp
var supports = new AxisAssembly(left, right);
if (!supports.SharedPlatform) return;
var pump = new HydraulicPump(20, 1200, 250);
var network = new HydraulicNetwork(pump);
var tank = new HydraulicReservoir(100, 100);
var cylinder = new HydraulicCylinder(100, 40, 20, 1200);
var leg = new HydraulicBranch(cylinder, 4, loadedMassKg * gravity / 2);
var stroke = network.Plan(tank, leg, leg);
var axes = new[] { left, right };
if (stroke.Seconds > 28) return;
for (int i = 0; i < axes.Length; ++i)
    if (!await axes[i].SetPistonForceAsync((float)stroke.Outputs[i].ForceLimit, token)) return;
var moves = axes.Select((axis,i) => new AxisDrive(axis, (float)stroke.Outputs[i].Velocity));
bool completed = await supports.DriveAsync(moves,
    TimeSpan.FromSeconds(stroke.Seconds + 1), () => supports.SharedPlatform, token);
```

This example assumes idle pistons with travel limits already set to 0–4 m. Pass measured mass in kg and gravity in m/s². Verify positions and measured travel before carrying stroke.TankAfter into the next plan. A drive returning true means the timed commands completed. A blocked piston can still fall short. Force limits persist. Stop and remeasure after any partial move.

Plan accepts up to 16 pumps and 16 cylinder branches. Use positive travel in metres to extend and negative to retract. Supply positive resisting loads in newtons. Parallel pumps share a pressure manifold and a return tank. The highest load divided by its effective piston area determines demand. The lowest relief or cylinder rating limits pressure. Each pump is limited by rated L/min and available kW. Proportional flow allocation synchronizes branches. Rod displacement changes tank volume. The ideal model omits line losses, inertia, leakage, heat, cavitation and fluid compressibility.

DriveAsync uses m/s for pistons and rad/s for rotary axes. Commands must target unique members. A false interlock, lost joint, cancellation or rejected drive cancels peer leases. Use a short, nonblocking interlock reading snapshots. The SDK's StudioDiagnostics.cs.txt includes the full Survival test and command checks.

## 0.31 live diagnostics

In a mod derived from SE2Mod, use `Api.Trace($"Running on {Api.DebugInfo.Runtime}")` to include the caller file name, line, method and activation ID in SE2ML.log. DebugInfo samples Instance, ProcessId, Runtime, Attached and nullable WorldId. Check Instance to distinguish a replacement from a second callback. A debugger can attach or detach between samples.

The [live development guide](SE2SDK/README.md#live-development-in-031) covers breakpoints, automatic rebuilds, example projects and packaging.

For a standalone project, follow the SDK README. The `se2mod` template includes a reference and XML documentation. A direct project reference is also supported inside the repository.

## Start with a native mod

```csharp
using SE2ML;

public sealed class PowerReport : SE2Mod
{
    protected override void OnWorldLoaded(WorldInfo world)
    {
        var batteries = Api.FindBlocks(new BlockQuery { Kind = DeviceKind.Battery, Working = true });
        Api.Log($"Working batteries at world load: {batteries.Length}");
    }
}
```

Use exactly one public entry point. Replace the template's Entry class if you use the example above. Existing IMod implementations continue to work. OnLoad runs once per mod instance. OnWorldLoaded runs on world entry and when enabling a mod during play. The host cancels world work before OnWorldUnloaded. OnUnload ends the mod instance.

FindBlocks combines all supplied filters and returns an immutable list of handles. An omitted filter matches any value. Device kind is independent of display language. Name and GridName match exactly ignoring case. Working requires a known state. Optional GridId, DefinitionId and HasInventory filters avoid unnecessary device checks. Read block.Device and block.Inventories for current cached values. Missing inventory data can indicate that sampling is still in progress. Keep handles in the current world only.

## Build from source

Build with .NET 9 and PowerShell 7. Reference Api/SE2ML.csproj. A mod needs one public IMod with a parameterless constructor. Any author can build a mod. Load only trusted code. Mods have the permissions of the game process.

## Try the sample

With SE2 closed and $game pointing at the installed Game2 folder, run

```powershell
dotnet build StationTools -c Release
$mod = (Resolve-Path StationTools/bin/Release/net9.0/StationTools.mod.dll).Path
./Test-Loader.ps1 -Native -Launch -DeveloperConsole -GameDir $game -ModPath $mod
```

Load a local save. Press F8 and enter `station`, `blocks refinery` and `terminal <id>` using a result from the current world. The [sample](StationTools/StationTools.cs) adds a log button to every block. Green Station refineries get a watch toggle and stock threshold when storage is ready. Click Apply for each edited value. The sample logs low stock every ten seconds while watching. Its demonstration count adds the amounts in all stacks regardless of item type. It does not order, transfer or produce items.

Omit -DeveloperConsole for normal play without these windows. The mod, scheduler, settings and game events still work.

## Work with blocks

```csharp
using SE2ML;

public sealed class RefineryWatch : IMod
{
    public void OnLoad(ModContext api)
    {
        api.WorldLoaded += world =>
        {
            var targets = api.Blocks("Refinery", "Green Station").ToArray();
            api.Every(TimeSpan.FromSeconds(10), async token =>
            {
                foreach (var block in targets.Where(b => b.Exists && b.Info.HasPower))
                {
                    var state = await block.PowerAsync().WaitAsync(token);
                    api.Log($"{block.Name} #{block.Id} working={state.Working}");
                }
            });
        };
    }
}
```

`api.Blocks(name, grid)` returns all matches. Both parameters are optional. Matching uses case-insensitive exact definition display names and grid names from the block index. Duplicate names are normal. `api.Block(id)` returns null on a miss. IDs last for one session. `Info` is an indexed snapshot. Use `InspectAsync()` for a fresh read and check `Exists` before work on a retained handle. Subscribe to BlockAdded and BlockRemoved for changes to the target set.

Use `PowerAsync`, `SetEnabledAsync`, `ProductionAsync`, `SetProductionAsync`, `CraftingAsync`, `QueueAsync` and `InventoriesAsync` on supported blocks. Inventory reads currently scan the whole world. Use a single `api.ReadInventoriesAsync()` and group its output for bulk operations. Game access is for local server sessions. Keep callbacks short, avoid blocking on Tasks and handle disappearing blocks.

## Events and scheduled work

Register event subscriptions in OnLoad. One mod instance can see many worlds.

```csharp
api.InventoryChanged += e => api.Log($"{e.Inventory} {e.Name} delta={e.Delta}");
api.PowerChanged += e => api.Log($"#{e.BlockId} working={e.After.Working}");
api.ProductionCompleted += e => api.Log($"#{e.BlockId} recipe={e.Recipe}");
```

- Inventory changes come from the native items-changed signal. Deltas are signed and slot-specific. A transfer can yield multiple changes.
- Enabled, working and supplied are separate native signals. One power action can produce several notifications.
- Production completion is inferred. The detector requires a unique recipe whose ingredient and product item IDs match the consumed input and added output during one inventory signal. It reports at most one matching recipe per batch of changes. A pause alone never counts. Coalesced recipes and ambiguous signatures can be missed. Coincident transfers can imitate a craft. Use it for monitoring and confirm state before any consequential action.

Use `api.After(delay, callback)` for one execution or `api.Every(period, callback)` for an independent repeating job. Schedule from a loaded world. Timing is wall clock on a worker thread. The first run follows the delay. Each subsequent delay starts when the previous invocation finishes. Different jobs can run concurrently. Dispose the returned handle to cancel. Unhandled job exceptions are logged and end that job. World detach, disable and reload cancel the token. Honor cancellation, especially before writes. Already dispatched operations can finish.

## World and block settings

```csharp
api.StorageReady += world =>
{
    int count = api.Settings.Read("visits", 0);
    api.Settings.Write("visits", count + 1);
};
```

Use `block.Settings.Read("threshold", 10)`, `Write` and `Delete` for a block. StorageReady follows WorldLoaded when the save container is known. Unsaved worlds may have no storage. Settings use local JSON files below `%LOCALAPPDATA%\SE2ML\Settings` keyed by mod ID and save container. Keys are hashed for path safety. Files are replaced atomically. Store simple serializable values. Reads and writes are synchronous and missing keys use the supplied fallback.

Block settings are tied to grid name, minimum cell and definition. A replacement at the same location inherits the setting. Ambiguous matches are rejected. A grid rename or split can change the key after the index refreshes. Save As can change the world key on the next load. Settings are local to this computer and separate from the game save.

## Terminal controls

Register `api.Terminal.Button`, `Toggle` or `Slider` once in OnLoad. See StationTools for all callbacks. Each can take a final visibility predicate over the selected block. Sliders use inclusive integer bounds. Value readers are synchronous and action handlers take a cancellation token. The optional DevConsole renders the controls in an SE2ML window through `terminal` for the aimed block or `terminal <id>`. This does not modify Keen’s control panel. Reopen the panel after a reload. Controls from unloaded mods are rejected.

For panels whose fields depend on the selected block, keep the handle returned by `api.Terminal.RegisterPanel` and dispose it when that panel ends. The builder returns an ordered list of `TerminalWidget` objects. Each holds a `TerminalField` and an optional write callback. The window receives only values and IDs. On submission the host rebuilds the panel, checks the current block, registration, enabled state, range and choices, then calls the matching writer. Keep IDs stable and unique within the panel. For example, a per-world registration could look like this.

```csharp
var names = new Dictionary<long, string>();
IDisposable panel = api.Terminal.RegisterPanel(block =>
[
    new TerminalWidget(
        new TerminalField("note", "Inspection note", TerminalKind.Text)
        {
            Text = names.GetValueOrDefault(block.Id, "")
        },
        edit => names[block.Id] = edit.Text ?? "")
]);
```

These notes are in memory only. Supply a shared lock as the second argument if the callbacks share state with other threads. Panel callbacks run on the terminal worker. Avoid waiting for the game thread under a lock. A null writer makes a field read-only. `TerminalEdit.Value` holds the slider position, switch value or combo index. `Selected` carries list indices. `Text` carries textbox input. Keep choice keys stable even if the labels are localized. Call `api.Terminal.Refresh()` to flag open windows for refresh. Applying one field reloads the panel, including other edits that have not been submitted.

## Inventory, models, characters and recipes

These reads use world-scoped snapshots. Keep native IDs for lookups during the session and requery after an event. Empty results can mean the component is unavailable. Do not cache block handles or a character ID across a world change.

```csharp
void Inspect(SE2ML.ModContext api, long blockId)
{
    var catalog = api.RecipeCatalog;
    var machine = api.GetMachineRecipes(blockId);
    foreach (var inventory in api.GetInventories(blockId))
    foreach (var stack in inventory.Items)
    {
        api.Log($"{inventory.Key.Index} / {stack.Name} x {stack.Amount}");
        foreach (var recipe in catalog.Producing(stack.Definition))
            if (machine?.Recipes.Contains(recipe.Id) == true)
                api.Log($"{recipe.DisplayName} takes {recipe.Duration} per batch");
    }
    if (api.GetBlockModel(blockId) is { } model)
        foreach (var point in model.Dummies)
            api.Log($"{model.AssetName} / {point.Name} at {point.Matrix.M41}, {point.Matrix.M42}, {point.Matrix.M43}");
    if (api.Character is { } body)
        api.Log($"{body.Name} / {body.Motion} / {api.GetInventories(body.EntityId).Length} backpack slots");
}
```

- `GetInventories(entityId)` orders samples by native index. `GetInventory(new InventoryKey(blockId, index))` selects a native index directly. Stacks expose definition GUID, name, amount and mass per unit. Stack numbers apply to one snapshot. Use `GetAmount(guid)` to total multiple stacks. The sample includes mass, mass limit, optional stack limit, fill ratio and outgoing connections. A reported link alone cannot guarantee transfer. Continue to use the existing checked transfer API for writes.
- Initial contents and connections are captured before world-load handlers. Content events update samples before delivery. Connections refresh about once per second, with staggered content verification over five polls. Recheck after network changes. A replicated local backpack is sampled at most every 200 ms without inferred connections or change events.
- `GetModelForDefinition(guid)` uses unambiguous base block models with available metadata and models seen on placed blocks. `HasAssetBounds` distinguishes asset metadata from local block bounds. Dummies are named attachment points with local matrices. Construction stages use lower build thresholds. No meshes or textures are exported.
- `Character` is the local client body. It can be absent while loading, switching control or respawning. `IdentityId` identifies the player. `EntityId` identifies the current body. Check optional health, jetpack and seat fields before use. `GetEntity` and `GetEntities` also expose the body. Filter by `IsGrid` when enumerating grids.
- `RecipeCatalog` holds items, per-batch inputs and outputs, durations, categories and construction costs. `Producing(itemGuid)` includes alternative recipes and by-products. `Production` indexes unambiguous converter definitions by block definition GUID. `GetMachineRecipes(blockId)` exposes a placed machine's supported recipe IDs and native input and output slots. Base speed and efficiency come from definitions. Use the machine state sample for queue and batch readings.

## Inspect motion and the camera target

`ModContext` exposes read-only samples in metres, seconds, kilograms and radians. An indexed block shares the rigid body of its grid. Pass a block ID, grid **entity** ID or local character entity ID to `GetPhysics`. If you already have a grid, use `grid.Physics` directly.

```csharp
using var watch = api.OnHudBlockChanged(target =>
{
    if (target == null) return;
    var speed = api.GetPhysics(target.BlockId)?.Speed;
    var label = api.Texts.Get("TargetSpeed", "Speed");
    if (speed.HasValue) api.Log($"{target.Name}  {label} {speed.Value:F1} m/s");
    if (api.Specializations.TryGetValue(target.DefinitionId, out var spec) && spec is ThrustSpec jet)
        api.Log($"Rated force {jet.ForceNewtons:F0} N");
});
// Keep watch alive for the intended observation period.
```

Keep a subscription field if the method returns immediately. The camera target is the first occupied cell within ten metres. Reading `api.HudBlock` or registering a change callback requests updates every six client frames. Null means no current target. Construction and stockpile data arrive separately from the server. Check nullable amounts before treating a component as missing. The first known shortage is indexed by `MissingIndex`, with -1 for none known.

- `RaycastBlocks(from,to,gridId)` and `RaycastAllBlocks` operate on transformed 25 cm grid cells. Omit the optional grid ID to search all indexed grids. Disjoint cell groups preserve gaps. Results include entry position, normal, fraction and distance. The all-hits version returns the first intersection per block in distance order. `grid.RayCells` also traverses empty cells within the grid bounds.
- Use `await api.CastRayAsync(from,to,token)` for native scene collision queries. A result may have a null entity ID. Both this query and `GetGravitySourcesAsync(position,token)` require native services. They dispatch onto the server simulation and cancel at world exit. Await them without blocking the simulation. Per-generator gravity samples in m/s² precede receiver filters and multipliers.
- `PhysicsInfo.GetVelocityAtPoint(worldPosition)` adds the angular contribution about the centre of mass. Rotation requires a known centre. A body can have no mass data. Force and velocity writes are outside this interface.
- `api.Specializations` is keyed by definition GUID. It covers door, sensor, timer, cockpit, connector, piston, gyro, thrust, gravity generator, solar, wind, battery, tank, cargo, projectile weapon and warhead metadata. Inspect the type before reading ratings such as `BatterySpec.CapacityMWh`. Ammunition describes magazine defaults. Per-weapon overrides can differ.
- `api.Texts.Get(key,fallback)` checks the installed localization catalog. With no fallback, a missing key returns itself. `api.Texts.Select(translations,fallback)` selects from a mod's own culture dictionary. Read the current catalog again after switching languages.

## Input actions, workers and local messages

`api.GameControls` contains the live action names and bindings. Use `api.GetControlState(name)` to read Down, Pressed, Released and Value. A quick tap can report both edges in one update. Focus loss clears the tracked state. Action dispatch can follow raw key sampling, and the active gameplay context determines which bindings fire.

Use `api.RunBackground(work,completed)` for cooperative CPU work on copied data. Its task tracks the worker. The optional completion callback runs on a later client update after success or failure. Cancellation discards pending callbacks. Check the supplied token in long loops and observe the returned task for errors. `api.PostToClient(action,startFrame,count)` queues work on client updates. A worker's `api.JobStopping` token stays tied to its original world.

`api.ListenForLocalPacket(channel,handler)` returns a disposable listener on a 16-bit binary channel. `api.SendLocalPacket(channel,bytes,recipient)` delivers synchronously to the confirmed local host, or to a matching local account if specified. It returns the number of listeners that completed. Each receives independent bytes. This API is separate from object message channels. Subscriptions end on world exit and neither transport connects remote players.

## Weapons, ownership and world rules

Read the latest sample by block ID. An absent reading can mean the server has yet to sample that block.

```csharp
if (api.GetWeapon(blockId) is { } gun)
    api.Log($"Firing {gun.IsShooting}, reloading {gun.IsReloading}");
if (api.GetBlockOwnership(blockId) is { } access)
    api.Log($"Grid {access.GridId}, owner {access.OwnerId}, local use {access.BasicUse}");
if (api.WorldRules?.Weather is bool weather)
    api.Log($"Weather enabled {weather}");
```

- Subscribe to `api.WeaponChanged` for shots, reloads, empty ammunition and firing transitions. Filter by `BlockId`. Muzzle transforms are optional. The weapon API observes firing and does not issue fire commands.
- Keep the disposable returned by `api.OnOwnershipChanged(blockId, changed)` while watching a block. The callback can receive null when the reading disappears. Use `api.GetGridOwnership(gridId)` for grid permissions, `api.Factions` for membership and `api.GetFaction(identityId)` for a single identity. Permission fields apply to the sampled viewer. Only a confirmed true grants the corresponding access.
- `api.WorldRules` exposes nullable sun, weather, autosave, lifetime, speed, gravity, PCU and personal creative readings. PCU already used across the world and the per-player budget have different scopes.

### Inspect damage and attachment faces

```csharp
api.AfterBlockDamage += hit =>
    api.Log($"Block {hit.BlockId} took a {hit.Type} hit of {hit.Amount} HP");
api.BlockDestroyed += hit => api.Log($"Destroyed block {hit.BlockId}");
api.BeforeBlockDamage += request =>
{
    if (request.CanModify && request.Hit.Type == "Training")
        request.TrySetAmount(0);
};
```

Game-originated hits carry the amount passed to the block. It can differ from the actual health lost. SE2's notification has no attacker ID and passes damage by value. For these hits, `CanModify` is false, `AttackerId` is zero and `Type` is `Unknown`. The destruction signal can occur before the after-damage callback. Destruction outside a damage pair can report zero damage.

To request a real hit on a locally owned grid, use `await api.ApplyBlockDamageAsync(hit, api.WorldStopping)` with a positive, finite `BlockDamage` amount. This is destructive. It requires an offline local host, current ownership and build permission. The synchronous method requires the server simulation thread. The native grid receiver enforces game rules. A successful request means the receiver signalled the hit. It does not guarantee a particular health change. Avoid issuing another hit from inside a damage callback.

Before handlers on this path can change the amount or cancel with zero. A request expires at the end of dispatch. Type and attacker are caller-provided metadata, unsuitable for authenticating players.

`api.BlockDefinitions[definitionId].Geometry` describes inclusive, pivot-relative cell bounds, occupied groups, attachment rectangles and model offsets. Null means geometry is unavailable. Use `Occupies(cell)` to test a specific cell and `GetMount(cell, normal)` to find a mounting group. The normal points out of the block. Check the optional primary subset if the distinction matters. Static geometry does not account for obstruction, damage or a matching face on a neighboring block. `ProjectileDamage.Apply(amount)` and `ExplosionDamage.Apply(amount)` subtract a flat reduction before scaling. They describe the definition and never issue a hit.

### Write to a free LCD

Claim an empty, editable panel without images. Read it again after claiming so the snapshot identifies the current writer.

```csharp
if (api.TryClaimTextSurface(blockId, 0))
{
    var screen = api.GetTextSurface(blockId, 0);
    if (screen is null || !api.TrySetTextSurface(screen,
        screen.Settings with { Text = "Online", ShowText = true }))
        api.ReleaseTextSurface(blockId, 0);
}
```

A successful request queues an edit. On a later update, check `ClaimedByThisMod`, `Pending` and the actual text. Reuse a fresh snapshot for each write. Call `api.ReleaseTextSurface(blockId, 0)` when finished. A player edit ends the claim. Restoring the original settings requires a matching last edit and current permission.

### Draw on a claimed LCD

Claim a blank panel as above and leave its text empty. From the owning mod, queue a complete frame with coordinates in LCD pixels.

```csharp
if (api.GetTextSurface(blockId, 0) is { ClaimedByThisMod: true } panel)
{
    var label = new LcdSprite(LcdSpriteKind.Text, panel.Width / 2f, 20,
        0, 0, HudColor.White, 1, Text: "Power");
    if (!api.TryDrawTextSurface(panel, new HudColor(8, 18, 28), [label]))
        api.Log("LCD frame rejected");
}
```

On a later update, inspect `SpriteMode` and `FrameSubmitted`. The latter means the local client submitted a batch for the latest frame. Visibility, power and the game's rendering budget determine when a target is available. Text uses the panel font and the background is opaque.  Release the screen before saving.

### Sample terrain

Select a loaded map from `api.VoxelMaps`. For a position inside that map, read one cell from an asynchronous method.

```csharp
var cell = map.ToCell(position);
var region = await api.ReadVoxelsAsync(map.Id, cell, cell, 0, api.WorldStopping);
var sample = region[cell.X, cell.Y, cell.Z];
api.Log($"Content {sample.Content}, material index {sample.Material}");
```

Look up material indices in `api.VoxelMaterials`. Both endpoints are inclusive in the selected level of detail, from 0 to 15. Split large reads into requests of at most 262,144 cells. A map can unload between enumeration and the request. The synchronous `ReadVoxels` call requires the server simulation thread or a valid pin for that map. `api.GetPlanetSurface(planetId, position)` samples the generated radial surface and can miss excavations.

- For supported storage providers, `api.TryPinVoxels(map.Id, action)` keeps storage alive for one synchronous callback. Read the same map inside the callback. Do not await, retain a reference or assume the contents cannot change. Use the asynchronous reader for providers restricted to the simulation thread.
- `api.IntersectVoxels(map.Id, from, to)` tests a finite world segment against storage. A hit reports the first world point and entry and exit distances in metres. A missing map or a missed segment can return null. Provider precision varies.
- Use `map.ToStorage(position)` for fractional coordinates. `map.Generator` can describe a loaded planet's ore materials and grouped biome layers. Material entries expose harvestability, yield per metre, drill time, generation sources and maximum asteroid weight. These values describe generation rules. Read actual cells to locate deposits.
- `OreDetectorSpec.MaximumRange` gives the configured limit in metres. `api.GetDevice(blockId)?.DetectionRange` gives the sampled setting.

## Terminal actions and connected grids

Start with a `BlockInfo` from the current world. Use its positive `GridId` for group queries and its `Id` for block commands. The results are snapshots.

```csharp
var attached = api.GetGridGroup(block.GridId, GridLinkKind.Mechanical);
foreach (var id in attached)
{
    foreach (var group in api.GetTerminalGroups(id))
        api.Log($"{id} / {group.Name} has {group.Blocks.Length} blocks");
}
if (api.GetConnection(block.Id) is { Attached: true } joint)
    api.Log($"{joint.Kind} connected to grid {joint.OtherGridId}");
```

- Logical groups follow the native ship graph. Mechanical groups follow pistons and hinges. Physical groups also include known locked connectors and magnetic locks between grids. Electrical groups follow the native electricity filter. Each group includes the queried grid. Unknown grids return an empty array. Terrain locks expose a voxel map ID and add no grid edge.
- Terminal group IDs belong to one grid. A parent includes blocks in its nested groups. Names can repeat. Allow roughly 500 ms for group edits and 100 ms for connection and motion samples. Brief intermediate states can be missed.
- Subscribe to `api.GridSplit` for the two positive grid IDs after SE2 signals a split. The adapter waits up to two seconds for both sides to enter the block index. `api.GridStaticChanged` reports transitions between known motion types. Check `api.GridConnectionVersion` to invalidate cached groups.

In an async handler, check a command before sending it. For example, to open a door or release a connector on explicit player request, use the matching operation.

```csharp
if (api.CanApplyTerminalOperation(doorId, TerminalOperation.OpenDoor))
    await api.ApplyTerminalOperationAsync(doorId, TerminalOperation.OpenDoor, token);
if (api.CanRequestConnection(connectorId, ConnectionCommand.Disconnect))
    await api.RequestConnectionAsync(connectorId, ConnectionCommand.Disconnect, token);
```

The native server rechecks the local player's unrestricted permission and block state on the simulation thread. These calls require an offline host. They support power, doors, timers, connectors, magnetic locks, piston and hinge attachment, and piston direction. A piston must be unlocked with a nonzero speed to change direction. Treat success as command dispatch and confirm the result in a subsequent sample.

### Ship readings

Use `api.GetShipController(id)` for control availability, parking, dampeners, wheel presence, grid-local input, mass and gravity. Combine it with `api.GetGrid(gridId)?.Physics` for velocities and center of mass. Mass describes the controller's grid. Check nullable fields before use. `api.GetGravityAt(position)` samples available natural and artificial fields at a world position.

`api.GetThruster(id)` exposes rated and effective force in newtons. Current force is estimated from override or directional demand. `api.GetSuspension(id)` reports the wheel corner module, steering and extension. Level torque fraction assumes equal wheel loads on level ground. Dynamic friction describes the tire material before contact with terrain. For cockpit options and thruster override writes, see [factory services](#factory-services-in-0341).

### Entity storage

Use the entity ID here. For a grid, pass `-block.GridId`. Choose a stable GUID for each key within your mod.

```csharp
var key = new Guid("859efa61-62e2-4696-b6b8-1d789607465a");
var store = api.GetEntityStorage(block.Id);
if (store is { IsPersistent: true } && !store.TryGetValue(key, out _))
    store.SetValue(key, "monitor");
```

Data belongs to one mod and world. `Snapshot` returns an immutable view. `RemoveValue` deletes a key and `Replace(null)` detaches the whole component. Before a save ID arrives, targeted edits merge with saved keys at storage attachment. Explicit replacement supersedes saved keys. Handles expire on removal and world unload.

- Planet data uses the planet GUID. A grid needs a unique name. A block also needs a minimum cell and definition ID. Rebuilding the same block at the same location can recover earlier data. Renaming a grid does not migrate its records. Writes using a previously bound name fail on a detected rename or collision.
- Characters, standalone voxel maps and entities with ambiguous identities at first resolution keep session-only data. Check `IsPersistent` after `StorageReady` before relying on a record surviving reload.

## Session mods, subparts and projections

`api.ThisMod` describes the running code mod. `api.GetSessionMods()` returns a fresh list of enabled SE2ML mods followed by the world's mounted mod projects. SE2ML IDs come from DLL names. Project IDs use SE2 GUIDs. Base game projects and DLC are excluded. A unique project and version match in the local UGC catalog can provide a published GUID and a numeric service ID. A zero Workshop ID means no verified number is available. Use the ID and service together.

```csharp
foreach (var mod in api.GetSessionMods())
    api.Log($"{mod.Service} / {mod.Name} ({mod.Id})");
foreach (var child in api.GetBlockSubparts(block.Id))
    api.Log($"{child.Name} has {child.Children.Length} children");
foreach (var plan in api.GetGridProjections(block.GridId))
    api.Log($"Projection {plan.Id} has {plan.Blocks.Length} pending blocks");
```

- Subparts are named server children, including nested local transforms and optional model bounds. They refresh about every 100 ms. Purely visual client details may be absent. Names come from SE2, with suffixes for duplicates.
- `await api.SetSubpartMatrixAsync(block.Id, child.Id, matrix, token)` requests a rigid local pose. Only visual leaves without a collider, physical body or children on an authorized local offline host are eligible. The server resolves the current child again, checks unrestricted use and rejects invalid transforms. A native animation can overwrite a pose. Check later samples.
- `api.GetProjection(id)` returns a snapshot of a grid-attached SE2 plan. Use `Preview` for its world transform. Each projected block includes definition ID, cell geometry, bounds and optional placement result. Every 500 ms the server checks up to 256 entries across active plans, rotating between batches. An unchecked result is unknown. A check includes collisions and uses the local identity. This API cannot weld blocks or change a plan.

## Gamepads, camera controllers and sound effects

In a client frame callback, inspect `frame.Gamepads`, `frame.PreviousGamepads`, `frame.GetGamepad(slot)` and `frame.GamepadLastUsed`. Slots persist until disconnect. Compare connection IDs when tracking an individual device. Both sticks range from −1 to 1 with positive Y up. Triggers range from 0 to 1. Unfocused input is neutral.

`api.Session?.Camera?.Controller` reports the observed camera mode, recognized character or seat ID, control state, third-person distance and available spectator speed settings. These are optional readings. Setting the view or taking control of another camera is unsupported.

```csharp
// On a local action, retain this handle if the effect follows a moving object.
var effect = api.PlaySound("event:/SFX/Tool/WelderTool", position, 0.4f);
// On later updates
effect?.MoveTo(nextPosition);
// When the action ends
effect?.Stop(fadeOut: true);
```

A sound request uses an existing vanilla SE2 effect or supported UI event. Omit the position for listener-relative playback. The client can queue up to 64 voices. Unknown events, unavailable audio and a full queue return null. Volume ranges from 0 to 1. A queued handle may still be starting. `Looping` can remain null for game events. Use `PlaySoundLoop` for explicit repeat. Use `Dispose` or `Stop` to release it. The client also retires voices when their owning mod or world stops. Only spatial events follow world positions. No custom bank or music playback is provided.

## Programmable blocks and jump drives

The installed simulation assembly includes InGameScriptingComponent with Script, Check, Run, Debug and Stop. We have not verified an editable in-game programmable block or a grid jump drive in this build. SE2ML lets an installed mod provide the behavior on an explicitly chosen ordinary switch or terminal. Each block has one provider at a time. Specialized devices keep their existing interfaces. Registration requires a live local host world and unrestricted permission on the block. For a program on a terminal without individual permissions, the local player must own the grid and have build permission. Register after the player and access sample are available.

```csharp
// The host mod supplies a trusted C# callback. Select a specific block ID in the loaded world.
var program = api.RegisterProgrammableBlock(blockId, "Status", (self, argument, source) =>
{
    self.Storage = argument;
    api.WriteToConsole($"Program {self.BlockId} ran from {source}");
});
program.Argument = "status";
bool ran = program.TryRun(null);
```

The description identifies the installed program. The argument and storage are strings scoped to the registration. Use entity storage for persistence. A missing, unpowered or busy program rejects runs. Throwing handlers are logged. SE2ML does not evaluate input as C# or execute source pasted from a blueprint.

```csharp
// supplyMovement validates a real destination, moves the ship and returns true only on success.
static JumpDrive AttachDrive(ModContext api, long id, Func<JumpRequest, bool> supplyMovement)
{
    var limits = new JumpLimits(CapacityMWh: 4, MinimumMeters: 500, MaximumMeters: 5000,
        ChargingMW: 2, MaxMassKg: 1000000);
    return api.RegisterJumpDrive(id, limits, supplyMovement);
}
```

The provider supplies charge via `StoredPower` and handles energy use, mass, collision checks and movement. The adapter exposes `Recharge`, clamps the requested distance ratio and checks that the block is working and fully charged. `TryJump()` calls the provider once. It drains the charge only on success. This build does not teleport ships or convert fast-travel gates into jump drives.

Use `GetBlockProgram(id)` and `GetJumpDrive(id)` to discover providers. Dispose a registration to release it. Removal, mod shutdown and world exit also release it. Look it up again by ID after an entity removal event.

## Build previews and local highlights

Use `api.CubeBuilder` in a client frame callback. Its nullable fields distinguish missing samples from a negative placement result. `api.FindBuilderGrid()` first checks the aligned grid and otherwise uses a short camera ray. The SE2 tool owns placement. Changes to build distance and symmetry require a local client frame on a non-dedicated server and can fail. Read the next frame to confirm.

```csharp
if (api.CubeBuilder is { CreatingBlock: true, DefinitionId: Guid selected } preview)
{
    api.Log($"Selected {selected} at {preview.PreviewPosition}, can place {preview.CanPlace}");
    if (preview.MinDistance is float min && preview.MaxDistance is float max)
        api.TrySetBuildDistance(Math.Clamp(5f, min, max));
}
```

- Use `api.TrySetBuildSymmetry(true)` to enable the current builder's symmetry. Plane coordinates belong to `GridInfo.Symmetry`.
- `api.TrySetHighlight(id, new LocalHighlight(new HudColor(255, 190, 40), 1))` requests a pulsing local outline. Use zero seconds for steady color. Pass null to clear it. A positive ID identifies a block or known model child. A negative grid entity ID selects its current blocks. Reapply after adding blocks. Requests use the existing render target limit of 4,096 models.
- A true result accepts a request. The renderer still needs a streamed model and an in-process client match. Each frame resolves overlapping requests by recency. Releasing the newest exposes any older request from another owner. Model replacement, cancellation and world cleanup dispose the native effects.

## Portable resources and loose items

- `RecipeItemInfo.Container` is populated from the game's resource container configuration. Inspect the resource, capacity and storage unit before interpreting `InventoryItemSnapshot.ContainerFillRatio`. A missing ratio means unknown. The tested vanilla configuration defines power cells and modules. Bottled oxygen and hydrogen require an SE2 item configured for the respective gas in litres.
- `await api.SetContainerFillAsync(key, stack, 0.5m)` changes a sampled single item to half fill. SE2's setter targets a definition. The bridge rejects a duplicate of that definition, a changed sample or an ambiguous stack. `await api.AddContainerAsync(key, definition, 0.5m)` creates one item with explicit fill. These are direct local inventory edits. They do not route gas through a conveyor.
- `api.GetDevice(id)?.Stockpile` reads the charge-only mode of a gas tank. `await api.SetGasTankStockpileAsync(id, true)` selects it. False restores a charging tank to automatic flow and preserves an existing discharge setting. The command itself does not alter tank contents.
- `api.GetFloatingObjects()` returns loose item stacks. `api.GetFloatingObject(entityId)` looks up one. Use `FloatingObjectAdded`, `FloatingObjectChanged` and `FloatingObjectRemoved` for changes between server samples. Inspect `Item`, `Position`, `Physics`, `PickupBlocked` and optional local model bounds. A loose stack's ID is valid for its scene lifetime. The bridge provides no pickup, spawn or removal command.

## Request a reply from another mod

`api.SendModMessage` delivers to listeners in the current world before it returns. Use `MessageRef<T>` for a mutable reply. Both sides must agree on the channel and payload type.

```csharp
var reply = MessageRef.Create(41);
int receivers = api.SendModMessage(18402791064L, reply);
api.Log($"Listeners called = {receivers}, answer = {reply.Value}");
```

Use a channel of your own for a real integration. Register your handler when the world opens. Dispose the subscription to stop early or let world cleanup detach it. The return count includes successful handlers that ignored a payload. Use a distinct initial value or an explicit acknowledgement in your protocol. Multiple handlers can update the same object, so design for a single responder where needed.

Use shared payload types. Classes compiled separately into two mods have different type identities. Pass bytes with an agreed serialization format in that case. Local replies do not cross the network.

## Change a definition for one world

These operations affect the current session. Use the GUID from `api.BlockDefinitions` to select a block definition. Editing its mass affects **every instance** built from it, including other grids and new placements. Select the exact definition before editing. This also applies to modded blocks.

```csharp
// Run once on a change to the mod's on/off setting.
if (api.BlockDefinitions.TryGetValue(definitionId, out var block))
{
    float? kilograms = enabled ? block.Mass * 1.25f : null;
    if (!api.TrySetBlockMass(block.Id, kilograms))
        api.Log($"Could not request a mass change for {block.Subtype}.");
}
```

`TrySetBlockMass` queues a positive finite mass up to 1,000,000,000 kg on a local, non-dedicated host. A request returning true has passed validation. `api.GetBlockMass(id)` includes pending requests. Read a fresh `api.BlockDefinitions[id].Mass` for the confirmed catalog sample. The server batches writes during its grid update, checks for an external change, and asks SE2's mass computer to refresh already tracked blocks. The physics result can arrive later. Cargo, passengers, deformation and other mass sources remain under engine control. Health, recipe costs, PCU and installed definition files are unchanged.

`api.TrySetMinimumBuildDistance(0.5f)` requests a base distance in metres on the local active placement tool. It must be at least 0.1 m and within the sampled maximum. Check `api.MinimumBuildDistance` for a request and `api.CubeBuilder?.MinDistance` for the sample. SE2 recomputes actual clearance from the preview and rotation. A paste cannot start a new override. Pass null to release it on the active tool.

When two mods request a mass or placement minimum, the most recent active request wins. Disabling a mod reveals the next request or restores the original. The engine thread performs restoration. A conflicting external write takes precedence. World exit releases all requests. A missing engine binding disables the corresponding operation.

### Armor edges

`api.TrySetArmorEdges(id, false)` requests hidden edges on one armor definition. Pass true for visible edges or null to release. `api.GetArmorEdges(id)` returns your local choice, a uniform override, or the client setting. Because SE2 renders one bevel setting, **one mod must request the same value for the entire armor catalog** before rendering changes. Requests from multiple mods are never pooled to reach that threshold. If uniform requests conflict, hiding wins. Releasing the last uniform request restores the current graphics preference. The renderer receives a transient material option. No preferences file is written.

## Save notifications and material catalogs

Subscribe to `api.WorldSaved` to receive a `WorldSave` with the world, completion time and optional backup ID. Notifications come from SE2's local client after a matching save has completed. Keep callbacks short and store changes in `api.Settings`. Mod state is separate from the native save archive. A Save As operation that changes the container ID needs the new save reopened before restoring its settings.

`api.RenderMaterials` and `api.PhysicsMaterials` are read-only, GUID-keyed catalogs of loaded definitions. Render entries include subtype, template, kind and optional fields for two-sided rendering, emission, specular colour, Fresnel, display geometry or refraction. Physics entries report friction, restitution and optional voxel hardness. Check optional values before use. A shader ID supplies no image data.

## Weather, grid conversion and local controls

`api.WeatherEvents` returns the current server sample. Each `WeatherArea` carries a session ID, optional planet GUID, name, centre, radius in metres, simulation elapsed time, lifetime and temporal intensity. `api.WeatherAt(point)` picks the strongest positive local intensity, using the lower event ID for ties. The optional event ID pins a query to one storm. `IntensityAt(point)` includes cubic distance falloff. Wind speed is a generator estimate in metres per second, including scale and gust. Resource modifiers can be absent. These readings omit building shelter and point-specific occlusion.

```csharp
var storm = api.WeatherAt(point);
if (storm != null)
{
    api.Log($"{storm.Name} at {storm.IntensityAt(point):P0}");
    if (clearRequested && !await api.RemoveWeatherAsync(point, storm.Id, token))
        api.Log("Storm moved, expired or could not be removed.");
}
```

Only the local creative host can remove an event. The server rechecks the player, creative mode, event identity, time and point. Success means the server accepted a single deletion request. The call never clears the other weather on a planet. `WorldRules.Weather` is the global spawning setting. It does not indicate whether a storm covers a point.

Use `await api.ConvertGridAsync(gridId, isStatic: false, cancellationToken: token)` to request a ship and pass `true` for a station. Use a positive SE2ML grid ID. The server checks the local owner, build permission, physics body and prior motion. A new station needs zero linear and angular velocity and, when `WorldRules.GridsNeedSupport` is true, terrain contact. Releasing a station requires its whole bounding box to be clear of terrain. A hollow grid around a rock can therefore be refused. Success confirms immediate motion readback. SE2 may later release an unsupported station. Observe the sampled state before scheduling follow-up work.

`api.TrySetInputRestricted("InteractPrimary", true)` requests a local restriction. Pass `false` to release your mod's request. Check `api.IsInputRestricted(action)` for requests from any mod and `frame.IsControlRestricted(action)` for the state in gameplay. Restrictions are single-player only. Each mod's requests expire on stop or world unload. The [21 allowed action names](Api/GameControls.cs) must have unambiguous live bindings. Menus, seats, spectator mode and focus changes suspend restrictions. Raw keys and mouse polling remain available. A control already held can remain active until released.

## Emit a projectile from a block weapon

Build a `ProjectileLaunch` from the working weapon's block ID, loaded item GUID, loaded projectile GUID, sampled muzzle world position and a unit world direction. Check `api.CanShootProjectile(request)` before `await api.ShootProjectileAsync(request, token)`. Only a local host with unrestricted block use can request a shot. The sample must be within half a metre of the muzzle. The server rechecks access and ammunition and uses the current muzzle, the selected world direction and native projectile velocity.

This creates an extra shot independently of the trigger, fire interval and ammo debit. A true result means submission to simulation. It does not confirm a hit. Handle ordinary firing and ammunition separately. Existing hits remain observational and cannot be undone by a tracer callback.

## Rename an entity and change suit levels

```csharp
// Read the expected value first so a newer name from the terminal wins.
if (api.GetGrid(gridId) is { } grid)
{
    bool applied = await api.RenameEntityAsync(grid.EntityId, grid.Name, "Sampling rig");
    api.Log($"Rename accepted = {applied}");
}
```

Use the signed `grid.EntityId` for a grid and a positive block ID for a terminal. The local player must own the grid and have build access, or have unrestricted access to the terminal. The server checks the previous name again, applies up to 64 printable characters and reads back the result. Projected and removed targets are unsupported.

`api.Character?.AmbientAir` contains the surrounding resource and density in kg/m³ when available. Its normalized oxygen estimate uses an oxygen-tagged resource at 1 kg/m³ as the reference. This does not measure cabin pressure. Use `api.Character?.OxygenLevel` and `HydrogenLevel` for the suit.

`await api.SetSuitGasLevelAsync(body.EntityId, SuitGas.Oxygen, 0.4f)` requests an absolute fraction between 0 and 1 on the local living character. The server verifies the player and body pairing, stat identity, previous level, game restrictions and final reading. Locked stats or stale samples can reject the request. Changing a bottle and changing a suit are separate operations. Do not assume an automatic transfer or rollback.

`api.Configuration?.MouseSensitivity` reports the current input setting when available. For read-only game metadata, check `api.HasGameMetadata(relativePath)` then dispose the stream from `api.OpenGameMetadata(relativePath)`. Use a relative path below `api.GameContentPath` in a loaded world. Supported loose vanilla files end in `.def` or `.loc-texts`. Assets, DLC paths, absolute paths and directory traversal are excluded.

## Medical rooms, landing gear and safe zones

For a live block, use `api.GetDevice(id)?.MedicalRoom` for the spawn name and presence of respawn and stat interaction components. Look up the block's definition ID in `api.Specializations` for `MedicalRoomSpec`. Healing and refuelling flags come from positive rates. Check the block's working state separately. There is no operation here to force a heal, respawn or wardrobe change.

```csharp
if (api.GetConnection(gearId) is { Kind: ConnectionKind.LandingGear, AutoLock: false })
{
    bool accepted = await api.RequestConnectionAsync(gearId, ConnectionCommand.EnableAutoLock);
    api.Log($"Requested automatic locking = {accepted}");
}
```

Read `AutoLock` and `Parking` again after the next native sample. Null means the feature was unavailable. Use `DisableAutoLock`, `EnableParking` and `DisableParking` for the other settings. `Lock` and `Unlock` are separate operations. `LandingGearSpec` provides the alignment angle when available.

`api.SafeZones` reports observed spheres with world-local IDs. Use `zone.Contains(point)` for a position in metres. `api.CanBuildOutsideSafeZones(gridId)` requires the local player's build grant and a native test excluding the whole grid from every observed sphere. A false result includes unknown permissions and incomplete samples. The game checks each actual build request.

A mod that manages a zone may bind a terminal to it with `api.RegisterSafeZoneController(blockId, limits, readZoneId, request)`. The reader returns a current zone ID or null. The optional callback accepts or declines a change. The controller reads back the observed zone independently. Neither proximity nor registration creates a protected volume.

## Character aim and interaction objects

`api.WeaponPosition` is a nullable snapshot of the local on-foot character. `Source` identifies a projectile muzzle, tool or eye origin. Use `PositionWorld`, `PositionLocal` and `DirectionWorld` for logical aim. `GraphicalPositionWorld` follows the rendered weapon when available. `AimPoint` is native convergence. `CrosshairPoint` can also be a projected range endpoint. Raycast separately to establish a hit.

```csharp
// Called once from a user command, outside the frame loop.
if (api.Interaction is { CanActivate: true } target &&
    target.Point.Primary == InteractionAction.OpenInventory)
{
    bool sent = await api.UseInteractionAsync(target, InteractionAction.OpenInventory);
    api.Log($"Inventory interaction dispatched = {sent}");
}
```

`api.GetInteractionMarkers(id)` lists recognized model dummies and the selected native point. Only the current local selection can be used. The client rechecks the same character, selection, action, gameplay input and edit access before a discrete press and release. Capture a new target after changing selection. A successful dispatch does not guarantee that a screen opened. Use `api.Session?.InteractedBlockId` for the block in an open terminal when the game exposes one. The client reader checks the types of two private interactor fields and skips unavailable samples after incompatible engine changes.

## Searchlights and emissive materials

`api.RegisterSearchlight(id, new SearchlightLimits(1000, Automatic: true), apply)` attaches a mod's aiming callback to a native reflector. The callback accepts a `SearchlightAim` and returns whether it accepted the request. `TryAim` validates the range in metres, angles in radians and target options against the provider's limits. Specify mechanical limits in degrees. The provider moves the mount and implements any tracking. The native lamp still controls light colour, intensity and attenuation.

```csharp
// Discovery is asynchronous. Check again after a client frame if the result is null.
if (api.GetEmissiveParts(id)?.Contains("Lamp") == true)
{
    bool queued = api.TrySetEmissive(id, "Lamp", new EmissiveStyle(new HudColor(255, 100, 0), 0.5f));
    api.Log($"Lamp override queued = {queued}");
}
```

Use the exact name reported for the current SE2 mesh. Brightness is a fraction from 0 to 1 of the authored emission. Local overrides affect the client renderer only. The first owner holds each part until release. Pass null as the style to release one part or call `api.ResetEmissives(id)` for all of your mod's overrides on that object. Unloading the mod releases them too.

## Batteries, timers and lights

Read `api.GetDevice(id)` in a loaded world. The snapshots may omit settings during loading or for unsupported blocks. Write requests require a local host with unrestricted access to the block. Check each returned boolean and read the next sample before assuming a device changed.

```csharp
if (api.GetDevice(batteryId)?.Battery?.ChargeMode == BatteryChargeMode.Discharge)
{
    bool accepted = await api.SetBatteryChargeModeAsync(batteryId, BatteryChargeMode.Auto);
    api.Log($"Battery mode request accepted = {accepted}");
}
if (await api.SetTimerDelayAsync(timerId, TimeSpan.FromSeconds(10)))
    await api.ApplyTerminalOperationAsync(timerId, TerminalOperation.StartTimer);
```

- Battery modes are `Auto`, `Recharge` and `Discharge`. Mode describes the allowed direction of power flow. Use `FlowMW` for measured flow and `CurrentMWh` for stored energy.
- Read `TriggerSeconds` for configured delay and `Timer` for state, remaining seconds and silent mode when available. A paused countdown is distinct from a stopped one. `SetTimerSilentAsync` requires native sound controls. Use `StopTimer` to reset or `TriggerTimer` to fire immediately. Subscribe to `api.TimerActivated` for the engine's activation signal, including the restart flag. Starting or accepting a command alone does not raise this event. The API rejects immediate retriggering of the same timer inside its activation callback. The callback can still start a new countdown.
- For a dedicated interior, corner or spot light, check `Light.Spec` for supported limits. Pass a `LightChange` to `api.SetLightAsync` with RGB color, brightness, or both. A requested `RadiusMeters` sets brightness through SE2's attenuation curve. Supply either radius or brightness. The achievable radius depends on the light definition. Falloff and blinking are fixed here.

## Target locks and controller toolbars

`await api.TryTargetAtReticleAsync()` asks the occupied local cockpit to use the game's current aim. It requires the pilot and active gameplay input. Check `api.GetGrid(gridId)?.TargetLock` on a later sample. A confirmed lock can lack a mapped target ID. The pilot's grid lock, an individual turret's aim and a combat provider's search result are independent.

`api.GetControllerSlots(id)` lists non-empty slots. Inspect the zero-based toolbar, page and index, action, target block or group, parameter and validity. To activate one specific assignment, pass the original snapshot to `await api.ActivateControllerSlotAsync(id, slot)`. The native host checks the current slot again before invoking it. Changed assignments, unavailable targets and unsupported parameters can reject the request.

`api.ControllerSlotChanged` reports native tile changes after the next device refresh. Multiple edits to the same slot during one refresh can produce one notification. Read the toolbar again to see the final assignment or removal. This event concerns controller slots. It does not modify a player's hotbar.

A combat or custom turret provider can call `api.ConfigureControllerToolbar(id, slots, activate)` with up to 256 actions. Give each a unique toolbar, page and slot combination, a unique serialized index and one target block or group. The provider implements the action and returns whether it accepted the request.

## Oxygen farms and merge blocks

Register these services on ordinary, editable local terminals. Dispose the handles when finished. Block removal and provider unload also release them.

- `api.RegisterOxygenFarm(id, limits, sample)` reads measured litres per second, production availability and occlusion from a mod. Limits describe rated output, operational MW and panel geometry. The provider supplies gas production. The adapter reports zero output when occluded or unable to work and does not inject oxygen.
- `api.RegisterMergeBlock(id, face, strength, request)` describes an outward unit axis in grid coordinates. Strength is provider metadata. Call `a.TryPair(b)` to declare an exclusive pair. Working faces must be within 15 mm at their centres with opposing normals and matching orientation up to a quarter turn. Check `a.Contact` again after movement. Use `Disconnect()` before pairing with a different endpoint.
- `Constrained` describes a logical pair on distinct grids. `Locked` requires aligned faces on the **same grid**. Pairing creates no force or physical constraint. For distinct grids, `TryRequestMerge()` requires an actuator callback on the initiating port. Both endpoints receive `BeforeMerge`, then contact is checked again. A handler can cancel by disconnecting. Callback acceptance does not confirm a weld. SE2ML has no native grid-weld operation. Use [grid merge observations](#grid-merge-observations) to refresh caches after an actual transfer.

## Grid merge observations

Subscribe once in `OnLoad` and unsubscribe in `OnUnload`. Use the surviving grid to rebuild caches after a transfer. The removed ID identifies the old cache entry. Both IDs are positive grid IDs.

```csharp
void OnMerge(GridMerge change)
{
    api.Log($"Grid {change.RemovedGridId} joined {change.SurvivingGridId} " +
            $"({change.BlockCount} blocks, {change.Evidence})");
    // Recheck the current grid before doing work that depends on its contents.
    var grid = api.GetGrid(change.SurvivingGridId);
}
api.GridMerged += OnMerge;
```

The installed simulation exposes a split signal. SE2ML infers a merge from scene membership changes. A source must disappear completely and all its blocks must arrive on one existing grid that retains at least one original block. A dock, conveyor connection, split or bare deletion cannot by itself satisfy those checks.

- `EntityIdentity` means the transferred entities and definition IDs matched. A single block requires this evidence.
- `MatchingGeometry` means at least one entity was recreated. At least two source blocks are required. Each recreated block must have a unique matching definition, world centre within 15 mm on each axis and matching forward and up axes. An exact cut and paste can look the same. Use this evidence to invalidate a cache, and verify state before making changes.

Changes settle for 100 ms, with a 400 ms maximum collection window. Stale batches over one second and batches over 65,536 changes are discarded. Rapid movement, streaming, a transfer spanning several batches, or a transfer to an entirely new grid can go undetected. No merge command is issued.

## Event controllers and registered devices

For a native event controller, inspect `api.GetDevice(id)?.EventController`. It reports the parameter type, comparison, numeric or boolean threshold, AND/OR mode, last result and known selected block IDs. `api.EventControllerTriggered` reports observed result transitions and requested toolbar activations. Branch 0 is true and branch 1 is false. `await api.TriggerEventControllerAsync(id, 0)` requests the true toolbar on a working, editable local controller. A successful request means the assigned action was invoked. Check the affected device separately for the result.

A mod can register additional behavior on an editable terminal block. Keep the returned handle for the life of that block in the current world. Another mod can discover the service through `api.GetAutomation(id)`. Removing the block or unloading the provider releases its callbacks.

| Register with | What the provider supplies | How to use it |
|---|---|---|
| `RegisterCombatController(id, defensive, rangeMeters, isEnemy, requestFlee)` | A grid hostility predicate and an optional retreat callback | Set `Priority` and call `TrySearch()`. Read `TargetEntityId` for the result. Closest uses distance to grid centre. Largest and smallest use block count. Release a search lock with the same key. Defensive retreat requires the callback to accept it. Call `FinishFlee()` when movement ends. |
| `RegisterTurretController(id, rangeMeters, aim, aligned)` | A function that accepts or rejects a targeting order and a function reporting alignment | `TryTarget(entityId, track)` validates a live target in range. The provider drives the mechanism. |
| `RegisterLaserLink(id, limits, hasLineOfSight, receive)` | Maximum range, optional clearance test and a message receiver | Call `SetTarget(worldPoint)`, then `TryConnect()`. A unique peer must be within 25 cm of that point. Both endpoints enforce range and their clearance policies. `TrySend(text)` accepts up to 4,096 characters on a connected local link. |

The mod supplies navigation, aiming and line-of-sight policy. These links are local to the process. They do not send radio traffic to other players.

## Physics and character data

`api.GetPhysics(entityId)` exposes available velocity, gravity and mass readings. Acceleration needs consecutive timed samples. Use a **positive grid ID** with `ApplyGridForceAsync`. For example, `await api.ApplyGridForceAsync(new GridForce(gridId, GridForceKind.WorldImpulse, new WorldPoint(0, 10, 0)))` requests a 10 N·s impulse along world Y. World and body forces act for one physics step. The host rechecks ownership, build permission, dynamic motion and body availability on the simulation thread. Only a local single-player owner can use this path. `ActiveOnly` rejects inactive bodies. `MaxSpeed` rejects a result above the limit.

`api.BlockVariantGroups` lists build menu families in their native member order. Intersect their block IDs with the loaded definition catalog. For the local character, look up `api.Character.DefinitionId` in `api.CharacterDefinitions` when both the character and ID are available. Body dimensions are metres and base mass excludes inventory. Normalized oxygen, hydrogen and energy readings can be absent. The API does not fill tanks or change suit stats.

## Room checks and construction events

Read `api.Session?.GameVersion` for the SE2 simulation assembly version and `api.IsPaused` for the live world pause flag. Either can be unavailable outside a native session.

Use `CheckRoom` on demand with a positive grid ID and an **empty grid cell** inside a room. The result uses six adjacent directions and the 25 cm occupied cell groups on that grid. For a leak, the path starts at the seed and ends one cell outside the grid bounds. A sealed result reports the connected air volume. Each free cell is 15.625 litres.

```csharp
var check = api.CheckRoom(gridId, new GridCell(2, 3, 5));
if (check.State == RoomState.Open)
    api.Log($"Leak exits at {check.Path[^1]}");
if (check.State == RoomState.Sealed)
    api.Log($"Enclosed volume {check.Liters} L");
// For an optional VentRoom, pause pumping on any uncertain result.
room.Airtight = check.Airtight == true;
```

The native adapter identifies full light and heavy armor cubes, flat window variants and the narrow sliding door from their definition keys. A door must be fully closed. Unfinished, destroyed or permeable cells permit flow. The grid must have complete geometry, including shapes rotated into grid coordinates. Unknown shapes cannot supply a leak path or certify a seal. If reachable air touches one and there is no known exit, the result is `Unknown`. A solid start cell returns `Occupied`. A search over the default 65,536 air cells returns `LimitReached`. Pass `maxCells` between 1 and 1,000,000 to change the search budget.

This is an SE2ML estimate for a single sampled grid. Other grids, terrain, exact mesh intersections, native oxygen and pressure are outside the model. Refresh after construction, damage, removal or door movement. Avoid running it every frame. Recheck after a grid changes during a query.

`api.BlockIntegrityChanged` gives the block ID and the before and after `BlockCondition` samples. Changes coalesce between server grid samples. Use `BuildProgress` for assembly and `AbsoluteHealth` for current durability. A damaged but complete wall can still seal a cell. Use `BlockAdded` and `BlockRemoved` for placement and removal.

## Machine, weapon and joint data

- Read `api.RecipeCatalog.Production` by definition GUID for machine kind, base speed, efficiency and optional standby and operating MW. Operating demand includes the base plus the active converter input. Use `api.GetMachineRecipes(blockId)?.State` for sampled speed, efficiency, batch progress and remaining queue. Queue entries include the active batch. Entries are snapshots without stable IDs.
- `api.GetDevice(id)?.Weapon?.LoadedRounds` exposes the equipped clip count where available. `ProjectileWeaponSpec.ShotsPerReload(ammo)` uses magazine capacity and consumption per shot. A missing result means there is no supported finite count. Check `AmmoSpec.Recoil`, `VisualsId` and `TracerEffectId` before using them. Visual effect identifiers do not supply a unique tracer material or tint.
- `MotorStatorSpec` and `MotorHeadSpec` expose joint definitions and whether the composition includes a mechanical conveyor. Use `api.GetConnection(id)` to inspect the attached peer. Definition limits and the current joint reading are separate.
- Register a trusted local cockpit with `var chamber = api.RegisterCryoChamber(blockId, idleMW: 0.01f);` to expose its real occupant as a cryo seat. The MW argument describes the provider. Registration adds no electrical load. Check `chamber.Occupied` and `chamber.PilotIdentityId` and dispose the registration when finished. It confers no stasis, life support or offline survival.

## Vent and camera providers

This SE2 build has no standalone air vent or camera block definition available to the adapter. A trusted mod can register a service on an ordinary, unrestricted local terminal or switch. Register once per world, keep the handles for early disposal and reacquire the block after a service change. Do not assign a specialized machine or use one terminal for both services.

```csharp
// readRoom supplies VentReading from your simulation. setMode returns true on acceptance.
var vent = api.RegisterAirVent(ventBlockId, new VentLimits(100, 0.001f, 0.01f), readRoom, setMode);
// For scans alone, omit isViewing and setFov. A live view requires both callbacks.
var camera = api.RegisterBlockCamera(cameraBlockId,
    new CameraLimits(0.2f, 1.1f, ConeDegrees: 45, DistanceMeters: 2500),
    isViewing, setFov);
camera.EnableRaycast = true;
```

The room provider owns airtightness, oxygen fraction, direction, gas flow and any power cost. `VentReading` requires a finite fraction from zero to one. `AirVent.Status` interprets the reading, direction, device power and low-level threshold. It cannot infer a sealed room from a tank or hull.

For a self-contained simulation, supply a `VentRoom` in place of the two callbacks. Use one registration per vent block.

```csharp
var room = new VentRoom(capacityLiters: 100, reserveCapacityLiters: 120,
    oxygenLiters: 20, reserveLiters: 60, airtight: true);
var pump = api.RegisterAirVent(ventBlockId, new VentLimits(100), room);
// To recover oxygen from the room later, set pump.Depressurize = true.
```

The vent moves up to 100 litres per second of elapsed world time in this example. Flow is limited by the source volume and the destination's free space. Keep `room.Airtight` current. An unsealed room or an unpowered vent pauses flow. Each vent subscribes to client frames until disposal or unload. The model is isolated from native tanks, suit oxygen and room pressure.

Camera field of view is in radians. The scan limit is in metres. Credit accrues using session elapsed time and metres per millisecond. A successful `TrySpend` debits one scan. A valid scan costs distance even when it misses. A camera provider owns the actual view and its field of view. For native terrain collisions use `await api.CastRayAsync(from, to)` from asynchronous code.

## Antennas, power and button panels

Sample a block by its session ID. Electrical readings are megawatts. Available output follows the current supply limit. Rated output is the design maximum. The ratio is current divided by available output, or zero when no power is available.

```csharp
if (api.GetPowerOutput(id) is { } output)
    api.Log($"{output.CurrentMW:F3} of {output.AvailableMW:F3} MW available, rated {output.RatedMW:F3} MW");
if (api.GetDevice(id)?.Radio is { } radio)
    api.Log($"{radio.Radius} m, broadcasting {radio.Broadcasting}, label {radio.HudText}");
if (api.GetDevice(id)?.Buttons is { } buttons && buttons.IsAssigned(0))
    api.Log(buttons.GetLabel(0) ?? "Bound button");
```

- `await api.SetAntennaHudAsync(id, text, visible)` edits the custom message and its visibility together. `await api.SetAntennaEnabledAsync(id, enabled)` changes power to the entire antenna. Range comes from the native antenna definition.
- `api.ButtonPressed` receives a zero-based slot and the server's activation result. `await api.PressButtonAsync(id, index)` requests the assigned toolbar action on a working panel. Check the result event for actual execution. The bridge rejects reentrant presses during a button callback.
- These edits require unrestricted access in a local, non-dedicated server session. The simulation thread checks identity and the live block again before applying a change. Re-read on a later sample.

## Inventory edits

`await api.AddItemsAsync(key, definition, amount)` creates items with SE2 default metadata. `await api.RemoveItemsAsync(key, definition, amount)` consumes them. Use `await api.RemoveItemsAtAsync(key, stack, amount)` for a particular sampled stack. The stack's position, definition and quantity must still match. Omit the amount for the whole stack. The methods return the actual decimal quantity changed, or zero for refusal. Cancellation can throw. Use `TransferAsync` for moving existing items between inventories.

The live edit checks local server authority, the current inventory, supported quantities, item definition, filters and capacity as applicable. The target must be an unrestricted block inventory or the active local character's own backpack. There is no remote inventory editing or debris spawning. Test on a disposable world.

## Flight input, symmetry and missiles

- `frame.GetFlightInput()` reports right, up, back, roll, pitch and yaw. The adapter uses dispatched movement and roll controls plus relative mouse motion or the active gamepad. Cursor capture by the UI, an open screen or focus loss suppresses these readings. Values describe player input, independent of ship motion.
- Use `api.GetGrid(gridId)?.Symmetry`. Each non-null axis is a mirror plane in signed 25 cm cell coordinates. `planes.Mirror(cell, x:true, y:false, z:false)` reflects only X when enabled. For example, X=1 mirrors to -7 about X=-3.
- `api.Missiles` exposes sampled explosive shots with known ammunition. Subscribe to `MissileAdded`, `MissileMoved`, `MissileCollided` and `MissileRemoved`. The server samples the projectile system's public object builder. SE2ML assigns observation IDs using flight time, weapon, owner and position when available. Short-lived shots can be missed. A match can break between samples. Origin is the first observed position. Treat a `VisualOnly` entry as one frame of a client tracer. Impacts require a unique match and arrive after simulation. Removal ends observation and does not establish a hit. No spawning, steering, interception or removal of live ordnance is provided.

## Warheads, inventory and local visuals

- `api.GetDevice(id)?.Warhead` samples the installed SE2 timer, power, armed state and seconds remaining. `WarheadSpec` includes the native explosion radius and the sum of nominal damage channels. Await `ControlWarheadAsync(id, command, seconds, token)` for the server result. Each command checks local authority and unrestricted access. Countdown and detonation require an armed, powered timer. SetTime accepts finite positive seconds up to 86,400. Changing the duration during a countdown restarts the native timer. Detonate requests a one-millisecond countdown and never arms a device.
- `InventorySnapshot.AcceptedDefinitions` is null for unknown filters. An empty set rejects everything. `CanItemsBeAdded(item, amount)` checks the sampled filter, quantity, mass and stack limits. Live transfers still require a route and permission. SE2 uses kilograms. `CompatibilityVolume` and `CompatibilityMaxVolume` express the same fill fraction in cubic meters at one equivalent liter per kilogram. They do not measure physical volume.
- Subscribe to `ProjectileAdded`, `ProjectileHit` and `ProjectileRemoving` for local client observations. A tracer segment can cover part of a shot. Removal ends that frame's observation. An impact may have no matching tracer. Only matching definitions with a unique endpoint within one centimeter in the same frame are paired. At most 1,024 traces and 1,024 impacts are retained per frame. Damage channels describe the corresponding definition before armor. No live hit is modified.
- `GetEntityRendering(id)` requests a local model sample and may initially return null. `TrySetEntityRendering(id, new EntityRenderStyle(Transparency: .25f))` queues a visual override. Use null to release it. Normalized HSV tint is available on supported block models. Shadows require a supported model. `GetBlockColorMask(id)` returns the native paint in HSV mask coordinates. A local tint never changes the saved paint. Object IDs are session-local and can change with the model.

## Resource inputs and equipped tools

Read a block's live resource demand from a world callback. For example, pass a block ID from `api.GetBlocks()` to this helper.

```csharp
static void InspectInputs(ModContext api, long blockId)
{
    foreach (var input in api.GetResourceInputs(blockId))
    {
        string units = input.Resource == "Electricity" ? "MW" : "L/s";
        api.WriteToConsole($"{input.Resource} received {input.Current} of {input.Required} {units}");
    }
    if (api.EquippedTool is { } tool)
        api.WriteToConsole($"Holding {tool.Name}, active = {tool.Active}");
}
```

- `Capacity` is the input rating. `Ratio` is the delivered fraction, clamped to 0–1. Zero demand yields 1. Check `IsPowered` for the sampled supply state. An empty array means no known inputs. Samples refresh with the device catalog, about five times per second.
- `GetResourceSupply(gridId, "Electricity")` can return null. Available and consumed rates come from the distributor. Requested demand sums the tracked electrical group for electricity and the local grid for other resources. `GetResourcePriority(definitionId)` returns the installed consumption priority when known.
- `await api.SetResourceDemandAsync(blockId, "Electricity", megawatts, token)` requests a change to the existing primary sink. Use a finite, nonnegative rate within the rating. Only a local host with unrestricted edit permission can change a functional, enabled block. Check the Boolean result and read a later sample. The game can recalculate demand. While the world stays open, the observer attempts to restore the original value after the owner stops if its last write is still present. There is no new resource network or permanent definition edit.
- `api.EquippedTool` follows the local character. Check for null when seated, dead, unequipped or changing bodies. `Kind`, `Active`, `Working` and `EntityId` describe the tool. The inventory item, world transform, interaction distance and gun data depend on available native components. Reacquire the reference after a tool switch.

## Frame text and the developer console

Read `frame.TextInput` in `OnClientFrame`. The string contains up to 1,024 UTF-16 code units of game-editor input per frame. Reads are repeatable for that frame. The adapter discards input when focus is absent, when a tracked screen or local chat dialog is open, and on world teardown. Missing editor or focus services leave it empty. It does not capture system input or automatically log typed characters. Treat text as private and avoid saving it to logs.

`api.WriteToConsole(message, ConsoleSeverity.Warning)` writes one mod-tagged log entry and queues a copy for the optional F8 developer console. The default severity is Info. The queue holds the most recent 256 pending lines and limits each preview to 4,096 characters. Messages never open the console. Use `api.Log(message)` for file-only diagnostics.

## Version and dependencies

Put a JSON file beside the compiled DLL. For example, use Example.mod.json beside Example.mod.dll.

```json
{
  "id": "Example",
  "version": "1.0.0",
  "minApi": "0.2.0",
  "maxApiExclusive": "1.0.0",
  "requires": { "Provider": "1.2.0" }
}
```

The ID must match the filename. Use numeric major.minor.patch. The API minimum is inclusive and maximum exclusive. Each required mod version is a minimum. Omit requires for independent mods. Legacy DLLs without a manifest remain eligible to load as version 0.0.0. `ScriptingApi.Version` reports the feature level. Assembly identity stays compatible with 0.1.

Provide all required mod paths to -ModPath. The loader orders dependencies first and isolates invalid, missing, incompatible or cyclic entries. The F7 manager can resolve dependencies from a selected release catalog. Separate mods do not automatically share private assemblies. Disable dependents before disabling or reloading a provider. Enable providers first. Use a newer .se2mod package to update a manifest live. Manual manifest edits still need a restart. Use `mods list` for status.

## Functional block names

Use live names when you need player-defined text. Block.Name remains the indexed block kind. The following trial reads back the applied value and restores the original localized name before returning.

```csharp
var names = await block.NamesAsync(token);
var check = await block.RenameAsync(names.Current, "Demo", trial: true, token: token);
api.Log($"{check.Before.Current} -> {check.Applied} -> {check.Final}");
```

Omitting trial keeps the new name. The native handler rejects stale expected names, nonfunctional block types, blank input, control characters and names over 64 characters. Passing the default display text restores the localized default. This requires the matching native adapter.

## Client frames and HUD text

Read `api.Session` for the current local session and `api.BlockDefinitions` for read-only SE2 definition data by GUID. The catalog uses 25 cm cells and is separate from the placed block index. A camera or player identity may arrive after the world loads. The frame counter follows the client input cycle. It does not measure simulation time.

```csharp
using SE2ML;

public sealed class CatalogHud : IMod
{
    public void OnLoad(ModContext api)
    {
        api.WorldLoaded += _ =>
        {
            bool show = false;
            api.ShowHud("Ctrl+J toggles the block count", 5000);
            api.OnClientFrame(frame =>
            {
                if (frame.Keys.Down(17) && frame.Pressed(74)) show = !show;
                if (show && frame.Session.Camera is { } camera)
                    api.DrawHudText($"{api.BlockDefinitions.Count} block definitions",
                        camera.Width * 0.5f, 60, align: HudAlignment.Center);
            });
        };
    }
}
```

SE2 reports virtual key numbers. Control is 17 and J is 74. Check `frame.Released(74)` for the release edge. A callback that throws is logged and unsubscribed. Avoid blocking I/O in client callbacks.

DrawHudText uses top-left pixel coordinates and draws for one frame. Use ShowHud for timed notifications. The returned handle supports Update, Reset and Dispose. A duration of zero keeps the message until disposal or world exit. Both callback and notification handles end automatically on world unload or mod disable. Each mod may register 64 callbacks and 64 notifications per world. The client displays up to 12 stacked notifications and 256 one-frame text draws, with a 512-character limit per string.

## Mouse, GUI and projected shapes

Use the client frame for local input. The following callback fits inside the WorldLoaded handler in the example above.

```csharp
bool enabled = false;
api.OnClientFrame(frame =>
{
    if (!frame.Gui.Focused) return;
    if (frame.Pressed(SE2ML.MouseButtons.Middle)) enabled = !enabled;
    if (!enabled || !frame.Gui.CursorVisible) return;

    var cursor = frame.Mouse;
    api.DrawHudLine(new(cursor.X, cursor.Y), new(cursor.X + 16, cursor.Y),
        new HudColor(64, 224, 180), 2);
    api.DrawHudText(frame.Gui.TerminalPage ?? frame.Gui.Screen ?? "Game",
        cursor.X + 20, cursor.Y);
});
```

`frame.Mouse` and `PreviousMouse` report position, relative movement, vertical wheel delta and five button flags. Use `frame.Mouse.Down(button)` for a held button, `Pressed` and `Released` for transitions, and `frame.ScrollWheel` for the cumulative value. The adapter scales wheel units by 120. `frame.Gui` includes window focus and dimensions, UI and cursor visibility and the most recently observed active screen and terminal page. Screen and page names may be null during gameplay. Input remains available to the game.

Submit geometry only from OnClientFrame. `DrawHudLine` takes two HudPoint pixels measured from the upper left, a HudColor and optional pixel width. `DrawWorldLine` takes two WorldPoint positions, color and thickness in metres. `DrawTriangle` and `DrawBillboard` take three or four world positions in perimeter order and a color. All use the current camera. World coordinates remain double precision until projection. The native client clips geometry and submits up to 4,096 shapes per frame across mods to an SE2 UI batch. Draw each visible frame. Shapes can show through terrain. Use the textured drawing calls below to add icons.

## Device readings

Use `api.GetDevice(block.Id)` for the latest immutable reading. A null result can mean a plain block, a removed block, an unavailable device or an inactive world. Check optional fields before use.

```csharp
foreach (var block in api.GetBlocks())
{
    if (api.GetDevice(block.Id) is { Door: { } door } device)
        api.Log($"{device.Name} is {door.Motion} ({door.OpenRatio:P0})");
}
```

The local server captures device capabilities at load and placement. It refreshes readings roughly five times per second. Fetch a new snapshot when you need current data. Removal and world exit clear the index. [DeviceInfo](Api/Devices.cs) lists the available fields.

## Entity queries and components

`api.GetEntities()` enumerates loaded grids, blocks and any planets in the session catalog. Pass `includeBlocks: false` for top-level entities. Select a particular object by its session-local EntityId. The same numeric grid index and block ID can coexist. Use `api.GetGrid(block.GridId)` to get a grid from a raw block record. Use the signed EntityId for `api.GetEntity(id)`. Planets have their own reserved ID range. Never save these IDs across sessions.

```csharp
foreach (var item in api.GetEntities(includeBlocks: false))
{
    if (item.IsGrid && item.Grid is { } grid)
        api.Log($"{grid.Name} has {grid.BlockCount} blocks. Cell zero is at {grid.Origin}.");
}
```

For live readings, reacquire a snapshot by ID. GridInfo converts between world metres and 25 cm cells. GetBlockGeometry exposes forward and up directions and the individual occupied cell groups. GetBlockCondition reads current construction progress and health when available. GetDevice supplies type and device readings. A missing transform or reading can return null. Use `api.Planets` or `api.GetClosestPlanet(point)` for catalogued bodies. Distances use average radii and ignore local terrain height.

## Client options and file storage

`api.Configuration` is a read-only snapshot for the current world. Read Culture, ScreenWidth, ScreenHeight, FieldOfView, TextureQuality, UIVisible, UIBackgroundOpacity, HideCrosshairWithUI, SoundEffectsVolume and MusicVolume. Missing values remain null. The client samples the engine's options about once per second and uses current UI and viewport information when available.

Use `api.Settings` for JSON settings. Use LocalFiles for a mod's files across worlds, WorldFiles for the current save or SharedFiles for files intentionally visible to other mods. Use WorldFiles only after a save ID is available. The methods are Exists, OpenRead, OpenWrite and Delete. OpenWrite replaces the file. The file API accepts one filename at a time under `%LOCALAPPDATA%/SE2ML/Settings/Files`. Dispose each stream, and ensure any pending writes finish before unloading. Use the built-in JSON settings for atomic replacement. Trusted C# mods run in the game process with the user's permissions.

## Local chat

Register handlers once in OnLoad. Submit local input with **Ctrl+Shift+Enter** during focused gameplay or type `chat /count` in F8. The handler below consumes the command and reports a count to this client.

```csharp
api.ChatEntered += message =>
{
    if (!message.Text.Equals("/count", StringComparison.OrdinalIgnoreCase)) return;
    message.Suppress();
    api.ShowHud($"Loaded blocks: {api.GetBlocks().Length}");
};
```

Only confirmed user input reaches ChatEntered. Suppress prevents local display and ChatReceived for that line. Other ChatEntered handlers can still see it. ChatReceived includes mod-generated messages and their ModId. `api.SendLocalChat(text)` queues a line without invoking command handlers. It returns false during delivery, for invalid input, without a world or when the queue is full. Each line allows up to 400 characters. The client queues 64 lines and drains up to eight per update. A zero sender ID means unavailable or mod-generated. No network messages are sent.

## Textured markers

Build a texture once and reuse it in client callbacks. The pixel array is row-major sRGB with straight alpha. The texture takes a copy. Use dimensions from 1 to 256 pixels per axis.

```csharp
var mark = new BillboardTexture(2, 2, new HudColor[]
{
    new(40, 220, 180), default,
    default, new(40, 220, 180)
});
// Inside OnClientFrame, with a, b, c and d in world metres
api.DrawTexturedBillboard(a, b, c, d, mark, HudColor.White);
```

Supply the four corners in top-left, top-right, bottom-right, bottom-left order. Optional TextureUv values specify the top-left and bottom-right crop in normalized coordinates. Reverse an edge to flip the image. DrawTexturedTriangle takes a UV per vertex. The renderer clips the projected geometry and merges adjacent runs of equal pixels into UI fills. It uses nearest sampling with up to 4,096 samples per shape and 16,384 per frame across mods. Larger images lose detail and additional textured draws may be skipped. This path is designed for small icons. The renderer does not sample scene depth or load Workshop files.

## Watching a station as grids stream in

World load can precede grid discovery. In OnWorldLoaded, read cached activity periodically and log changes.

```csharp
Api.WatchChanges(TimeSpan.FromSeconds(5), () => Api.GetActivity(), sample =>
{
    if (sample is { } s)
        Api.Log($"{s.SampledCargoBlocks}/{s.CargoBlocks} containers sampled, {s.CargoMassKg} kg");
});
```

Pass a session grid ID to GetActivity to restrict the result. Outside a world it returns null. A grid with no matching indexed devices returns zero totals, including when the ID is unknown. Mass and capacity sum only available cargo inventory slots. WorkingRefineries counts the working flag, which does not guarantee active processing. Readings are successive cache observations and cannot prove every grid has arrived.

WatchChanges samples after each interval on a background worker, delivers the first value, then compares using the default equality comparer. Prefer immutable records or scalars. Changes between polls may be missed. Callbacks run sequentially. Exceptions stop the job and are logged. Dispose the returned handle to cancel early. World exit and mod shutdown cancel future samples automatically.

## Local block placement

Use `Api.Placement` for the current local preview and `Api.CubeBuilder` for detailed geometry. Subscribe in OnWorldLoaded to handle tool, validation, grid, cell and symmetry changes on the client frame.

```csharp
Api.OnPlacementChanged(state =>
{
    if (state is not { Active: true, Pasting: false, CanPlace: true,
                       GridId: long grid, Cell: GridCell cell }) return;
    Api.Log($"Valid preview on grid {grid} at {cell}");
});
```

A null sample means no local reading is available. An idle tool has Active set to false. WaitingForPlayerData indicates the fallback symmetry preference is still syncing. A null Symmetry with no pending replication means the preference is unavailable. Treat both cases as unknown and wait for a new reading before offering a toggle.

Call `Api.GetPlacementPreview()` for an on-demand report. The helper reads one builder sample and resolves names from the local caches. A missing name leaves the ID available. A null result means there is no client sample. An idle sample has `State.Active == false`.

```csharp
if (Api.GetPlacementPreview() is { Visible: true, Face: { } face } preview)
{
    Api.Log($"{preview.BlockName} on {preview.GridName} at {face.Placement}");
    Api.Log($"Hit {face.Intersected}, normal {face.Normal}, verdict {preview.State.CanPlace}");
}
```

The hit cell, placement cell and face normal are grid relative. A face with a zero normal is unavailable even if the engine remembers a grid. A real cell at the origin remains valid. Visibility and the nullable placement verdict are independent of grid alignment. Use the detailed query for changes to visibility or hit geometry.

The first frame delivers a snapshot even if null. Later callbacks compare the fields on PlacementState. A change to distance or camera position alone is ignored. Dispose the subscription to stop early. World exit cancels it. Use BlockAdded and BlockRemoved for observed changes to the block index. Preview validation alone does not establish placement or identify the player responsible.

### Validation and HUD overlays (0.7)

Read `Api.Placement?.Failures`, `Api.CubeBuilder?.Failures` or `preview.State.Failures`. Null means no validation was supplied. A successful check has `PlacementFailure.None`. Any combination of OccupiedCells, Collision, Terrain, MissingMountPoint, Distance, Ownership, PcuLimit, GameplayRules and Unsupported can block placement. Check individual bits with `flags.HasFlag(PlacementFailure.Distance)`. Unknown bits are preserved. `DescribeValidation()` supplies English fallback text. A reason change triggers OnPlacementChanged even when CanPlace stays false.

Register once per world in OnWorldLoaded. Cache labels on changes and register the overlay after the observer so both use the same frame.

```csharp
HudLabel? hint = null;
Api.OnPlacementChanged(state =>
{
    hint = state is { Active: true } tool
        ? new HudLabel(tool.DescribeValidation(), HudColor.White)
        : null;
});
Api.AddHudOverlay(_ => hint, x: 0.5f, y: 0.68f);
```

The label is centered at viewport fractions from 0 to 1 measured from the top left. Return null to hide it. The overlay skips hidden UI and named screens other than HUD screens. Keep callbacks short. Dispose the returned subscription to stop early. World exit removes it. A blocked tool may have no visible ghost, so check Active when displaying failure reasons.

### HUD widgets (0.8)

Use `Api.AddHud` in OnWorldLoaded. Keep the canvas inside the callback. The subscription ends on world exit or disposal. Coordinates are pixels from the upper-left of the current HUD. Use `ui.Frame.Gui.Width` and `Height` to anchor widgets. The callback skips hidden UI and non-HUD screens.

```csharp
bool expanded = false;
Api.AddHud(ui =>
{
    var color = new HudColor(94, 229, 205);
    ui.Panel(new(24, 180, 320, 154), color);
    ui.Icon(new(48, 205), HudIcon.Power, color);
    ui.Label(new(70, 192), "Charge", HudColor.White);
    ui.Progress(new(44, 236, 280, 8), 0.75, color);
    expanded = ui.Toggle(new(44, 256, 280, 36), "Details", expanded, 0x76);
    if (expanded) ui.Label(new(44, 300), "75 percent", color);
});
```

- Fill draws a solid rectangle. Panel adds a dark background and accent. Progress clamps a finite fraction to 0 through 1 and draws an empty track for invalid data.
- Icon draws Check, Warning, Target or Power using line segments. Label draws text. The underlying client budgets are shared across mods.
- Button returns true on a new key press or visible-cursor left press inside its rectangle. Toggle returns the new value. Pass a virtual key code or zero to disable the key. The window must have focus. Inputs remain available to SE2 and other mods. The API does not unlock the cursor. Avoid conflicting bindings and overlapping controls.
- Marker projects a WorldPoint in metres, draws a diamond and caption, and returns false for points behind the camera, too close or outside the viewport. It does not check occlusion. For custom drawing, CameraInfo.TryProject returns camera-resolution pixels. For a moving grid, refresh the grid snapshot and use GridInfo.CellToWorld each frame.
- Use cached data for HUD rendering. The starter samples refinery counts on a worker and reads the latest immutable result in the client callback. The panel covers all loaded grids.

### Interactive HUD windows (0.9)

Create a window once in OnWorldLoaded. Use a stable ID within the mod. Keep the returned object in a field if a command will open it later.

```csharp
float range = 20;
int palette = 0;
string label = "Pin";
var window = Api.CreateHudWindow("waypoint", "Waypoint")
    .Slider("Range (m)", 5, 100, range, value => range = value)
    .Dropdown("Color", ["Mint", "Amber", "Ice"], palette, index => palette = index)
    .TextField("Label", label, value => label = value);
if (!window.TryOpen()) Api.Log("Another editor is active.");
```

**Input lifetime.** TryOpen reserves the single mod editor slot. IsOpen indicates a reservation. HasCursor becomes true after the focused game HUD acquires native cursor control. SE2ML adds an unnamed input context that captures lower game actions. The editor suspends during focus loss, chat and other screens. Returning to gameplay resumes it. Use Close to relinquish the slot or Dispose to retire a window. X closes on mouse release. Escape closes when delivered to the editor. The world token cancels the window on unload or reload. Ordinary HudCanvas buttons ignore presses while an editor has the cursor. Raw input snapshots remain observable to mods, so avoid sensitive text.

**Controls.** Configure controls before opening. The viewport shows up to six form rows. Use the wheel over the rows or click the scroll track for more. A slider sends a float as the thumb moves. A dropdown takes one to six choices and sends a zero-based index. The single-line text field appends committed characters up to 64 UTF-16 code units. Backspace removes a text element and Enter finishes editing. Keep callbacks short. They run on the client frame and an exception retires the window.

**Layout.** Drag the title bar and release to save the position in Api.Settings under SE2ML.HudWindow. followed by the ID. The two fractions are relative to available travel on each axis. This keeps the window within a resized viewport that can fit it. Unsaved worlds have no durable layout. Unbound controls retain values only in memory.

### Shared mod settings and tables (0.10)

Set minApi to 0.10.0 for these methods. In OnWorldLoaded register each finished window once. Players type `settings` in F8 and hide the console to choose an editor. A mod can also call `Api.OpenModSettings()` from its own shortcut. It returns false if the directory is empty, a window is open or the caller has no world. Use < Mods to go back. Disable, reload and world exit remove registrations automatically.

```csharp
bool enabled = true;
InventoryItemSnapshot[] items = [];
string[][] totals = [];
var window = Api.CreateHudWindow("station", "Station monitor")
    .Tab("Settings")
    .BindCheckbox("monitor.enabled", "Monitor", true, value => enabled = value)
    .Tab("Inventory")
    .Inventory(() => Volatile.Read(ref items))
    .Tab("Totals")
    .Table(["Grid", "Mass kg"], () => Volatile.Read(ref totals))
    .RegisterSettings();
```

**Binding.** BindCheckbox, BindSlider, BindDropdown and BindTextField take a stable Api.Settings key before the usual control arguments. Give each value a distinct key within the mod. The callback runs once during setup with the saved value or fallback, then on edits. Slider values are clamped. Dropdowns store indices, so preserve option order. Invalid indices revert to the fallback. Slider writes wait for release. Text saves on edited frames. Unsaved worlds use in-memory values. External writes require rebuilding the window to refresh it.

**Data.** Declare the first tab before any controls. Use up to four tabs with independent scroll positions. Give a table or inventory a dedicated tab. Tables have one to four columns and pinned headings. Hover over a shortened cell to see up to 37 characters. Both views are read-only. The visible tab reads its provider on the client frame. Publish fresh arrays from a scheduled job with Volatile.Write and leave published arrays unchanged. Inventory caches formatted rows by list reference. It displays individual stacks and computes kg from amount and mass per unit. The SDK template shows a complete five-second sampler.

### Window tools and native terminal context (0.11)

Drag the lower-right grip to resize a window. Width ranges from 456 to 1400 pixels and height changes in whole rows up to 18, subject to viewport space. Saved positions and sizes share the window ID. Existing layouts use their original size until resized. Click Search above a table and type to filter all columns. Backspace removes one text element. Enter finishes editing. Click a header to sort, then click again to reverse. Numeric cells use the current culture. Supply a new array when data changes so cached search and sort results refresh.

```csharp
var monitor = Api.CreateHudWindow("monitor", "Station")
    .BindCheckbox("enabled", "Enabled", true, value => enabled = value)
    .Tooltip("Show the station panel")
    .RegisterSettings();
var shortcut = new KeyChord(0x76, Ctrl: true);
Api.RegisterKeybinding(shortcut, () =>
{
    if (monitor.TryOpen()) Api.ShowNotification("Monitor opened", NoticeKind.Success);
});
Api.OnNativeTerminalChanged(state =>
    Api.Log(state == null ? "Closed" : $"Page {state.Page}, block {state.BlockId}"));
Api.RegisterTerminalShortcut(shortcut, state => monitor.TryOpen());
```

Register in OnWorldLoaded. Assign enabled to a local or field in your mod. Use HudCanvas.Tooltip with a rectangle for custom drawing. ShowNotification returns an IHudMessage. Info, Success, Warning and Error select the tint. Default duration is three seconds. Dispose a zero-duration message when finished.

Shortcuts observe exact Ctrl, Shift and Alt combinations on a virtual key press. They do not reserve the key or suppress SE2 actions. Gameplay shortcuts pause in chat and other screens and while an editor owns the cursor. Terminal shortcuts require Ctrl or Alt and run on the focused native terminal. A reserved window appears after returning to gameplay. Short taps between client updates can be missed. Dispose the subscription to unbind early.

Terminal state comes from the native TerminalScreen, its selected sub-screen and its interacted entity. An interaction ID may be missing, especially for personal inventory. It identifies the block used to open the terminal and may differ from the row selected inside it. With the terminal open, F8 `terminal` resolves that ID for registered mod controls. An explicit block ID takes priority. In gameplay it uses the crosshair. The F8 companion panel remains available alongside the native drawer introduced in 0.12.

### Inventory transfers

```csharp
var transfer = Api.CreateHudWindow("cargo", "Cargo")
    .InventoryTransfer(() => (sourceKey, destinationKey));
transfer.TryOpen();
```

Supply two InventoryKey values for distinct blocks on a dedicated page. Hover for stack details. Each pane scrolls independently. Drag an item across or right-click it to choose an amount by item definition. Move submits the request. The server validates connectivity, filters and available amount and reports the actual moved quantity. Stale source snapshots, same-pane releases and concurrent drops are ignored. Identical definitions can share multiple stacks, so this operation cannot select a unique instance of a tool or tank. Use Inventory for read-only lists.

### Native terminal drawer and dialogs (0.12)

Use minApi 0.12.0 for these controls. The SE2ML / Mods button attaches to the native terminal using Avalonia. Open it with the normal game controls or run `terminal open` in F8 and hide the console. Code can await Api.OpenCharacterTerminalAsync(). The drawer includes mod settings and registered global buttons even in personal inventory. Register global controls once during mod load. A global callback runs on a worker thread. Close the terminal to use a HUD editor opened by the callback.

```csharp
Api.Terminal.GlobalButton("Monitor", () => editor?.TryOpen());
```

When an interacted block is available, the drawer also resolves button, toggle, slider, text and label controls for that block. Refresh controls after a reload. The F8 companion panel also supports lists. The native drawer resolves action IDs against the current mod and rechecks the block before applying an edit.

Create a HUD window on world load. BindKey saves a KeyChord in the mod's world settings and calls the change handler at setup and on edits. Replace any previous subscription when changing keys. F8, Escape and standalone modifiers are reserved. ContextMenu returns up to eight right-click actions. Confirm invokes its callback only on confirmation. Cancel, Escape, outside clicks and losing focus discard pending dialogs.

```csharp
IDisposable? binding = null;
var window = Api.CreateHudWindow("monitor", "Monitor");
window.BindKey("monitor.open", "Open", new KeyChord(0x76, Ctrl: true), key =>
{
    binding?.Dispose();
    binding = Api.RegisterKeybinding(key, () => window.TryOpen());
});
window.ContextMenu(() => [new HudMenuItem("Close", () =>
    window.Confirm("Close this monitor?", window.Close))]);
window.RegisterSettings();
```

Transfers ask for a quantity before sending any request. Choose One, Half, All or type a positive quantity up to the sampled amount. Half may be fractional. SE2 decides which quantities are valid for the item. The selected stack and endpoint pair are checked again at confirmation.

### Network session preview

Session.Role distinguishes SinglePlayer, Host, RemoteClient and Unknown. DedicatedServer is reserved. A disabled multiplayer feature flag takes precedence over the presence of transport components. HasServerAuthority describes the simulation role and grants no player permissions. Host inventory transfers require unrestricted access to both blocks. Remote clients have no local simulation index or inventory write service.

Session.ConnectedClients contains session-scoped client IDs received by the server listener. Api.OnPeerChanged compares snapshots at client frame boundaries. It reports initial peers and can miss connections lasting less than one frame. The callback ends with the world. The installed build disables multiplayer, so remote startup, native connection events and multi-user behavior require future live verification. The native game transport is still pending. See the adapter preview below. SendLocalPacket is still local only.

### Block controls and player access (0.13)

Set minApi to 0.13.0. The native drawer follows the interacted block. In a single-player character terminal, Find blocks searches unrestricted devices by grid, name or session ID. It returns the first 20 matches. Select a result to load its mod controls, name and enabled state when supported. Refresh after other edits. The drawer also supports choice and list fields from RegisterPanel. Selecting a target in this drawer does not change Keen’s grid selection.

```csharp
Api.Terminal.Button("Standby", async (block, token) =>
{
    if (!await block.TrySetEnabledAsync(true, false, token))
        Api.Log("Permission, target or power state changed.");
}, block => block.Info.HasProduction && block.Info.HasPower && block.CanEditProperties);
```

Block.Allows(playerId, PlayerPermission.BasicUse) uses a game identity ID. AdvancedUse and EditProperties query separate permission flags. Missing samples, other viewers and removed blocks return false. These are local viewer checks. A network client ID is not a game identity. Never use an ID from a message payload to authorize an edit.

TryRenameAsync(expectedName, newName, token) and TrySetEnabledAsync(expectedEnabled, newEnabled, token) compare the live value and verify the result on the simulation thread. Both require unrestricted use and the local single-player server. A false result means refresh before trying again. Invalid names, cancellation and an unavailable simulation can throw. Changes affect the world. These guards apply to the new helpers and do not sandbox trusted DLLs.

### Mod channels and shared settings (0.13 preview)

Create subscriptions after the session role is known. Keep them for the world lifetime and dispose on replacement. Use a unique channel per purpose within your mod. For example, given an IModTransport adapter named transport and a saved world,

```csharp
var messages = Api.OpenChannel(10, packet =>
    Api.Log($"Received {packet.Data.Length} bytes from {packet.ClientId}"), transport);
var limit = Api.ShareSetting(11, "cargoLimit", 25, transport);
limit.Changed += value => Api.Log($"Cargo limit {value}");
if (Api.Session?.HasServerAuthority == true) limit.TrySet(30);
```

ToServer, ToClient and Broadcast return whether the route accepted a message, with a 16 KiB payload limit. Single-player loops back to the same channel. Remote routes return false without an adapter. Supply a trusted, world-scoped IModTransport that routes by mod ID and channel, authenticates the sender independently of payload bytes and delivers callbacks serially on the calling thread or a shared game thread. Only the server can target clients or broadcast. On a client a null destination means the server. On a server it means broadcast. See ConsoleTests/ChannelTests.cs for a two-endpoint test adapter.

Use immutable JSON values. The server saves a versioned snapshot under shared/ plus the key. TrySet reports local persistence, not delivery. Clients request a snapshot on creation and ignore older revisions. Call Request after reconnect or Publish on the host after a missed update. Read Value after construction since an immediate reply can precede event subscription. Only share data intended for every connected player. This protocol has been tested with simulated peers. The public playtest and native remote transport remain untested.

### Block operations and debugging (0.14)

Set minApi to 0.14.0. Use fresh block handles from the current world. All new writes require a local authoritative session and unrestricted access. They affect the game immediately.

#### Watch a block

```csharp
var block = Api.Block(id) ?? throw new InvalidOperationException();
var subscription = block.Watch(update =>
    Api.Log($"#{update.BlockId} frame {update.Frame} {update.Changes}"), everyFrames: 10);
```

Keep the subscription and dispose it when done. The watcher compares immutable samples on client frames, reports Device, Queue, Access, Connections and Removed, and stops on removal or world exit. Device readings may include changing measurements. Sampling can miss changes between frames. Use InventoryChanged, PowerChanged, BlockAdded, BlockRemoved or ProductionCompleted for existing specialized notifications. Keep callbacks short and watch selected blocks only.

Read block.Sample().Device before editing. TrySetHudAsync(expected, visible, token) checks the old value again on the server. TrySetLightAsync(new LightChange(Brightness: value), token), TrySetStockpileAsync(enabled, token) and TrySetAntennaAsync(text, visible, token) use the corresponding device services. These three convenience methods do not compare old values. Check the returned bool and refresh the device sample.

#### Manage production

```csharp
var queue = await block.ReadQueueAsync(token);
if (queue != null && queue.Active == null && queue.Waiting.IsEmpty)
{
    var updated = await block.AppendAsync(queue, recipeId, 1, token);
    if (updated == null) Api.Log("Queue unavailable or changed");
}
```

ReadQueueAsync reads the simulation directly. Active is separate from Waiting. AppendAsync accepts 1–100 batches of a supported recipe and also works behind existing orders. CancelWaitingAsync(snapshot, index, token) removes one zero-based waiting entry. Never pass the combined queue index from GetMachineRecipes. No operation cancels the active batch. Use a snapshot from the same world and block. Stale or unauthorized requests return null. Identical orders have no persistent identities. After an exception refresh before retrying since a write may already have happened.

#### Route cargo

```csharp
var preview = await Api.RouteAsync(source, destinations, itemId, amount, token: token);
foreach (var step in preview.Steps)
    Api.Log($"{step.Destination} {step.Status} {step.MassLimitedAmount}");
```

Use InventoryKey values for the source and up to 64 distinct destinations on other blocks. The default preview checks each destination independently without transferring. Connected means the path and filters passed. The mass estimate cannot guarantee stack space. To move items call RouteAsync again with preview: false. The server checks both directions, applies mass limits and attempts destinations in order until the request is filled or the list ends. Inspect Moved and Remaining. Partial moves persist. Transfers are by definition, not a specific stack. Do not blindly retry after an exception. This uses SE2 conveyor reachability and does not choose individual pipe segments.

#### Register a tab and debugger

```csharp
Api.Terminal.RegisterTab("Access", block =>
    [new(new("access", $"Editable {block.CanEditProperties}", TerminalKind.Label))]);
Api.RegisterDebugger(Api.Id + "-debug");
```

Register during OnLoad. Return an empty widget list to hide a tab for a particular block. The tabs appear inside SE2ML / Mods in the native terminal. Choose Block to return. Tab callbacks run on the terminal worker and follow RegisterPanel rules. Dispose the returned registrations for early removal. The debugger exposes read-only F8 tools. Omit it in production builds if not needed.

### Native automation and exploration (0.15)

Use minApi 0.15.0. Start world-specific work from OnWorldLoaded and wait for the local player, inventory samples and recipe catalog before making decisions. Reacquire blocks and IDs after each world change.

#### Conveyor and recipe trials

```csharp
var test = await Api.TrialRouteAsync(source, destination, itemId, token);
if (test != null) Api.Log($"{test.Before} -> {test.During} -> {test.After}");
```

The trial requests one unit through the same server routing code as RouteAsync. It needs two editable blocks, a return path, both filters and a stack of at least one. It compares totals by item definition and returns the moved quantity before the simulation callback exits. Use ordinary stackable materials without individual state. A null result means no eligible move. A failed restoration throws. Stop and inspect both inventories before retrying. For a lasting transfer use RouteAsync with preview set to false.

TrialRecipeAsync(recipeId, token) checks access, queues one single-output order on an idle converter and removes the verified order in the same simulation callback. It tests queue acceptance only. Both trials mutate the world temporarily and can emit events.

#### Stock automation

```csharp
var target = new StockTarget(recipeId, outputItemId, Quantity: 50m, BatchLimit: 2);
var decision = await machine.RestockAsync(target, token: token);
Api.Log($"{decision.Status} | stock {decision.Stock} | batches {decision.Batches}");
```

The default call previews the order. Use preview set to false for a single live attempt. For repeated live attempts use the following and keep the returned handle.

```csharp
var job = machine.MaintainStock(target, TimeSpan.FromSeconds(10), result => Api.Log(result.Status));
```

Dispose the job to stop. The first run waits one interval. Each run waits for the preceding run to complete. The interval must be at least one second. The target counts only that machine’s output inventory. The plan uses nominal recipe yield, rounds up and caps each order at 1–100 batches. Exporting output may trigger further orders. The controller leaves existing work alone, rechecks sampled stock and uses the guarded queue operation. Ingredients, available space and power determine actual production. A queued order can stall. Invalid or missing data can stop the job and log the reason.

#### Grid assemblies and budgets

```csharp
var group = Api.AssemblyOf(gridId, GridLinkKind.Mechanical);
var changes = Api.WatchAssembly(gridId, current => Api.Log($"Members {current?.Grids.Length}"));
var plan = await Api.DistributeAsync(gridId, "Electricity", 2.5f, priorityIds);
```

Subgrids lists peers relative to the chosen root. The grouping is undirected. Choose Mechanical, Physical, Electrical or Logical to match the task. WatchAssembly reports membership and endpoint changes after the initial sample. CommandEndpointAsync(group, blockId, command, token) compares the sampled endpoint and requests an authorized native operation. Check a subsequent sample to confirm attachment, movement or release.

DistributeAsync plans demand ceilings in the given order for 1–128 unique blocks. Electricity uses MW within one electrical group. Other resources use native rates on the same grid. The plan limits current demand. It cannot create supply or guarantee delivery. Preview is the default. Passing preview set to false requests changes to editable primary sinks only. Check Applied on each changed row. A refusal stops later writes. Earlier writes can persist and the simulation can recalculate demand. GetResourceSupply reads distributor totals. GetResourceInputs reports individual sinks. Avoid adding the same electrical group supply more than once.

#### Managed block components

Implement IBlockComponent with Update(ClientFrame) and Dispose(). In OnWorldLoaded register a placement filter and factory.

```csharp
var registration = Api.RegisterBlockComponent(
    info => info.HasProduction, block => new MachineMonitor(block, Api.Log), everyFrames: 60);
```

The generated mod contains MachineMonitor. Existing and new matching placements receive an instance. Client frames process up to 4096 queued IDs per frame. Update failures stop only the affected instance. Disposal follows removal, explicit unregistration or world exit. Cleanup may run on the cancellation thread. Keep callbacks short. These are managed mod instances and do not add serialized game definitions.

#### API Explorer

Call Api.CreateExplorer() once per world, retain the returned HudWindow and call TryOpen() on demand. RegisterDebugger also exposes it through the explorer command. API lists selected public types, members and parameter names. Devices, Grids and Resources refresh once per second while open. The resource table sums observed input requests and deliveries per grid. The explorer is read-only.

## 0.16 automation and saved components

Register rules in OnWorldLoaded. The client samples the predicate every N frames. The first true sample starts work, then the predicate must go false and true to trigger again. Edges during a running action are dropped. Dispose to cancel. Pass the token to asynchronous operations. An action exception logs and disables the rule. Only trusted compiled mod code runs.

```csharp
Api.When(frame => frame.Gui.Focused && !frame.Gui.TerminalOpen,
    token => {
        Api.Log("Gameplay focus acquired");
        return Task.CompletedTask;
    }, everyFrames: 10);
```

Use `var count = block.State("runs.v1", 0);` and `count.Set(count.Value + 1);` on a completed operation. Use immutable JSON values and version the key when changing schema. Check IsPersistent before promising a durable save. A uniquely named grid, definition and minimum cell identify the location within a world. A replacement at that location can inherit state. Renames, splits, moves and duplicate grid names can break continuity.

```csharp
Api.RegisterPersistentComponent("runs.v1", b => b.HasProduction, b => 0,
    (block, state) => new Counter(block, state), everyFrames: 60);
```

Supply your own Counter implementing IBlockComponent. Its constructor receives a Block and ComponentState<int>. Save on meaningful changes. Release subscriptions on disposal.

## 0.16 physics and world controls

```csharp
Api.WorldAction("Ctrl+F6  Inspect", new(0x75, Ctrl:true),
    b => b.Info.HasInventory, b => Api.Log($"Inventory block {b.Id}"));
```

The button follows the current usable interaction hit or block position. Chat, the terminal, lost focus and an owned HUD cursor suppress it. Include the shortcut in the label. Avoid conflicting bindings because the game still receives input.

On a disposable, locally controlled dynamic grid in open space, try
`await Api.NudgeGridAsync(gridId, new WorldPoint(0.1,0,0), 0.1, token);`
then inspect velocity before calling
`await Api.BrakeGridAsync(gridId, 0.1, token);`.
Both submit a center-of-mass impulse through the grid force API. The cap limits the requested change in m/s per call. Mass and velocity are snapshots. Other forces can change the outcome. Check the bool result and measure again before retrying.

See the SDK README for native content generation and the F8 catalog check.

## 0.17 machine ports and effects

Generate a project named PressWorks and include PressWorksMachine.cs in the mod. Use the generated GUIDs to avoid display-name collisions. Register the tab once on load and scope effects to the world.

```csharp
protected override void OnLoad() => PressWorksMachine.Install(Api);

protected override void OnWorldLoaded(WorldInfo world)
{
    PressWorksMachine.Effects(Api);
}
```

For your own controls call `Api.Terminal.RegisterBlockTab(definitionId, title, build)`. The filter is evaluated when reading the tab and again when applying an edit. Dispose the registration for early removal. Use a short tab title and stable widget IDs. Test with a different block and after reloading.

Given a placed Block named press and a player-selected InventoryKey named cargo, these calls preview one batch. Run each operation separately with preview set to false to commit. Wait for fresh inventory samples and actual production completion between operations.

```csharp
var machine = PressWorksMachine.Definition;
var token = Api.JobStopping;
var routes = await machine.SupplyAsync(press, cargo, preview:true, token:token);
var order = await machine.ProduceAsync(press, target:1, preview:true, token:token);
// Only preview collection once one unit is available.
var collection = await machine.CollectAsync(press, cargo, 1, preview:true, token:token);
```

SupplyAsync requests the shortfall of each ingredient for one batch. An empty list means no missing input at sample time. These are separate moves, with no rollback or automatic retry. ProduceAsync targets output stock, limits each order to one batch and refuses overlapping queued work. CollectAsync sends the specified finished quantity to the chosen port. Inspect Steps, Status and Moved. A preview moves zero units. The server checks current inventory, permissions, both conveyor directions, filters and mass. Use an editable local session.

Use `Api.GetEmissiveParts(press.Id)` to discover materials after the client streams the model. Pass the exact part name to the generated Effects method to pulse it during production. Machine effects use client samples, stop on idle or disposal and follow the block position. Audio depends on a loaded event and available client voice. Only enable an extra effect if it complements the block's native audio.

## 0.18 imported sound effects

WaveEffect.Load reads a local file. Its stream constructor also accepts seekable streams from embedded resources. Supply 16-bit PCM mono or stereo at 8–96 kHz, up to 15 seconds and 8 MiB including the RIFF header. The reader checks chunk lengths and sample layout. Use audio you own or have permission to include.

```csharp
var clip = WaveEffect.Load(localWavPath);
var handle = Api.PlayEffect(clip, volume: 0.2f, loop: true);
// Keep the handle during playback. Stop when finished.
handle?.Stop();
```

WAV playback uses Windows' default output device. Use `Api.Audio.WaveOutput` to check availability. Use `Api.PlayVoice(clip)` for a separate voice channel and `Api.PlayEffect(clip, position, volume, loop)` for distance and stereo panning. Call `Pause()`, `Resume()`, or `FadeTo(0, TimeSpan.FromSeconds(1), stopAfter: true)` on the handle. A queued handle may still be starting. Check SE2ML.log for failures. See [the audio guide](AUDIO.md) for relative gain, capabilities and limitations.

Generate with -EffectWav to embed a loop in the companion source. Register the companion's Effects method once per world. The generated controller plays while the matching recipe progresses and releases on idle or removal. The loop is listener-relative, so avoid using it on large fleets. Retest against the intended Windows playback device after updates.

See the SDK README for Block Studio, model stages, collision geometry and asset import.

## 0.19 block geometry

Use api.BlockDefinitions[definitionId].Geometry when the native client has published the catalog. Bounds.SizeMetres includes both end cells and any gaps. HasMountFace tests a local unit normal, and GetMount checks a particular cell. A matching face alone cannot prove conveyor connectivity. Inspect the connected inventory keys after placement.

```csharp
if (Api.BlockDefinitions.TryGetValue(block.Info.DefinitionId, out var def) && def.Geometry is { } shape)
{
    var size = shape.Bounds.SizeMetres;
    var top = shape.HasMountFace(new GridCell(0, 1, 0));
    Api.Log($"{def.DisplayName} {size} m, upper mount {top}, collision {shape.Collision}");
}
```

## 0.20 model attachments

Read the model after the native catalog is available. LocalPosition is in metres, including the model pivot. ConveyorPorts filters marker names using the large, small and generic conveyor prefixes. A port marker describes authored geometry. Confirm actual routing through the inventory graph.

```csharp
if (Api.GetModelForDefinition(block.Info.DefinitionId) is { } model)
{
    foreach (var port in model.ConveyorPorts)
        Api.Log($"{port.Name} at {port.LocalPosition}");
    var tool = model.FindAttachment("SideDeviceSubpart");
    if (tool != null) Api.Log($"Tool anchor {tool.LocalPosition}");
}
```

## 0.21 animation timelines

Use a timeline when a loop has unequal intervals. Each key specifies elapsed seconds, local travel in metres and normalized light intensity.

```csharp
var cycle = new AnimationTimeline(
    new AnimationKey(0, 0, 0.2f),
    new AnimationKey(1, 1, 1),
    new AnimationKey(3, 0, 0.2f));
var frame = cycle.Sample(2); // 0.5 metres and 0.6 intensity
var end = cycle.Sample(3, loop: false);
var light = new EmissiveAnimation(cycle);
```

Sampling linearly interpolates channels. The duration wraps to the first key by default. Pass false for a clamped endpoint. Use 2–256 finite keys starting at zero, separated by at least a microsecond, with a final time up to 86400 seconds. Brightness is in [0,1]. AnimationTimeline.Parse accepts invariant rows such as `0,0,0.2;1,1,1;3,0,0.2`. Sampling alone performs no game writes. Use the returned travel with a suitable transform in your own code. See the [Studio workflow](SE2SDK/README.md#block-studio-021-workflow) for motion export limits and generated block types.

## 0.22 runtime playback and conveyor distribution

```csharp
var cycle = AnimationTimeline.Parse("0,0,0;1,1,1;3,0,0");
var playback = api.PlayTimeline(cycle, frame =>
    api.DrawHudText("Transfer", 80 + 200 * frame.Travel, 160), loop: false);
```

PlayTimeline samples elapsed real time on client frames. A one-shot includes the final sample. Dispose the returned subscription to stop early. For a generated production tool use `new EmissiveAnimation(cycle, animationGuid)` with the machine effects registration. Use the Animation ID from ContentIds.json. TrySetToolTravel requests a local offset along that translator's axis. GetAppliedToolTravel reports the most recent client write, which expires after 250 ms. This is local visual state. Separate server visual leaves can use AnimateSubpartAsync with an ID from GetBlockSubparts. It attempts to restore the original matrix when finished. Missing, physical and unauthorized targets can reject the write.

```csharp
var plan = await api.DistributeAsync(source, new[] { primary, overflow }, itemId, 10);
if (plan.Remaining == 0 && confirmed)
{
    var result = await api.DistributeAsync(source, new[] { primary, overflow }, itemId, 10,
        preview: false, token: api.JobStopping);
    api.Log($"Delivered {result.Moved}, remaining {result.Remaining}");
}
```

Supply InventoryKey values on other blocks in priority order. Preview checks live filters, mass and connectivity and consumes the proposed allocation in order without moving stock. Committing rechecks the native route for each destination and can yield a different result. Earlier successful moves survive later rejection, cancellation or exceptions. Re-read inventory before retrying. The game selects the physical path. This API does not force a particular intermediate port.

## 0.23 block diagnostics

The following examples assume a live ModContext named api, Block handles for the named devices and a cancellation token named ct. Run the examples asynchronously. Keep the timer binding alive for the whole observation period.

```csharp
using var binding = api.OnTimer(timer.Id, hit => api.Log($"Activated {hit.BlockId}"));
if (await api.SetTimerDelayAsync(timer.Id, TimeSpan.FromSeconds(3), ct))
    await api.ApplyTerminalOperationAsync(timer.Id, TerminalOperation.StartTimer, ct);

var load = await battery.MeasureLoadAsync(TimeSpan.FromSeconds(8), ct);
api.Log($"{load.PeakAbsoluteMW} MW peak, {load.DeliveredMWh} MWh net");
foreach (var probe in await target.ProbeCollisionAsync(ct))
    api.Log($"{probe.Face} {probe.Hit?.Distance}");

var bin = new InventoryKey(cargo.Id, 0);
var preview = await target.GrindAsync(bin, .2f, token: ct);
if (preview.Status == "Ready")
{
    var cut = await target.GrindAsync(bin, .2f, preview: false, token: ct);
    if (cut.Status == "Ground")
    {
        var repair = await target.WeldAsync(bin, cut.Before - cut.After, preview: false, token: ct);
        api.Log(repair.Status);
    }
}
```

- OnTimer filters native activations by block and detaches on disposal or world cancellation. Timer actions require local authority. A timer without individual permissions requires grid ownership and build access.
- MeasureLoadAsync samples every 250 ms for 1 second to 30 minutes. DeliveredMWh is negative during net charging. AverageOutputMW uses wall time. Capacity changes abort the measurement.
- GrindAsync and WeldAsync preview by default. Each commit recomputes native component costs. WeldAsync repairs health and construction and reports effective progress. Grinding requires an undamaged block. Use a block without prepaid items and an editable separate inventory on the same locally owned grid in single player. Only supported stackable items qualify. Grinding leaves at least 5%. Check Status and Components after each call. Each step is immediate and independent.
- ProbeCollisionAsync samples the grid along three axes in both directions. Neighbouring blocks can intercept rays. Isolate the block for model tests.
- GetAppliedEmission reads the last local renderer override. Pass null to TrySetEmissive to release it. See SE2SDK/StudioDiagnostics.cs.txt for a timed pulse with cleanup.

## 0.24 compound collision and indicators

Pass grid-aligned boxes to `Block.ProbeCompoundAsync` in Layout.json order. Each box has a centre relative to the block centre and full dimensions in metres. For rotated blocks transform the centres and permute the extents into grid axes first. Use a stationary single-block grid.

```csharp
ColliderBox[] boxes = [
    new(new(0, -2.53, 0), new(2.88, .32, 3.88)),
    new(new(-1.28, 0, -1.78), new(.32, 4.74, .32))
];
foreach (var probe in await target.ProbeCompoundAsync(boxes, ct))
    api.Log($"Box {probe.Index} {probe.Face} {probe.Status} {probe.Hit?.Distance}");
```

Supply all boxes so the probe can avoid adjacent geometry. It tries faces on the shortest axis first. Hit requires a physics return within 1 cm of the expected 10 cm. Offset reports another distance, Miss reports no target hit and Occluded means no clear face centre. This tests one location per box and infers the box from the layout. It does not identify a physics shape by ID.

For a visible signal on a generated body, run Collision and glow. Watch a nearby port at full model detail. The companion requests a green strip for one minute with a five-second cycle. Intensity scales the material's original emissivity, so bright materials can saturate well below 1. Clear the override with `api.TrySetEmissive(target.Id, part, null)` after disposing playback. The renderer owns the runtime materials and the API releases its references on replacement or cleanup.

## 0.25 module service, impacts and production buildings

Use a live local battery, an editable cargo inventory on its grid and a fresh inventory snapshot. The slot index starts at zero. The spare is the actual inventory stack, including its stored charge. Choose the power module explicitly in a mixed inventory.

```csharp
var bin = new InventoryKey(cargo.Id, 0);
var spare = api.GetInventory(bin)!.Items.Single();
var plan = await battery.ServiceModuleAsync(1, bin, ModuleAction.Replace, spare, token: ct);
if (plan.Status == "Ready")
{
    var result = await battery.ServiceModuleAsync(1, bin, ModuleAction.Replace, spare, false, ct);
    api.Log($"{result.Status} old {result.RemovedFill} new {result.InstalledFill}");
}
```

Remove needs no spare. Install needs an empty slot. Replace requires room to hold the outgoing module before installing the selected one. A failed installation attempts to return the old module. Refresh both inventories after errors. Preview checks current access, space and item compatibility. It cannot reserve a stack. Service uses the native inventory transfer on a locally owned grid and does not require a conveyor path.

`await target.ObserveImpactAsync(sled, TimeSpan.FromSeconds(5), ct)` observes two grids. Only the Studio rig supplies an impulse. The report measures peak closing speed, target speed, closest sampled block centres and target health. These samples cannot identify a particular contact or estimate damage from speed alone.

For a generated stationary production machine, call `await definition.StartBuildingBatchAsync(block, bin, true, ct)` to check one batch. Pass false to supply missing inputs over conveyors and queue it. Check for Queued, wait for the product, then use `definition.CollectAsync`. The API never supplies free inputs. A concurrent queue change can leave transferred ingredients in the input.

### Programmable lights and tool motion

```csharp
var cycle = new SignalSequence(
    new SignalKey(0, new HudColor(255, 40, 0), .08f),
    new SignalKey(1, new HudColor(30, 200, 255), .1f, .3f, 180),
    new SignalKey(2, new HudColor(255, 40, 0), .08f, 0, 360));
await machine.PlaySignalAsync(cycle, "EmissiveGreen", animationGuid, token: ct);
await spotlight.PlayLampAsync(cycle, token: ct);
```

Keys interpolate time in seconds, colour, normalized brightness, travel in metres and rotation in degrees around the tool axis. Read animationGuid from the generated ContentIds.json. Stay within the translator's configured travel. Omit the GUID for an indicator alone or pass null for the part to target just the tool. Use loop with a cancellation token to repeat. Avoid multiple writers on a single channel.

PlaySignalAsync submits visual requests locally. Check GetAppliedToolRotation, GetAppliedToolTravel and GetAppliedEmission for recently applied samples. A successful submission does not guarantee that a compatible mesh is visible. Translation resumes the native animation when samples stop. Rotation returns to its original orientation. The program cannot turn collision geometry or create physical hinges.

PlayLampAsync updates an authorized lamp's actual colour and brightness at up to 10 Hz. Brightness scales to the lamp definition's maximum. The method attempts to restore the original settings while the world remains available. Avoid saving mid-cycle. Both controls are intended for local single-player use.

## 0.26 physical machinery

Bind named parts on one base grid. Each joint drives its own attached rigid grid. Use live Block handles from the same mod. A split invalidates the assembly if members separate.

```csharp
var press = new MachineAssembly(building, ("feed", piston), ("lid", hinge), ("turn", rotor));
var speeds = new Dictionary<string, float> { ["feed"] = 1, ["lid"] = 0.4f, ["turn"] = -0.4f };
bool stopped = await press.StrokeAsync(TimeSpan.FromSeconds(2), speeds, token);
var hits = await press["feed"].ProbeHeadAsync(token);
```

SE2 represents both hinges and rotors through ConnectionKind.Hinge. Use MotorStatorSpec or PistonSpec from Specializations for speed limits. DriveJointAsync accepts radians per second for angular joints and metres per second for pistons. Nonzero drives run for 100 ms to 30 s of wall time and stop on the next simulation sample. Zero requests an immediate stop. Run asynchronously, never block the simulation thread.

Local owner and build permission are required. Locked, disconnected or busy axes may refuse a stroke. A refusal signals cancellation to siblings. Motion is not transactional. Success indicates command acceptance and stop, with no guarantee of distance under load, limits or low simulation speed. Check live readings. ProbeHeadAsync keeps only face rays that hit the attached block or its physics grid. Rotating the probe also moves its sampling points. These rays do not establish impact forces or clearance across the whole arc.

## 0.27 custom heads and collision

Each generated joint companion exposes a JointDefinition. GetHead checks both definition IDs and live attachment. CaptureHeadAsync samples the current rigid head in six directions and stores only hits. CompareAsync repeats those exact world rays. A lost hit or a distance change above 1 mm counts as changed. A rotating symmetric face can leave the distance unchanged. Whole-grid motion can change the result. Test on a stationary base and check the actual angle or piston position too.

```csharp
var head = RamDemoMachine.Joint.GetHead(axis);
if (head is null) return;
var before = await axis.CaptureHeadAsync(token);
if (!await axis.DriveJointAsync(1f, TimeSpan.FromSeconds(2), token)) return;
var changes = await before.CompareAsync(token);
foreach (var ray in changes)
    api.Log($"{ray.Face} changed {ray.Changed}");
```

A detached or replaced head invalidates the sample. Use ProbeCompoundAsync on the single-block head grid to inspect specific shapes. An open shell may have zero centre hits.

## 0.28 joint limits and conveyor links

```csharp
var link = api.GetConnection(axis.Id);
if (link?.ConveyorConnected == true)
    api.Log("Mechanical conveyor connection active");
bool applied = await axis.SetJointLimitsAsync(0f, MathF.PI / 2, token);
```

The example sets a 90 degree upper limit on a compatible rotary joint. For pistons use metres. Bounds must be finite, increasing, inside the definition range and include the current position. Local writes require an attached, idle, unlocked joint and the local owner's build and block permissions. Read back Hinge.Minimum and Hinge.Maximum or Piston.MinLimit and Piston.MaxLimit after the next snapshot. ConveyorConnected is nullable when there is no mechanical conveyor component. Verify actual item routes using inventory snapshots.

## 0.29 actuator control

The example assumes two idle, locally owned pistons on one base grid with attached heads. Use a negative stroke for retraction by passing true to Stroke. Setting force persists until changed. Establish travel bounds before starting.

```csharp
var ram = new HydraulicCylinder(100, 40, 20, 300);
var stroke = ram.Stroke(false);
foreach (var axis in new[] { lead, follower })
    if (!await axis.SetPistonForceAsync(stroke.Newtons, token)) return;
bool finished = await lead.DriveAssemblyAsync(
    new[] { follower }, stroke.MetresPerSecond, TimeSpan.FromSeconds(7.8), token);
```

DriveAssemblyAsync accepts up to 16 axes including the lead. A refused drive cancels peer leases. Starting several drives does not guarantee mechanical synchronization. Measure travel from device snapshots and check each endpoint. To move cargo, resolve the attached head with GetConnection, confirm ConveyorConnected and use RouteAsync with preview set to false. Verify Moved and both inventory snapshots. See the StudioDiagnostics companion for an example.

## 0.30 package lifecycle

ModContext.HasMod("Example",new Version(1,0,0)) checks an active code dependency. ThisMod.Requirements contains an immutable manifest snapshot. To wait for inventory blocks on a streamed grid inside a world callback, use the following pattern in an async method.

```csharp
var bins = await api.WaitForInventoriesAsync("Green Station", TimeSpan.FromSeconds(60), token);
if (bins.Length == 0) return;
api.Log($"Found {bins.Length} station inventories");
```

The query samples every 1.5 s until a matching inventory appears. It returns an empty array on timeout and observes world, mod and caller cancellation. A first match does not mean that every grid has streamed in. Recheck grid identity before writing.

Use the SDK Pack-SE2Mod.ps1 script for distribution. F7 manages code in a running game. Unload callbacks should cancel outstanding work and release subscriptions. OnLoad and OnUnload can run several times within the same world. An updated package is prepared before the old instance stops. A startup failure triggers an attempt to restore its predecessor. External side effects of mod code cannot be reverted automatically.

## Block scripts

[ScriptDesk setup](Players/README.md#scriptdesk) uses existing ordinary terminals in single-player. Call after world storage, identity and devices are ready. Keep the station and editor alive for the duration of use.

```csharp
if (!api.CanProgramBlock(id)) return;
var station = api.InstallScriptStation(id);
station.Install("if (PowerMW > 1) { Echo(Grid); } Storage = Argument;");
var result = station.Run("last check");
api.Log(result.Output);
var editor = api.CreateScriptEditor(station);
editor.TryOpen();
// Dispose editor and station when finished.
```

Scripts compile to a restricted sequence of typed operations. They read Grid, Trigger, Argument, PowerMW (consumed electrical group MW, zero if unavailable) and writable string Storage. Use RunAsync to execute deferred device commands. A trusted mod can consume ScriptResult after a successful run. The compiler never loads pasted assemblies or dispatches arbitrary CLR methods. Regular installed mod callbacks run outside this budget.

| Profile | Sample |
| --- | --- |
| C# | `var label = Grid; Echo(label); Storage = Argument;` |
| JavaScript | `let label = Grid; console.log(label); Storage = Argument;` |
| Python | `print(Grid)` |
| F# | `printfn "%s" Grid` |

These profiles share finite double arithmetic, boolean values, double-quoted text, concatenation, comparisons, parentheses and top-level variable declarations. C# and JavaScript support braced if/else and while with semicolon-terminated statements. Python and F# accept indented conditions and loops, one statement per line. Use `Storage = Argument` in Python and `Storage <- Argument` in F#. No imports, classes, arrays, member access, package runtime or general language compatibility. Use `BlockScript.Compile(source, language).Run(new ScriptInput("hello"))` for offline tests.

Each invocation permits 4096 operations by default including expression evaluations and loop iterations. Pass a smaller budget or cancellation token to BlockScript.Run. Sources allow 4096 UTF-16 units, 32 variables, 12 nested blocks and 64 terms per expression. Strings, storage and combined output including newlines are limited to 1024 units each. BlockScriptError carries a one-based Line and Column. Check validates before installation. Runtime failure retains previous storage but leaves the installed source available for editing. Code is saved locally per mod, world, grid name, minimum cell and definition. Nothing executes automatically on restore.

### Grid automation in 0.35.1

Use a working host on a grid you own with build permission. Device calls are limited to that grid. Individual access restrictions still apply. Install source with station.Install, then use `await station.RunAsync("trial", ct)`. Synchronous Run supports reads only. A successful run returns a ScriptResult. Keep the station alive until work finishes.

| Call | Meaning |
| --- | --- |
| Count("Battery"), Find("Cargo", 0), Name(id) | Match a block name or device kind ignoring case. Light and Machine are category aliases. Use * for all accessible blocks. Find uses zero-based grid X/Y/Z order and throws for a missing index. |
| Sensor(id), Brightness(id), Position(id) | Detection flag, lamp brightness or piston metres / rotary radians. |
| Amount(id, slot, item), Queued(id, recipe) | Sample an inventory or sum matching batches in the machine snapshot. Use a GUID string or unique definition subtype or display name. |
| Transfer(from, slot, to, slot, item, amount) | Move up to one million units through a physical conveyor path. Recheck balances before retrying a partial transfer. |
| Queue(id, recipe, batches) | Append 1 to 100 batches through a checked native queue snapshot. |
| Light(id, brightness) | Set brightness from zero through the lamp definition maximum. |
| Drive(id, speed, milliseconds) | Drive an attached piston in m/s or rotary joint in rad/s for 100 to 2000 ms within its configured limits. Zero stops motion. |

Python example for a lamp controlled by the first sensor

```python
lamp = Find("Light", 0)
if Sensor(Find("Sensor", 0)):
    Light(lamp, 60)
else:
    Light(lamp, 1)
```

F# example for listing batteries

```fsharp
let mutable i = 0
let n = Count("Battery")
while i < n do
    printfn "%s" Name(Find("Battery", i))
    i <- i + 1
```

A run accepts 64 device calls with up to 16 distinct discovery queries and eight commands. Expressions read samples before any commands run. A compilation or evaluation failure sends no commands. Commands then execute in order. A later refusal stops the run, leaving previous world changes in place. Storage commits after successful execution. Use a new run to check results.

Call station.Schedule(TimeSpan.FromSeconds(5), "check") for a session-only loop. Intervals range from 1 to 3600 seconds after the previous run finishes. The first run waits a full interval. Trigger reads Scheduled. StopSchedule cancels pending work. Saving, disposing, losing the host or a failed tick ends the schedule. Inspect Scheduled, LastResult and LastError. A manually started run can prevent a scheduled run from obtaining the station. Commands never run concurrently on a station.

### Event and ship scripts

Use ScriptDesk 2.0.0 with 0.36.0 or newer. See [Watch a timer](Players/README.md#watch-a-timer) for the editor. SDK mods can subscribe directly on an installed ScriptStation.

```csharp
station.Install("Echo(Trigger + \" on \" + Name(SourceId));");
station.Listen(ScriptEvent.Timer, timerId);
// Later, inspect station.LastResult or station.LastError.
station.StopSchedule();
```

Listen replaces any existing listener or interval on that station. Events from one source coalesce until the next 250 ms check. The active source ignores repeated signals while its handler runs. Other sources can still queue work. The script receives the event name in Trigger, the numeric source in SourceId and its decimal ID string in Argument. SourceId is zero for manual and scheduled invocations. Stop, save, release, source loss, failed execution and world exit end the listener. A manual run or edit can interrupt scheduled automation.

| Event | Source and meaning |
| --- | --- |
| Timer, Button | Native timer activation or panel button signal |
| Inventory, Production, Power | Existing inventory changes, inferred production completion or power state changes |
| Sensor, Door, Connector | Sampled change in detection, door motion or connector attachment. Short transitions may be missed. |

All four script profiles use these functions on the owned host grid. Select the exact block first. IDs change after loading a save.

| Script call | Result or effect |
| --- | --- |
| LCD(id, surface, text) | Claim an empty, unreserved native display and wait for the simulation to confirm the text. Zero-based surface, up to eight panels per station. Release restores the original if an outside writer has not taken over. Find("LCD", 0) includes cockpit displays. |
| Format(number, decimals) | Invariant text with zero to six decimal places |
| Delay(id, seconds), Timer(id, action) | Set the native timer delay within its definition bounds. Actions are "start", "stop" and "trigger". Timer actions can activate existing toolbar assignments. |
| Running(id), Remaining(id) | Timer state and seconds left |
| DoorRatio(id), Airlock(inner, outer, side) | Open fraction and two-door sequencing. Use "seal", "inner" or "outer". Both doors must report closed before one opens. This checks door states only, without atmosphere, pressure or continuous protection against manual overrides. |
| Stored(id), Capacity(id), Charge(id), Flow(id) | Stored MWh, capacity MWh, percentage and signed native MW |
| BatteryMode(id), SetMode(id, mode) | Read or request "auto", "recharge" or "discharge" |
| Docked(id), Ready(id), Dock(id, action) | Read attachment or readiness. Use "connect" or "disconnect" on an aligned connector. The command checks the peer and waits for the link change. Navigation remains manual. |
| Parked(id), Dampeners(id), Mass(id) | Read cockpit parking, damping and total grid mass in kg when available |
| TargetGyro(id), StallWarning(id), Cockpit(id, gyro, warning) | Read and update both cockpit options using booleans |
| Override(id), Thrust(id, fraction) | Read and set thrust override from 0 to 1. Test on a secured grid. Ending a script does not reset thrust. |

Use RunAsync for writes. Native commands can complete after a timeout or cancellation. Inspect actual state before retrying. Stop ends scheduling and does not undo game actions. Keep IDs local to the run and recheck names before moving equipment.

## Flight and messages

ScriptDesk 2.0.0 and API 0.36.0 with the libraries listed above support the following calls in all four restricted profiles. [Link two terminals](Players/README.md#link-two-terminals) walks through the editor.

```csharp
station.Install("Storage = Trigger + \" \" + Argument;");
station.ListenMany(new ScriptListener(ScriptEvent.Timer, timerId),
                   new ScriptListener(ScriptEvent.Message, senderId));
var frames = await station.PreviewAsync("var n=2; Echo(n+1);", BlockLanguage.CSharp);
foreach (var frame in frames) api.Log($"{frame.Line} {frame.Detail}");
```

ListenMany replaces the schedule with one to eight distinct event and source pairs. Listeners returns a copy. Listen still selects one source. The Watch field accepts comma-separated pairs. F8 `ScriptDesk on` adds a pair. One invalidated source stops the group. Stop before changing the source set.

Send(receiverId, text) delivers up to 256 characters to a running station in the same mod on the same owned grid. The receiver must watch Message with the sender ID. Argument contains the latest text for this source in the 250 ms window. Delivery is transient with no acknowledgement. Avoid automatic replies in both directions.

Dbg captures a dry run on a worker. Next replays up to 128 records with line numbers, variable assignments, branch decisions, output, commands and errors. Long details truncate at 160 characters. Use an 870 px or wider viewport. Live reads can change during evaluation. The preview discards deferred commands and storage changes. It cannot predict failures during command application. Other active stations and schedules continue to run.

| Script call | Reading or effect |
|---|---|
| HasAirSample(c), AirDensity(c), InAtmosphere(c) | Cockpit c supplies Keen AirData.Density on the grid. Positive density indicates atmosphere. Missing samples raise an error on the last two calls. This does not measure room pressure or oxygen. SDK property ShipControllerReading.AirDensity. |
| Planet(id), Altitude(id) | Nearest planet name and metres above average radius at the block centre. Terrain elevation varies. SDK method PlanetAltitudeAt. |
| WorldX(id), WorldY(id), WorldZ(id) | Block centre in world metres. |
| Peer(id) | Attached or ready peer ID, zero when absent. |
| DockRange(a,b), DockRight(a,b), DockUp(a,b), DockBack(a,b), Closing(a,b) | From your connector a to a known connector b on another grid. Centre distance and signed local offsets in metres. Positive closing speed means approach in m/s. SDK method DockGuidance. Centre distance stays nonzero when latched. Check Ready before connecting. |
| Navigate(c,x,y,z,speed) | One run controls the approach and braking to a fixed world waypoint. Limit 1 km and requested speed up to 5 m/s. |
| Speed(c), Brake(c) | Read grid speed in m/s or request neutral input until dampeners bring speed down to 0.035 m/s or below. |
| Gyro(c,pitch,yaw,roll) | Request local angular velocity in radians per second for 350 ms then target zero. Maximum magnitude 0.5 rad/s. Requires a working gyro. |
| AutoDock(c,port,peer) | Approach a known stationary peer along the ship's forward axis and verify the native connection. Requires prealignment and a clear corridor. |

### Powered flight

Use an empty working cockpit on an undocked ship with dampeners and opposing powered thrusters. Start at rest. Use a single Run. Navigate now holds the command until arrival (within 18 cm and at most 0.035 m/s), failure or cancellation. It uses short native pilot inputs and leaves the thrust override alone. The speed setting is a target and short pulses can overshoot. Rotation and docking require low gravity (up to 0.05 m/s²). Atmospheric translation requires a positive air sample and at least 15% spare thrust against gravity on each significantly loaded axis, using effective force and total mass. Stay clear of artificial fields. Each flight leg times out after 120 seconds. Five seconds without approach progress stops navigation.

The controller screens the straight route using swept grid bounds and a centre ray against native colliders. On blockage, Navigate brakes and looks for a three-leg bypass at offsets of 3, 6, 12, 24 and 48 m. It checks all three segments before leaving the route and rechecks each approach. One bypass is allowed per waypoint. Tracking and docking stop on blockage. No terrain following or guarantee of clearance around irregular geometry or moving objects. AutoDock requires a known target ID within 25 m and lateral error within 18 cm. Use standard facing ports. Verify there is room for the entire hull at the destination. It does not rotate the ship into alignment.

### Live breakpoints

Click line numbers to mark up to 64 stops. Run saves the program and starts live execution. A pause occurs before a marked statement. Inspect cycles through variables. Step continues to the next statement, Resume runs to the next marked line, and Abort cancels the run. Each pause times out after 90 seconds. The world keeps running. Commands already applied cannot be undone. Commands queued during evaluation only execute once evaluation succeeds. Scheduled scripts run independently of editor breakpoints.

```csharp
var session = station.Debug(new[] { 2, 5 }, "trial", ct);
// Poll from the mod update or HUD without blocking the game.
if (session.Paused is {} stop)
{
    api.Log($"Stopped at {stop.Line} with {stop.Variables.Count} variables");
    session.Resume(singleStep: true);
}
// Observe session.Completion asynchronously. Use session.Abort() to cancel.
```

### Check a waypoint before starting the loop

Use a fixed point in world metres. Print WorldX, WorldY and WorldZ for your own cockpit and choose a nearby, clear destination. Replace all three example coordinates before **Run**. A goal recomputed relative to the cockpit each tick moves with the ship.

```csharp
var seat = Find("Cockpit",0);
if (HasAirSample(seat)) {
    Echo(Format(AirDensity(seat),3));
    if (AirDensity(seat) == 0) {
        Navigate(seat,125.0,20.0,-50.0,0.5);
    }
}
```

For docking, inspect the peer while the connectors are ready or linked. To monitor an approach from farther away, supply the known target connector ID instead of calling Peer.

```csharp
var port = Find("Connector",0);
var target = Peer(port);
if (target > 0) {
    Echo("Range " + Format(DockRange(port,target),2));
    Echo("Closing " + Format(Closing(port,target),2));
}
```

### Approach a known port

Read the connector IDs before the approach. Use an empty ship with its connector facing along negative local Z, and put the receiving connector directly ahead facing the ship. Ensure both are powered and editable. Replace 456 with the actual receiving connector ID in this session.

```csharp
var seat = Find("Cockpit",0);
var port = Find("Connector",0);
var peer = 456;
Echo("Range " + Format(DockRange(port,peer),2));
AutoDock(seat,port,peer);
```

Check Docked and Peer on a **separate run** for post-flight status. Reads in the same run describe the situation before queued commands execute. Keep the target stationary throughout the approach. If the target moves faster than 0.08 m/s, the position check fails. The controller uses a 1.095 m centre-distance gate for the tested connector pair and requires a matching native detector reading.

### Routes and attitude control

### Automatic fleet service

FleetOps with ScriptDesk 2.0.0 starts the fleet service in each single-player world. Only shuttles explicitly enrolled with FleetDuty participate. Save the world after setup. A queued mission on an enrolled ship **can start flying after reload**. Use a backup world, keep grid names unique and leave the approach clear.

1. Use ShuttleAssign on each ship with the same ore, station connector and refinery. Give each ship its own named grid and control panel.
2. On the standby ship run `FleetDuty(207,30);` using its own drill ID. Leave it empty, undocked, powered and unoccupied.
3. On the lead ship, run the following once with its drill ID.

```csharp
FleetDuty(107,30);
QueueShift(107,5000,18,5,12,2);
```

FleetDuty accepts a drill and a service interval of 5–3600 seconds. Pass the assigned ship connector instead of the drill for maintenance only. QueueShift saves work without running it in the current script. ScriptDesk checks due ships every five seconds. Do not run a separate scheduled script on the same panel. The service runs only built-in duty operations. It never evaluates a saved user script during recovery.

If a drill stops working before departure, an equivalent enrolled standby can inherit the mission, site and remaining trips. Both ships must be stopped, empty of drill and hold cargo, undocked and unoccupied. A missing grid, ambiguous address, unresolved cargo transfer or active delivery requires operator attention. The service retries safe work on its next interval. Use Dispatch Hold before parking a ship, or run `DutyOff();` to cancel enrollment and clear its depot target. This does not erase a mission or brake a moving ship.

### Shared supplies and scheduled repairs

```csharp
RepairSupply(106,108);
FleetStock(108,209,"Steel Plate",15,2);
FleetDuty(107,30);
```

Replace the sample item name with a recognized definition or item GUID. FleetStock sets one target per ship. Here the service tops up onboard source 108 from depot 209 toward 15 units, leaving at least two in the depot. The largest configured reserve for the same depot and item applies across the fleet. Transfer requires the assigned dock, accessible conveyors and owned station. The service checks up to 16 incomplete or damaged blocks per maintenance pass and uses the onboard components for native welding. It does not create materials.

### Fleet missions and recovery

Assign each uniquely named ship to its refinery first. Use one control panel per ship. On each panel, configure a spares bin and the source it may draw from. These example IDs refer to inventory zero on two connected blocks on the same ship.

```csharp
RepairSupply(106,108);
AutoRepair(106,16);
```

The welder previews each block, moves only missing components from the chosen source through a valid conveyor path, then checks the cost again. It stops on shortages or rejected transfers. Stock already moved stays in the bin. The supply setting persists with the shuttle and applies before mining departures and to matching ShuttleCare welds. Reassigning the ship clears the setting.

Install the following as a separate program. Use the drill ID and a local radius between 12 and 24 m. Schedule it with `ScriptDesk every 30` for repeated work.

```csharp
Priority(101,75);
FleetShift(107,5000,18,5,12,2);
```

FleetShift starts a new shift or continues a matching saved one. The saved remaining count takes precedence. An occupied site puts the miner on standby if no alternative is free. The next scheduled invocation checks again. All miners using these shifts under the same mod and world share claims. Rank governs flight lanes and dock requests. Site selection prefers a ship's prior claim and then sites without a recent depleted record. It always uses a live survey for travel.

For a **one-time recovery**, inspect the ship, make sure it has stopped safely and run `ResumeShift();` on the original panel. Use `ShiftLeft(101)` for the number of outstanding round trips, including a delivery still returning. A trip counts as complete once back at its departure point. Ore left in the drill is staged before new excavation. An uncertain transfer requires manual inspection and ShuttleResolve. A completed shift rejects another resume. For an abandoned mission, stop scheduling, undock safely and use ShuttleReset to release its claim after resolving any pending delivery. Only explicit FleetDuty enrollment permits automatic mission recovery after loading a world.

### Sustained mining

Use a uniquely named, owned ship and refinery. Follow [shuttle setup](#refinery-shuttles) first. Start stationary in space with an unoccupied cockpit, dampeners, a powered downward drill and conveyor-connected cargo. Leave a clear return lane and check fuel and spare components before dispatch.

```csharp
Priority(101,75);
MineShift(107,5000,18,5,12,3);
```

This requests three complete cycles. The parameters are drill ID, search radius (up to 10000 m), patch radius (12–24 m), target kg per pass, drill time (1–120 seconds) and cycle count (1–128). To run recurring shifts, install the script and select `ScriptDesk every 30`. The next interval begins after the current invocation. Stop scheduling with `ScriptDesk stop`. Dispatch Hold prevents the next launch. Checkpoints cover the freight trip. Use ResumeShift for interrupted MineShift runs. Use FleetShift for automatic continuation when the schedule runs again. Restart the schedule after loading a world.

Each empty departure checks the assigned ore again. When two scans 300 ms apart find no matching samples, the ship searches for the nearest eligible crown outside the patch within 4.9 km of its refinery. It climbs before crossing to a higher site. A depleted patch can still contain buried ore outside the sample or another usable deposit on the same asteroid. The ship stops for blocked approaches, insufficient supplies, missing destinations and uncertain deliveries. A drill timeout alone never proves depletion.

Shuttles reserve flight paths for site transfers and refinery round trips. Overlapping paths and shared docks queue by priority with arrival order breaking ties. Flight safety checks still run during motion. Keep parked ships off the lane. Manual pilots, unrelated scripts, obstacles and unexpected detours are outside the reservation system.

### Asteroid routes

Start from a [shuttle assignment](#refinery-shuttles) with a downward drill, an empty hold and an owned refinery within 5 km of the mining site. Keep the approach clear of parked ships. Run each stage separately so you can inspect the survey before committing to flight.

```csharp
Prospect(107,5000);
```

Use OreCount, OreName and OreRange on a later invocation. Prospect replaces the panel survey with the highest solid sample in the ship's up direction on each eligible loaded asteroid, nearest first. It skips crowns without a harvestable yield. Search range is 1–10000 m. At most 32 nearby maps through 512 cells per axis are considered, sampled at up to 64 cells per axis. Buried ore, thin veins and unloaded rocks can be missed.

```csharp
TravelSite(107,5000);
```

TravelSite repeats the scan, picks the closest crown matching the assignment and flies in cruise legs at the configured speed. Start stationary in space and undocked. The pilot aims the drill centre 8 m above the sample and checks nearby voxels. Mining separately checks the surface with a ray. If the survey or clearance check fails, inspect the ship and site before retrying.

```csharp
AutoRepair(106,8);
Priority(101,75);
ShuttleRoute(107,18,5,12,2);
```

ShuttleRoute takes drill, local radius in metres, target kg per pass, drilling seconds and 1–32 cycles. Each cycle mines, docks, unloads, services and returns. Existing selected cargo skips mining. A configured ShuttleCare spares bin also funds a preflight pass over up to 16 blocks. AutoRepair accepts a spares block and a limit of 1–64 blocks. It starts with the least complete block and consumes inventory zero components. Native welds also repair lost health. Prepaid parts and missing supplies can stop the pass. Destroyed blocks need replacement.

For a loaded courier use `ShuttleCycle();` to deliver once and return. Both commands queue for the destination before launching, highest rank first with arrival order breaking ties. A waiting ship times out after ten minutes. The winner keeps its turn through return. Other pilots and manual flights can still obstruct the lane. A stopped or cancelled route keeps trip checkpoints, but the remaining cycle count is local to the invocation. Resolve uncertain transfers before restarting. For continuous operation, install just `ShuttleRoute(107,18,5,12,1);` and use `ScriptDesk every 30` on the selected station. The scheduler waits for the run to finish and stops on errors. Use `ScriptDesk stop` to stop scheduling.

The Dispatch tab sets a temporary hold or rank override for each assigned shuttle. Hold prevents a new cycle or cancels a waiting launch. It never brakes a ship in flight. Clear Hold and rerun the command to resume. Rank applies on the next queue entry. Reopen after adding ships. Rank overrides clear on world unload. FleetDuty ships retain Hold until you clear it.

### Refinery shuttles

Use ScriptDesk 2.0.0 in a backed-up single-player world. Give each loaded grid a unique name and replace the sample IDs with current IDs. Start with an empty cockpit, active dampeners and a clear approach in low gravity.

On one panel per ship, configure the pilot, forward connector, ore hold, remote connector, remote refinery, item name or GUID and speed in m/s. Inventory zero of the hold must have a physical path to the connector. The remote station needs a conveyor path from the connector to the refinery input. The station and ship must be locally owned.

```csharp
ShuttleAssign(101,102,103,201,202,"Iron",2);
ShuttleCare(104,203,5,105,106);
```

ShuttleCare is optional. It selects the ship tank, station supply tank, target percentage, block to weld and separate onboard parts inventory. Use matching gas types. At the dock the ship tops up to the target and tries to finish construction with real components. A fully built healthy block needs no work. Missing components or prepaid materials may stop service. This does not replace destroyed blocks. Reassigning a route clears its previous service options.

Save the assignment once. After loading ore into the designated hold, run the following from the same panel.

```csharp
ShuttleRun();
ShuttleReturn();
```

If the ship has a drill already positioned over a deposit, prepend `ShuttleMine(107,18,5,12);` to that trip script. It selects a local site for the assigned ore, requests a 5 kg pass within an 18 m survey and a 12 second drill limit, then stages the ore in the hold. Connect drill 107 to the hold or assign the drill itself as the hold. Keep other automated transfers off the measured inventories. ShuttleRun sends **all** of that ore from the assigned hold, including earlier stock.

The shuttle records the departure point, sends the selected stack type to the refinery and services the ship if configured. Return undocks, flies back to the departure coordinates and resets the trip for the next load. Leave off the second command to stay docked. The 5 km freight limit and automatic docking requirements apply. This script leaves the refinery queue unchanged.

Read `ShuttleStatus(101)` from the original panel. The fleet dashboard also shows the saved state. No ship starts flying just because the world loads.

| State | Action |
|---|---|
| Ready | Load ore and start ShuttleRun. |
| Outbound | Resume ShuttleRun with the original hold and dock available. |
| Review | Inspect both inventories. Use `ShuttleResolve(101,1);` if fully delivered, or 0 only if the entire load still needs shipping. Then resume ShuttleRun. |
| Service | Correct the service issue and run ShuttleRun again. It skips the completed transfer. |
| Complete | Use ShuttleReturn while docked, or manually depart and use `ShuttleReset(101);`. |
| Returning | Resume ShuttleReturn after stopping the ship. |

Restore the corresponding world settings along with a game backup. An older game snapshot can disagree with newer assignment data.

### Asteroid sites

Point the ship's downward drill at an exposed asteroid surface and stop within scan range. Excavate and MineLoop now check nearby samples in 3 m tiles and evaluate up to 24 candidates within 12 m horizontally. They require a ray hit on the selected voxel map and reject deeply buried ore. A barren surface can return no site. The ship does not search the entire system or rotate itself toward an asteroid. Leave space for the full hull to move and retreat.

```csharp
Excavate(101,107,"*",18,5,12);
```

### Mining cycles

In ScriptDesk 2.0.0, replace sample IDs with live block IDs. Start hovering above a clear patch of exposed ore. Leave room overhead for the entire ship. After drilling, Excavate now climbs vertically toward its starting altitude before another survey. A cancelled script stops controlling the ship immediately. Check its position before restarting.

For independent mining into the drill inventory, this requests three passes, each with a 16 m scan radius, a 5 kg batch target and a 12 second drilling limit.

```csharp
MineLoop(101,104,"Iron",16,5,12,3);
```

For coordinated work, set a target on a dispatcher panel. Use a local block ID, a unique order name, an unambiguous item name or GUID, total kg and priority from 0 to 100.

```csharp
MineOrder(301,"plates","Iron",80,90);
```

On each mining ship, run the following with its own cockpit, drill, survey radius, batch kg, drilling seconds, pass limit, primary refinery and alternate refinery. Repeat the primary ID when there is only one machine.

```csharp
MineFleet(101,104,16,5,12,4,105,106);
```

The board is scoped to this mod and saved world. Each pass reserves an available batch of the highest-priority nearby order. Miners can split a large order. Updating the same name and item changes the total and priority for subsequent passes. A zero target suspends new claims. Current batches can finish. Read `OreDue(301,"plates")` on a later run for outstanding kg or -1 if absent. Progress counts newly mined material of the requested type even if delivery later fails. Native batches may overshoot. The board stores up to 128 orders and can prune completed orders when full.

Each worker runs 1–32 passes and returns early if no matching unclaimed ore remains. Use the scheduler for recurring runs. Workers drain the drill before starting and after each pass. Use dedicated drills and keep other automation away from their contents. The receivers must be on the same grid. To drain a drill separately, use `FeedOre(104,105,106);`. Each transfer checks the physical conveyor path and native inventory limits. If the first receiver cannot accept the entire stack, the worker tries available capacity and then the alternate. If both are unavailable it waits in half-second intervals for about ten seconds. Check remaining contents and retry FeedOre after a persistent failure. This command feeds the input inventory and leaves production queue management to the refinery operator.

If Keen automatically moves drill output into a cargo container, use a dedicated buffer on the same grid. Append the cargo ID to the worker call.

```csharp
MineBuffered(101,104,16,5,12,4,105,106,107);
```

This worker measures the requested ore across the drill and cargo inventory zero. It routes only the increase above the buffer's starting quantity each pass. Keep unrelated transfers off that container. If a delivery stops, inspect both inventories. To explicitly send **all** iron from the container, including old stock, run `FeedBuffer(107,105,"Iron",106);`. If there is no alternate input, repeat 105. Neither command creates items.

Use `JobPriority(301,"run-01",95);` or `JobCancel(301,"run-01");` for open freight jobs. Assigned deliveries keep their existing terms. Freight cruise, automatic docking and surface flight can brake and recheck a temporary obstruction. If the path remains blocked, inspect the route before resuming. A docked delivery retries a failed preview before submitting any inventory change.

### Fleet dispatch and mining

Use ScriptDesk 2.0.0 in a saved single-player world. Replace the example IDs with live block IDs. Each ship and depot needs a unique grid name. Commands execute in order after script evaluation, so read the results on a later run.

#### Dispatch from a shared board

On a dispatcher panel, use a local block (301) and a receiving connector (201) on an owned remote grid. This order sends four plates to inventory zero of the connector itself. Use a unique item name or definition GUID.

```csharp
PostJob(301,"run-01",201,201,0,"SteelPlate",4,90);
```

On the loaded courier, use cockpit 101 and connector 102. In this example the cargo is in the connector. To use a hold, replace the third argument with the connected hold ID.

```csharp
Dispatch(101,102,102,0,5);
```

Dispatch claims one open order per ship, highest priority first (0–100), oldest first on ties. It skips insufficient stock, unavailable receivers and docks reserved by another port. Start undocked. Cruise speed is above zero through 5 m/s. Each leg requires loaded grids within 5 km. A single run allows 64 cruise steps up to 120 seconds of nominal travel each. Allow extra time for braking and docking. Use clear approaches and compatible connector orientations. The board holds up to 128 orders and prunes completed jobs when full.

By default the courier only sends the ordered quantity. To automatically empty the source on arrival, append this second command to the dispatch script **only if all eligible jobs use receiver 201**. Otherwise run it from a dock event after checking the destination.

```csharp
Unload(101,102,102,0,201,0);
```

Unload needs an existing connection. It groups at most 64 item types, checks the conveyor route and verifies both inventories for each transfer. A later failure can leave earlier items delivered. Inspect both sides before retrying.

#### Recover a flight

Read `JobStatus(301,"run-01")` from a local block on any panel of the same mod and world. After a restart use `DispatchResume();` on the assigned panel for an Assigned job, or `FreightResume();` for a private route. These calls locate blocks by grid name, cell and definition. Keep the panel, cockpit and cargo blocks in place. Flight never starts just because a save was loaded.

A Review state prevents automatic replay when a transfer was submitted without a confirmed outcome. Inspect both sides. On the assigned panel `JobResolve(101,"run-01",1);` confirms delivery in Review. Use 0 to release an Assigned or Review order back to Open only when the full quantity still needs shipping. Delivered orders cannot resume. Unknown means the name is absent. Mod settings are separate from game snapshots. After restoring an older save, reconcile the inventories with the board before issuing another order.

#### Scan and excavate

Run `ScanOre(104,12);` on drill 104. On a subsequent run use `OreCount(104)`, then `OreName(104,0)` and `OreRange(104,0)` for the nearest result if the count is positive. Results are local to the live station. The range is in metres. A sample describes a material's potential yield.

```csharp
Excavate(101,104,"Iron",12,5,12);
```

This example rescans within 12 m, approaches a surface sample and runs the drill until it gains at least 5 kg or reaches the 12 second mining limit. Use a yield name, material subtype, item GUID or "*" for nearest. The mass limit counts all drill inventory gain, so check the actual contents afterwards. Use a 2–24 m radius and 1–120 seconds. For a planetary pass, start level and stationary in atmosphere with dampeners, an empty cockpit, spare capacity and a powered downward drill projecting at least 1 m below the hull. Keep the horizontal offset within 12 m. Clear the entire hull path yourself. Terrain rays check the drill path only. The ship retreats upward after drilling. Check clearance before repeating. Sideways travel requires at least 1 m beyond the drill tip along the sampled path.

### Persistent freight

Give each grid a unique name. All referenced grids must be loaded when defining and running the route. Save the plan on the same Control Panel you intend to run. In this example 101 is the cockpit, 102 is the forward connector and 201 is a receiving connector. Replace all example IDs and item names.

```csharp
FreightClear(101);
FreightAdd(101,102,201,102,0,201,0,"SteelPlate",4);
```

Replace that script with the following for subsequent trips to pending stops.

```csharp
Priority(101,80);
FreightRun(101,4);
```

- FreightAdd uses the CargoStop arguments. Add up to 32 stops in batches within the eight-command run limit. The plan stores grid names, block cells and definition IDs. Moving or renaming a block can invalidate the plan.
- FreightRun requests low-gravity travel at up to 5 m/s. Stay within 5 km and the simulation streaming range. It approaches a point 8 m out from the destination port, then requests a reservation and aligns. The 64-leg limit and per-leg timeouts can interrupt a long flight. Rerun to resume from the current position. No background flight runs while unloaded.
- FreightNext(c) reads the zero-based index of the next stop. A checkpoint precedes each inventory write. After an ambiguous interruption inspect the inventories. Use FreightResolve(c,1) to acknowledge a delivered stop or FreightResolve(c,0) to retry an unsent stop. Reconcile partial transfers manually first. FreightClear discards a resolved list.
- Priority(c,0–100) sets dock priority for the rest of this run. The default is 50. Higher priorities win simultaneous requests with arrival order breaking ties. Active leases keep their place. ReserveDock(port,peer,seconds) requests 1–300 seconds and waits up to eight seconds after the 150 ms bidding window. DockOwner(peer) reads the reserving connector ID or zero. ReleaseDock(port,peer) releases it. These are local ModKit reservations. They cannot stop a manual pilot.
- Mine(drill,kg,seconds) runs a stationary powered drill at the face for up to 120 seconds. It monitors the drill's inventory gain. Keep conveyors from moving material during the run. Mining occurs in batches and can overshoot the requested mass. A timeout may leave a partial load. The command does not prospect or steer.

### Cargo routes and service

Each CargoStop takes the same arguments as Deliver. This C# example uses illustrative block IDs. Replace them with your own and use an unambiguous item name or GUID.

```csharp
CargoStop(101,102,201,102,0,201,0,"SteelPlate",2);
Service(102,103,80,180);
CargoStop(101,102,301,102,0,301,0,"SteelPlate",2);
```

Start in low gravity within 25 m of a compatible forward-facing approach. The ship docks, delivers and waits for verification. The next different stop in this run releases the previous dock and backs out 4 m. Keep the next port within 20 m of the previous one and leave the entire retreat and transit lane clear. The final stop remains docked. Use up to eight deferred commands including service. No automatic replay or rollback occurs.

- `Service(port,device,percent,seconds)` waits for a connected ship battery or gas tank to reach the target. Choose above zero through 100% and 1–300 seconds. Provide a powered source and proper gas connections. The command requests Recharge or stockpile and attempts to restore the original mode on exit. Discharge-only gas tanks must be switched to Auto first. A timeout stops later commands.
- `Refuel(port,receiver,supply,percent,seconds)` requires owned tanks holding the same gas. Use a source in Auto or discharge mode. On one grid, ModKit requests discharge and stockpiling and restores changed modes. Across a paired dock, ModKit checks the connection and enabled paths on both sides before each conserved transfer of up to 50 L. The amount is capped by the source contents and remaining target. An interruption can leave a partial fill. Other consumers may change readings. Use a dedicated network for metering.
- Battery and local tank targets are stopping thresholds sampled on the simulation thread. Native flow continues between samples and can overshoot. A target below the current reading does not drain the receiver.
- `ReserveHome(c,tank,percent,speed)` arms one run. Pass zero for the ship battery bank or a local tank ID for gas. Save home first. At or below the threshold the script skips remaining commands and attempts ReturnHome at up to 2 m/s. Checks occur on arming, departure and flight updates. This does not release a dock or guarantee sufficient range.
- `Traffic(c)` forecasts crossing moving grids over four seconds using current velocities. Flight also checks intended travel and cancels a threatened leg with neutral input for dampener braking. Avoid blind turns and keep clearance for braking. Unloaded grids, acceleration and fast rotation can defeat the prediction.
- `LandNear(c,x,y,z)` searches around a target within 24 m horizontally, sampling all lowest supports. It tries offsets of 4, 8 and 12 m along each grid axis within the 24 m limit. It selects a flatter site when support height spread exceeds 0.35 m. Keep lateral transit space clear. It cannot conform gear to a steep slope.
- Corridor now checks side paths at 6, 12 and 24 m offsets before climbing around a blocked segment. Each leg is checked again in flight.

### Planetary corridors and delivery

Use an empty, level, powered ship with dampeners on and 1–32 blocks on its lowest layer. Commands take block IDs. Use a backup world and keep Abort available.

- `Corridor(c,x,y,z,clearance,maxClimb,speed)` flies toward a world position projected onto the starting horizontal plane. Use a cockpit c, 2–60 m target hull clearance, 0–60 m climb budget above the initial cockpit height and a speed above zero up to 2 m/s. One leg is limited to 500 m and 900 seconds. The controller rejects climbs beyond the budget with 0.22 m positioning tolerance.
- Cruise samples beneath the supports at intervals up to 2 m. If three ray attempts miss, both voxel and radial readings must agree within 2 m over a 0–100 m range. The higher surface wins. The controller checks the ship envelope and searches above obstacles in 3 m steps up to 45 m per obstruction. It can stop if no overhead passage is available. Corridor can also attempt short lateral detours.
- `EmergencyLand(c)` checks below the hull, then four directions at 4, 8 and 12 m. It requires physical ground or static pad hits with at most 0.35 m spread across supports. The approach needs thrust. Below 0.30 m indicated clearance and 0.10 m/s it can secure a ready landing gear to a static grid. Check the lock separately on terrain.
- `EnergyPercent(c)` returns charge weighted by functional battery capacity. `FuelPercent(tank)` and `FuelLiters(tank)` read a specific gas tank. Choose the correct gas. Readings do not predict range or automatically trigger landing.
- `Deliver(c,port,peer,source,sourceIndex,dest,destIndex,"item",amount)` uses DockAlign for the final approach within 25 m or accepts an existing matching dock. Use an inventory on your ship and one on your owned receiving grid, zero-based inventory indices and an item definition GUID. It waits for a conveyor connection, previews capacity, sends once and verifies both inventory changes. The ship stays docked. Check both inventories before retrying after partial or unconfirmed transfers. Keep competing sorters off during verification.

### Return to base and docking

Save the position of an empty cockpit at the base once. In space, pass zero for clearance. Over a planet, choose a safe height above the surface, such as 15 m. The saved value belongs to this station in the local world settings.

```csharp
var c = Find("Cockpit",0);
SetHome(c,15);
```

Run a separate script after departure. Do not call SetHome again unless you want to replace the destination.

```csharp
ReturnHome(Find("Cockpit",0),2);
```

ReturnHome flies to the saved coordinates in space or hovers over the saved site at the specified clearance in atmosphere. It leaves docking and gear release to the caller. A script can call it on an event. It does not arm a background failsafe. The home point stays fixed if the base moves.

| Call | Operation |
|---|---|
| DockAlign(c,port,peer) | In low gravity, face the other owned grid's connector, correct lateral offset, match point velocity and confirm the requested latch. Use a grid-forward local connector, approach the front of the target within 25 m and leave room to turn. Limits are 0.25 m/s grid speed, 0.05 rad/s rotation and 0.5 m/s at the approach point. These are refusal thresholds, not a guarantee of capture. |
| GearReady(g), GearLocked(g) | Read native magnetic state. Find("LandingGear",0) includes magnetic plates. |
| GearLock(g), GearRelease(g) | Wait for a confirmed lock or release. Release disables auto-lock if active. Check other gear before taking off. |
| LandLock(c,g,x,y,z) | Approach the site, descend and confirm the selected magnetic gear locked. A refused lock can leave the ship on the ground unlocked. |

### Atmospheric legs

Surface flight uses the target's horizontal displacement in the local tangent plane. The vertical coordinate along gravity is replaced by measured clearance. Begin level in atmosphere, within 100 m of the surface. FollowTerrain and atmospheric ReturnHome support up to 500 m horizontally per leg. Land and LandLock support 100 m. Use a flat, unobstructed site with 1–32 bottom supports. Physical rays sample their centers and look ahead up to 12 m at intervals of at most 2 m. Narrow obstacles, projections and gaps between samples may be missed. Atmospheric cruise has a 15-minute limit and 512 steps. Each individual move and the landing approach have a 120-second limit. Keep the pilot seat empty and dampeners enabled.

```csharp
var c = Find("Cockpit",0);
FlyTo(c,WorldX(c)+3,WorldY(c)+1,WorldZ(c)-1,0.8,0.2,0.12,-1,0.08,1,0);
```

Use this example only in open space. In atmosphere, use a separate script such as `Land(c,WorldX(c),WorldY(c),WorldZ(c));` to descend directly below the current cockpit.

Use ScriptDesk 2.0.0 with SE2API 0.36.0 in an owned, uniquely named single-player grid. The commands use a cockpit ID c. [Save and fly a route](Players/README.md#save-and-fly-a-route) gives a round trip in C# mode.

| Call | Behaviour |
|---|---|
| FlyTo(c,x,y,z,speed,fx,fy,fz,ux,uy,uz) | Fly to world coordinates while aligning the grid to forward and up. Uses native movement and gyro pulses together. Low gravity only. Leave space for the entire turning hull. An obstructed approach aborts. |
| DockMoving(c,port,peer) | Match peer velocity in low gravity and wait for a confirmed connector latch. Use prealigned facing ports on owned grids within 25 m, with the peer ahead along grid negative Z. Limit peer speed to 0.25 m/s and angular speed to 0.01 rad/s. Initial lateral error must stay within 18 cm. |
| FollowTerrain(c,x,y,z,clearance,speed) | Fly short level legs above sampled ground or static pads. Choose 2–60 m clearance under the lowest blocks and up to 2 m/s. |
| Land(c,x,y,z) | Approach at 3 m clearance and descend slowly over a level site. Requires low speed and repeated close surface readings. Leaves dampeners on. No gear lock. |
| RouteResume() | Rebind the stored cockpit on the current terminal grid by cell and definition, then continue the first unfinished waypoint. Explicitly run RouteRun once to establish the binding. |
| Align(c,fx,fy,fz,ux,uy,uz) | At rest in low gravity, rotate the grid to the specified world forward and up directions. Forward is grid negative Z and up is positive Y. Choose nonzero, nonparallel vectors. The controller orthogonalizes up and uses short gyro commands until angular error is within 0.012 radians. Allow room for the full rotation. |
| Track(c,target,dx,dy,dz,speed,seconds) | Follow a block on another owned grid for 1–60 seconds, using an offset in world metres. Target speed must stay at or below 5 m/s. Stop with dampeners at the end. Choose a clear offset well outside both hulls. Tracking follows position updates and can lag. |
| RouteAdd(c,x,y,z,speed) | Append a fixed waypoint to the terminal's route. Up to 32 points, speed above zero through 5 m/s. Limit each leg to 1 km. |
| RouteRun(c) | Run remaining legs in order. Save the next index after each successful arrival. Completion does not loop. |
| RouteNext(c), RouteCount(c) | Zero-based next index and total points. Equal values mean no unfinished legs. |
| RouteReset(c), RouteClear(c) | Rewind to point zero or remove every point. |

Routes belong to the programming terminal and use its existing per-world local settings key. Keep the grid name and host position stable. Edits and flight are deferred commands. Reads during evaluation see the last committed route. A refused leg preserves its index. Reloading a world never launches a route automatically.

```csharp
station.SetRoute(new[] {
    new ScriptWaypoint(firstPosition, 0.5),
    new ScriptWaypoint(homePosition, 0.5)
});
var saved = station.Route;
api.Log($"Next waypoint {saved.Next} of {saved.Points.Length}");
```

Align and Navigate can run in sequence for orientation and translation. Align uses the grid frame, independently of the cockpit's mounting direction. Recheck clearance after rotation. For example, `Align(c,0,0,-1,0,1,0);` restores the world-axis orientation. Route points store positions and speeds only.
