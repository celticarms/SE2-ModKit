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

## 0.23.0-alpha

Survival runs used a separate local harness to spawn completed test grids in fresh Quick Start worlds. The distributed Studio launcher uses Empty World. No multiplayer testing was performed.

| Run | Observed result | Limits |
| --- | --- | --- |
| 0.22 Survival | The powered timer rejected delay and action requests on its owner's grid. | No individual permissions component on this timer. |
| Timer fix | Both Survival and Studio accepted a three-second delay, start, stop, immediate trigger and restart. Two target activations and a stopped final state. | The owner fallback requires local grid ownership and build permission. |
| Battery load | With a gravity generator and no second battery, Survival reported 1.6 MW peak and a drop from 1.1975778 to 1.1941036 MWh in 33 readings over eight seconds. Creative showed the same flow without discharge. | The live container reported 4 MWh despite the generated 6 MWh definition. Use live readings for planning. The test does not establish the cause or the maximum output. |
| Construction | Both modes recovered eight units into cargo at 80% progress and spent eight to restore 100%. | These are immediate component-funded build steps on an undamaged battery. Hand-tool reach and timing were outside this test. |
| Compound collision | The isolated 3 × 5.5 × 4 m body with 0.06 m inset returned 0.310 m at top and bottom and four misses through the open sides. | Face centres only. Corner posts and dynamic impacts remain untested. |
| Emissive | The regenerated body exposed EmissiveGreen and accepted changing client intensity values. | No visual brightness measurement. |

## 0.24.0-alpha

- A fresh Survival run of the 0.23 sources with a separate placement harness reproduced 4 MWh from the 6 MWh definition. The original rig lost cargo access during this baseline. The new run below completed both construction steps.
- The engine recalculates capacity from installed modules. An intermediate six-slot prototype had only four model anchors and crashed the client in InventorySlotRenderComponent. The fixed generator pairs every module with a slot and action point. The launcher rejected the old capacity mismatch and the incomplete anchor set before starting SE2.
- A new 6 MWh battery in Survival showed six inventories and 6 MWh live capacity. Under a 1.6 MW gravity load, 33 readings over eight seconds measured a drop from 1.7984444 to 1.7948962 MWh. Grinding recovered eight units and welding consumed eight. The 1–8 module layouts were checked for matching definition keys. Only the six-module version was tested live in this pass.
- In an isolated Studio Empty World, both plates, all four posts and the internal box returned hits at 0.100 m on a 3 × 5.5 × 4 m frame. The test samples a single clear face per box.
- The initial unregistered material stayed white on screen. With registered runtime PBR materials the same port indicator visibly changed from bright green at 0.1 intensity to unlit grey at zero in two game-window observations. Verification used a close view of the generated body. Distant LODs omit the indicator.
