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

## 0.25.0-alpha

Tests used local single-player worlds and the stock game runtime. The Survival harness placed a fresh, completed battery rig. Studio launched separate Empty Worlds. No multiplayer testing was performed.

| Test | Observed result | Scope |
| --- | --- | --- |
| 0.24 Survival baseline | 6 MWh live capacity, 1.6 MW peak, 3.51 kWh delivered in eight seconds. Grind recovered eight units and weld spent eight. | The harness adds placement support to the 0.24 source build. |
| Battery service | Studio and Survival both reported 6, 5, 5 and 6 MWh across baseline, remove, replace and install. Cargo ended empty. The subsequent Survival grind and weld also passed. | Both serviced cells read 30% charge. Swapping cells with differing charge remains unverified. |
| Impact | Two runs with a 669.08 kg sled starting 10 m away reached 4 m/s closing speed and 0.525 m/s target speed. The second run sampled 100 times and read final health 2377.94, unchanged. | A low-speed momentum transfer on a compound battery. High-speed destruction remains untested. |
| Production | A static forge took two steel plates from the rig cargo, queued one four-second recipe and returned one forged beam. Peak sampled tool travel reached 0.798 m for a 0.8 m stroke. | The companion added only test inputs. The forge uses the native production template. |
| Lighting and motion | The client reported two cycles of interpolated colours and rotation to 360 degrees, then both overrides cleared. A separate native spotlight sample showed RGB 15,191,240 with brightness 465.62 and the restore write succeeded. | The camera showed the indicator. Rotation was confirmed by the client pose writes, with no clear camera view of the tool. The spotlight lacked a block permission component, so the fallback requires a local grid owner with build permission. |

## 0.26.0-alpha

Repeated the 0.25 Survival battery test. The loaded rig delivered about 3.47 kWh over eight seconds. Module removal, exchange and installation gave 6 → 5 → 5 → 6 MWh. Grinding to 80% and welding back to full returned and consumed eight components.

The local 0.26 Empty World rig mounted six vanilla drives on a static custom press grid. Piston pivots are near the base. The 19-cell body needs a five-cell offset above the battery centre. The large and small hinges reached 0.772 rad, both rotors reached 0.820 rad and both pistons reached 2.05 m. All reported zero speed and six matching head-grid hits after the stroke. Reverse completed. Forge26 collected two outputs from two plates and a wire. Peak sampled tool travel was 0.798 m.

This covers stock joints on the installed build. Custom sizes require compatible pivots, limits, mount geometry and allowed head types. The static rig and drive writes are for local testing. No multiplayer, arbitrary mesh deformation or custom joint definitions were tested.

Quick Start Survival cross-check with Creative=false used a local placement harness outside the package. Early placement during streaming produced missing heads and missed probes. Ground placement after loading produced both outputs but only four attached heads at sampling time. A farther placement also failed the attachment check. Delaying placement by 22 seconds and raising the rig 32 m along camera up produced six attached heads, 36 paired ray hits, zero stopped velocities and a successful reverse. The elevated grid became dynamic, so the static building guard refused that batch. Combined motion and production passed in Empty World. The packaged launcher keeps automatic placement confined to a fresh Empty World and the diagnostic waits for six attached heads.

## 0.27.0-alpha

Repeated 0.26 in local Quick Start Survival with the elevated placement harness. All six native heads passed the paired ray and reversal check. The press could not run on the elevated dynamic grid. The automatic joint rig therefore uses a dedicated battery, the selected joint and its own head. The shipped launcher keeps the Empty World guard.

Custom tests on the installed SE2 build used fresh local projects generated from installed definitions. The first rotor moved 0.5125 rad and matched six face probes. The first hinge had a centred pivot and stopped at 0.074 rad against the base. Moving both pivots to the opening edge produced 0.479 rad, six matching head probes and four changed fixed rays. Both reversed. These two tests ran in Empty World.

A 3.5 × 5.5 × 3 m piston carried a 3.5 × 2.5 × 3 m compound head. Travel reached 2.117 m in Empty World and 2.083 m in Quick Start Survival with Creative=false. Both fixed rays that initially hit the open shell changed. Each of the seven boxes returned Hit before and after the Survival stroke and reverse completed. The Survival placement harness is local only. Multiplayer, long-term damage, every size combination and full-stroke clearance under load remain unverified.

The content pipeline can return 301 with LOD recommendations. Restrict acceptance to the recognized model LOD warnings on joint projects and still require valid compiled definitions and successful cache generation. Keep generated assets and local game data outside Git.

Final extracted SDK check used -TestInGame with a 3.5 × 3 × 3 m rotor and 4 × 2.5 × 3 m head. The runtime matched the generated head ID and measured 0.517 rad, six paired face hits, four changed fixed rays and a successful reverse. Block Studio --check exercised the preview bindings and rendering. The full build and launch used the packaged PowerShell path.

## 0.28.0-alpha

The 0.27 Quick Start Survival rerun attached the generated hinge, moved to 0.479 rad, matched six head rays, changed four fixed rays and reversed. The 0.28 local test matrix used separate fresh projects on the installed game.

| Fixture | World | Result |
| --- | --- | --- |
| Fold28B, 0.5 m cube base and head, small ports | Empty World | Reached 90 degrees and returned to zero. Both directions covered 10/10 intervals with zero head misses. |
| Spin28, 1.5 × 2 × 1.5 m base, large ports | Empty World | Reached 360 degrees and returned to zero. Both directions covered 10/10 intervals with zero head misses. |
| Ram28E, 1.5 × 2 × 1.5 m base, 0.5 m high head, small ports | Empty World | 4 m out and back, 45/45 extension and 33/33 retraction shaft probes. |
| Ram28E | Quick Start Survival, Creative=false and IsStatic=true | 4 m out and back, 44/44 extension and 33/33 retraction shaft probes, 90 head samples without misses. |

At extension the measured shaft widths were 0.750, 0.645, 0.540 and 0.435 m in both worlds. The native component reported a conveyor link throughout each successful sweep. The checks do not establish cargo-to-cargo transfer or payload limits. The four shaft render references were checked against their physics models. Visual appearance was not manually inspected.

Initial moving probes could overshoot a retracting shaft because device snapshots lag physics. The retraction probe now allows 350 ms of travel and counts only exposed samples. The airborne Survival fixture lost the base and a ground-level placement gave inconsistent readings. A local harness aligned the base with planet up and anchored the battery in terrain, then confirmed the grid was static. The packaged automatic test remains isolated in Empty World. Small blocks use two fracture groups. The game content builder still reports LOD recommendations on these custom sizes.
