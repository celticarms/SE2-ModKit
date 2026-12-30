# Native API validation

Use PowerShell 7 with the .NET 9 SDK. Set $game to the installed Game2 directory. Run the solution build and SDK package tests before opening the game.

```powershell
dotnet build SE2.sln -c Release "-p:GameDir=$game"
./Build-SE2SDK.ps1 -GameDir $game
```

The package script checks the launcher, builds the API and template, tests the generated mod in an isolated host, checks the Studio preview, and compiles the generated machine companions. The [host guide](HOSTING.md) covers native plugin startup. The older Creative smoke test observed 23,397 blocks across 15 grids and cleared the index on world exit. Counts depend on the save and game build.

## 0.22.0-alpha

These observations came from local single-player sessions with the stock game runtime. The game, generated content, logs and saves stay outside the repository.

| Test | Result | Scope |
| --- | --- | --- |
| 0.21 Survival baseline | A powered press pulled two steel plates from cargo and returned one finished item after eight seconds. | The harness spawned a finished rig and supplied the inputs. |
| Battery | The live BatterySpec reported 6 MWh capacity, 12 MW input and 13.5 MW output. | The grid had a second battery. A load test is still needed to measure actual discharge. |
| Timer | SE2 placed the timer, cargo and battery on one grid. The timer reported working and supplied. | Trigger actions were not tested. |
| Junction | Both cargo endpoints saw each other. Preview allocated two plates and moved zero. Commit moved two and the destination contained two. | Only the junction connected the two containers. A separate test harness supplied stock. The shipped rig checks connectivity without adding items. |
| Build and destroy | Observed build progress of 5%, 30%, 80% and 100%. Damage lowered health from 2377.94 to 1902.35. The next hit removed the standalone block. | Uses direct progress changes and native damage in a new Empty World. No hand welding or salvage test. |
| Runtime playback | The HUD callback ran 66 frames to its endpoint. During a production cycle the client accepted tool translations ranging from 0.13 to 0.98 m in sampled frames. Overrides expired after completion. | Samples confirm client transform writes. The renderer exposed zero emissive parts on the test model. Brightness remains unverified. |
| Box editing | Studio checks seven default shapes, movement and resize bounds, projection and rendering. | Final contact behavior for each edited box requires an in-game collision test. |

For safe retesting use the [Studio instructions](SE2SDK/README.md#block-studio-022-workflow). The destructive setup targets only the standalone block created for that run. Never use a normal save for a destructive diagnostic.
