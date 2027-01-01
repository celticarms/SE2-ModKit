# SE2 ModKit roadmap

[Downloads](https://github.com/celticarms/SE2-ModKit/releases) · [Release notes by version](DEVELOPMENT.md) · [Player guide](Players/README.md) · [SDK guide](SE2SDK/README.md)

The project focuses on native Space Engineers 2 mods. Players should be able to install a trusted mod without a development environment. Authors should be able to build, debug and distribute one without depending on private game internals in their own code.

## 0.36.3 · Native audio and voice playback

[Release notes](releases/0.36.3-alpha.md) cover sound discovery, relative volume, Windows WAV playback and the SDK-only AudioDesk example. See the [audio guide](AUDIO.md) for test results and remaining device checks.

## 0.36.2 · Economy and mission monitoring

[Release notes](releases/0.36.2-alpha.md) cover sampled mission and contract events, reward and sector snapshots, station catalogs, native trade interaction, transfer notices and save checkpoints. Next validate an actual purchase and sale, a completed contract and a transfer between consenting players.

## 0.36.1 · Native session access

[Release notes](releases/0.36.1-alpha.md) cover save completion, grid permissions, objective and contract snapshots, ownership requests and the separate script runtime. Next verify authorized two-player transfers when multiplayer support is available, compare contract transitions through reload and rerun autonomous routes against the extracted runtime.

## 0.36.0 · Script libraries

[Released scope](releases/0.36.0-alpha.md) covers optional FleetOps, FreightOps and RoutePilot examples, the script registration API and SDK starters. Next, validate host reload and existing saves, separate remaining flight and cargo policies, and investigate save completion, link and merge permissions, mission snapshots and ownership requests. See the [native audit](KEEN-API-AUDIT.md).

## Available through 0.29

- Native SE2ML host and C# scripting API with lifecycle events, scheduling, persistent settings, block inspection, inventory routing and production controls.
- Player launcher, SDK template and Block Studio with custom models, collision editing, mechanical heads, hydraulic profiles and paired actuator tests.
- Separate player and developer downloads. Single-player validation on the stock runtime and optional .NET 10.

## 0.30 · Mod management and distribution

- [x] Install, update and remove versioned code packages. Keep enable and disable choices across launches.
- [x] Check API compatibility and order dependencies. Reject cycles and restore a previous working mod if a replacement fails to start.
- [x] Exercise install, update, disable, enable, reload and removal with SE2IM in one running Concordia world.
- [x] Add a visual mod library, public GitHub release checks, package digest verification, safe mode and a runtime selector.
- [x] Add SDK packaging and an API for waiting on streamed inventories.

The [0.30 test report](releases/0.30.0-alpha.md) describes the verified scope. SE2IM remains a separate private test project.

## 0.31 · Developer experience

- [x] Ship five C# projects and Visual Studio templates with offline API search.
- [x] Attach a managed debugger to SE2 and hit breakpoints before and after a source edit.
- [x] Reload a successful build in the active world and keep the previous mod running through compiler errors.
- [x] Package a starter for the Player loader with Package.cmd or the Pack target.

The [0.31 test report](releases/0.31.0-alpha.md) covers debugger detach risk and outstanding Visual Studio IDE checks.

## Proposed releases

Version numbers describe the proposed order. Dates depend on testing against the installed game build. Each release gets its own [test report and source tag](DEVELOPMENT.md). A skipped test stays open.

| Target | What someone should be able to do | Proof before we call it ready |
| --- | --- | --- |
| 0.31.1 | Finish a first mod using Visual Studio or VS Code | Create, debug, rebuild, package and install Pulse in a fresh Player folder |
| 0.32 | Build a working cargo lift in Block Studio | Move a shared payload in Survival under gravity, then recover from a fault |
| 0.33 | Run a co-op mod with host approval | Two live clients agree on state after a reconnect and a rejected request |
| 0.34 | Automate production using the public C# API | Compare two refineries and reverse an upgrade without restarting |
| 0.35 | Program a terminal in Survival | Compile a short script, enforce its budget and reopen saved state |
| Planned | Update a modded world safely | Roll back a broken update and recover the previous settings |
| 0.36 | Share a complete custom machine | Another player installs its code and content without an SDK |
| 0.37 | Diagnose slow or conflicting mods | Trace a slow callback and verify cleanup after repeated reloads |
| 0.38 | Build and distribute a mod from the public guides alone | An independent author and player complete a clean end-to-end trial |

### 0.31.1 · Developer tools follow-up

See the [0.31.1 verification report](releases/0.31.1-alpha.md) for test conditions and remaining limits.

- [x] Investigate rapid detach in a disposable world and record versions, evidence and results in [0.33.1](releases/0.33.1-alpha.md).
- [ ] Identify the original native fault if it recurs. Keep the safe detach guidance until its cause is confirmed.
- [x] Verify VS Code build, attach, breakpoint, resume and package tasks with spaces in the project path.
- [x] Exercise Visual Studio's project picker, breakpoint binding and Pack menu command. See the [0.33.1 verification report](releases/0.33.1-alpha.md).
- [x] Verify ten consecutive live replacements in the same world, compiler failure recovery, a shifted breakpoint and a clean exit.
- [x] Switch between two live Empty World sessions, check Pulse timer cadence, then verify ten replacements with duplicate command detection.
- [x] Install the package in a separate Player folder and verify the timer in SE2 without SDK references or debug symbols in that folder.
- [ ] Exercise the installed command with a console available in the Player session.

### 0.32 · Advanced machinery

The [0.32 test report](releases/0.32.0-alpha.md) and [20 stroke measurements](releases/0.32-lift.csv) cover ten complete loaded Survival cycles. The independent piston rig remains available as a control. The [0.29 tests](releases/0.29.0-alpha.md) moved 100 and 300 plates in Empty World. Those results establish comparison loads only.

| Trial | Build and measure | Pass condition |
| --- | --- | --- |
| A. Baseline | Repeat unloaded, 100-plate and 300-plate runs. Record gravity, load, stroke, travel time and item counts. | Record both endpoints, reconcile all items and return to starting mass within the measured precision. |
| B. Shared platform | Attach two actuators to one platform. Track the difference between their positions, contact and conveyor continuity. | Complete ten loaded cycles in Survival under measured gravity without detachment, duplication or increasing drift. Publish the observed position error. |
| C. Fault recovery | Interrupt power, obstruct travel and disconnect a conveyor in separate runs. | Stop motion on a fault, explain why and require an explicit restart. Verify no duplicate transfers after recovery. |
| D. Second axis | Add a loaded hinge or rotor. Check moving collision geometry, travel limits and transfers throughout the sweep. | Complete a lift, rotate, unload and return sequence. Report hinge and rotor results separately. |
| E. Hydraulic simulation | Model a pump, reservoir and shared flow budget in the SDK. Compare one actuator with two competing for flow. | Explain measured speed and force changes from the configured limits. Identify simulated values separately from native readings. |

The working design uses separate static supports embedded in terrain. Earlier runs with airborne supports failed when Survival converted a base to a dynamic body. [0.32.1](releases/0.32.1-alpha.md) adds absolute angle feedback, a powered motor and inventory-backed hydraulic vessels. The Survival test covers power loss, overload refusal, an emergency stop with recovery and a detached support. [0.32.2](releases/0.32.2-alpha.md) adds dedicated hydraulic definitions, pipe rupture tests, axial rod stress, fatigue and wear. [0.32.3](releases/0.32.3-alpha.md) adds grid bone deformation, component repair, pressure-based leaks and service journals. Obstruction, asymmetric structural loads, fatigue calibration and restoring deformation across archived save rollbacks remain open.

[0.32.4](releases/0.32.4-alpha.md) adds a generated piston guide, persistent deformation, leak spray, sampled stress damage and a Maintenance tab. Remaining machinery checks include alternate shaft sizes, native save reloads and manual terminal interaction.

[0.32.5](releases/0.32.5-alpha.md) adds general motion programs, coordinated piston and rotary feedback, sensor gates and a Shuttle starter. Future work includes collision-aware motion planning and testing branched mechanisms.

[0.32.6](releases/0.32.6-alpha.md) introduces custom sensors, conditional moves, native collision beams, two inverse kinematics solvers and a LiftRotor route editor. Continuous swept collision checks and a physical two-link arm test remain open.

[0.32.7](releases/0.32.7-alpha.md) adds assembly discovery, swept box contact, a LiftRotor node editor and automatic two-coordinate planning. Physical testing of an articulated elbow, rotating link envelopes and automatic scene obstacle mapping remain open.

[0.32.8](releases/0.32.8-alpha.md) introduces a physical shoulder and elbow, rotating box sweeps, streamed block scans, spatial A* and parameterized nodes. Future work includes full-chain trajectory checking, dynamic obstacle prediction and tool interaction.

[0.32.9](releases/0.32.9-alpha.md) adds three-axis pick-and-place control, custom end effectors, magnetic grip confirmation and predictive obstacle bounds. Automatic full-link replanning and tool changers remain open.

### 0.33 · Native terminal groups

[0.33.0](releases/0.33.0-alpha.md) exposes group hierarchy and visibility, owner-checked creation, renaming, hiding and ungrouping. The SDK includes GroupReport. Nested group editing and membership changes remain open.

[0.33.1](releases/0.33.1-alpha.md) fixes missing template files and packaging in Visual Studio. It also delays reloads after observed debugger detachment and batches debug symbol cleanup.

### Multiplayer · Deferred from 0.33

First verify which roles and transport the target SE2 build exposes. The [scripting guide](SCRIPTING.md) describes the local messaging preview.

- [ ] Negotiate mod IDs, versions and dependencies before accepting requests. Show which dependency is missing or incompatible.
- [ ] Have the host validate identity, ownership and permissions for every write. Test denied requests, duplicate requests and a disconnect during a transfer.
- [ ] Synchronize settings and machine state for two clients. Verify late join, reconnect, host reload and stale state recovery. Compare item totals on every peer.
- [ ] Track dedicated servers separately. Require a real headless session before advertising support.

If live testing is unavailable, keep networking experimental, publish local test results separately and proceed with 0.34. Keep the live multiplayer checks open.

### 0.34 · Production and logistics

[0.34.1](releases/0.34.1-alpha.md) adds native exact inventory pulls, recipe and flow events, upgrade mounts and profiles, conveyor diagnostics, thrust override and cockpit settings. Next, test item requests across a live grid split, expose native request failure details and verify save migration.

[0.34.0](releases/0.34.0-alpha.md) adds removable speed, yield and power upgrades, stock planning by output, resource samples and UpgradeBench. The [native API audit](KEEN-API-AUDIT.md) prioritizes conversion events, item requests, contracts and survival.

[0.33.8](releases/0.33.8-alpha.md) adds targeted docking requests, physical path diagnostics, supplier failover and production recovery after a save reload.

[0.33.7](releases/0.33.7-alpha.md) adds multiple supplier grids, automatic dock selection, production load balancing and a dashboard with native cursor capture.

[0.33.6](releases/0.33.6-alpha.md) links a supplier and a factory through one connector pair. Saved orders support pause, resume and a paged HUD. SupplyDesk demonstrates the workflow.

[0.33.5](releases/0.33.5-alpha.md) adds connector-specific routing, automatic intermediate production, priority and power checks, and the ProductionDesk HUD.

[0.33.4](releases/0.33.4-alpha.md) adds linked-grid route checks, cooperative inventory reservations, dependency planning and persistent single-grid production fleets. The SDK includes FleetManager.

[0.33.3](releases/0.33.3-alpha.md) adds conveyor graph searches, inventory batches, configurable production rules and grid change invalidation. StockPlanner demonstrates one step at a time.

[0.33.2](releases/0.33.2-alpha.md) adds grid inventory scans, reciprocal conveyor peers, checked transfers, queue top-ups and distributor readings. The SDK includes a read-only GridLogistics example.

- [ ] Verify that the simulation dispatcher cancels pending work when switching worlds. Confirm that queued writes cannot reach the next world.
- [ ] Expose route failures, queue changes and production totals through the public API. Test grid splits, merges, disconnected conveyors and streamed inventories.
- [x] Build an example upgrade mod using only public references. Install and remove speed and efficiency modules during the same recipe.
- [x] Compare elapsed time, input consumed, output and energy per item against an unchanged refinery. Verify that removal restores baseline behavior and leaves the control untouched.

### 0.35 · Programmable terminals

[0.35.0](releases/0.35.0-alpha.md) introduces ScriptDesk, a multiline editor and bounded language profiles. [0.35.1](releases/0.35.1-alpha.md) adds scheduled scripts, discovery, transfers, queue commands, sensor readings, light controls and timed joint drives. [0.35.2](releases/0.35.2-alpha.md) adds event listeners, timer commands, LCD output, two-door sequencing, battery monitoring, connector commands and ship settings. [0.35.3](releases/0.35.3-alpha.md) adds dry-run debugging, messages, multi-source listeners, air density, connector guidance and experimental waypoint corrections. [0.35.4](releases/0.35.4-alpha.md) introduces native flight input, braking, straight-line obstacle checks, docking, gyro rate control and live breakpoints. [0.35.5](releases/0.35.5-alpha.md) adds multi-axis navigation, alignment, detours, tracking, atmospheric control and saved routes. [0.35.6](releases/0.35.6-alpha.md) adds combined motion, ground clearance control, landing, moving docking and cockpit recovery. [0.35.7](releases/0.35.7-alpha.md) adds automatic docking alignment, slow rotation tracking, magnetic landing gear, longer atmospheric approaches and a saved home position. [0.35.8](releases/0.35.8-alpha.md) adds terrain checks, climb limits, overhead detours, emergency landing, reserve readings and docked delivery. [0.35.9](releases/0.35.9-alpha.md) adds local cargo stops, dock service, reserve-triggered return, lateral corridor detours, landing site selection and crossing traffic checks. [0.35.10](releases/0.35.10-alpha.md) adds persistent freight stops, dock priorities, resource targets and stationary mining. [0.35.11](releases/0.35.11-alpha.md) adds local prospecting, drill approaches, shared dispatch, unloading and explicit freight recovery. [0.35.12](releases/0.35.12-alpha.md) adds vertical retreat, repeated excavation, shared mining demand and refinery routing. [0.35.13](releases/0.35.13-alpha.md) adds persistent refinery shuttles, asteroid approaches, service stops and fleet monitoring. [0.35.14](releases/0.35.14-alpha.md) adds asteroid travel, recurring routes, dock queues, dispatch controls and automatic construction repairs. [0.35.15](releases/0.35.15-alpha.md) adds repeatable mining shifts, patch checks, site switching, reserved transit lanes and native health repair. [0.35.16](releases/0.35.16-alpha.md) adds coordinated mining, saved site history, repair supplies and shift recovery. [0.35.17](releases/0.35.17-alpha.md) adds opt-in save recovery, standby replacement, depot reserves and scheduled repair. Next, test longer shifts, interrupted transfers and deeper ore searches. Pressure-aware operation depends on room pressure readings. Player recovery remains planned.

### Planned · Player recovery and saved worlds

- [ ] Add per-world mod profiles, pinned versions, missing dependency explanations and a preview of update changes.
- [ ] Back up settings before migration. Test a failed migration, a missing package and a disabled dependency against a copy of a save.
- [ ] Verify recovery after a full restart. Preserve unrelated mods, settings and inventory totals.

### 0.36 · Block Studio distribution

- [ ] Package a machine's code, definitions, original assets, recipes and dependencies with a content manifest. Flag missing files and unsupported game versions before installation.
- [ ] Preview required files and executable code separately. Require explicit trust for code. Keep GitHub packages usable independently of any Workshop integration.
- [ ] On a clean Player installation, build, power, save and reload the machine. Check collisions, conveyor ports and terminal actions. Document safe removal from an existing world.

### 0.37 · Performance and diagnostics

- [ ] Show per-mod callback time, scheduler backlog, active subscriptions and recent failures. Export a report that removes personal paths by default.
- [ ] Compare a fixed scene with no mods, one mod and multiple mods. Record frame times, memory and callback counts over repeated reloads and world switches.
- [ ] Use a deliberately slow example to verify attribution. Set performance budgets from the measured baseline and publish regressions.

### 0.38 · Community trial

- [ ] Ask an independent author to build a mod from the SDK, publish an update and document its dependencies. Have a player install and roll it back using only the Player guide.
- [ ] Record the first place either person needs help. Fix the instructions or tooling and rerun the blocked step.
- [ ] Publish a compatibility table by game build, runtime and supported mode. Include known issues and example projects for each stable API area.

## Path to 1.0

Propose a release candidate once authors can rely on a documented compatibility policy. Freeze the stable API surface, keep experimental features clearly marked and provide migration examples for breaking changes. Require a clean install, an upgrade from the previous supported version, recovery from a failed update and a successful test of an older compiled mod. List multiplayer support by verified role.

## Release checklist

1. Build from a clean checkout. Run lifecycle and packaging tests. Check public API changes against the previous tag.
2. Test the extracted downloads separately. Record the game build, runtime, world, enabled mods and results for each supported configuration. Mark untested combinations explicitly.
3. Publish separate Player and SDK downloads, checksums, release notes, known issues and a source tag. Update the version history and this roadmap.

[Report an issue](https://github.com/celticarms/SE2-ModKit/issues) with the ModKit version, SE2 build, runtime, reproduction steps and sanitized logs.
