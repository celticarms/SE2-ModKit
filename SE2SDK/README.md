# SE2SDK 0.36.3-alpha

Create a native C# mod for Space Engineers 2 on Windows. This independent preview targets SE2ML. Use PowerShell 7 and the .NET 9 SDK. The game is needed only for in-game testing.

## AudioDesk developer example in 0.36.3

Build Examples/AudioDesk and load it in an isolated SDK session. Run the mod ID as a console command to open the sliders. Append `list` to see sources, `block 123` for a specific active ID, or `voice` to preview your own Documents/SE2AudioDesk/voice.wav recording. Use PCM16 mono or stereo, 8–96 kHz, up to 15 seconds and 8 MiB. No recording ships with the example. The Player download contains no audio desk or audio command.

Check `Api.Audio`, `Api.SoundEvents` and `Api.ActiveSounds` before offering a control. Group, definition, block and path gains use the lowest matching request. Dispose each handle to release it. Native loop metadata may be unknown. Windows effects use the default playback device.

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

## Standalone mod projects

[ScriptDesk](https://github.com/celticarms/ScriptDesk) · [RoutePilot](https://github.com/celticarms/RoutePilot) · [FreightOps](https://github.com/celticarms/FreightOps) · [FleetOps](https://github.com/celticarms/FleetOps)

Clone each project separately. Run its Setup.ps1 to restore the pinned API and packager.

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

## Survey and docking primitives

Use `await api.ScanOreAsync(origin,12,ct)` for the nearest solid sample per harvestable yield. OreSample.Cells counts matching sample cells at the scan resolution. It cannot predict ore mass. ScriptStation.Survey contains that panel's latest scan. FreightOps owns the job board. Use script commands on an owned ScriptStation to post, claim, resume or resolve orders. [Dispatch and mining examples](../SCRIPTING.md#fleet-dispatch-and-mining)

ScriptStation.Freight reads a saved FreightPlan. SetFreightPlan replaces it while idle. Each FreightAddress uses a unique grid name, block minimum cell and definition GUID. ModContext.ReserveDockAsync, GetDockReservation and ReleaseDock coordinate access across mods. MineAsync takes a drill ID, desired inventory gain in kg, timeout in seconds and cancellation token. [Freight and mining guide](https://github.com/celticarms/SE2-ModKit/blob/v0.36.3-alpha/SCRIPTING.md#persistent-freight)

Use ModContext.FleetConflict(gridId) for a four-second forecast against moving grids. ReservePolicy(tankId, threshold, speed).ShouldReturn(percent) compares a validated reserve against a live reading. A tank ID of zero selects battery monitoring in ScriptDesk. Check DeviceInfo.GasDischargeOnly before starting gas service. ModContext.SetGasTankDischargeAsync(id, enabled, token) switches between discharge and Auto and refuses stockpiling tanks. Restore any changes after service. [Cargo route guide](https://github.com/celticarms/SE2-ModKit/blob/v0.36.3-alpha/SCRIPTING.md#cargo-routes-and-service)

Read functional batteries with ModContext.ReadFlightEnergy(gridId) for StoredMWh, CapacityMWh and Percent. Check CapacityMWh before accessing Percent. ModContext.ReadTankLevel(blockId) returns a nullable TankLevel with Resource GUID, Liters, CapacityLiters and Percent. Match the resource to your engines before interpreting the reading as fuel. [Planetary flight and delivery](https://github.com/celticarms/SE2-ModKit/blob/v0.36.3-alpha/SCRIPTING.md#planetary-corridors-and-delivery) covers the corresponding ScriptDesk commands.

Use ScriptStation.SetHome(new FlightBase(position, clearance)) to store a return point. Zero clearance selects space flight. Use 2–60 m for atmospheric return. ScriptStation.Home reads the saved point or null. In ScriptDesk, SetHome samples the cockpit and ReturnHome flies back. Use DockAlign for slow rotating ports and LandLock to finish a landing with a magnetic lock.

Use FlyTo for combined gyro and thrust commands, DockMoving for velocity matching, and FollowTerrain and Land for level atmospheric flight. ScriptRoute exposes CockpitCell and CockpitDefinition once RouteRun has bound the pilot seat. Run RouteResume() explicitly after a reload.

See [routes and attitude control](../SCRIPTING.md#routes-and-attitude-control) for the new commands, route persistence and ScriptStation.SetRoute.

Use [live breakpoints](../SCRIPTING.md#live-breakpoints) to pause an installed script, inspect locals, step and resume. [Powered flight](../SCRIPTING.md#powered-flight) replaces the experimental impulse assist. Existing scripts should issue Navigate once per waypoint and allow time for arrival.

Build [ScriptDesk](https://github.com/celticarms/ScriptDesk) or install ScriptDesk 2.0.0. Use RunAsync for device commands, Schedule for recurring evaluations and Listen for a single event source. [Event and ship scripts](../SCRIPTING.md#event-and-ship-scripts) includes the SDK example and command list. [Grid automation examples](../SCRIPTING.md#grid-automation-in-0351) cover sensor lighting and battery discovery. ScriptDesk keeps up to eight stations active with one editor. Use ListenMany for multiple sources and PreviewAsync to trace a draft without applying writes. See the [language reference and API walkthrough](../SCRIPTING.md#block-scripts) and [player steps](../Players/README.md#scriptdesk).

## Factory examples in 0.34.1

RequestDesk logs recipe, inventory-derived completion and sampled resource events for one block. Replace the placeholders with current inventory indices, runtime block IDs and the item definition GUID. The check is read-only. Pull requests real materials from any eligible source.

```text
RequestDesk watch machineId
RequestDesk check sourceId sourceSlot destinationId destinationSlot itemGuid
RequestDesk pull destinationId destinationSlot itemGuid 40
RequestDesk watch 0
```

UpgradeBench can use an existing adjacent powerable block as a module. Install it on a named grid with face contact, then use its block ID. Each saved slot name stores one profile per world in this example. Saving the same slot again replaces its previous profile.

```text
UpgradeBench mount machineId Speed adjacentBlockId
UpgradeBench save machineId Speed
UpgradeBench show machineId
UpgradeBench restore Speed
UpgradeBench forget Speed
UpgradeBench remove machineId Speed
```

The sample attempts to restore saved profiles five seconds after storage becomes ready. Retry restore if the grid loads later. Use forget as well as remove to prevent a future restore. See [factory services](../SCRIPTING.md#factory-services-in-0341).

## UpgradeBench in 0.34

Install the sample in a backed-up single-player world. Use F8 to list production blocks, then substitute the chosen ID for 123. Choose a powered refinery you own. This example changes gameplay and charges no construction cost.

```text
UpgradeBench list
UpgradeBench install 123 Speed
UpgradeBench install 123 Yield
UpgradeBench install 123 Power
UpgradeBench show 123
UpgradeBench remove 123 Power
UpgradeBench remove 123 Yield
UpgradeBench remove 123 Speed
```

Each slot belongs to the installing mod in this world session. The example applies 1.5x speed, 2x output and 0.75x active power demand. Install creates a software slot. Mount ties one to an existing physical block. The sample adds no new inventory item or model. Use save to retain an upgrade profile.

See the [upgrade and resource API](../SCRIPTING.md#production-upgrades-and-resource-flows) and [native coverage review](../KEEN-API-AUDIT.md).

## Live docking and recovery in 0.33.8

Start with two powered supplier grids physically supported when disconnected. Use a test save. The commands below use runtime block IDs. Replace the argument names with numbers.

```text
SupplyDesk paths homeCargo assembler target cargoA smelterA cargoB smelterB
SupplyDesk network homeCargo assembler target cargoA smelterA cargoB smelterB
SupplyDesk docks factoryGridId
SupplyDesk undock supplierConnector factoryConnector
SupplyDesk status
SupplyDesk peer supplierConnector
SupplyDesk dock supplierConnector factoryConnector
```

Paths reports native node counts for each input, output and connector crossing. Both suppliers must be docked to configure the line. A valid physical route can still reject an item or lack space. Undock releases a real connector. An unsupported grid can fall in gravity. Dock requires both ends in range. Check the peer ID and confirm the result with docks.

The remaining supplier can take over automatically. When the original returns, it can contribute on the next pass. Save the world with an order in progress, exit and reopen it with SupplyDesk enabled. Check status before entering a new order. The mod restores the plan from local world settings and reads existing stock and queues. Moving the world to a different computer does not copy these settings. Use unique grid names. Recheck IDs after loading.

## Multiple suppliers in 0.33.7

Install SupplyDesk. Give each supplier its own named grid, iron ore cargo and smelter. Physically dock each supplier to the factory. The factory needs cargo and an assembler. Use block IDs for equipment and the factory grid ID for discovery.

```text
SupplyDesk docks factoryGridId
SupplyDesk check homeCargo assembler target cargoA smelterA cargoB smelterB
SupplyDesk network homeCargo assembler target cargoA smelterA cargoB smelterB
SupplyDesk controls
```

Align the yellow ports face to face. SupplyDesk network requires a physical conveyor route for local transfers as well as dock transfers. For your own schedules set `RequirePhysicalPath = true` to enforce this on the same grid. The API default remains false for compatibility.

Check previews one step. Network saves the line and starts production. Supply one to eight cargo and smelter pairs. SupplyDesk discovers the links between those grids and prefers the original dock. It skips disconnected or unresolved automatic suppliers. Only steel plates may cross. The legacy start command pins one specific pair.

Use controls or Ctrl+Shift+M for the native pointer and Escape to release it. Use `SupplyDesk dwell` from the closed state for one-second hover activation. Pause and resume affect new work. Page cycles through groups of five when a mod supplies multiple orders. See [supplier selection](../SCRIPTING.md#multiple-suppliers).

## Supply desk in 0.33.6

Use two named, connected grids you own in single-player Survival. Put iron ore in the supplier cargo. Connect it to the smelter and outbound connector. On the receiving grid, link a cargo container to the other connector and an assembler. Install SupplyDesk and use session block IDs in the console.

```text
SupplyDesk preview outboundConnector supplyCargo smelter homeCargo assembler target
SupplyDesk start outboundConnector supplyCargo smelter homeCargo assembler target
SupplyDesk pause
SupplyDesk resume
SupplyDesk stop
```

The target is the number of heavy-duty plates to maintain in home cargo. Each side reserves 1 MW. The smelter produces steel plates in batches of up to four. Only steel plates may cross the selected dock. Preview reports one step. Start saves the order and replaces the previous SupplyDesk job. Pause keeps monitoring without issuing new work. Stop removes the saved order. Neither action clears machine queues.

Use Ctrl+Shift+P to toggle pause and Ctrl+Shift+N for the next five orders, or click the buttons when the game cursor is available. Use one production dashboard at a time. The example has one order. See [cross-grid production](../SCRIPTING.md#cross-grid-production) for multiple orders.

## Production desk in 0.33.5

Install ProductionDesk and open the developer console in a single-player world. Substitute session block IDs in this command.

```text
ProductionDesk preview bufferId destinationId reserveMW smelterId assemblerId refineryId fabricatorId
```

Use two cargo containers on the same grid as the four machines. Put iron, copper, gold and magnesium ore in the buffer. Preview shows the next step on the HUD. Replace preview with start for automatic production of one heavy-duty plate (priority 80) and one laser (10). Use `ProductionDesk stop` to stop replenishment and hide the HUD. Existing queues remain. Start again after loading a world. See [production scheduling](../SCRIPTING.md#production-scheduling) to customize orders.

## Production fleets in 0.33.4

Install FleetManager or build the new starter. Run `FleetManager preview supplyId destinationId recipeGuid productGuid quantity machineId machineId`. Supply and destination use slot zero on the same named grid as the machines. Pass from one to 32 distinct machine IDs. The example limits each machine to four batches per pass. Use a dedicated product bin.

Change preview to enable to save and start the rule. It resumes when the mod loads in that save. Run `FleetManager stop` to stop and forget it. Queued batches remain. Avoid running multiple managers against the same stock. A split or merge requires checking the grid bindings before restarting. See SCRIPTING.md for cross-grid routing, claims and ingredient planning.

## Stock planning in 0.33.3

Build Examples/StockPlanner. Run `StockPlanner preview machineId supplyId destinationId recipeGuid itemGuid quantity`. Replace the arguments with current IDs and a positive integer quantity. Supply and destination are cargo blocks on the machine grid using slot zero. Use the recipe catalog for GUIDs. Change preview to apply for one live action, then inspect the result. The sample stages ingredients, queues up to two batches when idle or delivers finished stock. It never starts a repeating job.

For a route query use `GridLogistics gridId sourceBlockId sourceSlot destinationBlockId destinationSlot`. Node numbers belong to the current sample. Check an actual transfer preview before moving items.

## Grid logistics in 0.33.2

Build Examples/GridLogistics or use the GridLogistics Visual Studio starter. Run `GridLogistics <grid ID>` in the developer console. It shows inventory count, reciprocal pairs, the twelve largest stock totals, machine batches and resource rates. Use the runtime grid ID from the block inspector. The command is read-only.

## Native terminal groups in 0.33

Build Examples/GroupReport and run its command in the developer console. It reads the game's group list and reports how many members accept a power command. It makes no changes. No Block Studio assets or hydraulic parts are required.

To create a group, pass a grid ID and a list of ungrouped functional block IDs to `Api.CreateTerminalGroupAsync`. Keep the returned snapshot for edits. Call `Api.EditTerminalGroupAsync` with the snapshot, desired name and visibility. Use the updated snapshot when calling `Api.UngroupAsync`. Refresh from `Api.GetTerminalGroups(gridId)` after a refusal and ask the player before replacing their changes. See the scripting guide for limits.

## Transfer demo in 0.32.9

Use a fresh disposable Survival world. Select the 4 m lift preset, LiftRotor, full stroke, FaultTest On, a 60° turn, one cycle and 300 plates. Leave the body height at 2 m. Open **Node editor → Transfer → Apply flow**, then **Test in SE2**. The rig adds a vertical actuator, shoulder, elbow, magnetic plate, two pads and an independent cargo grid. ArmTransfer uses the fixed receiving pad at local (6, 3) m. Choose either Arm demo or Transfer per project.

The gripper requests a specific grid by session ID. The transfer stops if grip is lost. The rig tests predictive routing separately with the raised payload as a moving obstacle. Fault testing disconnects a support and destroys a pipe.

## Articulated arm and custom nodes in 0.32.8

Use the disposable LiftRotor configuration below. In Node editor choose **Arm demo**, then **Apply flow** and **Test in SE2**. The generated test places a separate two-rotor arm and runs ArmPick with the argument `6,3` in local metres. It measures the centre of the end block and returns to rest. The demo has no gripper. The 3D test plans a separate path around the base.

To create your own nodes, enter an action ID and argument at the bottom of the editor. Choose **+ Custom** and wire its outputs. Select a custom card to load its settings, then **Edit selected** to apply changes. Save JSON for your own mod and register the action with NodeLibrary. The stock test mod knows ArmPick and the four built-in actions. It rejects unknown action IDs before executing the graph.

## Node editor in 0.32.7

Use the 4 m lift preset with LiftRotor, full stroke, FaultTest On, 60° turn and one cycle in a disposable Survival world. Open Node editor. Drag a card to move it. Click the green true or orange false output and then a destination. Right-click an output to disconnect. Set start chooses the entry. Save JSON to keep the flow across sessions. Apply flow includes it in the next build. Detach flow restores the built-in test sequence.

Loaded checks mass and cargo. Reach plans to 0.6 m around a synthetic obstacle. Home plans back to zero. Halt interrupts the machine and intentionally fails the test. The graph runs after route playback and the sweep test. Test diagnostics restore home before the hydraulic cycle. Use -GraphFile for the same input from New-SE2Content.ps1. C# mods can bind other action names through ControlGraph. These four actions are the built-in LiftRotor palette.

## Machinery editor in 0.32.6

In Block Studio select the lift preset, Piston, LiftRotor, full stroke and FaultTest On. Use a disposable Survival world. The fault test deliberately breaks the rig after the route and full strokes. Set 4 m travel and a 60° target for the sample.

Open **Machinery editor**. Horizontal position is turn angle, vertical position is lift height. Click to add a target, drag to adjust, and use Earlier or Later to reorder. The editor accepts up to 16 targets with 1° and 5 cm snapping. Try 20° at 0.5 m and −15° at 1 m. Save JSON to keep a copy between sessions. Apply route attaches the sequence to the next build. Test in SE2 runs it before the normal lift cycle. Clear and apply to return to the single default move.

The generator accepts -RouteFile with exported JSON. Motion.json stores the targets as Waypoints. The editor covers LiftRotor motion only. Define custom sensors, logic and other mechanisms in C# as described in SCRIPTING.md.

## Mechanical programs in 0.32.5

Start with Examples/Shuttle or the Shuttle Visual Studio template. Use an isolated test piston with a clear path, 25 cm of spare travel and a moving grid below 5,000 kg. Run the command in the starter table below. The sample only moves on request. See SCRIPTING.md for a three-axis example. The LiftRotor fault test exercises preflight, a sensor timeout and a loaded indexing move when range is at least 1 m and the turn exceeds 0.1 rad.

## Piston inspection in 0.32.4

Generate a fresh piston body to include the overlapping guide. Existing exported models stay unchanged. Set **Inspection pause (ms)** between 0 and 30000 to hold at full extension on the first cycle and during the fault-test spray. The default is 2500. Select the lead piston to use the Maintenance tab. Stop motion before servicing. The destructive fault sequence automates repairs, then detaches a support and ruptures a pipe. Use a disposable test world. Repeat with the same project and ServiceId to check dent recovery.

## Survival cargo lift in 0.32

1. Extract the SDK. Set the SE2 Game2, Mod SDK, Blender and destination paths in Block Studio. Start from a fresh project.
2. On **Actuator**, choose **Apply 4 m Survival lift preset**. This changes the project fields, dimensions, ports, pressure, payload and cycle count. Choose a unique project ID on Machine. Leave the test setup on Standalone.
3. Keep **Lift** for a shared deck or select **LiftRotor** to add a rotary axis to the deck. Use **Test in SE2** with Steam running and the game closed. These opt-in tests launch Quick Start Survival and create a completed test mechanism and payload. The game may autosave. Use disposable worlds.
4. Open the project's Playtest/SE2ML.log. Look for two coupled supports, a shared dynamic deck, positive gravity and a loaded mass increase. Each direction logs measured travel relative to the support, speed at rest, separation, and the simulated pump pressure, flow and tank level. A completed run ends with **Lift PASS** and returned cargo. A failed run needs inspection and a fresh launch.

The default test builds a 10 m deck on two independent terrain-anchored bases spaced 7.5 m apart. A single pump feeds both cylinders. Set 1–20 cycles. Use 0 plates for an unloaded control. The test creates plates at the lead base and transfers them through its conveyor into the attached head inventory. They stay aboard for every stroke. After the last return they move back to the base.

For command-line generation use a custom Piston with centered pivots, large conveyor ports and top mounts on a 0.5 m high head. Set both footprints between 1.5 and 2.5 m across. The preset uses 1.5 × 2 × 1.5 m for the base and 1.5 × 0.5 × 1.5 m for the head. The following arguments extend New-SE2Content.ps1 with your normal paths, layout files and project name.

```powershell
-BlockType Piston -CustomBody -JointRange 4 -ShaftWidth 0.75 -JointPorts Large -Assembly Lift -PressureMPa 20 -BoreMm 100 -RodMm 40 -FlowLpm 1200 -PumpKW 250 -ReservoirL 100 -LoadPlates 300 -LiftCycles 10 -TestInGame
```

### Protected lifts in 0.32.4

Use **LiftRotor** with **Rotor target** in degrees relative to home and a **Deck limit** in kg including the empty deck. Defaults are 60° and 20,000 kg. The SDK uses timed rotation during each stroke and corrects the final angle from encoder readings. A failed check stops the sequence.

New Lift and LiftRotor projects generate a hydraulic pump, reservoir, straight pipe, chamber and divisible Hydraulic Fluid item. They inherit installed block models. The pump uses a zero-torque gyro component with a fixed electrical load in kW while enabled. The pipe uses native conveyor ports. Block Studio checks power and routes fluid between the two vessels at each measured endpoint. Each unit accounts for one litre and one kilogram. Pressure and flow are calculated. Older projects still use their original gyro and ice setup. Generate a fresh project to use the new definitions.

**Rod yield**, **Stress range**, **Cycles at range** and **Rated travel** are configurable on Actuator. The defaults are 250 MPa, 80 MPa, 100,000 cycles and 50,000 m. The model assumes equal loading and a half-second acceleration ramp. Each completed stroke counts as one stress cycle. Pressure scales sliding wear. The disposable test starts with fresh rods. A trip stops the sequence and may leave cargo on the deck. For an accelerated wear test use the preset with three cycles, 300 plates, rated travel 3 m and fault testing Off. Look for a Wear trip after the first round trip.

**Repair + rupture tests** defaults to Off. To exercise faults in a disposable world use On or add `-FaultTest On -Assembly LiftRotor -MaximumKg 20000 -TargetDegrees 60` in place of the Assembly argument above. The test lowers a separate controller's limit, disables and restores the motor, emergency-stops a loaded jog, resets and homes the lift. It dents a real pipe, drains the reservoir for a simulated one-second leak, checks the interlock, grinds and rewelds the pipe, straightens the dent and consumes a spare steel plate for a seal before refilling from test stock. The default dent command is 0.04 m and the default opening is 10 mm². The centroid offset logged by SE2 differs from the displacement command. It also checks synthetic yield, fatigue and wear limits. After unloading, it detaches a support and destroys the generated pipe. Discard the rig after that test. From the kit folder, run `pwsh ./Verify-Lift.ps1 -LogPath <log> -Cycles 3 -Turntable -FaultTest -Hydraulics -Service` for a three-cycle LiftRotor fault run.

The generated Motion.json stores a ServiceId. Use the same project, mod ID, saved world, grid name, block type, position and serial to continue its history. A freshly generated project gets a new serial. Legacy projects without a serial start a fresh test record each launch. Save data lives in the mod settings folder outside the SE2 save. The last 128 events are retained. Back up both locations together.

## Live development in 0.31

Open **API.html** from the extracted SDK. Press / to search for a type or member, for example WaitForInventoriesAsync. Filter by member kind, copy a signature or bookmark the current type. The browser works offline and shows summaries where available. The examples view shows the same source as the projects in Examples.

| Starter | What to try |
| --- | --- |
| Pulse | Set a breakpoint in Sample and edit the revision returned by its command. |
| GroupReport | List terminal groups and available power actions without writing to the world. |
| GridEvents | Observe block changes as you build. |
| SpatialWatch | Use `SpatialWatch <block ID>` to run a read-only custom node that counts nearby blocks on other grids. |
| Shuttle | Run a 25 cm round trip on an isolated piston with `Shuttle cycle <piston ID>`. Use `Shuttle stop` to interrupt it. |
| PowerWatch | Inspect the power supply. |
| StockReport | Read inventory totals after streaming. |
| StationMonitor | Explore the HUD and saved settings. |

### VS Code

Open the folder containing a single starter project. Install the recommended Microsoft C# extension for debugging. Ctrl+Shift+B runs the Debug build. Start the development session as described below, then choose **SE2: Attach to game** in Run and Debug and select the PID from SE2ML.log. Use **Tasks: Run Task** → **SE2: Package** for a Release archive. The build task alone does not deploy to a running game.

### Visual Studio

Install the .NET 9 SDK and PowerShell 7. Copy the desired ZIP from VisualStudio (for example SE2-Pulse.zip) into your [Visual Studio user project templates directory](https://learn.microsoft.com/en-us/visualstudio/ide/how-to-locate-and-organize-project-and-item-templates). Leave it zipped. On upgrades use a new versioned subfolder and move old SE2 template ZIPs outside the template directory. Restart Visual Studio, search for SE2 in Create a new project, check the 0.36.3-alpha label instead of opening an older recent template and choose a unique name starting with a letter. Use only ASCII letters, digits and underscores. Alternatively open any Examples project directly. Keep the project name, assembly prefix and manifest ID aligned.

### Test a change without exiting SE2

From the extracted kit, with Steam running and the game closed, use a trusted local project. Build scripts and mods run with your permissions.

```powershell
pwsh -File .\Start-Dev.ps1 -Project .\Examples\Pulse\Pulse.csproj -GameDir "E:\SteamLibrary\steamapps\common\SpaceEngineers2\Game2" -EmptyWorld
```

Adjust GameDir to your installation. Omit -EmptyWorld to choose a save manually. Add -Net10 for the optional runtime. Use -BuildOnly to deploy without launching. The mod still targets .NET 9.

1. In F8 run Pulse. Find the game PID in SE2ML.log. In Visual Studio choose Debug → Attach to Process and attach the managed .NET debugger to that PID. Open the matching Mod.cs and set a breakpoint inside Sample. A break can pause the whole game.
2. Clear breakpoints, continue and wait for two more samples before detaching. An early test crashed on rapid detach. Use a disposable world. Detach before editing and attach again for the new build.
3. While a managed debugger is attached, the watcher holds a changed build and applies the latest successful build after detach and a short delay. The manager rejects manual changes to that watched mod until the debugger clears. Retry those commands after detaching. Change pulse-v1 to pulse-v2 and save. The terminal watches C# files in that project. A successful Debug build deploys a DLL, portable PDB and hash marker. The host checks the marker for the selected mod. A compiler error leaves the last working build active. Fix the error and save again.
4. Run Pulse again. Expect the same world and process with a new revision and instance ID. Reload replaces the whole mod. Persist important state and release subscriptions and tasks on unload. Restart for manifest or dependency changes. Ctrl+C stops automatic builds.

Debug copies live in Mods/.debug. The watcher waits three seconds after observing a debugger detach. The runtime reclaims retired assemblies during normal garbage collection. Rapid external disconnects remain unverified. Close SE2 before cleaning these copies. Ordinary player launches do not watch source files.

### Package a release

Double-click **Package.cmd** in a starter project. It builds Release and opens Packages. The project also supplies a Pack target for Visual Studio and `dotnet pack -c Release`. Right-click the project in Solution Explorer and choose Pack. The project runs lib/SE2Pack.dll with dotnet. It writes only the mod DLL and manifest into Packages. Repacking the same version replaces the local archive, so keep a copy if needed. Distribute the resulting .se2mod file. Keep symbols and the reference assembly local. Increment the version in the .mod.json manifest before packaging an update. Test installation with the Player kit in a separate folder.


## Build your first mod

Extract the developer kit to a writable folder. Open a PowerShell terminal there. The template also works on its own from the folder containing the template package.

```powershell
dotnet new install .\SE2ML.SE2SDK.0.36.3-alpha.nupkg
dotnet new se2mod -n MyFirstMod
dotnet build .\MyFirstMod -c Release
```

Choose a unique name starting with an ASCII letter and using letters, numbers or underscores. Open MyFirstMod.csproj in your editor. The lib folder contains the compile-time API and IntelliSense documentation. The generated project has no dependency on the game, Git checkout, Workshop or a package feed. To remove the installed template, run `dotnet new uninstall SE2ML.SE2SDK`.

## Package a code mod

Build your project first. In the extracted kit run

```powershell
./Pack-SE2Mod.ps1 -Dll ./MyFirstMod/bin/Release/net9.0/MyFirstMod.mod.dll -Destination ./Packages
```

The script reads the matching MyFirstMod.mod.json and creates MyFirstMod-1.0.0.se2mod. Use an ASCII letter followed by up to 63 letters, numbers or underscores for the ID. Keep the exact filename. Each update requires a greater three-part version in the manifest. Match the minimum API to what the code uses. Map each required mod ID to its minimum version in requires. Use only a managed mod DLL and a manifest. Distribute built content and instructions separately.

Upload the .se2mod as a public GitHub release asset. Give players your owner/repository and mention whether to include previews. The manager verifies GitHub's SHA-256 digest before offering installation. Local installs allow several packages in one selection. Disable dependents before updating a provider. Package operations are separate from the F8 development console and source overrides.

## Try the command in SE2

From the extracted kit folder, with Steam running and SE2 closed, set the path below to your Game2 directory.

```powershell
$game = 'C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers2\Game2'
dotnet build .\MyFirstMod -c Release "-p:SE2Kit=$PWD"
./Start-SE2.ps1 -GameDir $game -Check
./Start-SE2.ps1 -GameDir $game
```

To opt into the installed x64 .NET 10 Desktop Runtime, add `-Net10` to Start-SE2.ps1. Check the line beginning with “Starting SpaceEngineers2 on” in SE2ML.log. The switch applies only to the launched process. The template still targets net9.0. For an existing Studio fixture, run its Playtest/Start-SE2.ps1 with -GameDir, -ContentProject, -StudioWorld and -Net10.

The optional SE2Kit property checks the host DLL against your project reference and copies only your mod DLL and manifest. It replaces files with the same ID. To iterate, rebuild with that property and reload the running mod in F8 after the build succeeds. A new mod needs a fresh launch.

Use a local test world. Press F8 and enter `MyFirstMod`. The command reports cargo blocks, sampled cargo weight and working refineries. Enter `grids` to find session IDs, then try `MyFirstMod 1` for grid 1. The log follows changing samples every five seconds. Try `mods list`, `mods disable MyFirstMod`, `mods enable MyFirstMod` and `mods reload MyFirstMod`. Look for messages in SE2ML.log beside the launcher.

## Make it yours

Edit Mod.cs. Register commands once in OnLoad. Read the world and start timers in OnWorldLoaded. The host cancels scheduled work when a world ends or the mod stops. Release your own external resources during cleanup. The scripting guide in the kit describes more APIs.

The generated Mods directory contains exactly MyFirstMod.mod.dll and MyFirstMod.mod.json. Distribute those files together for this example. Keep the shared API, loader and game files out of your mod. Only install trusted code. Mods run with the game's permissions.

The kit uses SE2's installed runtime and launches through the native plugin argument. It includes DevConsole and no game files. The loader is experimental and may need rebuilding after a game update.

## Check the local build tool

Run `MyFirstMod builder` in F8 to inspect the placement preview. Watch SE2ML.log for builder mode and symmetry changes. The SDK reports syncing separately from off while player settings load. For the placement subscription example see SCRIPTING.md.

The starter shows a placement label while building. Green means ready, orange lists blocking reasons and white indicates unknown validation. In F8 use MyFirstMod hud off or MyFirstMod hud on. Reloading the mod restores the default on setting. The builder command includes the verdict even when the overlay is off.

### Refinery panel

Enter `MyFirstMod panel on` in F8 to show the working refinery count across loaded grids. The bar shows the share working. Enter `MyFirstMod pin` to show the panel and toggle a temporary marker 20 metres ahead of the camera. The point stays fixed in world space. F7 is the sample button shortcut when the game delivers keyboard input. The button also accepts left presses when SE2 provides a visible HUD cursor. Inputs are shared with the game. Use `MyFirstMod panel off` to hide the panel and clear the marker. The panel starts off on mod load.

### Monitor settings

Run `MyFirstMod edit` in F8 and close the console to give the editor focus. Drag the header, set the distance for the next pin, choose a color and type a label. Use X or repeat the command to close. Try `MyFirstMod pin` to place or clear a marker. In a saved world the window position, pin range, color, label and Panel mass checkbox persist across reloads.

You can also type `settings` in F8 and hide the console. Choose MyFirstMod in Mod settings. Use Inventory for individual cargo stacks and Cargo for container totals. Scroll with the wheel or click the scroll track. Samples refresh every five seconds. A dash means a missing reading. Use < Mods to switch editors. Only mods that register a window appear here. The shared menu leaves the refinery panel off until you enable it.

### Window and cargo tools

Resize the monitor with the bottom-right grip. Hover over Range for help. Search Inventory or Cargo and click a column header to sort. Ctrl+F7 requests the monitor. In the native terminal this shortcut queues it for return to gameplay. F8 and the command **terminal** open the companion controls for the interacted block. Choose Open monitor on a block with inventory.

For live moves, enter **MyFirstMod move 123 456** in F8, replacing the numbers with two connected cargo block IDs from Cargo. This command opens their first inventories. Drag across or right-click a stack. Choose One, Half, All or type a quantity, then select Move. Cancel dismisses the request. The change affects the world. Scroll each pane independently. Close with X.

### Native controls and shortcuts

Run `terminal open` in F8, hide the console and expand **SE2ML / Mods** in the top right of the character terminal. Choose Monitor, then close the terminal. In Settings click Shortcut and press a new combination. The sample saves it per world. Use Ctrl or Alt to also enable the terminal shortcut. F8 and Escape are reserved. Right-click the monitor to hide the refinery panel with confirmation. The F8 editor command remains available.

### Block controls in 0.13

In single-player open **SE2ML / Mods**, type part of a device name such as cargo and choose **Find blocks**. Select a result to view its grid, session ID, access label and **Open monitor** action on inventory blocks. The name and power controls make live changes. Search again to switch targets. See SCRIPTING.md for permissions and the multiplayer adapter preview.

### Debug a development mod in 0.14

The template registers a Diagnostics tab for selected devices and a read-only console toolkit. Press F8 and try these commands with a live session ID from **blocks refinery** or **blocks cargo**. Replace MyFirstMod with your generated project name.

| Command | Result |
| --- | --- |
| MyFirstMod-debug status | API version, session role, block and recipe counts |
| MyFirstMod-debug inspect 1650 | Current access, power, HUD, inventory links and queue length |
| MyFirstMod-debug watch 1650 | Start one block watcher and clear its history |
| MyFirstMod-debug events | Last 64 sampled changes in this world |
| MyFirstMod-debug stop | Stop watching |
| MyFirstMod-debug routes | Preview the first eligible inventory stack, with block ID and inventory index |
| MyFirstMod-debug queue 4787 | Active batch and up to 20 waiting orders |

Run **terminal open**, hide F8, expand **SE2ML / Mods**, select an editable block and scroll to **MyFirstMod / Diagnostics**. Switch back to **Block** to edit. Refresh to resample. See SCRIPTING.md for queue management, routing and event examples.

### Explore a live world in 0.15

Press F8, enter **MyFirstMod-debug explorer**, then hide the console with Escape. Use the searchable API, Devices, Grids and Resources tables. Resize with the bottom-right grip and close with X. Enter **MyFirstMod-debug grid 1** to inspect a grid’s mechanical peers, endpoint count, electrical group and power. Replace 1 with an ID from Grids.

The sample registers a MachineMonitor component per production block. Check SE2ML.log for queue count changes. Automatic orders, transfers and resource writes are opt-in. See SCRIPTING.md for reversible trials and stock controllers.

## Generate a native production block

Use the full kit ZIP, PowerShell 7, your installed Game2 folder and the matching Space Engineers 2 Mod SDK. Choose a unique project name and an empty destination name. Project and definition IDs derive from Name. Keep it stable across builds. The generator refuses to overwrite a project.

```powershell
$game = 'C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers2\Game2'
$sdk = 'E:\SteamLibrary\steamapps\common\Space Engineers 2 - Mod SDK'
./New-SE2Content.ps1 -Name PressWorks -GameDir $game -Sdk $sdk
./Start-SE2.ps1 -GameDir $game -ContentProject ./PressWorks/PressWorks.vrgproj -Check
./Start-SE2.ps1 -GameDir $game -ContentProject ./PressWorks/PressWorks.vrgproj
```

Omit -Sdk to generate source only. The builder and cache pass produce build.log and cache.log. Launch requires both caches and a restart. Test with a new creative world. With MyFirstMod installed, open F8 and run `MyFirstMod-debug content Press`. Match the block, item and recipe GUIDs to ContentIds.json. Then place the machine, connect power, supply two steel plates and queue one Pressed Plate. Verify input and output counts after completion.

The example derives a production block from the installed assembler and a new item from steel plate. It uses existing visuals. Customize -BlockName, -ItemName, -InputPlates (2), -Seconds (5) and -PowerKW (800). Changes to the installed definition layout may require generator updates. Keep generated game content local.

The sample also registers Ctrl+F6 to open its monitor when targeting a usable inventory block. See SCRIPTING.md for saved components, rules and grid impulses.

## 0.17 custom machine workflow

Start with the creative test above. The generator now emits a C# companion in the project root, for example PressWorksMachine.cs. Copy that file beside Mod.cs in a se2mod project. In OnLoad call `PressWorksMachine.Install(Api);` to register a Production tools tab for the exact block ID. In OnWorldLoaded optionally call `PressWorksMachine.Effects(Api);`. Rebuild and deploy the mod to the same kit used to launch the content. Changing the project name changes the generated class and all definition IDs.

The tab reports output quantity and external port count. Produce one more submits one batch against the current output target if idle and editable. A successful order still requires power, inputs and space. The generator uses the assembler footprint, attachment points, conveyors, damage states and construction stages. The moving side tool can be customized independently of the body.

```powershell
./New-SE2Content.ps1 -Name Forge17 -GameDir $game -Sdk $sdk -BlockName 'Forming Press' -ItemName 'Formed Sheet' -AnimationSpeed 0.35 -AnimationDistance 0.8 -UseSound 'event:/SFX/Block/Assembler' -ModelFolder ./ToolArt
```

- Omit ModelFolder to keep the existing moving tool. To supply art, use a dedicated, trusted folder with one top-level VRage .model, its .model.meta and its dependencies, including matching metadata. The generator copies the folder locally. PBR material definitions, FBX geometry and associated textures are supported. Preserve GUIDs and keep the mesh aligned to the side tool's local origin. Alternatively pass -ModelAsset with a model GUID already available to the launched project.
- AnimationSpeed sets the tool's positive local Z velocity. AnimationDistance sets travel. Defaults are 0.5 and 1.65. SE2 controls the native production animation. The optional C# effect can also pulse a named emissive part.
- UseSound and DestroyedSound select existing SE2 SFX events. Use known paths from the installed game. The generator checks syntax only. It does not import audio banks or arbitrary WAV files.
- Rebuild and restart for native content edits. C# companion changes can use the usual mod reload process. A failed import can leave logs and partial assets. Generate into a fresh directory after fixing the issue.

## Block Studio and full bodies in 0.21

Extract the full ZIP. Launch Studio/BlockStudio.exe on Windows with .NET 9 Desktop Runtime and PowerShell 7. Select the Paths tab, choose Game2, Keen's Mod SDK and an existing writable output parent. For generated geometry select Blender 5.1. Use the Blender executable you installed. The build runs a factory-startup background process without editing any open Blender scene.

1. On Machine choose a unique project ID, display names, timing, power and motion. Keep the same ID when rebuilding into another parent to retain stable GUIDs.
2. On Appearance choose Generated, Installed assembler or Import FBX set. The selector above the schematic shows five stages of the generated body. The schematic illustrates proportions and fracture bands. Check the actual imported art in SE2.
3. Optionally select a moving-tool folder, existing game event paths or a local PCM WAV loop. Save settings to JSON to reuse them. Loading settings intentionally leaves the Blender executable unchanged.
4. Click Build project. Inspect geometry.log, build.log and cache.log in the resulting project if a stage fails. For C# controls and audio copy the generated Machine.cs companion (prefixed with the project ID) to your mod and register it as in the 0.17 example. Native assets require a game restart.

Equivalent CLI with the same Game2 and SDK variables used above

```powershell
./New-SE2Content.ps1 -Name Vector18 -CustomBody -GameDir $game -Sdk $sdk -EffectWav ./click.wav
./Start-SE2.ps1 -GameDir $game -ContentProject ./Vector18/Vector18.vrgproj
```

The default generated press uses a 2.5 × 5 × 5 m envelope on the assembler grid. Its original Blender geometry has three or four detail levels. The intact collider is a solid box. Five named horizontal glTF collision sections support the damaged and fractured meshes. The middle band is critical. The construction model changes from Frame at 0% to Assembly at 30% and Body at 100%. Construction and damage use native definition references. The six port positions are editable. Terminal and module anchors scale with the body. The two moving tool mounts are still based on the assembler.

For advanced imports, -BodyFolder expects Frame, Assembly, Body, Damaged and Fracture FBX files with matching .materials.txt files containing one installed assembler material name per line. Supply lower detail files such as Body_1.fbx and Body_1.materials.txt in continuous numerical order. Optional per-stage .hkt files override the installed collision references. Imported bodies must match the assembler mount and fracture layout, including critical groups 03, 12 and 13. The generated five-band mapping applies only to Generated mode. Arbitrary FBX imports and user-provided HKT files need independent validation in Keen's tools.

### Edit and test a generated machine

Run Studio/BlockStudio.exe from an extracted kit. Use Windows with .NET 9 Desktop Runtime, the .NET 9 SDK and pwsh on PATH. Select the Game2 folder, the Keen Mod SDK root containing Editor and GameData, Blender 5.1 and an existing output parent on Paths. Use a fresh project ID for each build. Existing projects are never overwritten.

1. Select Generated. Drag the preview to orbit and use the wheel to zoom. This is a simplified 3D view of the generated press, including ports, collision bounds and construction stages. Use FBX for the textured mesh viewer. HKT files have no editor visualization.
2. On Layout set width, height and depth between 2.5 and 10 m in 0.5 m steps. Inset shrinks the collision box and its five fracture bands by 0–12 cm on each side. Set Mount faces to All or a comma and space separated list drawn from Forward, Backward, Left, Right, Up and Down. Keen generates attachment groups on those faces.
3. On Ports, choose a face and use Add port or Remove selected. Add as many 0.5 m or 1.5 m ports as fit. Check Drag port and click or drag the centre on the face. The editor clamps each opening inside the face and snaps it to 25 cm. U/V correspond to X/Y for front and back, Z/Y for left and right and X/Z for top and bottom. These are local coordinates even when viewed from behind. Turn off drag mode to orbit.
4. Tool accepts an optional moving tool anchor in metres relative to the body centre. Check travel and clearance in game. The generator adds the engine half-cell bias. Appearance accepts a trim PNG up to 32 MiB. Layout accepts a PBR .def whose dependencies are available to the game. PNG overrides its color map, with default metal input. The SDK does not collect missing material dependencies.
5. Close SE2 and click Test in SE2. The SDK builds a new project, stages a private Playtest directory with the companion alone and launches SE2. The Studio launch requests the built-in EmptyWorld template. In the first empty single-player session it places one completed block 16 metres ahead. It never seeds inventories. SE2 can autosave the test world and make it the latest save. Use Start-SE2.ps1 without -StudioWorld for a manual launch. Check Playtest/SE2ML.log for Studio geometry, and Playtest/companion.log for C# build errors. Use Build project for content only.

For scripts, pass -CustomBody -LayoutFile layout.json and optionally -TrimTexture, -TrimMaterial and -TestInGame to New-SE2Content.ps1. The CLI layout file differs from the Studio settings file. Reuse the emitted Layout.json or start with this example.

```json
{"Collider":"Convex","Disabled":["Left","Back"],"Extra":{"Front":[0,1.25]},"Width":3,"Height":5.5,"Depth":4,"Inset":0.06,"Mounts":"Up, Down","Tool":[0.25,0.5,-0.75],"Ports":{"Front":[-0.5,-0.5]}}
```

### Studio preview and placement in 0.20

- FBX reads a selected mesh through Blender in the background. With no file selected it uses the active stage in the Appearance import folder. Click Load textured preview again after switching stages. The viewer centres the geometry and renders UVs, direct image links on Principled base color and the optional PNG trim. If the named trim is absent the PNG covers all materials. The viewer uses fallback colors for unresolved maps, scales textures to at most 512 pixels per side and accepts up to 250,000 triangles. This approximates materials without engine lighting or PBR effects. Leaving the tab returns to the generated layout.
- Choose Convex for a closed mesh hull derived from the generated body. It spans gaps. The five damage sections remain boxes. The layout overlay shows the bounds. Custom FBX sets retain the separate HKT workflow.
- For legacy layouts Disabled lists faces with zero ports and Extra holds a second large centre per face. PortList takes precedence. Check reachability with the live inventory graph.
- On Tool choose XY, ZY or XZ and drag to position the tool origin. The third axis is preserved. Play tool motion uses the Machine speed and travel in a local Z round trip. Preview tool FBX shows a centred mesh as an overlay. Neither the marker nor the optional overlay tests collision, skinning or production timing. Build-time tool substitution still uses the model folder.
- A test launch uses -startContent:EmptyWorld and a generated prefab ID. Placement skips subsequent sessions, existing grids and remote worlds. Look for Studio placed, Studio ports and Studio geometry in the playtest log. The standalone grid needs a separate power source for production.

### Block Studio 0.21 workflow

Use Generated on Appearance. On Stages select Production, Cargo or Battery. Give the block a suitable name on Machine. Utility types use the shared generated shell, a native functional composition and a diagnostics tab. Cargo uses CargoKg as its maximum mass. Select 1–8 MWh on Power. The generator adds one stock power module, slot and action point per MWh. The CLI accepts whole multiples of 3,600,000 kW·s. Regenerate older batteries to update their slots. Existing saves retain their inventories. Check front clearance against the battery cells when arranging ports. Machine recipe fields only affect Production. Leave moving tool, timeline and audio overrides empty for utilities. A model port alone cannot add routing behavior to a component.

On Layout select Compound. The intact shell uses two caps, four posts and a central box by default. For custom boxes enter rows such as `0,1,0,2,0.3,2;0,-1,0,2,0.3,2` on Stages. Each row is centre X/Y/Z followed by full width, height and depth in metres. Inset applies to generated defaults. The dotted outlines are design geometry. The engine owns the final physics shapes. Damaged and fractured models retain five horizontal boxes.

Set Assembly ratio to choose the first native threshold showing Assembly. Frame precedes it and the completed mesh appears at 100%. Damage tilt controls the angle of the damaged ram in degrees from 0 through 15. Critical bands run from bottom to top, 1 through 5. Enter a comma-separated list and inspect the coral outlines in Fracture groups. A generated project contains the stage models, critical fracture changes and Layout.json.

A CLI layout can specify the complete list of openings. An empty array removes them all. Leave at least half the sum of two widths between centres along either U or V on the same face. After resizing, check for overlap. The generator rejects overlaps and positions off the 25 cm grid.

```json
{"Width":3,"Height":5.5,"Depth":4,"Mounts":"Up, Down","Collider":"Compound","Critical":[2,4],"AssemblyAt":0.2,"DamageTilt":9,"PortList":[{"Face":"Front","U":0,"V":1.25,"Size":1.5},{"Face":"Front","U":0,"V":0,"Size":0.5},{"Face":"Front","U":0,"V":-1.25,"Size":1.5},{"Face":"Top","U":0,"V":0,"Size":1.5}]}
```

Choose Powered on Stages and Test in SE2. A large top port and both vertical mount faces are required. This starts a fresh single-player Empty World with cargo above the first large top port and a battery below the block. Studio does not add items or queue recipes. Check Playtest/SE2ML.log for live grid membership, inventory and power. A supplied battery reading alone cannot establish discharge under load.

```powershell
./New-SE2Content.ps1 -Name PulseLab -BlockName 'Pulse press' -GameDir $game -Sdk $sdk -CustomBody -LayoutFile ./layout.json -Timeline '0,0,0.2;1,1,1;3,0,0.2' -PoweredRig -TestInGame
./New-SE2Content.ps1 -Name BinLab -BlockType Cargo -CargoKg 50000 -BlockName 'Test bin' -GameDir $game -Sdk $sdk -CustomBody
./New-SE2Content.ps1 -Name CellLab -BlockType Battery -BlockName 'Test battery' -GameDir $game -Sdk $sdk -CustomBody
```

Timeline rows are seconds, travel in metres and brightness. Play or scrub to inspect them. The production companion exposes Timeline and uses its brightness during production, targeting EmissiveGreen by default on generated bodies with ports. The native translator accepts a single speed and distance. The exporter uses peak travel and round-trip duration, and the 0.22 companion supplies asymmetric timing and holds during production. Leave Timeline blank for the original Machine speed and distance.

### Block Studio 0.22 workflow

Use a fresh project ID. Choose Generated on Appearance, then select a block type on Stages. The new Conveyor template uses the native junction component and needs at least two ports. Timer uses the native timer composition. The shared generated shell gives these templates the same body, collider and stage editing options as Cargo and Battery. Template-specific settings only affect the selected type.

**Visual colliders.** Open Boxes and choose Use shell to turn the seven automatic boxes into editable rows, or Add box to start with a single custom shape. Select a row, choose Front, Left or Top and drag to move the gold outline. Shift-drag right or up to enlarge about its centre. Movement and half-extent changes snap to 5 cm. Switch planes to edit the third axis. Positions and sizes are in metres. Removing the final row restores the automatic shell. Explicit boxes retain their dimensions when the body is resized. Recheck clearance after resizing. The layout validator rejects out-of-bounds boxes. These controls edit the intact compound model. Fracture bands are separate.

**Battery.** Power uses the native kW·s and kW units. Multiply MWh by 3,600,000 and MW by 1,000. The example requests 6 MWh, 12 MW input and 13.5 MW output. The playtest companion reads the loaded BatterySpec in engineering units. This reports definition limits. Available charge and actual power depend on the installed cells and grid.

```powershell
./New-SE2Content.ps1 -Name AmpLab -BlockType Battery -BlockName 'Lab battery' -GameDir $game -Sdk $sdk -CustomBody -BatteryCapacity 21600000 -ChargeRate 12000 -DischargeRate 13500
./New-SE2Content.ps1 -Name ClockLab -BlockType Timer -BlockName 'Lab timer' -GameDir $game -Sdk $sdk -CustomBody
./New-SE2Content.ps1 -Name LinkLab -BlockType Conveyor -BlockName 'Lab junction' -GameDir $game -Sdk $sdk -CustomBody -LayoutFile ./junction.json -ConveyorTest -TestInGame
```

Use this minimal junction.json for two opposing ports.

```json
{"Mounts":"Up, Down","PortList":[{"Face":"Top","U":0,"V":0,"Size":1.5},{"Face":"Bottom","U":0,"V":0,"Size":1.5}]}
```

**Test setups.** Choose one setup and click Test in SE2. The game can create automatic saves. Close the game before launching again.

- Standalone places one block. Powered adds a battery below and cargo above.
- Conveyor test adds two cargo endpoints. Use a large top port, a centred large bottom port, and both vertical mounts. The companion checks two-way inventory connectivity. The shipped test leaves stock alone. Use DistributeAsync for item-level checks.
- Build and destroy is destructive. The editor asks before launch. The CLI equivalent is `-ExerciseBlock` with `-TestInGame`. The native test requires the newly spawned standalone grid in the initial single-player Empty World. It changes build progress to 5%, 30%, 80% and 100%, requests damage and logs the observed state. It skips existing grids and does not simulate component consumption, welding time or grinder recovery. Check Playtest/SE2ML.log for Studio build, Studio damage and Studio removed.

**Runtime animation.** Regenerate the production companion to include the animation GUID. During production it submits timeline travel to the matching local client translator. Model-only installs keep the native constant-speed fallback. A model needs an exposed emissive material to show brightness changes.

### Block Studio 0.29 actuators

Choose a generated piston under Stages and Standalone for the rig. On Motion set a 4 m stroke, 0.75 m shaft and large ports. Use a 1.5 × 2 × 1.5 m base and a 1.5 × 0.5 × 1.5 m head. On Actuator choose Pair, set Z shift to 0.125, payload to 100 plates and pressure to 20 MPa. Leave the 100 mm bore, 40 mm rod and 300 L/min flow defaults. Select Test in SE2. Read the sweep, cargo, grid mass, axis error and endpoint results in Playtest/SE2ML.log.

| Generator option | Effect |
| --- | --- |
| HeadShiftX / HeadShiftZ | Shift the head relative to its pivot in local metres. Hinges allow Z only. Keep the pivot inside the face. |
| Assembly | Pair adds a matching follower 7.5 m away on the same test grid. Both get the same speed command. The heads are independent. |
| LoadPlates | 1–1900 adds a 67,200 kg cargo buffer to each generated base and head. The test seeds only the lead base and routes plates in both directions during motion. Zero leaves inventories unchanged. |
| PressureMPa | Positive values enable an ideal double-acting cylinder on a piston. BoreMm, RodMm and FlowLpm set effective area and travel speed. Plan 4–28 s in each direction. Zero selects normal motor control. |

Pair, pressure and payload enable the full stroke test. The generated project saves the parameters in Motion.json. Generated C# exposes Cylinder when pressure is positive. The test applies the profile at runtime. In a gameplay mod, call SetPistonForceAsync before driving each direction. The game uses a mechanical motor with a force ceiling. Fluid storage, leaks and shared pumps are outside this model.

### Block Studio 0.28 diagnostics

Select a rig and use **Test in SE2**. For the command line use New-SE2Content.ps1 with `-CustomBody -TestInGame` and one flag below. Read Playtest/SE2ML.log. The companion runs in a new local Empty World. These tests can create autosaves. Use top and bottom mounts for the three-block rigs.

| Setup | Flag | Expected observations |
| --- | --- | --- |
| Module swap | `-ModuleTest` | Use a battery of at least 2 MWh. Remove slot 0 into empty cargo, exchange that spare for slot 1 and put the displaced cell into slot 0. Watch the capacity and cargo count. |
| Impact test | `-ImpactTest` | In a fresh Empty World the test launches a cargo grid from 10 m away at 4 m/s. Allow for movement and possible damage. Review approach speed, target speed and health over five seconds. |
| Lights and motion | `-SignalTest` | Choose a production body with a port and a moving tool. Two four-second cycles mix orange and blue while rotating the visual tool. Other generated blocks can play the indicator alone. |
| Production building | `-BuildingTest` | Choose Production with a large top port and both vertical mounts. The rig places a static machine, cargo, a spotlight and a battery. The lamp runs a two-second colour cycle and restores its previous setting. It adds one batch of ingredients to test cargo and collects the products. The companion waits up to 30 seconds. Use a short recipe. |
| Physical machinery | `-MachineryTest` | Same requirements as Production building. Six stock joints drive and reverse on one powered base. Look for “Studio moving heads verified 6/6, reverse True” before the recipe runs. The probe waits up to ten seconds for all heads. |
| Battery load | `-BatteryLoad` | Choose Battery. A gravity generator draws power for the measurement. Compare eight seconds of peak flow and net stored energy. Creative can show flow without depletion. Check live capacity separately from the definition. |
| Timer actions | `-TimerTest` | Choose Timer. Start and stop a three-second countdown, trigger immediately and start again. Expect two activations for this block. |
| Grind and weld | `-ToolTest` | Preview then grind 20% into the cargo container and weld from the same stock. Inspect both statuses. If the weld fails the block can remain incomplete. |
| Collision and glow | `-GlowTest` | Inspect each compound box and six face-centre rays on a standalone block, then watch the EmissiveGreen strip pulse for one minute. Regenerate older bodies with ports for the new emissive material. |

Open faces can legitimately miss. Compare hits with the collider layout. The glow log measures renderer submissions. Check visibility in the game under the intended lighting.

Build a static test forge with the generated shell and default ports. Change the name for each fresh export. The test flag applies to the launched rig. Placing the same machine in a normal world does not force the entire grid to become a station.

```powershell
./New-SE2Content.ps1 -Name ForgeDemo -BlockName 'Station Forge' -ItemName 'Forged Beam' -Seconds 4 -GameDir $game -Sdk $sdk -CustomBody -Timeline '0,0,0;1,0.8,0.1;2,0,0' -BuildingTest -TestInGame
```

The scripting guide covers ServiceModuleAsync, ObserveImpactAsync, StartBuildingBatchAsync, PlaySignalAsync and PlayLampAsync. The test companion source is in StudioDiagnostics.cs.txt.

### Recipes and animation

On Machine, leave Inputs override empty to use Plates / batch. Enter `SteelPlate=2,Wire=1` and set Units / batch to 2 for a two-output batch. Each production building generates one recipe for its named product. The generator divides total input mass and volume across the output units. Check that a batch fits the inventories.

Use one entry per component with integer counts from 1 through 100. Available names are SteelPlate, Wire, Motor, ElectronicParts, ConstructionComponent, Glass, PowerCell and TurbineBlades. The product count has the same range.

On Timeline, click either lane to insert a key. Drag vertically for travel or brightness and horizontally for time. Right-click an interior key to remove it from both lanes. The first and last times are pinned. Edit the final time in Keyframes to change duration. Scrub or play to preview. A blank text field displays a starter graph and exports no timeline until edited. The production tool is visual. Use physical heads for moving collision.

```powershell
./New-SE2Content.ps1 -Name ForgeDemo -GameDir $game -Sdk $sdk -Destination $projects -CustomBody -BlockName 'Station Forge' -ItemName 'Forged Beam' -Ingredients 'SteelPlate=2,Wire=1' -OutputCount 2 -Seconds 4 -Timeline '0,0,0;1,0.8,0.1;2,0,0' -MachineryTest -TestInGame
```

### Custom physical joints in 0.28

1. On Appearance choose Generated. On Stages select Hinge, Piston or Rotor and the Standalone rig. Choose a new project ID and name the base on Machine.
2. Set the base dimensions and keep the Down mount. On Joint name the head and set its width, height and depth independently. Both sets of dimensions use 0.5–10 m in 0.5 m increments. Head inset is in metres from 0 to 0.12.
3. Choose Box or Compound for the moving head. Blank compound boxes create a seven-piece shell where it fits. Use explicit boxes or Box on compact heads. For custom shapes enter rows such as `0,0,0,2,1,1;0,0.75,0,1,0.5,1`. Each row gives local centre X,Y,Z then full width,height,depth in metres. Keep boxes inside the head. The Joint slider previews a pose and the gold lines show collision. The preview is schematic. It does not simulate loads or clearance.
4. Choose Test in SE2. In a new Empty World the launcher adds a battery below the base and requests the generated head. The companion verifies its definition, runs a two-second stroke, checks fixed and moving rays, then reverses. Read Playtest/SE2ML.log. A compound shell can have holes along centre rays. Check the individual before and after box probes. A successful reverse means the drive stopped after reversing. Verify the final position separately.

```powershell
'{"Width":3.5,"Height":5.5,"Depth":3,"Inset":0.04,"Mounts":"Down"}' | Set-Content base.json
'{"Width":3.5,"Height":2.5,"Depth":3,"Inset":0.04,"Mounts":"Up","Collider":"Compound"}' | Set-Content head.json
./New-SE2Content.ps1 -Name RamDemo -BlockType Piston -BlockName 'Shop ram' -ItemName 'Ram head' -GameDir $game -Sdk $sdk -Destination $projects -CustomBody -LayoutFile base.json -HeadLayoutFile head.json -TestInGame
```

The head gets its own model, breakable stages, collision, prefab and multiplayer binding. A hinge pivots at the left edge, a rotor at the centre and a piston along the native extension axis. The drive retains native head compatibility rules. The head spawns from its base. If any dimension is below 1 m the generator uses two fracture bands with band 1 critical. Sizes can trigger model LOD recommendations in build.log. The generator checks compiled IDs, pivots, head linkage and cache output.

### Motion settings

Choose Motion in Block Studio. Joint test defaults to Short stroke. Full stroke uses the generated Motion.json and a static rig in Empty World. The pose slider on Joint uses the same travel and shaft dimensions.

| Option | Units and behaviour |
| --- | --- |
| JointRange | Piston metres from 0.1 to 15, hinge degrees up to 180 or rotor degrees up to 360. Zero chooses the default. Pistons default to three times the height, capped at 15 m. Maximum extension is 3.6 times base height, leaving overlap between four sections. |
| ShaftWidth | Outer square width in metres from 0.1 to 85% of the smaller base cross-section dimension. Zero sizes automatically. Sections use 100%, 86%, 72% and 58% of that width. |
| JointPorts | None, Small or Large. Centres one port under the base and one above the head. Allow 0.5 m or 1.5 m of face width and depth. |
| FullStroke | Drive to the upper bound and return to zero. The test checks ten position intervals each way, head rays, exposed shaft hits and requested mechanical conveyor links. It measures four section widths at extension. |

```powershell
'{"Width":1.5,"Height":2,"Depth":1.5,"Inset":0.04,"Mounts":"Down"}' | Set-Content base.json
'{"Width":1.5,"Height":0.5,"Depth":1.5,"Inset":0.02,"Mounts":"Up"}' | Set-Content head.json
./New-SE2Content.ps1 -Name CompactRam -BlockType Piston -BlockName 'Compact ram' -GameDir $game -Sdk $sdk -Destination $projects -CustomBody -LayoutFile base.json -HeadLayoutFile head.json -ShaftWidth 0.75 -JointRange 4 -JointPorts Small -FullStroke -TestInGame
```

Check Playtest/SE2ML.log for sweep endpoints, coverage, individual shaft widths and the final result. The test samples collision at intervals. It cannot prove uninterrupted clearance, impact resistance or safe operation with a payload. The conveyor check reads the native mechanical link and exposed ports. Inventory routing still depends on connected cargo, port alignment, power and item restrictions.
