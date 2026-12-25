# Proposal: 2.0 audio — virtual voices, occlusion, ray-traced acoustics and procedural sound

**Status:** approved direction (2026-12-21). The owner decided the five questions in [Decisions](#decisions); each step
still lands as its own PR with its gates.
**Milestone:** [Audio 2.0](https://github.com/Mainframe-Games/mainframe-engine/milestone/12), issues #400–#407, one per step.
**Pulled by:** MOTH (impacts and footsteps, procedural sound first); the owner's larger 2.0 games (emitter counts).
**Related:** [Audio](../audio/audio.md), [Adaptive music](../audio/adaptive-music.md), [ECS migration](ecs-migration.md),
[Physics](../physics/physics.md), [Procedural animation](procedural-animation.md), [Remove ZzFX](remove-zzfx.md),
ADRs [0315](../../memory/decisions/0315-procedural-sound-in-the-runtime.md) and
[0314](../../memory/decisions/0314-steam-audio-acoustics.md).

## Summary

2.0 audio adds four things on top of the current `AudioServer`, which keeps its design: **virtual voices**, so a world
can hold thousands of emitters and only the audible ones mix; **sound occlusion**, so walls muffle and quieten what is
behind them; **ray-traced acoustics** through Valve's Steam Audio (reverb that follows the room, sound through doorways,
HRTF); and **procedural sound**: modal synthesis for impacts and granular synthesis for textures (wind, fire, rain,
crowds, footsteps). None of it replaces SoundFlow as the mixer, the lock-free command rings or the 0 B rule. All of it is
written against the ECS from the start, with node facades until ECS phase 7.

Procedural sound reverses the runtime half of [ADR 0304](../../memory/decisions/0304-remove-zzfx.md) under its own
revisit clause (a game needs sounds whose parameters change per play); [ADR 0315](../../memory/decisions/0315-procedural-sound-in-the-runtime.md)
records it. The difference from ZzFX is the source material: modal impacts resynthesise measured resonances, and
granular textures are cut from real recordings.

## Problem

A review of the audio engine (2026-12-21, at `fe3f357`) found the core sound for large games: game-thread cost scales
with playing voices, not emitters (32 moving positional voices ≈ 2.2 µs a frame; mixing them ≈ 0.6 % of a core on the
M5), and steady state allocates nothing. The gaps are about many emitters and realism:

- **No virtual voices.** A looping sound that is stolen or rejected is gone for good. A sound beyond its max distance
  still holds a pooled voice and keeps mixing at gain 0, and nothing checks range before `Play`.
- **No occlusion.** Sounds behind walls are not muffled.
- **Reverb only per bus.** No reverb that follows the room, no per-voice sends, no HRTF; stereo only, one listener.
- **No run-time synthesis** since ADR 0304, so impacts and textures repeat recordings with only random pitch.

World streaming does not remove the first gap: it decides what is *loaded*, virtual voices decide what is *heard*. A
loaded ring of cells holds far more emitters than are audible, and cells can unload under a playing loop. Audio reuses
the hash grid and cells the ECS scaling work plans rather than building its own. Graphics occlusion culling (hiding
meshes) is separate from sound occlusion and is not covered here.

## Virtual voices

**Built** ([Audio](../audio/audio.md#virtual-voices), [ADR 0415](../../memory/decisions/0415-emitters-play-without-a-voice.md) for what differs from this).

Every emitter is tracked on the game thread as plain data, and only the most audible ones per bus get one of the real,
pooled voices. Target: 10,000 emitters for under 0.2 ms of game-thread time on the M5, 0 B per frame, no pops on swaps.

| State | Holds a real voice | What happens |
| --- | --- | --- |
| Virtual | no | Its position in the sound advances by time, so a loop resumes where it would be. One audibility estimate per update. |
| Warm | no | Close to audible: a streamed sound asks the streaming thread to decode ahead at its virtual position, so promotion is instant. |
| Real | yes | Mixed as today, through `SpatialSmoother` (or Steam Audio's effects). |
| Fading | until faded | Demoted: 20 ms fade-out, then the voice returns to the pool. |

Each frame:

1. **Cull by range.** Emitters in cells beyond their bus's largest max distance are skipped (the ECS hash grid; a flat
   list until it exists). Far emitters update every 4th frame, near ones every frame.
2. **Estimate audibility.** `volume × attenuation × occlusion × bus gain`, the math `AudioPlayer3D.Compute` does now, over
   arrays in `Jobs` chunks.
3. **Choose per bus.** Keep the top N by priority, then audibility (a partial select). Hysteresis: a virtual emitter must
   beat the weakest real one by 3 dB, and a real voice stays real for at least 100 ms.
4. **Swap.** Promote with a 10 ms fade-in at the virtual position (a seek for memory clips, `RestartStream` for streamed
   ones); demote with a 20 ms fade.

Policies:

- `VirtualMode` per emitter: `Resume` (default for loops), `Restart` (dialogue), `Drop` (short one-shots). A one-shot
  under 2 s that starts inaudible is dropped and counted.
- Stealing becomes demotion with a fade, which closes the known issue of a stolen voice clicking.
- Default pools grow (SFX 32 → 64): real voices are cheap; the emitter count is what needs virtualising.
- The dev overlay's Audio panel adds virtual, warm and real counts and promotions per second.

The audio thread, the command rings, the streaming thread and the bus graph stay as they are. Promotion and demotion are
the existing `PlayVoice`, `RestartStream` and `StopVoice` commands plus a fade-in field; the audio thread never sees a
virtual emitter.

## Sound occlusion

**Built** ([Audio](../audio/audio.md#sounds-behind-walls), [ADR 0416](../../memory/decisions/0416-sounds-behind-walls.md) for what differs from this).

Sounds behind walls get quieter and duller, from physics ray casts between the listener and each audible emitter. It
folds into the gain and low-pass cutoff every voice already has (`VoiceParams.LowPassHz`), so the audio thread does not
change.

- **Who is tested:** only Real and Warm emitters (bounded by the voice budget, about 100); virtual ones keep their last
  value.
- **Rays:** three per emitter (centre and two offset by the emitter's size), so a doorway gives partial occlusion. A
  budget of 96 rays a frame, round-robin, nearest and loudest first; each result eases over 150 ms.
- **What blocks:** colliders on an `AudioOccluder` collision layer named in `project.mfproj`. `PhysicsMaterial` gains
  `TransmissionDb` (default −15 dB) and `TransmissionLowPassHz` (default 1,500 Hz).
- **Result:** `gain ×= dB(occlusion × TransmissionDb)`, the cutoff moves towards `TransmissionLowPassHz`, and the value
  feeds virtual-voice audibility.
- **Thread:** the main thread after the physics step, through `PhysicsDirectSpaceState3D.RayCast`. Jobs only once
  Jitter2 queries are known to be safe across threads.
- **2D games** skip it, or set an emitter's occlusion by hand.
- Portals and propagation were left to Steam Audio's pathing (next section); the engine has [ways around corners](../audio/audio.md#sounds-around-corners) now.

## Ray-traced acoustics with Steam Audio

**HRTF is built** (AU3b, #404) in a package of its own instead of the engine: [Steam Audio](../audio/steam-audio.md) and [ADR 0422](../../memory/decisions/0422-steam-audio-is-a-package.md) say what differs from this text.
**Reflections are built** for the listener's place instead of for each sound, and worked out while the game runs instead of baked ([ADR 0423](../../memory/decisions/0423-the-reverb-of-a-place.md)). **Pathing is built** in the engine itself, for every game and without a bake ([ADR 0424](../../memory/decisions/0424-sound-goes-around-corners-in-the-engine.md)).

2.0 uses [Steam Audio](https://valvesoftware.github.io/steam-audio) (Valve, open source since 2024; latest v4.8.1 at
the time of writing) for reverb that follows each room's shape and materials, sound that travels around corners and
through doors, and HRTF for 3D on headphones. It runs on Windows, Linux, macOS (Intel and Apple Silicon), Android and
iOS. [ADR 0314](../../memory/decisions/0314-steam-audio-acoustics.md) adds the dependency.

| Feature | What the player hears | Steam Audio piece |
| --- | --- | --- |
| Occlusion and transmission | walls muffle, by material (3-band EQ) | direct effect |
| Reflections | each room's own reverb | reflection simulation, baked or real-time |
| Pathing | a voice next door comes from the doorway | pathing between baked probes |
| HRTF | above, below and behind on headphones | binaural effect, ambisonics decode |

- **SoundFlow stays the mixer.** Steam Audio processes app-supplied buffers and opens no device
  ([C API guide](https://valvesoftware.github.io/steam-audio/doc/capi/guide.html)). Its effects run per real voice on
  the audio thread in place of `SpatialSmoother`'s panning; the stereo panner stays as the fallback (low-end machines,
  Steam Audio off).
- **Virtual voices matter more.** Every real voice gets HRTF and the direct effect; only the top 8–16 get reflections.
- **Occlusion moves onto it.** Its custom ray tracer callbacks point at our physics queries, or Embree traces a static
  copy of the level. The ray budget and `PhysicsMaterial` transmission fields are its inputs.
- **Bake static, simulate dynamic.** Reflections and pathing are baked at probes over the static level by `mfe audio
  bake` into an `.mfres` beside the scene (and in export). Moving geometry uses real-time rays on Steam Audio's own
  simulation thread, never the audio thread.
- **Natives.** `phonon` ships in `MainframeEngine/runtimes/<rid>/native` through `natives.yml`, called with
  `LibraryImport` (NativeAOT-clean). Every Steam Audio call lives in `Src/Audio/SteamAudio/`, as Jitter2's live in
  `Src/Physics`.
- **Spike first** on the M5: one level, 32 voices with HRTF, 8 with reflections, measuring audio-thread and
  simulation-thread time. The licence text is checked in the repo before the natives are added.

## Procedural sound

Two new voice sources run on the audio thread beside clips and streams. Both are seeded, allocate nothing after play
and fit the voice pool, so virtual voices, occlusion and Steam Audio apply to them unchanged.

### Modal synthesis: impacts

**Built** (AU4, #405): [Impact sounds](../audio/impacts.md), with what changed from this text.

An impact excites a bank of damped resonators (modes: frequency, decay, gain) plus a short filtered-noise burst for the
contact click.

| Input | Changes |
| --- | --- |
| Material (wood, metal, glass, stone, plastic, ceramic, flesh) | mode frequency ratios, decay times, click hardness |
| Object size | all frequencies scale as 1 / size |
| Impact impulse | loudness, and how many high modes ring |
| Hit point | which modes are strong (centre against edge) |
| Seed | ±2 % detune per hit |

- **Realism comes from fitting:** the DAW package fits modes to a recording of a real hit, and the game resynthesises
  that object at any size and force. Hand-made presets ship for the common materials.
- **Resource:** `ImpactSound` (`.mfres`): material, up to 32 modes (two-pole resonators, ≈0.1 % of a core per sounding
  voice), click settings. A voice ends below −60 dB.
- **Scrape and roll (second step):** continuous contacts drive the same modes with noise scaled by sliding speed.
- **Physics first:** contacts give only `BodyEntered(Node3D)` today. Impacts need a contact report with impulse,
  relative velocity, point and both `PhysicsMaterial`s, raised after the step without allocating.

### Granular synthesis: textures

**Built** (AU1, #401): [Granular sounds](../audio/granular.md), with what changed from this text.

A granular player cuts windowed grains (20–200 ms) from recordings and layers them with randomised timing, pitch and
source position; game parameters move density, grain length, pitch, filter and gain along curves.

| Texture | Recording | Parameter |
| --- | --- | --- |
| Wind | wind and air layers | speed, gustiness |
| Fire | crackle and roar | size, intensity |
| Rain | drops and wash | intensity |
| Crowds | walla, cheers | size, excitement |
| Footsteps | gravel, grass, snow, mud | speed, weight, surface |

- **Resource:** `GranularSound` (`.mfres`): memory-loaded source clips, grain settings, and parameter curves reusing
  adaptive music's `MusicParameterSet` and `MusicCurve`.
- **Runtime:** a fixed pool of 64 grains per voice, a seeded xorshift, no allocation. Big ambiences play as one
  non-positional bed plus a few positional layers.
- **Footsteps** (built, #406: [Footsteps](../audio/impacts.md#footsteps)) combine both: `ProceduralLocomotion3D`'s foot plants fire a modal hit on hard ground and a granular
  burst on soft ground; the surface is the ground collider's `PhysicsMaterial`.

### Tools

- `mfe sfx render` learns `impact` and `granular` recipes for baked placeholders.
- Seeded output is compared by hash (as `MfeSfxTests` does), and the allocation gates cover both sources.

## ECS mapping

Audio keeps its server, as physics does in the [ECS migration](ecs-migration.md): components hold what a game edits,
systems turn them into one batch of voice updates a frame.

| Component | Written by | Holds |
| --- | --- | --- |
| `AudioEmitter` | game | sound asset handle, bus, volume, pitch, priority, loop, `VirtualMode` |
| `Attenuation3D` | game | model, unit size, max distance, rolloff, low-pass at max, size |
| `ImpactSound`, `GranularParams`, `SteamAudioSource` | game | procedural source and live parameters; acoustics settings |
| `AudioVoiceState` | audio systems | state, virtual position, voice handle, audibility, occlusion |
| `AudioListener` | game | a tag on one entity |
| `AudioFinished` | audio systems | a one-frame event, in place of the `Finished` signal |

Systems in frame order: `AudioAudibilitySystem` (job, after transforms), `AudioOcclusionSystem` (main thread, after the
physics step), `AudioVoiceSelectSystem`, `AudioSubmitSystem` (one call into a new public
`AudioServer.Submit(ReadOnlySpan<VoiceUpdate>)`). `Submit` replaces the internal `IAudioVoiceOwner.UpdateVoice`
callback; the node facades use it too.

| Work | ECS phase | Needs |
| --- | --- | --- |
| `Submit` API, nodes moved onto it | before phase 0 (can ship in 1.3.x) | nothing |
| Granular synthesis | any time | nothing |
| Virtual voices | phase 4 (crowd systems) | Jobs v2 (phase 0), the hash grid (phase 2) |
| Occlusion, Steam Audio | phase 4, after virtual voices | ray queries (exist) |
| Modal impacts, scrape and roll | phase 5 (physics edge) | contact reports |
| Footsteps from locomotion | after phase 3 | locomotion as systems |

## The DAW package

The runtime (sources, resources, virtual voices, occlusion, Steam Audio) lives in `MainframeEngine`, because shipped
games play it. The DAW package (working name `MainframeEngine.Studio`) gets the authoring views, reusing its waveform,
curve and undo code: mode fitting from recordings, an impact auditioner (material, size, force), and a granular editor
(grain regions on the waveform, parameter curves). Both write plain `.mfres`, so games never need the package to play
them. The F12 overlay shows the runtime side: voice counts and occlusion rays drawn with `DebugLines`.

## Order of work

1. **AU0: Submit API.** Public batched voice updates; nodes move onto it. No behaviour change.
2. **AU1: Granular player.** `GranularSource`, `GranularSound`, wind and fire in the Demo. Built: [Granular sounds](../audio/granular.md).
3. **AU2: Virtual voices.** States, selection, hysteresis, fades, bigger pools, overlay counters.
4. **AU3: Occlusion.** Rays, `PhysicsMaterial` transmission, smoothing, overlay rays.
5. **AU3b: Steam Audio.** Spike on the M5, `phonon` natives, HRTF and the direct effect per real voice, then baked
   reflections and pathing (`mfe audio bake`).
6. **AU4: Modal impacts.** Contact reports, `ModalSource`, `ImpactSound`, material presets; then scrape and roll.
7. **AU5: Footsteps.** Locomotion plants into modal and granular sounds by surface.
8. **AU6: DAW package views.** Mode fitting, impact auditioner, granular editor. Built: [Sounds in Studio](../audio/daw.md#sounds).

Each step keeps the gates: 0 B per frame on the game and audio threads (`AudioAllocationTests` grows a case per source
and state change), seeded output hashes, and a benchmark in `baseline.json`. New benchmarks: 10,000 emitters'
audibility and selection (< 0.2 ms on the M5), 96 occlusion rays, one modal and one granular voice per 10 ms block, and
Steam Audio per-voice cost.

## Scenarios

- Given 10,000 looping emitters spread over the loaded cells and an SFX pool of 64, when a frame runs on the M5, then
  audibility and selection finish in ≤ 0.2 ms, allocate 0 B, and at most 64 voices mix. Benchmark:
  `AudioBenchmarks.VirtualVoices10k`.
- Given a looping emitter that lost its voice while the listener was far away, when the listener walks back into range,
  then it is heard again at the position it would have reached, with no step in the output above 0.005 per sample.
  Test: `VirtualVoiceResumesAtVirtualPosition`.
- Given an emitter behind a wall on the `AudioOccluder` layer, when the listener stands on the other side, then its gain
  falls by the wall's `TransmissionDb` and its cutoff reaches `TransmissionLowPassHz` within 150 ms. Test:
  `OcclusionAppliesMaterialTransmission`.
- Given an `ImpactSound` and a fixed seed, when two bodies collide with twice the impulse, then the rendered hit is
  louder and has more energy above 2 kHz, and the same seed and impulse give the same bytes. Test:
  `ModalImpactFollowsImpulse`.
- Given a `GranularSound` wind with its speed parameter swept from 0 to 1, when 10 s render, then the audio thread
  allocates 0 B and the output hash matches the recorded one for that seed. Test: `GranularSweepIsDeterministic`.
- Given a project with Steam Audio turned off, when the Demo's audio scenes render on the null device, then the output
  matches the 1.x panner's sample for sample. Test: `EnginePannerUnchangedWithoutSteamAudio`.

## Decisions

Decided by the owner on 2026-12-21:

- Virtual voices are the 2.0 voice model: every emitter is virtual, real voices are a budget.
- Occlusion by physics ray casts within a per-frame budget; portals only if a game needs them.
- Modal and granular synthesis in the core runtime, authoring views in the DAW package.
- MOTH drives procedural sound first (impacts and footsteps).
- Two ADRs: [0315](../../memory/decisions/0315-procedural-sound-in-the-runtime.md) (supersedes ADR 0304's runtime
  half) and [0314](../../memory/decisions/0314-steam-audio-acoustics.md) (Steam Audio as a dependency, in 2.0).

## Open questions

- Are Jitter2 ray queries safe from job threads? This decides whether occlusion can leave the main thread.
- Do the Demo's CC0 packs have enough clean single hits to fit material presets, or does a preset set need recording?
- Per-voice reverb sends: still needed beside Steam Audio's reflections (for authored zones), or not?
- The DAW package's final name.
