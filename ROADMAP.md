# SE2 ModKit roadmap

[Downloads](https://github.com/celticarms/SE2-ModKit/releases) · [Release notes by version](DEVELOPMENT.md) · [Player guide](Players/README.md) · [SDK guide](SE2SDK/README.md)

The project focuses on native Space Engineers 2 mods. Players should be able to install a trusted mod without a development environment. Authors should be able to build, debug and distribute one without depending on private game internals in their own code.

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

## 0.32 · Advanced machinery

- Shared moving platforms and multi-axis assemblies.
- Hydraulic pumps, reservoirs and fluid networks.
- Load limits, stress, mechanical failures and conveyor tests under gravity.

**Milestone:** demonstrate a loaded multi-axis machine in Survival and record its operating limits.

## 0.33 · Multiplayer

- Server-authoritative execution and permissions.
- Synchronized mod settings and block state.
- Client dependency checks and dedicated server support.

**Milestone:** verify matching and mismatched clients, reconnects, permissions and authoritative state in a live multiplayer session.

Future milestones are proposals. They depend on SE2 support and test results. Use [GitHub Issues](https://github.com/celticarms/SE2-ModKit/issues) to report problems with the ModKit version, SE2 build, runtime, reproduction steps and sanitized logs.
