# Steam Audio

`MainframeEngine.SteamAudio` places the sounds of a game in 3D for headphones with Valve's [Steam Audio](https://valvesoftware.github.io/steam-audio/): above, below, ahead and behind, not only left and right
and gives them the reverb of the place where the player is
([ADR 0314](../../memory/decisions/0314-steam-audio-acoustics.md), [ADR 0422](../../memory/decisions/0422-steam-audio-is-a-package.md)).

It is a NuGet package of its own, as its library adds 25 to 53 MB to a game for each platform:

```bash
dotnet add package MainframeEngine.SteamAudio   # the version of the engine
```

```csharp
audio.Spatializer = headphones ? new SteamAudioSpatializer() : null;
```

- **All positional 3D sounds** go through it: emitters, one-shots, impacts and footsteps. Volume, distance and [walls](audio.md#sounds-behind-walls) stay the engine's. Music, UI and 2D sounds are not changed.
- **It is for headphones.** On loudspeakers it sounds hollow, so make it a setting of the player. Make the spatializer once and keep it: taking it away and giving it back is free, and what plays fades over.
- **`Interpolate`** (on) goes between the directions that were measured, so that sounds that move past do so smoothly. Without it a voice costs about half.
  On macOS it does nothing: there Steam Audio 4.8.1 loses the delay between the ears when it interpolates, so the nearest direction is always taken. Its blocks fade over from one direction to the next, so nothing clicks.
- **Platforms:** Windows and Linux x64, macOS arm64 and x64. Elsewhere the constructor throws an `InvalidOperationException`; catch it and go on with panning.
- **Credits:** Steam Audio is under the Apache License 2.0. Its licence and those of what it contains are in the package's `licenses/`; ship them with the game.

## The reverb of a place

```csharp
audio.Acoustics = new SteamAudioAcoustics { Headphones = headphones };
world.Spawn(new LocalTransform(at), new Body3D(BodyMode.Static), new Collider3D(wall), SoundReflection.Brick);
```

A tunnel rings, a living room does not, and in a field there is hardly any. It is on loudspeakers what it is on headphones, so it does not depend on the spatializer. [The engine](audio.md#the-reverb-of-a-place) finds the surfaces.

| Setting | At first | |
|---|---|---|
| `Rays` | 1,024 | for each time it is worked out. More is steadier |
| `Bounces` | 128 | surfaces that a ray goes to. A small room that rings for long needs more |
| `MaxSeconds` | 2 | the longest reverb. The audio thread pays for it |
| `Headphones` | off | the reverb comes from around the head |
| `Volume` | 1 | as physics has it, which is tested against Sabine's and Eyring's formulas. Many games want less |

Rays go from the listener from surface to surface, and what comes back is a sound of up to `MaxSeconds`, in four channels that tell the direction. Every sound is convolved with it. In the cloud (x64), working it out takes 20 to 30 ms for a room on a thread of
its own, up to ten times a second while the listener moves, and the audio thread needs 0.15 ms for each 10 ms block, however many sounds play.

A sound in the next room has the reverb of the room where the listener is.

## How it works

Each voice has a binaural effect, which filters its sound as the head and ears would from that direction. Steam Audio takes blocks of one size and sound devices ask for any, so what is heard is 128 samples (2.7 ms) late.

| For each 10 ms block | Apple M5 | Cloud (x64) |
|---|---|---|
| 32 voices, `Interpolate` | (0.19 ms) | 0.23 ms |
| 32 voices, nearest direction | 0.10 ms | 0.15 ms |

These are of Steam Audio alone, in blocks of 480 samples and with its own distance and wall filters, which the engine does not use. Nothing allocates.

## In this repository

`build/fetch-steam-audio.sh` downloads Valve's release into `artifacts/steam-audio`, checked against its hash. The project builds without it, but `SteamAudioTests` skip and `just pack` runs it. To take a new release, change the
version and the hashes there, and `Phonon.Version`.

## What it does not do

Sounds that come through a doorway are [the engine's](audio.md#sounds-around-corners) and need no package. With a spatializer they come from the doorway in 3D.
