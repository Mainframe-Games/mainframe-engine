# Granular sounds

A `GranularSound` makes a texture such as wind, fire, rain, a crowd or gravel underfoot while it plays: it cuts many short, overlapping pieces (grains) from a few recordings, each
at another place, time and pitch. Ten seconds of recorded wind become wind that never repeats, and parameters of the game (its speed, the size of the fire) move how it sounds.
It is the second half of the [2.0 audio plan's](../proposals/audio-2.md#granular-synthesis-textures) procedural sound ([ADR 0315](../../memory/decisions/0315-procedural-sound-in-the-runtime.md),
[ADR 0420](../../memory/decisions/0420-granular-sounds-are-streams.md)).

## Playing one

It is an `AudioStream`, so whatever plays a recording plays it, on the same buses and voices and with the same attenuation, panning and Doppler:

```csharp
var wind = ResourceHandle.Of(ResourceLoader.Load<AudioStream>("Assets/Audio/wind.mfres"));
var entity = world.Spawn(new AudioEmitter(wind) { Bus = "SFX" }, new GranularParams("speed", 0.2f));

world.Get<GranularParams>(entity).Set("speed", 0.9f);   // the wind rises, at the parameter's SeekSpeed
```

It goes on until it is stopped, unless it has a `Duration`: grains start for that long, and it ends with the last of them. That makes single sounds, such as a step on gravel, that differ each time:

```csharp
var step = audio.PlayOneShot(gravel, "SFX", position: foot);
audio.SetParameter(step, "weight", 0.8f);               // right after the play: there from the start
```

`Loop`, on the sound or the emitter, makes one with a `Duration` endless too. Seeking does nothing, since there is no place to go to.

## Making one

A sound has up to 8 layers, which play together, and up to 8 parameters. It is written in code or as a `.mfres`. The Demo's campfire (`CampfireSound`) has both a wind and a fire.

| `GranularLayer` | |
|---|---|
| `Clips` | The recordings; each grain takes any of them. They are held decoded in memory, also those a player would stream, so keep them to some 10 seconds |
| `RegionStart`, `RegionEnd` | The part of the recordings that grains are cut from, in seconds |
| `Density` | Grains a second. Where grains overlap, their power is held: more of them are denser and not louder |
| `TimingRandomness` | 0 starts them evenly, which can hum; 1 at any time, as crackles and drops come |
| `LengthMs`, `LengthRandomness` | How long grains are |
| `Fade` | How much of a grain fades in and out. 1 for smooth textures; 0.1 to 0.2 keeps the attack of a crackle |
| `Pitch`, `PitchSpread` | Semitones, and how many more or fewer each grain may have |
| `VolumeDb`, `VolumeSpreadDb` | Volume, and how much quieter each grain may be |
| `StereoSpread` | How far to the sides grains go. Only without a place: a 3D emitter puts them all where it is |
| `CutoffHz` | A 12 dB low-pass over the layer |
| `Curves` | What the parameters change |

- **Smooth textures** (wind, a roar, surf): grains of 300 to 1,000 ms, enough of them for 5 or more at a time (`Density` × seconds), `Fade` 1.
- **Events** (crackles, drops, gravel): 30 to 150 ms, `TimingRandomness` 1, a small `Fade`, a wide `VolumeSpreadDb`.
- One voice has at most 64 grains at a time. One that is due while there are as many is left out.

### Parameters

A `GranularParameter` has a name, a range, a default and a `SeekSpeed` in units a second (0 jumps). A `GranularCurve` on a layer says what a parameter does there, over points with straight or `Smooth` lines between them;
parameters and curves are [adaptive music's](adaptive-music.md) (`MusicParameterSet`, `ParameterCurve`).

| `Target` | Its values | Several curves |
|---|---|---|
| `Volume` | dB on top of the layer's; −80 is silence | add |
| `Density`, `Length` | factors of the layer's | multiply |
| `Pitch` | semitones on top of the layer's | add |
| `Cutoff` | Hz | the lowest is used |

Density, length and pitch are those of grains that start from then on; volume and cutoff glide over about 10 ms.

`GranularParams`, a component beside the emitter, has up to four values and sends those that changed. `AudioServer.SetParameter(handle, name, value)` is for `PlayOneShot`; it returns false for a voice that has ended or a name the sound does not have.

### Seeds

With `Seed` 0 each play draws another seed. Any other seed gives the same grains every time, to the byte on one platform, whatever the size of the device's blocks: parameters, curves and starts of grains are worked out every 64 frames counted from the start of the sound.

### Making and listening to one

[Studio](daw.md#sounds) shows the recording with the region of its grains, the curves, and knobs for all of the above, while it plays.

`mfe sfx render Wind.mfres -o /tmp/wind.wav --seconds 10 --set speed=0..1` renders it while `speed` goes from 0 to 1. `--set speed=0.4` holds it, and may be given for several parameters.

### Changing one that has played

The first play (or `Preload`) puts the sound together as a `GranularProgram`, which the audio thread reads without a lock. After a change, `Rebuild()` has the next play use it. What cannot be used is logged once and left out: a recording that does not load, a curve over an unknown parameter, an empty region.

## How it works

| Type | File | Notes |
|---|---|---|
| `GranularSound`, `GranularLayer`, `GranularCurve`, `GranularParameter` | [Audio/Synthesis/GranularSound.cs](../../MainframeEngine/Src/Audio/Synthesis/GranularSound.cs) | resources |
| `GranularProgram` | [Audio/Synthesis/GranularProgram.cs](../../MainframeEngine/Src/Audio/Synthesis/GranularProgram.cs) | the compiled sound, an `AudioSource` (internal) |
| `GranularSource` | [Audio/Graph/GranularSource.cs](../../MainframeEngine/Src/Audio/Graph/GranularSource.cs) | grains, curves and the layers' filters on the audio thread (internal) |
| `GranularParams` | [Audio/Emitters/GranularParams.cs](../../MainframeEngine/Src/Audio/Emitters/GranularParams.cs) | component |
| `AudioServer.SetParameter` | [Audio/AudioServer.Granular.cs](../../MainframeEngine/Src/Audio/AudioServer.Granular.cs) | one command per changed parameter and flush |

A voice gets its `GranularSource` (about 7 KB) with its first granular sound and keeps it, so later plays allocate nothing on either thread. The voice's pitch (`PitchScale`, Doppler) moves the pitch of all grains and not their timing.
Grains read their recording with linear interpolation, as voices do.

**Cost:** `AudioBenchmarks.MixBlock480FramesGranular`, one voice with about 24 grains and a filter, and `GranularSoundTests` for 0 B.

## Changes from the proposal

- The proposal's test compared a hash of the output with a recorded one. The maths libraries of the operating systems differ in the last bit, so `GranularSweepIsDeterministic` compares bytes only between two renders of a run, and the loudness of each half second with recorded values.
- `mfe sfx` has no granular recipes yet, and footsteps come with [AU5](https://github.com/Mainframe-Games/mainframe-engine/issues/406).

## Related docs

[Audio](audio.md) · [Adaptive music](adaptive-music.md) · [Audio 2.0](../proposals/audio-2.md) · [Demo](../tools/demo.md)
