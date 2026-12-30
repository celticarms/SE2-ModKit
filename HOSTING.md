# SE2ML host runtimes

SE2ML can launch the installed game on .NET 10 without Pulsar. The shared API, loader and engine adapter still target `net9.0` so they can also run with the retail game's current .NET 9 configuration. The runtime is selected at process startup.

## Start SE2 on .NET 10

Use 64-bit Windows with Steam running, SE2 closed and the x64 .NET 10 Desktop Runtime installed in Program Files. To build from source, use the .NET 9 SDK and PowerShell 7 in the repository root. Adjust the Game2 path for your installation.

```powershell
$game = 'C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers2\Game2'
./Test-Loader.ps1 -GameDir $game -Native -Launch -Net10 -DeveloperConsole
```

The command prints a reusable `SE2ML.PlayNet10.exe` and the path to `SE2ML.log`. For subsequent launches double-click the executable. Keep it beside `Game2.txt`, the three SE2ML libraries and the `Mods` directory. Update `Game2.txt` if the game moves. This launch loads the bundled HelloWorld example and F8 developer console. Only add trusted DLLs. Mods have the permissions of your account.


### Optional local project

For a development world that needs a specific local SE2 project, use the standalone launcher with one explicit full path. The following commands preview the arguments and then start the game.

```powershell
./SE2ML.PlayNet10.exe --check --local-project $project
./SE2ML.PlayNet10.exe --local-project $project
```

Set `$project` to a trusted local `.vrgproj`. The launcher supplies the project path and the game's two stock project directories to the native game process. The `--check` option writes the planned arguments to `SE2ML.Play.log` and exits before creating a game process. It also works with no project.

Use the normal launcher for worlds with Workshop subscriptions. Mounting the same project both locally and through the save's Workshop list can cause a duplicate mount. Choose the intended world explicitly in the Load menu. A project lookup failure can occur before SE2ML's session components initialize. Check the game log for the requested project ID and the directories searched before diagnosing an API failure.

### How launch selection works

[Net10Runtime](Launcher/Net10Runtime.cs) inspects the stable Core and Windows Desktop installations. It sets [DOTNET_ROOT_X64](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-environment-variables#dotnet_root-dotnet_rootx86-dotnet_root_x86-dotnet_root_x64) and [DOTNET_ROLL_FORWARD](https://learn.microsoft.com/en-us/dotnet/core/versions/selection#framework-dependent-apps-roll-forward) on the game process start information. The game and its child processes inherit those values. No Steam options, game files or machine-wide environment settings are modified.

The `LatestMajor` policy selects the highest installed stable release. The launcher refuses this option if either framework is missing or has a later stable major version, even if 10 is also installed. This prevents silently running an untested version. Launch normally in that case. The standalone launcher passes one native plugin argument to the retail executable, clears inherited startup hooks and the optional refinery test flag, then exits. SE2ML owns gameplay mod loading.

### Check the running game

With the default HelloWorld mod loaded, pass the printed loader log path to the verifier after the main menu appears.

```powershell
./Verify-Menu.ps1 -LogPath $logPath -Net10
```

SE2 can start a second process for its visible window. The PID in `SE2ML.Play.log` identifies the initial process only. The verifier checks the visible process's CoreCLR and Windows Forms modules, matches the runtime version to that PID in the loader log, checks a single plugin initialization and HelloWorld greeting, and looks for the game's main menu completion marker. A log from a previous session does not count.

On SE2 4.1.1.97 the live test reached the main menu under Core and Windows Desktop 10.0.14. HelloWorld and DevConsole loaded once. The game executable, main DLL, dependency manifest and runtime configuration had matching hashes before and after launch. This test stopped at the menu. World simulation, save and reload, and in-game performance on .NET 10 remain unverified.

[Microsoft's support table](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core) lists November 10, 2026 as the end of .NET 9 support and November 14, 2028 for .NET 10 LTS. The [runtime changes](https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-10/runtime) include better code generation for some struct arguments. SE2ML passes many positions and transforms as structs. We have no in-game performance measurements yet.

## Test a host without starting SE2

From the repository root, run PowerShell with the build SDK on PATH. Set `$game` to the installed Game2 directory. Set the alternate executable and exact framework patch to an installed version. The version here records the v20 test machine.

```powershell
$hostExe = Join-Path $env:ProgramFiles 'dotnet/dotnet.exe'
& $hostExe --list-runtimes
./Test-Loader.ps1 -Native -GameDir $game
./Test-Loader.ps1 -Native -GameDir $game -ProbeDotnet $hostExe -ProbeFrameworkVersion 10.0.14
```

Both calls build the same projects. The second one runs the isolated native probe with the selected runtime and rejects an unexpected version. It cannot be combined with `-Launch`. The two scenarios in each call use separate processes for Keen's development plugin setting and plugin argument. The probe creates the retail PluginHost, verifies a single SE2ML entry, dispatches startup callbacks and disposes the host. The script checks the HelloWorld and plugin logs for duplicate initialization and missing callbacks. There is no running world in this test.

| v20 offline check | .NET 9.0.23 | .NET 10.0.14 |
|---|---|---|
| Native plugin routes | Both passed | Both passed |
