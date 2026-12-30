# SE2 development workspaces

Open [SE2.sln](../SE2.sln) for all three areas. In Visual Studio, open a solution filter below for one area and its dependencies. In VS Code, open the corresponding workspace. The files use repository-relative paths.

| Area | Visual Studio | VS Code | Ownership |
| --- | --- | --- | --- |
| SE2ML | [Filter](SE2ML.slnf) | [Workspace](SE2ML.code-workspace) | Loader, VRage3 integration, console, launchers and host tests |
| SE2API | [Filter](SE2API.slnf) | [Workspace](SE2API.code-workspace) | Public contracts, queries, events, lifecycle and API tests |
| SE2SDK | [Filter](SE2SDK.slnf) | [Workspace](SE2SDK.code-workspace) | Template package, first-party examples and developer kit |

## Start a mod

Use [the SDK](../SE2SDK/README.md) for a new mod. From this checkout, run `./Test-SE2SDK.ps1` in PowerShell 7 to create the template package in `dist/SE2SDK`. It tests generation with an isolated template cache. The files in SE2SDK/Template are packaging inputs. Generate a project before editing a standalone mod.

## Work on the platform

The [API](../Api/README.md) builds independently of the game and loader. Its existing path and assembly name preserve compatibility with SE2IM. Use the game-facing Native adapter to publish observations and dispatch approved operations. Keep engine types out of the public API. The SDK embeds a reference and XML documentation. Run the SDK test when changing the API.


Build from the repository root with the .NET 9 SDK. The full solution and SE2ML filter require the installed game assemblies. Configure the GameDir environment variable before opening Visual Studio or pass it on the command line.

```powershell
$game = 'C:\Program Files (x86)\Steam\steamapps\common\SpaceEngineers2\Game2'
dotnet build SE2.sln -c Release "-p:GameDir=$game"
dotnet build Workspaces/SE2API.slnf -c Release
dotnet build Workspaces/SE2SDK.slnf -c Release
./Test-SE2SDK.ps1
./Build-SE2SDK.ps1 -GameDir $game
```

The final command writes a Windows developer kit under dist. Inspect and test it locally before sharing. The API and template NuGet packages are local artifacts. No public feed is required.
