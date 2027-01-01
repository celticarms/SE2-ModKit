# Audio API · 0.36.3-alpha

AudioDesk is an SDK example. Player includes runtime support for installed mods and ships with an empty mod list. No audio window or command is included. A separately installed mod can expose its own controls.

## Before and after

| Area | Earlier behavior | 0.36.3-alpha |
| --- | --- | --- |
| Native playback | PlaySound, position, level, status and stop | Preserved via Keen event interfaces. Added pause, resume, fades and PlaySoundLoop |
| Existing game sounds | ScaleSound by exact event using backend discovery | Same signature for accessible voices. Added per-group, definition and block requests. Discovery depends on public spatial components |
| Loop information | Read underlying event metadata | Native Looping can remain null. Explicit repeat restarts completed events and can have a gap |
| WAV | PlayEffect and WaveEffect through game mixer | Same entry points on the Windows default device. Added PlayVoice, overlap, pause, fades, positional panning and distance falloff |
| Discovery | No source list | Audio reports capabilities, SoundEvents lists playable names and ActiveSounds reports observed sources and measured levels |

## Example

Keep the handles until you want to release the adjustment. Disposing a request immediately may end it before the next client update.

```csharp
var engines = Api.ScaleSoundGroup(SoundGroup.Engines, 0.7f);
var size = Api.ScaleSound("event:/SFX/Block/ThrusterHydro_05m", 0.5f);
var source = Api.ActiveSounds.FirstOrDefault(s => s.Group == SoundGroup.Hydrogen && s.BlockId.HasValue);
var block = source?.BlockId is long id ? Api.ScaleBlockSound(id, 0.3f) : null;
var family = source?.DefinitionId is Guid def ? Api.ScaleDefinitionSound(def, 0.6f) : null;
// Later
block?.Dispose();
family?.Dispose();
size.Dispose();
engines.Dispose();
```

Gains range from zero to one. The lowest matching gain multiplies the original level once. A different game write becomes the new baseline. An identical external write cannot be distinguished. Requests expire on mod or world cancellation. The client restores only levels it still owns and never changes a global bus or stops a borrowed voice.

Check Audio.NativePlayback, SpatialEvents, BlockPairing and WaveOutput. Pairing depends on the local session. Look for a matching ActiveSounds entry before offering a control. A catalog entry does not guarantee access to a playing instance. Groups infer families from event and block names. Short events can escape observation and a new sound may briefly play at full level. There is no global fallback.

```csharp
var line = Api.PlayVoice(WaveEffect.Load(recordingPath), volume: 0);
line?.FadeTo(0.8f, TimeSpan.FromMilliseconds(200));
// On later actions
line?.Pause();
line?.Resume();
line?.FadeTo(0, TimeSpan.FromMilliseconds(300), stopAfter: true);
```

Use licensed PCM16 mono or stereo WAVs at 8–96 kHz, up to 15 seconds and 8 MiB. Up to 64 voices share the client stage. A null handle indicates rejection. Check the log for later errors. IsPlaying includes queued and paused voices. Native positioning depends on the event. Windows output uses 48 kHz stereo, camera-relative panning and inverse distance beyond five meters. It follows available master and SFX levels and observed world pause. Fades use elapsed time. Buffered output can trail changes. Game occlusion, separate device settings, focus and mute parity are not guaranteed.

## Verification

- Release and Test-Lifecycle.ps1 passed. Tests cover changed baselines, overlapping requests, cancellation across two contexts, a second world, unavailable features, pause, resampling, looping, spatial attenuation and summing.
- Quick Start Survival exposed 393 eligible cues. Two hydrogen thrusters read back 0.30 and 0.70, then 0.70 each, then 1.00 each. Overlapping event requests produced 0.50, 0.20, 0.50 and 1.00.
- Separate 40% checks matched 5 atmospheric, 2 ion, 6 wheel engine and 74 machinery instances. Each snapshot showed zero changes outside its group.
- A native sound and two generated PCM test clips ran together. Pause, resume, fade termination, stop and completion were checked by handle state. The game exited with a silent loop and engine adjustment active. AudioDesk opened, reloaded and reopened. All 16 SDK starters packaged. The extracted Player passed its checks.
- The earlier ship drill count included an electrical particle effect on a damaged block. Particle effects now remain outside tool groups. A missing or expired replication pairing no longer prevents other sources from being sampled.

### Follow-up Survival verification

A local instrumented build ran a dedicated test mod in single-player Quick Start Survival. The test selected the three toolbar slots and requested their primary actions. It also placed a powered grid with a cargo mount for the drill, activated its native tools and supplied two production queues. No sample game sounds were substituted. Each row below had a measured gain of 0.32 followed by a return to 1.00.

| Control | Observed sound or activity |
| --- | --- |
| Hand drill | HandDrillNoContact |
| Hand welder | WelderTool |
| Hand grinder | GrinderTool |
| Ship welder | Welder400Idle |
| Ship grinder | Grinder400Idle |
| Ship drill | DrillSmallGrass, voxel removal and DrillSmallNoContact |
| Refinery | Active enriched uranium recipe |
| Assembler | Active heavy-duty plate recipe |

Four save switches ran in one process across three test saves. On the first switch all three running ship tool instances read back 1.00 during cleanup. The mod reported stopped voice and loop handles. Each new stage started with zero inherited volume rules and 393 playable events. Windows reported success closing each open playback device.

The local speech test used a 7.74-second Windows-synthesized announcement. Play, pause, resume, natural completion, simultaneous voice and loop playback, and cancellation were observed. The first three sampled non-silent buffer peaks after the last switch matched the original baseline (1, 10528 and 41). These are software samples sent to Windows, not microphone or listening measurements.

Two early attempts to equip tools directly crashed disposable sessions. Those test-only paths were removed in favor of selecting the toolbar tile. A server-thread world load failed before the harness moved loading to the client. A file-sharing error interrupted one test command. The voice transition was repeated using atomic command delivery. These test hooks, the generated voice and test saves are excluded from the distribution.

### Follow-up block contact tests

Two additional disposable Survival sessions verified the five contact cases below. The test selected each hand tool from the toolbar, activated its primary action and monitored the native working flag. Powered ship tools faced a separate target grid. The harness sampled server build progress and health roughly every 80 ms. Only trials with a changing target during attenuation counted. Each listed event read 1.00, then 0.32, then 1.00 again during contact.

| Tool | Native event | First and last target readings during attenuation |
| --- | --- | --- |
| Hand grinder | GrinderTool | Build 92.95% → 79.49% |
| Hand welder | WelderTool | Build 72.44% → 85.90% |
| Hand drill | HandDrillMetal and HandDrillImpactMetal | Health 99.63% → 99.07% |
| Ship grinder | Grinder400Contact | Build 69.23% → 30.77% |
| Ship welder | Welder400Contact | Build 47.23% → 72.87% |

Over the complete operations, the hand grinder reduced a cargo container to 66.35% build progress and the hand welder returned it to 100%. The ship grinder dismantled its target. The powered welder rebuilt a battery from 28% to 100% using supplied components. The first repair-only pass reported idle audio, so that pass was excluded. An early simultaneous trial produced only idle sounds as the targets moved out of position. The follow-up below used a stable rig.

### Simultaneous ship-tool contact

**Passed in Survival.** A powered welder and grinder on one grid faced two separate batteries on a stationary target grid. The test started both tools in the same simulation update. It waited for both running contact events before adjusting the two group requests. Each row reports both Keen instance levels from the same client sample, relative to the original levels.

| Change | Welder | Grinder | Samples with both contact events |
| --- | ---: | ---: | ---: |
| Baseline | 100% | 100% | 1 |
| Lower welder | 32% | 100% | 8 |
| Lower grinder | 32% | 65% | 10 |
| Release welder | 100% | 65% | 7 |
| Release grinder | 100% | 100% | 4 |

During the ten samples with both reductions active, the latest server readings for the weld target rose from 46.05% to 58.87% built. The grinder target fell from 69.23% to 53.85%. Both continued changing after the controls were released. The welder finished its battery and the grinder dismantled the other one. The test used the API directly. A lifecycle regression check now exercises the same five gain combinations using two mod contexts.

AudioDesk also retains a selected block's displayed gain when its slider is reopened in the same world. That display change was checked by build and packaging only.

These are managed volume and simulation readings. The separate equipped-tool inspection API reported Other for these client tools. Audio groups were verified by event name and volume readback.

### Live slider, mute and output tests

Two fresh Survival worlds ran an instrumented copy of the SDK example. The probe opened the panel and logged callbacks. Mouse drags on the game HUD changed WAV effects from 1 through 0.5203 to 0 and Voice to 0.3333. A voice line continued with the effect loop muted. The first window opened before save storage attached and lost both changes on reopening. AudioDesk now uses the active gain when there is no saved value. In the second world, reopening kept WAV effects at zero, the loop remained active and a separate voice produced nonzero samples. A mixer test also checks that a muted source advances without erasing another source and resumes at the expected sample.

Windows output switched from BlackShark V3 Game to Chat and back during looping playback in one SE2 process. Each time, the SE2 session was active on the selected endpoint and voice playback produced output. Original endpoint roles, volume and mute states were verified after returning. Windows app mute was applied only to SE2. The local test meter used NAudio.Wasapi 2.2.1 (MIT) outside the kit and kept numeric readings only.

| Windows output | Loopback peak before mute | Muted | After restoring |
| --- | ---: | ---: | ---: |
| Game | 0.03748 | 0 across 108,480 samples | 0.02759 |
| Chat | 0.37930 | 0 across 107,520 samples | 0.41821 |

The pre-mute session meter remained active. These peaks measure different parts of playback and do not quantify gain. The tests cover two Windows endpoints on one headset. Physical unplugging, explicit device overrides, the separate game settings menu, every individual slider and subjective listening quality remain unverified.

## Distribution boundaries

Only public Keen managed event and spatial interfaces are used for sound access. No PCM input was found on the inspected manager. Windows provides [waveOutOpen](https://learn.microsoft.com/en-us/windows/win32/api/mmeapi/nf-mmeapi-waveoutopen) and [waveOutWrite](https://learn.microsoft.com/en-us/windows/win32/api/mmeapi/nf-mmeapi-waveoutwrite). No new package, Windows library, game assembly or audio asset ships with this change.

Review [Keen's EULA §9A](https://2.spaceengineersgame.com/eula/) before distribution. Keep the Windows plugin free, original and tied to a lawful installation. Limit AI inputs to permitted material and minimal necessary Keen managed excerpts, using training opt-out where available. Exclude middleware implementations and game installations. Check channel rules separately. This engineering review does not establish legal clearance or catalog approval.
