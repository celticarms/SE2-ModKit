# SE2 ModKit

Native C# modding API, SDK and Block Studio for Space Engineers 2. This independent Windows developer preview uses the SE2ML loader. Existing mods can keep their SE2ML namespace and assembly references.

[Project roadmap](ROADMAP.md) · [Release history](DEVELOPMENT.md) · [Report an issue](https://github.com/celticarms/SE2-ModKit/issues)

## Independent mods

[ScriptDesk](https://github.com/celticarms/ScriptDesk) · [RoutePilot](https://github.com/celticarms/RoutePilot) · [FreightOps](https://github.com/celticarms/FreightOps) · [FleetOps](https://github.com/celticarms/FleetOps)

Each project maintains its own source, tests and releases. The original 0.36.0 SDK archive still contains the four starters. New builds include 15 other starters.

## License

Original SE2-ModKit code and documentation are available under the [MIT License](LICENSE). Copyright (c) 2026 celticarms. Keen Software House game assets, SDK files and third-party dependencies remain under their own terms. Mod authors retain the rights to their own contributions and projects.

## Choose your download

| What you want to do | Download for Windows | Start here |
| --- | --- | --- |
| Play with compiled mods | [Player ZIP](https://github.com/celticarms/SE2-ModKit/releases/download/v0.36.3-alpha/SE2-Player-0.36.3-alpha.zip) | [Install and run mods](Players/README.md) |
| Write mods or build blocks | [SDK and Block Studio ZIP](https://github.com/celticarms/SE2-ModKit/releases/download/v0.36.3-alpha/SE2SDK-0.36.3-alpha.zip) | [Create a first mod](SE2SDK/README.md) |

**Single-player developer alpha.** Only use trusted mods. Back up saves first. Start with ModManager.exe or press F7 in a managed game. The [HelloWorld sample](https://github.com/celticarms/SE2-ModKit/releases/download/v0.36.3-alpha/HelloWorld-0.36.3.se2mod) logs a greeting and registers a command. Neither ZIP includes game assets. See [version history](DEVELOPMENT.md) for results and [GitHub releases](https://github.com/celticarms/SE2-ModKit/releases) for checksums.

[Choose script libraries](Players/README.md#optional-script-libraries-in-0360) · [Write your own](SCRIPTING.md#write-a-script-library)

**0.36.3-alpha** · [Native sound controls and Windows WAV playback](releases/0.36.3-alpha.md) · [Keen API audit](KEEN-API-AUDIT.md) · [Native terminal groups](SCRIPTING.md#native-terminal-groups) · [Build a Survival cargo lift](SE2SDK/README.md#survival-cargo-lift-in-032) · [Live debugging and examples](SE2SDK/README.md#live-development-in-031) · [Build your first mod](SE2SDK/README.md) · [Scripting guide](SCRIPTING.md) · [Visual block editor](SE2SDK/README.md#block-studio-028-diagnostics) · [Workspaces](Workspaces/README.md)

## Start developing

Install PowerShell 7 and the .NET 9 SDK. Build the API and run the template tests from the project root.

```powershell
dotnet build Api -c Release
./Test-SE2SDK.ps1
```

For a complete local kit, set `$game` to your installed Game2 directory and run `./Build-SE2SDK.ps1 -GameDir $game`. Extract the resulting ZIP from dist. The [SDK guide](SE2SDK/README.md) covers the separate Keen Mod SDK and Blender prerequisites for generated content.

The [runtime guide](SCRIPTING.md#022-runtime-playback-and-conveyor-distribution) includes live timeline and conveyor examples. See [validation notes](DEVELOPMENT.md) for the scope of in-game testing.

On retail build 4.1.1.97, the native plugin registered a server session component and read 23,397 blocks across 15 grids in one Creative test. HelloWorld looked up individual blocks by ID and received an empty index on shutdown. Use the native launch option below to reproduce this check.

## Project layout

| Project | Output | Responsibility |
| --- | --- | --- |
| Api/SE2ML.csproj | SE2ML.dll | Public C# contracts, events, data and scripting methods |
| ScriptRuntime/SE2ML.ScriptRuntime.csproj | SE2ML.ScriptRuntime.dll | Execution of block commands, flight and logistics |
| Loader/SE2ML.Loader.csproj | SE2ML.Loader.dll | Startup, mod discovery, command dispatch, session index and reload |
| Native/SE2ML.Native.csproj | SE2ML.Native.dll | VRAGE3 plugin, client and server components and game-thread operations |
| DevConsole | DevConsole.mod.dll | Optional F8 interface for the loader |

**Mod authors** can build the API alone with `dotnet build Api -c Release` using the .NET 9 SDK. Reference only `Api/SE2ML.csproj` or its output `Api/bin/Release/net9.0/SE2ML.dll`. Use the ModContext supplied to OnLoad. Ship the mod DLL and its manifest together. All mods use the API provided by the host.

**Upgrading** an existing project requires changing `Loader/SE2ML.csproj` to `Api/SE2ML.csproj`. The namespace and assembly identity remain SE2ML. The launcher stages the API, script runtime and loader alongside the native adapter. Refresh these as a set before starting the game. Manual diagnostic startup hooks should now point at SE2ML.Loader.dll.

## Run the smoke test

Install the .NET 9 SDK and PowerShell 7. From the repository root run

~~~powershell
./Test-Loader.ps1
~~~

The script builds the loader, HelloWorld and a separate console host. It starts the host with a process-local .NET startup hook and checks the log for the sample greeting, a host assembly event and recovery from a deliberately invalid DLL. Every run gets a new folder under dist. No game installation is needed for this test.

To check assembly notifications against your own installation, set the path to the directory containing SpaceEngineers2.exe.

~~~powershell
$game = 'C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers2\Game2'
./Test-Loader.ps1 -GameDir $game
~~~

This loads three local assemblies in the test host without starting a world. For an experimental game launch, close the game first and run the following with Steam running.

~~~powershell
./Test-Loader.ps1 -GameDir $game -Launch
~~~

Check the printed SE2ML.log path. A greeting only confirms startup. After reaching the menu, run `./Verify-Menu.ps1 -LogPath <path-to-SE2ML.log>` with the printed path. The script leaves Steam settings and game files untouched.

## Write a mod

Only load code you trust. Mods run with your full user permissions in the host process. There is no sandbox or dependency isolation. A faulty mod can crash the game.

Copy the HelloWorld project to a sibling folder called MyMod, rename the project file to MyMod.csproj and replace the sample class with your own implementation.

~~~csharp
using SE2ML;

public sealed class MyMod : IMod
{
    public void OnLoad(ModContext context)
    {
        context.Log("Ready");
        context.AssemblyAvailable += name => context.Log($"Observed {name}");
    }
}
~~~

~~~powershell
dotnet build MyMod -c Release
Copy-Item ./MyMod/bin/Release/net9.0/MyMod.dll ./MyMod/bin/Release/net9.0/MyMod.mod.dll
./Test-Loader.ps1 -ModPath ./MyMod/bin/Release/net9.0/MyMod.mod.dll
~~~

Each single-file mod needs one public concrete IMod class with a public parameterless constructor. The filename before .mod.dll becomes its ID. Mods load alphabetically. Keep callbacks short. AssemblyAvailable reports SmokeHost, Game2.Client, Game2.Game and Game2.Simulation once each when observed, possibly on different threads. It does not signal a loaded world or a safe time to change game state.

## Next milestones

See the [proposed releases and test plans](ROADMAP.md#proposed-releases) for developer tools, advanced machinery, multiplayer and production automation.

## Observe a world and look up a block

In native mode the server session component builds a read-only index on load and subscribes to scene additions and removals. CaptureBlocksAsync and GetBlocks return copies of the current index. GetBlock retrieves a single entry.

~~~csharp
public void OnLoad(ModContext context)
{
    context.WorldLoaded += world => _ = InspectAsync(world);
    context.WorldUnloaded += world => context.Log($"Exited world {world.Id}");

    async Task InspectAsync(WorldInfo world)
    {
        try
        {
            var blocks = await context.CaptureBlocksAsync(world);
            if (blocks.Length == 0) return;
            var block = context.GetBlock(blocks[0].Id);
            if (block != null) context.Log($"{block.ComponentType} on grid {block.GridId}");
        }
        catch (Exception error) { context.Log(error.Message); }
    }
}
~~~

- World IDs count sessions within one game process. They are unrelated to save identifiers. Native notifications run synchronously inside game lifecycle callbacks. Keep handlers short and avoid game mutations. The diagnostic fallback uses a background thread.
- GetBlocks returns a copy of the latest completed snapshot. GetBlock returns null for missing or expired IDs. A new session invalidates old IDs. Diagnostic recaptures also replace the shared index. Native grid IDs apply within one session. Diagnostic grid IDs apply within one capture.
- Only the non-native fallback uses Microsoft.Diagnostics.Runtime in a separate local process. It reads registered managed block components without suspending the game. Collection or streaming during the scan can produce an incomplete result. Both server and client representations may be present. Counts do not measure unique physical blocks.
- DefinitionId identifies a definition. ComponentType is the runtime class name. Neither is a persistent identifier for a placed block.
- Diagnostic captures can take seconds. Avoid polling or calling them per frame. The game log format and internal field names can change in future builds. Abrupt termination may prevent an unload notification.

## Test the lifecycle

Run `./Test-Lifecycle.ps1` with the .NET 9 SDK. It exercises load cancellation, duplicate signals, repeated sessions, registered and unregistered components, ID lookup and invalidation using synthetic data.

For a live check, use the launch command above, enter a populated Creative world, wait for a Lookup entry in SE2ML.log, then return to the menu. Run `./Verify-World.ps1 -LogPath <path-to-SE2ML.log>` against that launch. A passing test requires a matching lookup and an empty index on unload.

## Launch SE2 on .NET 10

With Steam running and SE2 closed, run `./Test-Loader.ps1 -GameDir $game -Native -Launch -Net10 -DeveloperConsole` to build and start the game. Reuse the printed `SE2ML.PlayNet10.exe` to play again. The launcher uses the installed retail game and the x64 .NET 10 Desktop Runtime. It leaves normal Steam launches unchanged. See [launch instructions and verification](HOSTING.md#start-se2-on-net-10) for prerequisites and limits.

## Native VRAGE3 plugin experiment

With the retail Game2 directory in `$game`, run the following from PowerShell 7 with the .NET 9 SDK. The probe runs in separate processes and leaves the game installation unchanged.

~~~powershell
./Test-Loader.ps1 -GameDir $game -Native
~~~

This builds SE2ML.Native.dll against local VRAGE3 references. It tests the installed PluginHost with a process-local DEV_PLUGINS value, then with the original setting plus the -plugins argument. Both probes execute the bundled HelloWorld mod. Only supply trusted code. The probe manually invokes the two startup callbacks and does not run an engine or open a world.

For a separate, experimental live test with Steam running and SE2 closed, use

~~~powershell
./Test-Loader.ps1 -GameDir $game -Native -Launch
~~~

This passes the native adapter as a plugin argument and omits the .NET startup hook for that child. Use Verify-Menu.ps1 with the printed log path once the main menu appears. Native mode is opt-in and verified in one single-player Creative session. It skips the log monitor and diagnostic reader. See [development notes](DEVELOPMENT.md) for the scope of the test.

## Track native block changes

Subscribe during OnLoad. BlockAdded runs after the block enters the index. BlockRemoved receives the last recorded values after its ID stops resolving. Existing blocks are indexed silently. With the diagnostic fallback these events are unavailable.

~~~csharp
context.BlockAdded += block =>
{
    var p = block.Properties;
    if (p != null)
        context.Log($"Added {p.Name} on grid {block.GridId} at {p.Min} with integrity {p.HealthIntegrity:P0}");
};
context.BlockRemoved += block => context.Log($"Removed {block.Id}");
~~~

Events reflect server scene membership. Streaming, scripted spawns or grid changes may also trigger them. An event does not identify who placed or removed a block. Keep handlers short. The sample logs the first 100 changes per session. Subscribers continue receiving events after that.

Properties holds a read-only sample from load or addition. Min and Max are the grid-local bounding cells. BuildProgress and HealthIntegrity are ratios. AbsoluteHealth is the engine health value. Name is the block kind label when available. Diagnostic snapshots leave Properties null. Changes to damage or construction after sampling do not refresh these values.

For an in-game test launch with -Native -Launch, enter the Creative test save, place a block, then remove that same block. Run ./Verify-Blocks.ps1 -LogPath <path-to-SE2ML.log> with the printed path. The verifier requires a matching ID, consistent properties and correct lookup visibility at both events.

## Native power access

In an active native server session, use the current ID of a PowerableBlockComponent. These calls access the live component on the simulation thread. Await them asynchronously. Never block a game callback with Wait or Result.

~~~csharp
var before = await context.ReadPowerAsync(block.Id);
if (before.Enabled)
{
    var cycle = await context.TestPowerCycleAsync(block.Id);
    context.Log($"Off working state {cycle.Off.Working}, restored {cycle.Restored.Working}");
}
~~~

SetEnabledAsync(id, enabled) changes the setting and returns the observed state. That change remains in effect until changed again and may be saved. TestPowerCycleAsync instead requires an enabled block and restores the original setting in a finally block during the same simulation callback. The client may never display the intermediate state. ReadPowerAsync reports Enabled, Working and Supplied independently. Calls fail on missing, destroyed or unsupported blocks and outside a native server session.

PowerTest is a separate opt-in test mod. It targets a narrow sliding door by definition, session grid number and grid coordinates. Run only on the dedicated Creative test save. The standard launch does not include it. Do not rely on those coordinates to identify a particular save.

## Per-machine production settings

Use a native server block whose HasProduction flag is true. Await calls without blocking the simulation thread. Speed and output multipliers are absolute values. A yield of 1.1 means a 10 percent output bonus before recipe rounding. These methods do not edit shared game definitions.

~~~csharp
var machine = context.GetBlocks().First(b => b.HasProduction);
var state = await context.ReadProductionAsync(machine.Id);
context.Log($"Speed {state.Speed}, yield {state.Yield}, flow {state.CurrentFlow}");
await context.SetProductionAsync(machine.Id, 1.25f, 1.10m);
~~~

SetProductionAsync leaves the multipliers in the current session. To revert, pass the original Speed and Yield. Speed affects new recipe timers. The current countdown may already have been calculated. No save persistence is implemented.

RatedDemand is the converter definition's active demand. RequestedPower is the current block sink request. CurrentFlow is the actual flow reported by resource distribution. Values use engine units. A missing sink produces null readings. SetPowerRequestAsync(id, demand) changes the current request, subject to the sink and rating checks. Allow simulation ticks before reading flow. The engine can recalculate the request when crafting or power state changes. This is an experimental override that relies on the internal _sink field in build 4.1.1.97.

TestProductionAsync performs a temporary write and restores the original component data in the same callback. The separate ProductionTest mod also runs a multi-tick trial on an idle refinery. Use it only in the dedicated test world. Normal launches do not load this test.

### Active refinery comparison

The recorded samples show a live Creative server test using six vanilla Permanent Magnet jobs per refinery. Both consumed 60 cobalt ore. The control produced six magnets in 6.094 seconds. The modified refinery produced twelve in 4.111 seconds. Active flow was 3200 on the control and 2400 after the modified sink request took effect. These are sampled wall times and engine power units.

The opt-in test in Native/RefineryComparison.cs starts only if SE2ML_REFINERY_TEST is set to Concordia-3 in the launch environment. Leave it unset for normal use. This value is an opt-in flag, not a save identity check. Use only the dedicated Creative test save. The harness supplies test ore and leaves the resulting magnets in the output inventories. It expects the original IDs and empty recipe queues, with no matching materials already present. Run Verify-Refineries.ps1 -LogPath <loader-log> to check a completed run.

## Native block inventories

With a live server session, await context.ReadInventoriesAsync() for a snapshot of indexed block inventories. InventoryKey combines a session block ID and the native inventory index. Keep empty entries. Connected contains other indexed inventories returned by the game's related-inventory enumerator, including any connected grids. Item filters and remaining capacity can still prevent transfers. Reads walk the block index and enumerate connections on the simulation thread. Avoid polling every frame.

Await context.TestTransferAsync(sourceKey, destinationKey, itemGuid) for a one-unit diagnostic between distinct blocks. Use disposable worlds only. It checks both routes and filters, calls TransferByDef without partial transfers, then reverses the destination increase in finally on the same simulation thread. Null indicates no movement or an ineligible pair. Compare Before, During and After for exact deltas. A failed restoration raises an exception. Counts do not guarantee identical stack order or metadata. This API does not enforce player permissions.

Launching with explicit -ModPath entries now loads only those mods. Launches without custom mods and smoke tests retain HelloWorld.

## Developer console and block inspector

Use the native launch setup above with the optional Windows console mod enabled.

```powershell
./Test-Loader.ps1 -GameDir $game -Native -Launch -DeveloperConsole
```

Load a local world, aim at a block and press F8. A separate desktop window opens and runs `inspect` once. Press Esc or F8 to hide it. Use Up and Down for command history. Enter commands in the window, optionally prefixed with `/se2ml`. Inspection commands are read-only. Lifecycle commands change which mods run. Custom commands can change the world.

| Command | Result |
| --- | --- |
| `mods` or `mods list` | Show enabled, disabled and failed mods |
| `mods disable HelloWorld` | Stop a mod, including its commands and event delivery |
| `mods enable HelloWorld` | Load the DLL and attach a fresh instance to the current world |
| `mods reload HelloWorld` | Replace a running mod from disk without restarting SE2 |
| `grids` | Grid IDs and block and production counts |
| `blocks 1 refinery` | Search grid 1 by block name or component type. Omit the number to search all grids. Shows up to 60 matches. |
| `inspect 4787` | Live block name, grid, definition, cells, build and health. Includes available power and production readings. |
| `inspect` | Nearest occupied grid cell along the center of the camera view within 100 m |
| `inventory 4787` | Slots, connection counts and item amounts for the block |
| `help`, `clear` | Show usage or clear the display |

IDs are session-specific. Search again after reloading. Camera selection uses occupied cells, so gaps in a model may still register a hit. Terrain and characters do not block the query. Use an explicit ID while the camera is unavailable. Inventory queries scan all block inventories before filtering.

Mods can use the inspector without installing the console. From an async method with a `ModContext` named `context`, after world load, use

```csharp
var hit = await context.InspectAsync(); // or pass a session block ID
if (hit is not null)
    context.Log($"{hit.GridName} / {hit.Block.Properties?.Name} #{hit.Block.Id}");
```

A miss returns null. An unavailable session or missing client camera can raise InvalidOperationException. Await reads without blocking the simulation thread. `hit.HasPower` indicates support for power queries. Call `ReadPowerAsync(hit.Block.Id)` to check whether the block is supplied. `context.LoadedMods()` returns a snapshot of mod names.

### Register mod commands

Press F8 and enter `help` to discover registered commands and their owners. Try `hello` with the default HelloWorld mod loaded. Use `help hello` to see its description.

Reference SE2ML and register a root command once in `IMod.OnLoad`. The optional DevConsole DLL is only needed to enter commands. This inventory manager example implements a read-only `im status` and `im scan`.

```csharp
using SE2ML;

public sealed class ExampleManager : IMod
{
    public void OnLoad(ModContext context)
    {
        context.RegisterCommand("im", "im status | im scan", async (args, token) =>
        {
            if (args.Length != 1) return "Usage: im status | im scan";
            switch (args[0].ToLowerInvariant())
            {
                case "status":
                    return $"Indexed blocks: {context.GetBlocks().Length}";
                case "scan":
                    token.ThrowIfCancellationRequested();
                    var inventories = await context.ReadInventoriesAsync().WaitAsync(token);
                    return $"Inventories: {inventories.Count()}";
                default:
                    return "Usage: im status | im scan";
            }
        });
    }
}
```

- Names start with an ASCII letter. Remaining characters can include ASCII letters, digits, underscores and hyphens. Matching ignores case. Built-ins and earlier registrations take precedence. A conflict logs a warning and returns null.
- The handler receives the words after the command, split on spaces with original casing preserved. There is no quoting syntax. Both `im scan` and `/se2ml im scan` pass a single argument, `scan`.
- Return a string for display. Handlers run on a worker thread. Use SE2ML APIs for game access. Exceptions are logged with the mod name and reported in the console.
- The console cancels its token after six seconds and stops waiting. Cancellation is cooperative. Check the token before making changes. A timed-out operation may still finish.
- Registration lasts across world changes. Query the current world on each invocation. Keep the returned IDisposable and call Dispose to unregister early. Disposal leaves running calls alone. A failed OnLoad releases that mod’s commands.

### Reload a mod while playing

Launch SE2 with the console and the mod you plan to work on. For example, with an existing SE2IM release build and the Game2 directory in $game, run this from the SE2-ModKit repository.

```powershell
$mod = (Resolve-Path ../SE2IM/bin/Release/net9.0/SE2IM.mod.dll).Path
./Test-Loader.ps1 -GameDir $game -Native -Launch -DeveloperConsole -ModPath $mod
```

The example loads the mod with its default settings. Keep any configuration environment variables your mod needs set at launch. Rebuild the original .mod.dll, then enter `mods reload SE2IM` in F8. The launcher records original paths in the generated Mods/sources.json. For the bundled HelloWorld sample, replace Mods/HelloWorld.mod.dll beside the printed SE2ML.log. The F7 window can add new package slots while playing. Development folders with sources.json keep the original command workflow. IDs ignore case. DevConsole stays enabled outside safe mode. A .disabled marker preserves each disabled mod across restarts in the same folder.

Each ordinary mod loads from bytes in a collectible .NET AssemblyLoadContext and shares the host SE2ML API. Use single-file mods. Assembly.Location can be empty. Keep constructors free of side effects because the replacement is constructed before shutdown. An unreadable or invalid DLL leaves the old instance active. If OnLoad fails, the loader tries to start a new instance from the previous bytes. In-memory state and world edits are not rolled back.

**Lifecycle for mod authors**

1. Register commands and event handlers in OnLoad. An activation replays known AssemblyAvailable events and sends WorldLoaded once if a world is open. Use GetBlocks for the existing index. Block events cover subsequent changes.
2. The loader detaches the outgoing mod, cancels context.Stopping and pending command tokens, and removes its commands. While attached to a world, the mod receives WorldUnloaded even when the game continues. The global block index stays intact for other mods.
3. Implement optional `public void OnUnload()` to stop timers and unsubscribe from external events. The loader calls IDisposable.Dispose afterward if implemented. Cleanup should also tolerate partial initialization. Use context.Stopping for background work and a separate token for each world.
4. Keep callbacks short. Reload callbacks run on a worker thread. Use the SE2ML API for game access. Stopped contexts reject new writes. Already submitted operations may finish. .NET can only reclaim the old assembly once all references, threads and tasks release it. Only load trusted mods.
