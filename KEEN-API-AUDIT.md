# SE2API exposure review

## 0.36.2 economy and mission review

The installed Game2.Simulation 4.1.1.97 exposes contract credits and item definitions separately from player-specific block and sector stage rewards. ContractSessionComponent.GetContractReward and ColonizationProgressSessionComponent.GetProgressFor supplied live results in Survival. WatchMission compares snapshots. Contract disappearance alone cannot establish a payout.

TradingStationDefinition contains tier stock and price defaults. Live balances come from TradeScreenViewModel. Requests use the visible native screen's TryBuyItem or TrySellItem with an unchanged item model. TradingServerSessionComponent.OnTradeCompletedSignal supplies transaction receipts. A connected trade window and a completed transaction still need live verification.

OwnershipSessionComponent exposes OnTransferRequestCreatedSignal, OnTransferRequestRemovedSignal and OnOwnershipTransferredSignal. Subscriptions attach and detach with the server session. Follow up with two authorized players to verify delivery. No ownership changes were forced.

## 0.36.1 native verification

Keen's IWorldSaveTracker.OnSaveCompleted already reached the client adapter. The former storage equality check dropped Save As. Destination now reports the written container independently of the active world settings. Verified both same-slot and separate-slot saves.

ReadGridPermissionsAsync uses CanMergeGrids and CanLinkGrids with live mechanical connection groups. ReadMissionAsync combines MissionSessionComponent.Objectives, GetContractsStateFor and GetContractsForPlayer on loaded boards. The Survival fixture had zero contracts in player history but seven offers. RequestOwnershipAsync uses the native request flow. Invalid recipients were rejected. A positive handoff needs another eligible identity. The previous review below records the original candidates.

## 0.36.0 native interface audit

Inspected public instance members in installed Game2.Simulation 4.1.1.97 and compared the names with Native and Api. These are implementation candidates. Reflection establishes presence only. The Survival tests in this release exercise the existing flight, inventory, drill and repair paths.

| Priority | Already available | Keen members to investigate | First verification |
| --- | --- | --- | --- |
| 1. Save consistency | World load, unload and per-world storage | SaveSessionComponent.OnSavePerformed(), AutosaveGame() | OnSavePerformed is a method. No public event was visible on this component. Find the authoritative completion signal and distinguish a successful save from cancellation before checkpointing. Never call the method to simulate success. |
| 2. Grid operations | GetGridOwnership, GetBlockOwnership, action permissions and faction snapshots | PermissionsSessionComponent.CanLinkGrids and CanMergeGrids | Return separate permission results for two grids. Test foreign ownership and mechanical connection groups. Keep physical compatibility separate. |
| 3. Mission readers | General world and entity queries | MissionSessionComponent.TryGetObjective, TryGetProgressTracker, GetContractForTrigger and MissionProgressTrackingSessionComponent.ProgressData | Compare snapshots on an active contract, after completion and in a world without missions. Expose stable IDs and values before permitting changes. |
| 4. Ownership requests | OnOwnershipChanged and faction lookups | OwnershipSessionComponent.CanCreateTransferRequest, RequestCreateOwnershipTransfer, RequestAcceptOwnershipTransfer and RequestCancelOwnershipTransfer | Start with eligibility only. Verify player identity, authority and rejection paths before allowing requests. |

The next separation pass should consider moving the remaining reserve, cargo route and flight policies out of the core. Keep native readings, permissions, actuators and cancellation available to every mod. The fleet scheduler, job board and waypoint runner already live in examples.

## Original 0.34.0 review

The first priority is production and resource accounting. A mod can change a converter and read its resulting inventories, but cannot yet attribute every resource unit to an individual recipe. The next independent modding area to open is mission and contract scripting.

## Follow-up in 0.35.17

ScriptDesk resolves enrolled panels, tools and cargo by grid name, definition and cell after world storage attaches. Duty uses the existing local ownership, native connector transfer and component-priced welding APIs. The game save and mod settings remain separate. Avoid rolling back only one of them. Review uncertain transfers manually.

## Follow-up in 0.35.16

Fleet claims and site records live in mod settings for the current world. They use stable grid names, cell positions and definition IDs for blocks, and world coordinates for ore patches. Native voxel observations, component quotes, conveyor transfers and flight checks remain authoritative. A settings checkpoint cannot prove whether a native transfer succeeded during a crash. Review uncertain transfers before resuming.

## Follow-up in 0.35.15

Keen's existing ChangeBuildProgress handles damage as well as construction. GetItemsDelta prices the change against EffectiveBuildProgress. The native adapter now uses that same measurement for welding, including inventory rollback and progress checks. Grinding damaged blocks and prepaid construction remain excluded. CheckDepositAsync combines local voxel samples with collision rays. The flight path queue operates within the mod host.

## Follow-up in 0.35.14

The survey uses loaded voxel storage and harvestable material definitions. The shuttle queue coordinates participating scripts within one process. Native flight, connector, conveyor and inventory checks still apply. Read GetBlockCondition for live build changes. BlockInfo.Properties can contain the original state. ChangeBuildProgress supports construction. No public health repair method was confirmed on CubeBlockComponent, so damaged blocks stop the weld pass.

## Follow-up in 0.35.13

Physics ray hits on tracked nonplanetary voxel bodies now carry their session map IDs. The prospecting controller joins those IDs to harvestable material samples and checks for a physical surface before starting an approach. Refinery shuttles resolve the native machine input slot and use the existing freight and dock checks. Service uses metered gas transfer and component-funded construction. Welding an incomplete block cannot repair every damage state.

## Follow-up in 0.35.12

Mining orders reserve demand while a drill is working and credit only measured gains of the requested ore. Drill inventory relationships alone can include unreachable receivers. Check Keen's conveyor graph and a live transfer preview before routing material to the machine's input inventory.

## Follow-up in 0.35.11

The scanner joins voxel material indices to harvestable yield definitions. Positioning uses planet geometry, physics rays and the existing flight controller. Only the powered drill performs excavation. Fleet assignments are ModKit settings shared within a mod and world. Docking and inventory changes still require a native connector and a valid conveyor route.

## Follow-up in 0.35.10

Keen exposes drill mining through DrillComponent.TrySetPrimaryAction. SE2API uses soft activation and observes inventory growth. Battery and gas service now use simulation-thread charge readings. Dock ordering and route checkpoints belong to ModKit. Connector attachment alone did not establish gas flow in the Survival rig. The cross-grid pump is a ModKit feature. It debits and credits an identical fixed-point amount in the two resource containers on the simulation thread, after dock and local graph validation. It does not change tank capacity or global definitions.

## Follow-up in 0.35.9

Cargo stops combine paired connector release, flight and inventory verification. Dock service uses native battery modes and gas stockpile writes, with live readings for completion. GasDischargeOnly distinguishes a discharge override from automatic operation. ModKit evaluates reserves, landing candidates and crossing traffic using the existing position, velocity, physics and resource snapshots. There is no shared traffic authority across clients.

## Follow-up in 0.35.8

SE2API combines physics rays, voxel intersections and planet surface data for cruise. Only a confirmed static pad or planet hit qualifies for touchdown. Flight energy uses functional battery snapshots. Gas volumes combine live tank fill ratios with definition capacities. Delivery uses the existing connector pair, conveyor preview and native transfer. Site selection and flight decisions run in ModKit. Fuel endurance and a global planetary route planner remain open.

## Follow-up in 0.35.7

DockAlign reads block orientation, grid transform and rigid-body velocity at the approach point. It uses existing controller pulses and the native connector latch. Gear commands use the magnetic connection service and confirm observed state. Atmospheric cruise reuses collision queries. FlightBase is local per-station data. No engine assets or custom physics components are required.

## Follow-up in 0.35.6

Combined flight sends movement and angular velocity in one native pilot lease. Surface guidance uses collision rays, atmospheric controller readings and effective thruster output. DockMoving uses point velocity and confirms the requested native connector pair. Recovery reuses the local station settings and rechecks cockpit access. No new engine hooks or game serialization patches are needed. Direct contact force readings, moving terrain and rotating docking targets remain outside this release.

## Follow-up in 0.35.5

The script controller combines sampled linear velocity, effective thrust, mass, air density and gravity projected into grid axes. Align closes the orientation loop with gyro rate requests. Detours and tracking use local guidance logic with native pilot input. The test harness applies an initial impulse only to the separate target grid. Routes use existing mod settings on the programming terminal.

## Follow-up in 0.35.4

The flight controller submits bounded ControlData and AngularControlData requests on the simulation thread. Native thrust demand and grid consumption respond to movement input. The scripting path no longer writes velocity or applies impulses. Dampeners and reverse thrust handle stopping.

Grid storage boundaries include unused capacity. Refine broad-phase overlap using occupied block extrema. Connector readiness alone can precede a successful latch by metres. Confirm the actual peer after the connection request.

## Follow-up in 0.35.3

Cockpits expose the native grid AirData.Density used for thrust efficiency. Keep missing samples distinct from vacuum. On Verdure the planet catalogue's atmosphere radius was smaller than the mean radius despite positive surface air density. Use the catalogue for mean altitude only. No cabin pressure inference.

DockGuidance projects connector centres into local grid axes and uses point velocities for closing speed. The script controller combines live grid physics, native gravity queries and a bounded centre-of-mass impulse. It does not expose a Keen autopilot or orientation controller.

## Follow-up in 0.35.2

ScriptDesk uses native timer signals, editable text surfaces, battery flow modes, door actions and targeted connector requests. The separate door sequence observes closure and checks the opposite door while opening. It makes no pressure guarantee. Parking and damping state are readable. The installed grid interface exposes toggle network stories, but no checked setter was verified for this release. Cockpit options and thrust override use checked writes.

## Follow-up in 0.35.0

ScriptDesk uses SE2ML's own bounded compiler, a live ordinary Control Panel, local block settings and the HUD cursor. The host checks unrestricted permission or, for terminals lacking a permission component, local grid ownership plus build rights. No native programmable block definition or general engine script compiler is required. The new syntax profiles do not establish support for full language runtimes.

## Follow-up in 0.34.1

The exact inventory pull is now exposed through RequestItemsAsync on Keen's PersistentRequestProcessorComponent. RequestDesk demonstrates a bounded pull and item-specific conveyor diagnosis. RecipeChanged uses converter signals. ResourcesChanged compares sampled flow records. Remaining work includes observing requests created by the game, explaining why a native request is waiting, and correlating individual recipes to resource units.

Installed metadata also exposes InGameScriptingComponent and distinct in-game and mod compilation descriptors. The local SDK has ProgrammableBlock250 model assets but a block definition and a usable in-game editor were not confirmed. RegisterProgrammableBlock continues to run trusted callbacks from a compiled mod. The counts below remain the 0.34.0 baseline.

## How to reproduce

Build the native adapter in Release. From the repository root in PowerShell 7 run:

```powershell
$types = ./Audit-Keen.ps1 -GameDir $game
$types | Group-Object Assembly,DirectReference
$types | Where-Object { !$_.DirectReference } | Export-Csv ./dist/review.csv
```

The scan reads .NET metadata without loading the game. It counts public top-level Keen.Game2 types ending in Component, System, Service, Manager or Definition. It checks for direct type references in SE2ML.Native.dll. On game build 4.1.1.97 the release adapter scan produced the following shortlist.

| Assembly | Direct references | Other candidates |
| --- | ---: | ---: |
| Game2.Simulation | 170 | 714 |
| Game2.Client | 27 | 676 |
| Game2.Game | 2 | 16 |

These counts cannot measure API coverage. A native reference might support just one property. Reflection, inherited members and shared services can provide access without a direct reference. The scanner misses enums, nested types and other naming patterns. It includes debug, replication and internal infrastructure that should stay outside the scripting API. Re-run after game updates.

## Priorities after reviewing public wrappers

| Priority | Native leads | Current capability and next public contract | Acceptance test |
| --- | --- | --- | --- |
| 1 | ItemToResourceConverterComponent, ResourceContainerInventorySyncServerComponent | Input and output rates, distributor readings, container data and demand controls exist. Add reasoned conversion events with units, network identity and simulation timestamps. | Reconcile a tank, producer and consumer across a disconnect without double counting. |
| 1 | ItemRequesterComponent, PersistentRequestProcessorComponent | SupplyDesk issues explicit transfers. Expose existing game requests and their lifecycle before adding another scheduler. | Observe fulfillment, cancellation and full inventory refusal with no duplicate transfer. |
| 2 | ContractBlockComponent, ContractStartedEventComponent, ContractEndedEventComponent, TraderComponent | Inventory and HUD primitives exist. Start with read-only contract IDs, objectives, rewards and trade offers. | Track an accepted contract through save, reload and completion. Verify rewards once. |
| 2 | CharacterConsumablesComponent, RespawnSessionComponent | Medical room and character readings cover parts of survival. Add consumable effects, duration, and respawn events. | Track one effect across death and respawn. |
| 3 | NPCComponent, AIControllerComponent, PatrolPathComponent, NPCDialogComponent | Entity queries and physics exist. Add NPC identity, current behavior and dialogue events before issuing AI commands. | Observe a patrol, target change and despawn without retaining stale handles. |
| 3 | WeaponConvergeGridComponent, TargetingSessionComponent, SimulatedProjectileComponent | Target locks and projectile traces exist. Correlate weapon groups, shots and impacts with a stable shot ID. | Match simultaneous shots from two weapons to their impacts. |
| 3 | AntennaConnectionsSessionComponent, ConnectedUsersServerSessionComponent | Antenna controls and ownership snapshots exist. Add link changes, identity mapping and server-validated permissions. | Reject an unauthorized edit and a stale request after reconnect on a real multiplayer host. |

Each new API should expose game-independent value types, explicit units, lifecycle cancellation, a small public-only SDK example and a repeatable in-game test. These are investigation leads. The scan alone does not establish that a native interface is supported or safe to write.
