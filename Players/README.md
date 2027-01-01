# Playing with SE2 mods

Audio support is built into the runtime. The Player download has no mixer interface or example mod enabled. Installed mods can provide their own controls.

For 0.36.3 extract the entire Player ZIP, including SE2ML.ScriptRuntime.dll. Back up your Mods and settings before upgrading.

[Player ZIP · 0.36.3-alpha](https://github.com/celticarms/SE2-ModKit/releases/download/v0.36.3-alpha/SE2-Player-0.36.3-alpha.zip) · [All versions](https://github.com/celticarms/SE2-ModKit/releases)

For the Windows Steam edition of Space Engineers 2. The library window uses the x64 .NET 9 or 10 Desktop Runtime. You can launch the stock game with Play-SE2.exe without the standalone library. No SDK, Blender or compiler needed. Back up saves. This single-player preview is unsigned. Check SHA256SUMS.txt from the release. Only install trusted mods because their code runs with your Windows account's permissions.

## First launch

1. Start Steam and close SE2. Extract the entire Player ZIP to a writable folder outside the game. Use a separate folder for each release.
2. Open **ModManager.exe**. Select **Install or update** and choose the author's .se2mod file. Include any required packages in the same selection. Check the confirmation list before accepting. Offline installs start when you play.
3. Choose **Play** for the stock runtime or **.NET 10** if you installed the x64 .NET 10 Desktop Runtime. Locate Game2/SpaceEngineers2.exe if asked. Review the enabled files, then confirm.
4. In SE2 press **F7** to open the mod library window. Use a fresh single-player world first. Select a mod to disable, enable, reload or remove it. Updates to enabled mods take effect immediately. Disabled mods stay disabled across restarts and updates.
5. Press F7 or Escape to hide the window. Refresh the list after changes from another tool. See SE2ML.log next to the launcher for startup and compatibility messages.

## Get mods from GitHub

Enter an author's public **owner/repository** and press **Check releases**. For a sample, enter **celticarms/SE2-ModKit** and tick **Include previews**. Select **HelloWorld** and choose **Get selected**. Its greeting appears in SE2ML.log. Only compatible .se2mod packages with a GitHub SHA-256 digest are eligible. Verify the author independently. A matching digest verifies file integrity.

Checks are manual by default. Tick **Check on open** before checking a repository to remember that source for the next time the library opens. Clear the box to stop automatic checks. Downloads and installs still need your selection and confirmation. The library highlights newer versions in gold. It scans the 30 most recent releases, skips drafts and excludes previews unless selected. Missing dependencies from the same catalog appear in the confirmation. Install dependencies from other authors separately. Disable dependent mods before replacing a shared dependency, then re-enable them in dependency order.

## Recovery and upgrades

- **Safe mode** skips startup mods and local content. An interrupted managed session leaves Session.active, so the next Player launch enters recovery automatically. Disable or remove suspect packages, close SE2 normally and launch again.
- **Remove** moves the DLL and manifest into Mods/Removed. Settings are retained. Keep saves that need a particular mod separate. A failed live startup attempts to restore the previous files and instance. Packages already installed earlier in a batch stay installed.
- Launch normally from Steam to bypass ModKit. Close SE2 before changing files manually. Move trusted .mod.dll and .mod.json pairs directly into Mods if the author provides loose files. Do not replace the SE2ML libraries. Leave developer source overrides out of the Player folder.
- For built block content, put one full project folder with its .vrgproj and Content caches under ContentMods before launch. Content changes require a restart. This release does not automatically import SE1 or Workshop subscriptions.
- Remove GamePath.txt to choose the executable again. When reporting issues, include the versions and relevant log excerpts after removing personal paths.

## Optional script libraries in 0.36.0

Install ScriptDesk 2.0.0 first. It supplies the editor, script stations and built-in commands. Add only the libraries your scripts use. All three can run together. Each package requires ScriptDesk 2.0.0 or later.

| Example | Commands supplied |
| --- | --- |
| [RoutePilot](https://github.com/celticarms/RoutePilot/releases/download/v1.0.0/RoutePilot-1.0.0.se2mod) | RouteResume, RouteCount, RouteNext, RouteAdd, RouteClear, RouteReset, RouteRun |
| [FreightOps](https://github.com/celticarms/FreightOps/releases/download/v1.0.0/FreightOps-1.0.0.se2mod) | DispatchResume, PostJob, JobPriority, JobCancel, JobStatus, JobResolve, Dispatch, Unload |
| [FleetOps](https://github.com/celticarms/FleetOps/releases/download/v1.0.0/FleetOps-1.0.0.se2mod) | DutyOff, ResumeShift, ShuttleCycle, ShuttleReturn, ShuttleRun, TravelSite, AutoRepair, ShiftLeft, RepairSupply, FleetDuty, FleetStock, QueueShift, FleetShift, MineShift, ShuttleRoute, ShuttleMine, ShuttleAssign, ShuttleCare, ShuttleStatus, ShuttleResolve, ShuttleReset, MineOrder, OreDue, MineLoop, MineBuffered, MineFleet, FeedBuffer, FeedOre, Excavate |

When upgrading from 0.35.17, back up your save and update the Player and ScriptDesk together. Keep existing panel scripts. Install the relevant libraries before running them. A missing command will fail compilation. FleetOps uses the host's saved assignments, so enrolled ships can launch when you load a world. Use DutyOff before upgrading if you want them grounded. The fleet console command is now `FleetOps`. FreightOps reports deliveries through JobStatus.

### Install the editor

Install [ScriptDesk](https://github.com/celticarms/ScriptDesk/releases/download/v2.0.0/ScriptDesk-2.0.0.se2mod) with the matching Player using F7. Use a saved single-player world and a working Control Panel on your uniquely named grid.

1. Use **Edit block script** in the SE2ML terminal drawer on an eligible block, then return to gameplay. For the optional command interface, copy `Mods/DevConsole.mod.dll` from the matching SDK ZIP into the Player Mods folder before launch. Press F8, enter `ScriptDesk list`, then `ScriptDesk edit 123` with your actual ID. Close F8.
2. Choose the language in the top left. Start with `Echo(Grid);` for C#. **Check** validates without saving. **Save** installs valid code. **Run** saves valid code and executes it once.
3. Use arrow keys, Home, End, Backspace, Delete and Enter. Click a line to jump to its end. Tab switches between code and the argument. Escape closes the editor. Save before switching blocks. Saving or switching stops the current schedule.
4. `ScriptDesk run hello` supplies an argument to the current program. `ScriptDesk release` releases all ScriptDesk terminals and retains saved code. Select the block again after loading a world. A rebuilt panel in the same slot can inherit local settings. Renaming a grid changes its storage key.

**5s loop** saves and schedules your script every five seconds after each run finishes. Close keeps it running. Reopen the editor and use **Stop**, or use `ScriptDesk stop`. In F8, `ScriptDesk every 10 hello` schedules the saved script with argument hello. Use `ScriptDesk status` for the latest output or failure. Schedules end on release, unload, errors or reload. Check target names and counts before running commands. Real inventory movements, production and mechanical changes can persist after a later command fails.

The editor accepts small [language subsets](../SCRIPTING.md#block-scripts). It cannot import an SE1 script or load Python packages. Installed DLL mods have separate privileges and must be trusted.

### Watch a timer

Use separate working blocks on the same owned grid. Find the timer ID by running `Echo(Find("Timer",0));`. Replace that code with the following C# script on a Control Panel. Use a blank LCD Square and a battery.

```csharp
var battery = Find("Battery", 0);
LCD(Find("LCD Square", 0), 0, "Battery " + Format(Charge(battery), 1) + "%");
Echo(Trigger);
```

Enter `Timer 123` in Argument using the actual ID and select **Watch**. Activate that timer in the game. To end the listener, use **Stop**. Closing the editor keeps the listener active. Alternatively, after saving the code, run `ScriptDesk on Timer 123` and `ScriptDesk status` in F8 with DevConsole. A station watches up to eight sources or runs one repeating schedule. Use commas in Argument, for example `Timer 123, Connector 456`. Switching panels leaves their listeners running. Releasing the station gives up its displays. Use the [event and ship reference](../SCRIPTING.md#event-and-ship-scripts) before testing physical actions. A thrust override can move a ship and persists until changed.

### Link two terminals

Install ScriptDesk 2.0.0. Use two working Control Panels on your own grid. Open the sender and note its block ID at the bottom, then close the editor. On the receiver, enter `Storage = Trigger + " " + Argument;` in C# mode. Set Argument to `Message 123` with the sender ID and click **Watch**. Note the receiver ID and close its editor.

Reopen the sender and enter `Send(456,"ready");` with the receiver ID. **Dbg** previews the draft. Click **Next** to review recorded lines without sending anything. **Run** sends the message. Reopen the receiver to see `Message ready` in Storage. Stop the listener when done. Switching panels drops unsaved drafts.

Use the [navigation and debugging reference](../SCRIPTING.md#flight-and-messages) for flight limitations. Test in a backup world with a clear flight path.

### Pause a live script

With ScriptDesk 2.0.0, enter these three lines on a working Control Panel in a saved single-player world.

```csharp
var n = 2;
n = n + 3;
Echo(n);
```

Click the line number **2**. An asterisk marks the breakpoint. Choose **Run**. Use **Inspect** to cycle to n, which should read 2. Choose **Step** to execute the assignment and inspect n again. It should now read 5. Choose **Resume** to finish or **Abort** to cancel. Pausing holds the script worker for up to 90 seconds while the game keeps running.

**Run** executes real commands. Use **Dbg** for a dry run. For flight experiments use a backup world and read [the powered flight limits](../SCRIPTING.md#powered-flight) before starting. Closing the editor cancels its manual run. Schedules stay active.

### Save and fly a route

Use a backup world. Start stopped in open space with an empty cockpit, dampeners on, and working thrusters on all six faces. Verify a clear path for the whole ship. In ScriptDesk C# mode enter the following. The first run replaces this terminal's existing route.

```csharp
var c = Find("Cockpit",0);
var x = WorldX(c);
var y = WorldY(c);
var z = WorldZ(c);
RouteClear(c);
RouteAdd(c,x+1,y+1,z+1,0.5);
RouteAdd(c,x,y,z,0.5);
```

Choose Run to save the two points. Then replace the code with `RouteRun(Find("Cockpit",0));` and choose Run once to fly. Abort interrupts the trip. Running that same command resumes at the first unfinished point. After both legs, use RouteReset before replaying.

### Automatic duty

[Enroll a ship](../SCRIPTING.md#automatic-fleet-service) with FleetOps and ScriptDesk 2.0.0 to restore assigned work and maintenance after a reload. Enrolled ships may launch automatically. Use Dispatch Hold to keep one parked or run `DutyOff();` on its panel to withdraw it from service.

### Fleet recovery

Use [FleetShift and repair supplies](../SCRIPTING.md#fleet-missions-and-recovery) with ScriptDesk 2.0.0. The dashboard shows remaining trips. After an interruption, check cargo and ship clearance before resuming on the same control panel.

### Autonomous mining

Use ScriptDesk 2.0.0 in a backup Survival world. [Set up MineShift](../SCRIPTING.md#sustained-mining) for repeated mining and automatic site selection. Supply components for repairs and keep parking spots clear of other flights.

### Fleet dashboard

Install FleetOps with ScriptDesk 2.0.0. Choose **Fleet dashboard** in the terminal drawer of a programmable panel, then return to gameplay. With the optional developer console you can also run `FleetOps` and close the console. Use **Dispatch** to hold a shuttle before launch or change its priority for the next dock request. Reopen the dashboard after assigning a new ship. Clear Hold and rerun the route to resume. The Shuttles, Mining and Sites tabs show the current world's assignments and order progress. [Set up a mining shuttle](../SCRIPTING.md#refinery-shuttles)

### Working with multiple miners

Install the matching ScriptDesk 2.0.0 and use a backup world. Check that each miner has a clear vertical escape path, a downward drill and a working conveyor route to its refinery input. Set a shared target from one panel, then run a worker on each ship. [Mining commands and troubleshooting](../SCRIPTING.md#mining-cycles)

### Shared jobs and mining

With FreightOps and ScriptDesk 2.0.0, post a delivery from one panel and dispatch a loaded courier from another. After a restart, check your ship and cargo before running `DispatchResume();` on the original panel. Use a backup save for flight and drill tests. Start mining over a clear patch of ground and leave room for the hull to descend. [Examples and recovery steps](../SCRIPTING.md#fleet-dispatch-and-mining)

### Saved freight

Use a backup Survival save, matching ScriptDesk 2.0.0 and uniquely named grids. In a Control Panel, save the stop list once. Run the route separately so restarting a script cannot accidentally append the same stops. If a delivery is interrupted, inspect both inventories before deciding whether to retry. [Freight commands and recovery](../SCRIPTING.md#persistent-freight)

### Cargo and flight safety

Install matching ScriptDesk 2.0.0 and start with a backup world. For a battery reserve test, save home first. Put `ReserveHome(Find("Cockpit",0),0,35,2);` before the flight commands in your next run. If charge is already at or below 35%, the ship attempts to return immediately. Keep the seat empty and dampeners on. A diversion ends the remaining commands.

Use [cargo routes and service](../SCRIPTING.md#cargo-routes-and-service) for delivery and dock service. Test each stop individually before combining them. Check both inventories before restarting an interrupted run.

### Emergency landing

In a backup single-player world, hover a level, powered ship over a wide flat pad. Leave dampeners on and the cockpit empty. Use C# mode in ScriptDesk and run `Echo(EnergyPercent(Find("Cockpit",0)));` to check the battery reserve. To request touchdown, replace the script with `EmergencyLand(Find("Cockpit",0));` and run once. Keep the area within 12 m clear. The ship may move sideways to find a level spot. Use Abort to interrupt. On final approach the script can lock one ready magnetic gear to a static grid. Check the gear after stopping.

You choose when to land. Keep enough reserve for powered descent. [Planetary flight and delivery](../SCRIPTING.md#planetary-corridors-and-delivery)

### Return to base

In an empty, powered ship with dampeners on, save a home position in the same ScriptDesk terminal you will use later. Choose C# mode and run `SetHome(Find("Cockpit",0),15);` once for atmospheric flight at 15 m hull clearance. Use zero in space. After departure, replace that line with `ReturnHome(Find("Cockpit",0),2);` and run it. The ship returns autonomously and stops. Use a separate landing or docking command if needed. [Flight limits and gear commands](../SCRIPTING.md#return-to-base-and-docking)

### Recover an interrupted route

Save the world after starting a route. After reloading, open the same terminal and run `RouteResume();` in C# mode. The ship stays put until you run the command. Keep the grid name unique and the cockpit and terminal in their original cells. Local route settings are separate from the save. Restoring an older save can leave the local waypoint index ahead of the ship. Check RouteNext and the flight path before resuming. Use RouteRun with a newly selected cockpit to rebind it. See [routes and attitude control](../SCRIPTING.md#routes-and-attitude-control) for limits.
