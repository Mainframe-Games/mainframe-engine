# Audio

## Purpose

Sound for games: components for entities (emitters without a place, in 2D and in 3D, and a listener) on top of an
engine-owned `AudioServer` that drives [SoundFlow](https://github.com/LSXPrime/SoundFlow) 1.4.2 (MIT; miniaudio
underneath). The server owns the output device, a bus mixer (Master → Music, SFX, UI, Voice by default), pooled
voices and the threads; it reads the components once a frame. Short sounds are decoded to memory, long
ones are streamed from disk by a dedicated thread. Positional sounds are attenuated with engine curves, panned in
the listener's frame and smoothed, so moving emitters never click or zipper. Decisions:
[SoundFlow backend](../../memory/decisions/0030-soundflow-audio-backend.md),
[engine panner instead of `SurroundPlayer`](../../memory/decisions/0031-positional-audio-engine-panner.md),
[OGG via NVorbis](../../memory/decisions/0032-ogg-via-nvorbis.md),
[threading and command queue](../../memory/decisions/0033-audio-threading-and-command-queue.md),
[null device](../../memory/decisions/0034-audio-null-device.md),
[bus layout resource](../../memory/decisions/0035-audio-bus-layout-resource.md).

## Key types

| Type | File | Notes |
|---|---|---|
| `AudioServer`, `AudioOptions`, `AudioDeviceMode`, `AudioVoiceHandle`, `AudioServerStats` | [Audio/AudioServer.cs](../../MainframeEngine/Src/Audio/AudioServer.cs) | `IFrameServer`; voice pools, stealing, listener, command batching |
| `AudioBus` | [Audio/AudioBus.cs](../../MainframeEngine/Src/Audio/AudioBus.cs) | live fader / player volume (`UserVolume`) / low-pass cutoff (`LowPassHz`) / mute / solo / meter |
| `AudioBusLayout`, `AudioBusInfo`, `AudioEffect` (+ `LowPass`, `HighPass`, `Reverb` (engine Freeverb), `Compressor`) | [Audio/AudioBusLayout.cs](../../MainframeEngine/Src/Audio/AudioBusLayout.cs) | `.mfres` resources |
| `AudioStream`, `AudioLoadMode` | [Audio/AudioStream.cs](../../MainframeEngine/Src/Audio/AudioStream.cs) | the sound resource; `.mfmeta` import settings; `PitchRandomness` |
| `AudioStreamGenerator`, `AudioStreamGeneratorPlayback` | [Audio/Synthesis/AudioStreamGenerator.cs](../../MainframeEngine/Src/Audio/Synthesis/AudioStreamGenerator.cs) | samples pushed while a stream plays |
| `GranularSound`, `GranularParams` | [Audio/Synthesis/GranularSound.cs](../../MainframeEngine/Src/Audio/Synthesis/GranularSound.cs) | textures of grains, their parameters; [Granular sounds](granular.md) |
| `ImpactSound`, `ImpactSounds`, `StepSounds`, `Footsteps` | [Audio/Synthesis/ImpactSound.cs](../../MainframeEngine/Src/Audio/Synthesis/ImpactSound.cs) | what is hit rings with the tones of its material, and steps; [Impact sounds](impacts.md) |
| `WavWriter`, `WavSampleFormat` | [Audio/Decoding/WavWriter.cs](../../MainframeEngine/Src/Audio/Decoding/WavWriter.cs) | 16-bit PCM / 32-bit float WAV export |
| `AudioEmitter`, `AudioEmitter2D`, `AudioEmitter3D`, `AudioListener`, `MusicPlayer` | [Audio/Emitters/](../../MainframeEngine/Src/Audio/Emitters/) | components |
| `AudioSpatializer`, `AudioSpatialVoice` | [Audio/AudioSpatializer.cs](../../MainframeEngine/Src/Audio/AudioSpatializer.cs) | places voices in 3D in place of panning; [Spatializers](#spatializers) |
| `AudioAcoustics`, `SoundReflection` | [Audio/AudioAcoustics.cs](../../MainframeEngine/Src/Audio/AudioAcoustics.cs) | the reverb of the place around the listener; [The reverb of a place](#the-reverb-of-a-place) |
| `AudioMath`, `AttenuationModel` | [Audio/AudioMath.cs](../../MainframeEngine/Src/Audio/AudioMath.cs) | dB, attenuation curves, listener projection, pan law, doppler |
| `AudioMixRoot`, `AudioGraph`, `AudioVoice`, `VoiceSource`, `SpatialSmoother`, `BusProcessor` | [Audio/Graph/](../../MainframeEngine/Src/Audio/Graph/) | audio-thread side (internal) |
| `SpscRing<T>`, `AudioStreamChannel`, `AudioStreamer` | [Audio/Threading/](../../MainframeEngine/Src/Audio/Threading/) | lock-free rings, streaming thread (internal) |
| `MusicGrid`, `MusicParameterSet`, `MusicCurve`, `MusicPlan`, `MusicDirector`, `MusicManifest` | [Audio/Music/](../../MainframeEngine/Src/Audio/Music/) | adaptive music logic shared by the editor and games (the beat grid, parameters, curves, rules, `.mfmusic`) |
| `AdaptiveMusic` (+ `AdaptiveMusicImporter`), `AdaptiveMusicInstance`, `MusicPosition` | [Audio/Music/](../../MainframeEngine/Src/Audio/Music/) | the adaptive-music runtime: the `.mfmusic` resource and its stems, one playing piece on the game thread; [Adaptive music](#adaptive-music) |
| `MusicVoice` | [Audio/Graph/MusicVoice.cs](../../MainframeEngine/Src/Audio/Graph/MusicVoice.cs) | audio-thread music player: lane groups, the music clock, scheduled actions, fades, tails, the layer filter (internal) |
| `Svf` | [Audio/Dsp/Svf.cs](../../MainframeEngine/Src/Audio/Dsp/Svf.cs) | state-variable filter shared by the editor's effects and the music layer filter |
| `AudioDecoder` (`WavDecoder`, `VorbisDecoder`, `MiniAudioFileDecoder`), `AudioClipData`, `AudioStreamSource` | [Audio/Decoding/](../../MainframeEngine/Src/Audio/Decoding/) | decoding (internal) |
| `AudioOutput` (`SoundFlowOutput`, `NullOutput`), `NullAudioEngine` | [Audio/Devices/AudioOutput.cs](../../MainframeEngine/Src/Audio/Devices/AudioOutput.cs) | devices (internal) |

## Architecture

```mermaid
flowchart TB
    subgraph Game["Game thread"]
        N["AudioEmitter / 2D / 3D<br/>AudioServer.PlayOneShot"] --> AS["AudioServer<br/>voice slots · stealing · listener · spatial math"]
        L["AudioListener (or the camera)"] --> AS
        AS -- "pending batch (AudioCommand structs)" --> F["Flush() once per frame"]
    end
    F -- "SPSC ring (lock-free)" --> R
    subgraph Audio["Audio thread (miniaudio callback, or the null device)"]
        R["AudioMixRoot: drain commands"] --> M["Bus Master (SoundFlow Mixer)"]
        M --> Music["Bus Music"] & SFX["Bus SFX"] & UI["Bus UI"] & Voice["Bus Voice"]
        SFX --> V["pooled voices: SoundPlayer(VoiceSource) → SpatialSmoother"]
        M -. "effects → BusProcessor (fader, meter)" .-> M
    end
    R -- "SPSC ring: VoiceFinished, VoiceFailed, GraphRetired" --> AS
    subgraph Stream["Streaming thread"]
        D["AudioStreamer: decode ahead (OGG/WAV/MP3/FLAC)"] -- "per-voice SPSC sample ring" --> V
    end
```

- **One server per process**, created by `Engine.OnLoad` when `EngineOptions.Audio.Enabled` (default) and
  registered in `SceneTree.Servers` as an `IFrameServer`, so `SceneTree.Tick` runs `AudioServer.Process` after
  transform sync. Without one (headless trees, tools) emitters stay as they are and nothing sounds.
- **Startup never throws.** `AudioServer.Create` tries the default playback device through SoundFlow; with no
  device, a missing native library or any init failure it logs a warning and runs on the **null device**, which
  pulls audio in real time on a background thread and discards it (positions advance, sounds end). The
  engine also guards the call, so audio can never fail a game's startup. `AudioDeviceMode.Null` forces the null
  device (render tests); `NullManual` renders only when `RenderNullDevice` is called (unit tests).
- **Mix format:** 32-bit float stereo at 48 kHz (configurable); miniaudio converts to the hardware. miniaudio follows
  OS default-device changes (headphones plugged in) on Core Audio and WASAPI by itself.

### Threading

| Thread | Runs | Talks to the others through |
|---|---|---|
| Game | systems, `AudioServer` (allocation, stealing, listener, spatial math) | appends `AudioCommand`s to a pending array; `Flush` publishes the frame's batch with one release store |
| Audio | `AudioMixRoot.GenerateAudio`: drain commands → mix the SoundFlow graph → report ends | command ring in, event ring out; reads clips (immutable) |
| Streaming | `AudioStreamer`: opens files, decodes ahead, loops by seeking, closes files | per-voice `AudioStreamChannel`: a seqlocked request + an SPSC float ring |

- **Lock-free and allocation-free on the audio path.** Commands and events are value types in `SpscRing<T>`
  (power-of-two array, cache-line-padded 64-bit head/tail, acquire/release, dequeued slots cleared). The audio thread
  only touches SoundFlow objects created up front on the game thread, and the game thread only creates (and, once
  retired, disposes) SoundFlow objects the audio thread is not using. Fader and voice gains go through the engine's
  own modifiers, so SoundFlow's locking setters (`Volume`, `AddModifier`) never run on the audio thread. (SoundFlow's device callback reads its solo slot under an
  uncontended monitor; the engine never solos through SoundFlow, so it never blocks.)
- **Batched:** a frame's commands appear to the audio thread together. Per-voice parameter updates are coalesced
  (one `SetVoiceParams` per voice per batch, latest wins) and only sent when they change. If the ring is full the
  rest of the batch waits for the next flush, in order; nothing is dropped.
- **Faults:** an exception inside the audio callback would unwind into miniaudio and kill the process, so the
  root catches it, outputs silence and keeps the exception for the game thread to log once
  (`AudioServerStats.Faulted`); applying a new layout resets it.
- **Recorder tap (optional):** with a gameplay recording running in live mode, the root copies each block it hands the
  device (after the fault guard, so silence after a fault too) into an `AudioCaptureTap`: lock-free, whole blocks only
  (a block that does not fit is dropped and counted in `OverflowSamples`, never split mid-frame).
- **Unity gain:** SoundFlow applies its constant-power pan law at the centre on every component (×√0.5 per
  channel); every mixer and player the engine creates is set to volume √2 so the chain is exactly unity (tested).

## Buses

`AudioBusLayout` is a resource: a list of `AudioBusInfo` (name, send, volume dB, mute, solo, voice-pool size,
music voices, effect chain). The default layout is Master (16 voices) → Music (4), SFX (64), UI (8), Voice (8).
`MusicVoices` is how many adaptive-music players the bus can run at once (`MusicPlayer`, created up front and
idle until used); −1, the default, means 2 on the bus named Music and 0 elsewhere. The server
loads `AudioOptions.BusLayoutPath` (default `Assets/Settings/AudioBusLayout.mfres`) and falls back to the default
on a missing or invalid file. `GetBusLayout()` snapshots the live state, `SaveBusLayout()` writes it through
`ResourceSaver` (regular `.mfres` with a `res_` UID), `ApplyBusLayout()` swaps a new graph in at runtime (all voices
stop; the old graph is disposed when the audio thread reports it retired). M10 can store the
same resource inline in `project.mfproj` instead of the file.

- Each bus is a SoundFlow `Mixer` nested in its send's mixer, with its effects (`AudioEffect` resources create the
  modifiers: SoundFlow's low-pass, high-pass and compressor; the engine's own allocation-free Freeverb
  `ReverbProcessor` for reverb, because SoundFlow's `AlgorithmicReverbModifier` reallocates its comb buffers on the
  audio thread as its modulation moves) and then a `BusProcessor`: the fader gain (ramped over ~10 ms) and a peak
  meter (`AudioBus.Peak`).
- **Live low-pass:** `AudioBus.LowPassHz` moves the cutoff of the bus's first `AudioEffectLowPass` at run time, one
  `SetBusLowPass` command per change, 0 B (for example muffling a bus as the player goes indoors). The cutoff steps
  once per audio block, unramped: sweep it, do not jump it. At `AudioEffectLowPass.OpenHz` (20 kHz) the filter passes
  everything, so a bus can carry one that stands open. `GetBusLayout()` keeps the authored `CutoffHz`, and applying a
  layout resets the live value.
- **Solo:** when any bus is soloed, only soloed buses, their sub-buses, and the buses they send through are
  heard; a bus that only passes a soloed sub-bus through has its *own* voices silenced (`DirectAudible`).
- `AudioBus.VolumeDb` / `UserVolume` / `Mute` / `Solo` setters mark the buses dirty; gains are recomputed and sent in
  the next `Process` (one `SetBusGain` command per bus, no allocation). A sound naming an unknown bus plays on Master.
- **Player volume:** `AudioBus.UserVolume` (a slider position, 0..1, default 1; clamped, NaN = 1) is a second gain stage
  on top of the designer's fader: `gain = DbToLinear(VolumeDb) · UserVolume²`. The squared curve is perceptual (50 % ≈
  −12 dB) and 0 is silent; stages multiply down the bus tree like the faders. `GetBusLayout()` does not include it, so
  the editor never saves a player's volume into the project, and `ApplyBusLayout()` resets it to 1. `UserSettings`
  sets it from `settings.json` (`audio.volume.{bus}`; muting through settings sets `Mute`), see
  [project and GameHost](../engine/project-and-gamehost.md#user-settings). Godot stores one linear volume per bus
  (`AudioServer.set_bus_volume_linear`); the separate stage is a deviation that keeps the designer's mix.

<a id="nodes"></a>

## Emitters

| Component | Place | Settings of its own |
|---|---|---|
| `AudioEmitter` | none | `From` |
| `AudioEmitter2D` | `LocalTransform2D` | `MaxDistance` (2000), `Attenuation` exponent (1), `PanningStrength` (1) |
| `AudioEmitter3D` | `LocalTransform` | `AttenuationModel` (Inverse), `UnitSize` (10), `MaxDistance` (0 = none), `RolloffFactor` (1), `LowPassAtMaxDistance` (0 = off), `PanningStrength` (1), `DopplerTracking` (off), `ThroughWalls` (off) |

All have `Stream`, `Bus` (Master), `VolumeDb`, `PitchScale` (resampling: pitch and speed together), `Playing`, `Loop` (or the
stream's), `Paused`, `PlaysWhilePaused`, `Priority` (0) and `VirtualMode` ([Virtual voices](#virtual-voices)).

<a id="emitters-as-entities"></a>

An entity of the tree's [ECS world](../engine/ecs.md#in-a-scene-tree) sounds with an `AudioEmitter3D` and a `LocalTransform`, or their `…2D` twins
([ADR 0338](../../memory/decisions/0338-audio-emitters-and-countdowns.md)):

```csharp
var crackle = ResourceHandle.Of(ResourceLoader.Load<AudioStream>("Assets/Audio/fire.mfres"));
world.Spawn(new LocalTransform(place), new AudioEmitter3D(crackle) { Bus = "SFX", Loop = true, UnitSize = 2f, MaxDistance = 40f });

world.Get<AudioEmitter3D>(bell).Play();            // from the start, also while it plays
world.Get<AudioEmitter3D>(bell).Playing = false;   // stops
```

- **An emitter plays one sound at a time.** For sounds that overlap there is `PlayOneShot`.
- **`Playing`** starts and stops the sound, and is true from the constructor on. The server clears it when the sound has ended, heard or not.
- **The `AudioServer`** goes through the emitters once a frame, so there is no system to add. Emitters that are silent cost a look at their row.
- The sound stops with its entity. A copy of one that plays starts its own. Emitters hold while the tree is paused, except those with
  `PlaysWhilePaused` (the sounds of a pause menu; `MusicPlayer` has it too).
- **A sound from nowhere**, such as wind, a voice-over or a menu's click, is an `AudioEmitter`. It needs no place and is heard equally on both sides:
  `world.Spawn(new AudioEmitter(wind) { Bus = "Ambience", Loop = true })`.

<a id="the-listener-as-an-entity"></a>

### The listener

An `AudioListener` beside a `LocalTransform` is where 3D sound is heard, such as the head of a character that a camera looks at from behind:

```csharp
world.Spawn(LocalTransform.Identity, default(GlobalTransform), new Parent(head), new AudioListener());
```

The enabled one with the highest `Priority` is used. Without one it is the camera, which also is an
entity in a [game of systems](../rendering/camera-and-environment-of-entities.md).

## Streams and resources

`AudioStream` (resource) holds `File` (project path or `aud_` UID), `LoadMode`, `Loop`, `LoopStart`, `LoopEnd`
(seconds; 0 = end) and `PitchRandomness` (0–1, per-play pitch variation, see [Voices](#voices)). `AudioStream.Load(path)` applies import settings from the file's `.mfmeta` sidecar
(`"importer": "audio", "settings": {"loadMode", "loop", "loopStart", "loopEnd"}`); `AudioStream.FromSamples` wraps
generated PCM (procedural audio, the QA melody, tests). `AudioImporter` makes sound files loadable through
`ResourceLoader` too (`.wav/.ogg/.mp3/.flac` → `AudioStream.Load`), so a resource's `AudioStream` property can reference
the file directly, as an imported asset (path + `aud_` UID) like a texture. Loading happens on first use or `Preload()`; a failure is
logged once and the stream stays silent (`LoadError`). Subclasses inside the engine produce their source through
the `private protected virtual CreateSource()` hook (the file branch is the base implementation) and drop it with
`Invalidate()`: `AudioStreamGenerator`, `GranularSound` and `ImpactSound`.

| Load mode | What happens | Used for |
|---|---|---|
| `Memory` | decoded once to float PCM (`AudioClipData`, cached weakly per file and shared by every voice) | short sounds |
| `Stream` | header probed at load; the streaming thread decodes while it plays, one decoder per voice | music, ambience |
| `Auto` (default) | `Memory` under 1 MB, else `Stream` | |

| Format | Decoder |
|---|---|
| WAV (PCM 8/16/24/32, float 32/64, `WAVE_FORMAT_EXTENSIBLE`) | engine `WavDecoder` (managed) |
| OGG Vorbis | NVorbis 0.10.5 (`VorbisDecoder`; sample-accurate seeking done by the engine, see the ADR) |
| MP3, FLAC | SoundFlow's miniaudio codecs (`MiniAudioFileDecoder`; header read by SoundFlow's managed metadata reader) |

Sources wider than stereo are downmixed (ITU coefficients, normalized against clipping); everything is resampled to
the mix rate per voice (linear interpolation, with pitch scale and doppler folded into the step, ramped over each
block).

**Streaming.** Each voice that ever streams gets an `AudioStreamChannel` (reused): the game thread writes a request
(source, start frame, loop points) under a sequence lock and bumps its generation; the streaming thread opens the
file, seeks, publishes the generation's start position, and keeps a 32 768-frame float ring topped up, rewinding
the decoder at the loop end so the voice reads one continuous stream. The voice only reads once the active
generation is its own (skipping leftovers of the previous sound). A voice that runs dry outputs silence and counts
an underrun; it ends when the producer has finished its generation and the ring is empty. The generation record
(active generation, its start and channels, and where the previous one closed) is published under a sequence lock,
and a consumer reads at most up to its own generation's end, never into the next sound's samples. A file that fails
to open or decode ends its voice as an error (`VoiceFailed`: counted in `StreamErrors`); any
exception on the streaming thread only affects that voice. Seeking a streamed voice sends `RestartStream`, which the
audio thread ignores once the voice has ended, so a seek racing the natural end cannot resurrect it. Released
voices close their file two frames later (after the stop fade).

## Voices

- Voices are created up front per bus (`AudioBusInfo.MaxVoices`), each a SoundFlow `SoundPlayer` permanently in its
  bus mixer, reading a retargetable `VoiceSource` (an `ISoundDataProvider` that reports a "live" length of 0, so
  SoundFlow never ends or disables it), followed by `SpatialSmoother`. Idle voices are disabled and cost nothing.
- **Allocation** (game thread): a free slot of the bus, preferring the one released longest ago. **Stealing** when all voices of the bus play: the lowest
  priority goes first, then what a pause holds, then the quietest, then the oldest. A voice with a higher priority than the new sound is never taken: a one-shot is
  dropped instead (`Stats.Rejected`). What gives way fades out over 20 ms beside the new sound: a bus has up to 8 slots more than voices for that.
- **Stop** fades out over ~3 ms (no click); a voice stopped before it rendered anything goes silent at once.
  Starting a sound snaps to its level (no fade-in blunting the attack). A sound started while its owner may not run
  (tree paused) starts paused in the same command.
- `AudioServer.PlayOneShot(stream, bus, volumeDb, pitchScale, position, priority, processMode)` plays without an
  entity; with a position it uses inverse attenuation (unit size 1) and full panning.
- **Pitch randomness:** every voice start (emitters and `PlayOneShot`) multiplies the voice's pitch by
  `1 + stream.PitchRandomness × (2u − 1)` for a uniform `u` in [0, 1) — Godot's randomizer pitch, so a recorded
  footstep or impact played often does not sound repeated. The variation is kept for the voice's life:
  each frame's pitch (`PitchScale` × doppler) is multiplied by it and clamped to 0.01–16. The random source is a
  server-owned xorshift32 on the game thread (no allocation); `AudioOptions.RandomSeed` (internal) fixes it for tests.

### Virtual voices

A world may hold thousands of emitters that play, on the few voices of their buses ([ADR 0415](../../memory/decisions/0415-emitters-play-without-a-voice.md)). Each frame
the ones that matter most have the voices: by `Priority`, then by how loud they come out of the mixer. The others play on unheard.

```csharp
world.Spawn(new LocalTransform(mill), new AudioEmitter3D(wheel) { Bus = "SFX", Loop = true, MaxDistance = 60f });                     // one of a thousand
world.Spawn(new LocalTransform(guard), new AudioEmitter3D(line) { Bus = "Voice", Priority = 5, VirtualMode = VirtualMode.Restart }); // nobody may miss it
```

| `VirtualMode` | While it has no voice |
|---|---|
| `Resume` | goes on by the clock and is heard again from where it would be, with a fade of 10 ms |
| `Restart` | waits, and is heard from its start |
| `Drop` | is not heard again, and ends when it would have ended |
| `Auto` (the default) | `Drop` for a sound under two seconds that does not loop, `Resume` for the others |

- `Playing` stays true all the time, and a sound ends at its time whether anyone hears it or not.
- An emitter gives its voice back when it is quieter than −76 dB, buses included, and gets one from −70 dB on. So `MaxDistance` is worth setting: without one, a sound
  that fades with `Inverse` is heard for kilometres.
- A sound that goes on has to be 3 dB louder than one with a voice to take it, and a voice stays with its sound for 0.1 s. A higher `Priority` takes it at once.
- What is far from getting a voice is looked at every fourth frame.
- A sound whose length is not known, such as a generator's, keeps its voice when it is quiet, and ends when another takes it.
- A `GranularSound` starts its grains anew each time.
- `AudioServer.Stats` has `VirtualVoices` and `Promotions`; the dev overlay shows both.

## Sounds and generators

The engine has no oscillators for game sounds (ADR 0304, which removed the ZzFX port of ADR 0143): games bring recorded sounds —
CC0 packs such as Kenney's, Freesound filtered to CC0, or the Sonniss GDC bundle in a game's own repo — and play them
as `AudioStream`s. `PitchRandomness` on the stream keeps a sound played often from repeating. A scene or resource
that still names the removed `ZzfxStream` loads: the resource table keeps it as a `MissingResource` with a warning, and
the member that referenced it is left empty, so the emitter is silent until it points at a recording.

- **`GranularSound : AudioStream`** — wind, fire and other textures, cut from recordings while they play and moved by the game's
  parameters: [Granular sounds](granular.md).
- **`ImpactSound : AudioStream`** — hits on wood, metal, glass and others, of any size and force: [Impact sounds](impacts.md).
- **`AudioStreamGenerator : AudioStream`** (Godot's) — samples pushed while it plays (procedural audio, the editor's
  song engine). `BufferSeconds` (0.5) and `MixRate` (44 100 Hz) are exports; frames are interleaved stereo. Each play
  creates its own `AudioStreamGeneratorPlayback` ring (the `Play` path swaps the stream's template source for a per-play
  `AudioGeneratorSource`); `AudioServer.GetGeneratorPlayback(handle)` returns it. The ring is lock-free SPSC (one
  producer thread at a time, the audio thread consumes; allocation only at play): `FramesAvailable`, `FramesQueued`,
  `PushFrames(ReadOnlySpan<float>)` (all or nothing), `PushFrame(l, r)`, `ClearBuffer()` (the consumer skips to the
  producer's position on its next block), `FramesConsumed`. The voice resamples `MixRate` → device rate with the same
  linear interpolation as streams (pitch applies). It never ends on its own; an empty ring after the first push plays
  silence and counts `Underruns` (also in `AudioServerStats`).
- **`AudioStream.DecodedSamples`** — the interleaved samples of a memory-loaded stream, for tools that mix sounds
  themselves (the editor's song engine). **`AssetDatabase.WriteMeta`** writes a `.mfmeta` (the song render's loop points).
- **`WavWriter`** — writes interleaved floats as 16-bit PCM (× 32768, saturating, the decoder's inverse) or 32-bit float.
- **Tests:** `ZzfxRemovalTests` upgrades a scene that names `ZzfxStream` and checks no engine, Demo or test file names ZzFX.

### Placeholder sounds (`mfe sfx`)

When a project needs a stand-in before it has recordings, `mfe sfx` (in `Tools/MainframeEngine.Cli`, a build-time tool,
not the runtime) renders one into a `.wav` the game commits and plays like any recording:

```bash
just mfe sfx list                                       # blip, coin, hit, jump, laser, explosion, power-up
just mfe sfx render coin -o Assets/Audio/placeholder/coin.wav --seed 7
just mfe sfx render --all -o Assets/Audio/placeholder/
```

`SfxRenderer` builds each `SfxRecipe` from SoundFlow's own components on the engine's device-less `NullAudioEngine`
(`InternalsVisibleTo` `mfe`): an `Oscillator` (sine, square, sawtooth, triangle) or a seeded noise `SoundComponent`
(SoundFlow's noise oscillator cannot be seeded), a low-pass `Filter` modifier whose cutoff sweeps over the sound, and an
`EnvelopeGenerator` ADSR. Pitch and cutoff move once per 64-sample block (exponential sweeps, an optional pitch jump).
Output is 44.1 kHz mono 16-bit through `WavWriter`; the same recipe and seed (default 1) give the same bytes, and the
seed also detunes by up to ±6 % so another seed is another take. Game code still never calls SoundFlow. Tests:
`MfeSfxTests`.

`mfe sfx render` also renders an [`ImpactSound`](impacts.md#from-a-recording) (`--impulse`, `--size`, `--edge`) or a [`GranularSound`](granular.md) (`--seconds`, `--set speed=0..1`) from its `.mfres` to a
`.wav`, with the sources that the game's voices use, so an agent can measure one and a person can listen to it without the game.
`mfe sfx fit` makes an `ImpactSound` from the recording of a hit.

## Spatialization

Every frame `AudioServer.Process` resolves the listener — the entity with an `AudioListener`, else the camera, else the origin (in 2D it is the middle of the view) — then, for each positional voice:

```
rel      = emitter.GlobalPosition − listener.Origin
x, z     = rel · normalize(listener.Basis.X), rel · normalize(listener.Basis.Z)   // listener space, looks down −Z
d        = |rel|                                                                  // full 3D distance
pan      = x / |(x, z)| · PanningStrength                                         // flattened: elevation does not pan
gain     = DbToLinear(VolumeDb) · attenuation(model, d, UnitSize, MaxDistance, RolloffFactor) · busDirectAudible
(L, R)   = (min(1, √2·cos a), min(1, √2·sin a)),  a = (pan + 1)·π/4               // centre = unity on both
cutoff   = lerp(20 kHz, LowPassAtMaxDistance, (d − U)/(M − U))                    // optional
pitch    = PitchScale · doppler(listener/emitter velocities)                       // optional
```

| `AttenuationModel` | Gain for `d > U` (1 within the unit size; 0 beyond a set max distance) |
|---|---|
| `Disabled` | 1 |
| `Inverse` | `U / (U + R·(d − U))` (−6 dB per doubling at R = 1) |
| `InverseSquare` | `Inverse²` |
| `Logarithmic` | `1 − ln(d/U) / ln(M/U)` |
| `Linear` | `1 − R·(d − U)/(M − U)` |
| `Exponential` | `(d/U)^−R` |

Range-based models use `M = 100·U` when no max distance is set. `AudioEmitter2D` follows Godot's
`_update_panning`: the listener is the centre of the root viewport's view
(`CanvasTransform⁻¹ · visible size / 2`), gain `(1 − d/MaxDistance)^Attenuation` (silent beyond it), pan = the screen
x offset over the visible width, clamped to ±1, × `PanningStrength` × `AudioServer.PanningStrength2D` (Godot's
`audio/general/2d_panning_strength`, 0.5) × 0.5 + 0.5, then **linear** gains left = 1 − pan, right = pan (0.5 each in
the centre, as in Godot; until 2026-10-06 it was equal-power around the camera position, 6 dB louder).

- The audio thread's **`SpatialSmoother`** (one per voice) ramps gain, both pan gains and the low-pass coefficient
  towards their targets with a ~10 ms one-pole per sample: no zipper noise, however fast emitters move (tested:
  a left→right jump changes the output by < 0.005 per sample). Positional voices are folded to mono before panning.
- **Doppler** (`DopplerTracking`, off by default): emitter and listener velocities from per-frame position deltas;
  `AudioServer.SpeedOfSound` (343) and `DopplerScale`; the factor is clamped to [0.5, 2] and applied as resampling,
  so it is a true pitch shift.
- **Why not SoundFlow's `SurroundPlayer`:** the design proposed it as the panner. Measured on 1.4.1 it hard-switches
  between the left and right speaker under VBAP (a centred source plays only on the left), its other panning modes
  allocate on the audio thread on every block, it does not interpolate panning, and its in-place channel mapping
  corrupts sources narrower than the output. The engine therefore pans in `SpatialSmoother` with the same
  listener-space projection; see the [ADR](../../memory/decisions/0031-positional-audio-engine-panner.md).

### Spatializers

`AudioServer.Spatializer` places the sounds in 3D in place of the panning. [Steam Audio](steam-audio.md) is one, for headphones, in a package of its own.

- It gets each voice as one channel, with volume, distance and walls done, and the direction from the listener. `PanningStrength` says how much of the direction counts, and within 30 cm of the head it counts less.
- Sounds without a place and 2D emitters are not changed.
- Set it or take it away at any time: what plays fades from one to the other in some milliseconds. The server disposes it when it ends.
- To write one, derive from `AudioSpatializer` and `AudioSpatialVoice`. The second one's `Process` runs on the audio thread, so it must not allocate or lock.

### The reverb of a place

`AudioServer.Acoustics` gives sounds in 3D the reverb of the place where the listener is, worked out from the surfaces around ([ADR 0423](../../memory/decisions/0423-the-reverb-of-a-place.md)). [Steam Audio](steam-audio.md#the-reverb-of-a-place) is one, in
a package of its own.

- **Surfaces** are the colliders of static `Body3D`s near the listener. A `SoundReflection` beside a body says how much of the low, middle and high tones it swallows; there are some to start with, such as `SoundReflection.Concrete` and `Carpet`.
  `AudioServer.AcousticsLayers` leaves layers out, such as invisible walls.
- **It follows the level.** Every quarter of a second the server looks at what is around. When a body came, went, moved or changed, or the listener is well away from where it was, it hands the triangles over anew. The rays run on a thread of their own.
- **What goes in** is each positional 3D sound with its volume, the volumes of its buses and what [walls](#sounds-behind-walls) leave of it. Distance takes only half as many dB from it as from the sound, so that far sounds are more of the room.
  The reverb joins the master bus before its effects. The effects of other buses do not count for it.
- **Turn it on or off at any time.** It fades in 50 ms. The server disposes it when it ends.
- `AudioServerStats.AcousticsTriangles` is how many triangles it has. Above 200,000 it takes no more and logs a warning.
- To write one, derive from `AudioAcoustics`. It is called from three threads; its remarks say which.

For a reverb that does not depend on the place, use the effect of a [bus](#buses).

### Sounds behind walls

A game says which physics layers keep sounds out; what is on them muffles every sound in 3D behind it ([ADR 0416](../../memory/decisions/0416-sounds-behind-walls.md)):

```json
"audio": { "occluderLayers": 4 }
```

```csharp
world.Spawn(new LocalTransform(at), new Body3D(BodyMode.Static) { Layer = CollisionLayers.Layer(3) }, new Collider3D(wall));       // -15 dB, 1,500 Hz
world.Spawn(new LocalTransform(at), new Body3D(BodyMode.Static) { Layer = CollisionLayers.Layer(3) }, new Collider3D(pane), new SoundTransmission(-6f, 4000f));
```

- The number is a mask, as `Body3D.Layer`: 4 is layer 3. `AudioServer.OccluderLayers` is the same at run time; 0, the default, turns it off. Leave characters and small things out.
- `SoundTransmission` on the body says how much comes through, in dB, and above which frequency it is muffled.
- A ray goes from the listener to the emitter. If it is blocked, two more go 0.5 m to either side, so that a sound beside a door is muffled in part. The body that the emitter is on, or
  attached to, is not in the way, nor is anything within 0.2 m of it.
- 32 emitters a frame are looked at in turn, each at most every 50 ms, and a change is eased over 150 ms. A new sound starts muffled. A `PlayOneShot` with a position stays as it started.
- A muffled sound counts as that much quieter for [its voice](#virtual-voices).
- `ThroughWalls` on an `AudioEmitter3D` leaves it alone, for a voice on the radio.
- `AudioServer.Stats.OcclusionRays` and the dev overlay show the rays of a frame.

### Sounds around corners

A sound in the next room comes through the open door, not through the wall: it is heard from the doorway, a bit quieter and duller for the way there ([ADR 0424](../../memory/decisions/0424-sound-goes-around-corners-in-the-engine.md)). It needs nothing but `occluderLayers`, and nothing is baked.

- **The louder way wins.** A sound behind a wall is heard through it, as above, or around it: the length of the way counts as distance, and each turn of 90° takes 8 dB and two octaves. Going around the corner of a house, a sound slides from the corner to its place.
- **Doors count.** The ways go around static and kinematic bodies of the occluder layers, and are worked out again up to four times a second when one moves. Dynamic bodies are not in the way.
- **It reaches** 32 m to each side of the listener and 6 m up and down, and ways of up to 48 m. A gap of half a metre or more lets sound through.
- A thread of its own works the ways out, in about 45 ms, while the listener moves and there are sounds behind walls. Asking for one sound costs some microseconds. The first sound behind a wall for half a minute may start muffled.
- `AudioServer.AroundCorners = false` turns it off.
- The Demo's Audio 3D scene has a wall to hear it with.

## Pause and process mode

An emitter holds while `SceneTree.Paused`, unless it `PlaysWhilePaused` (menu sounds), and while it is `Paused` itself.
Transitions send pause/resume commands (SoundFlow `Pause`/`Play` on the audio thread), so a voice resumes exactly where
it stopped. A one-shot (`AudioServer.PlayOneShot`) holds while the tree is paused, unless
`whilePaused` is true.

## Adaptive music

Games play music authored as a [Studio](studio.md) song with sections, layers, parameters and beat-quantized transitions
(FMOD-style), baked to stems ([Adaptive music](adaptive-music.md) has the whole design; ADR 0196).

- **Author and bake.** A song with an `adaptive` block bakes
  with [`mfe music bake`](studio-cli.md) to `Assets/Music/<Song>.mfmusic` and `<Song>.stems/*.ogg`: one stem per
  layer per section, tails, stingers. Section bodies stream; tails, stingers and transition segments are memory-loaded.
- **Play.** An entity with a `MusicPlayer` (`Music` = the `.mfmusic` by its `mus_` UID, `Bus` "Music", `Playing`,
  `StartSection`, `ScheduleAhead`) has an `AdaptiveMusicInstance`, which systems reach through the resource `MusicPlayers`
  ([Music as an entity](adaptive-music.md#music-as-an-entity)):

  ```csharp
  var music = players.Value.Of(theme)!;       // a ResMut<MusicPlayers> and the entity
  music.SetParameter("intensity", 0.8f);      // continuous parameters seek at their speed
  music.SetParameter("area", "Combat");        // a labeled parameter by its label: the rule moves on the next bar
  music.TriggerStinger("hit");                 // on its quantum, its pickup first
  music.GoToSection("boss", MusicQuantize.Bar);
  ```

  `CurrentSection`, `PendingTransition`, `PendingSeconds` and `GetPosition()` (section, bar, beat, seconds; for visual
  sync) say where the music is; `SectionStarted`, `Beat`, `Bar`, `Marker`, `TransitionScheduled` and `Finished` are
  `MusicEvent`s. The game thread decides (the shared `MusicDirector`), the audio thread's `MusicVoice` executes on the exact
  sample; see [Threading](adaptive-music.md#threading).
- **Voices.** Each `MusicPlayer` needs a music voice on its bus (`AudioBusInfo.MusicVoices`, 2 on Music by default; see
  [Buses](#buses)).
- **Tweak a running game.** The dev overlay's Music panel drives every playing instance (parameters, stingers, Next);
  the editor's Adaptive tab can target a game's player over the editor link (protocol 8), and a bake while the game
  runs reloads the music at its next pass ([Adaptive music, As built: A6](adaptive-music.md#as-built-a6)).
- **Demo:** the Music tab ([Demo](../tools/demo.md)) plays `Assets/Music/adaptive_theme.mfmusic` with an intensity slider, an
  area select and a stinger.

## Debugging and QA

- The dev overlay's Audio panel ([Developer overlay](../tools/dev-overlay.md)) shows the device, voice/steal/underrun counters and a
  fader, mute, solo and peak meter per bus (allocation-free; writes go through `AudioServer` commands). Its Music
  panel appears once adaptive music plays: section, bar.beat, the scheduled transition, layer gains, a control per
  parameter, Fire per stinger and Next (`AudioServer.MusicInstances` lists what plays).
- `AudioServer.Stats`: active/total/virtual voices, steals, promotions, rejected plays, stream underruns and errors, rendered frames and
  blocks, pending commands, fault flag.

## Performance

- Steady-state frames allocate nothing on the game thread or the audio thread, with positional, moving, streamed,
  paused/resumed and finishing voices (unit test `AudioAllocationTests`; the render-test `showcase` scene gate also
  plays a streamed and an orbiting doppler voice).
- Benchmarks ([baseline.json](../../Tests/MainframeEngine.Benchmarks/baseline.json), Apple M5): a 64-command batch
  enqueue + drain ≈ 0.25 µs; spatial math for 32 emitters ≈ 0.25 µs; `AudioServer` frame for 32 moving positional
  voices ≈ 2.2 µs; mixing a 10 ms block of 32 voices ≈ 59 µs (≈0.6 % of one core); one adaptive-music instance's
  frame ≈ 0.4 µs and a 10 ms block of 16 music lanes ≈ 42 µs. All 0 B.
- 10,000 emitters that all play around a listener who walks take 0.2 ms a frame in a cloud container (`AudioBenchmarks.VirtualVoices10k`).
- `AudioEmitterTests` holds the same for 500 emitters whose sounds start, move and end.
- Adaptive music has its own gate (`AdaptiveMusicAllocationTests`: transitions, stingers, misses, pause), and the
  `showcase` scene plays adaptive music too.

## Known issues

- Output is stereo: multichannel (5.1/7.1) panning is not implemented (miniaudio upmixes stereo for such devices).
- NVorbis seeking is not sample-accurate, so OGG seeks reopen the file and decode forward to the target: cheap for
  loops back to the start, but a loop point (or `Seek`) deep into a long OGG decodes up to it each time.
- Linear interpolation resampling: fine for game audio, audible aliasing on bright content pitched far up.
- `AudioEffect` parameters apply when a layout is applied; the only live one is the low-pass cutoff
  (`AudioBus.LowPassHz`).
- When more than 8 sounds of a bus give way to new ones within 40 ms, the fades of the first are cut short (which can click).
- If the audio or null-device thread fails to stop within 2 s at shutdown, its graph is left to the GC rather than
  disposed under it.
- SoundFlow 1.4.1 reports the miniaudio backend through an enum that is off by one; the engine names backends by
  native value.
- Editor integration: previews are in [Editor → Audio previews](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#audio-previews); range
  handles are still open.

## Related docs

[Scene tree](../engine/scene-graph-and-nodes.md) · [Scene serialization](../assets/scene-serialization.md) ·
[Engine lifecycle](../engine/engine-lifecycle.md) · [Testing](../tools/testing.md) · [Demo](../tools/demo.md) ·
[Game UI](../ui/game-ui.md) · [Editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md)
