# ADR 0422 — Steam Audio is a package of its own

- **Date:** 2026-12-25
- **Status:** accepted (packaging decided by the owner)
- **Docs:** docs/audio/steam-audio.md

## Context

ADR 0314 puts Steam Audio into the engine: its library in `MainframeEngine/runtimes`, its calls in `Src/Audio/SteamAudio/`. The spike it asks for ran on the M5 and in the cloud on 2026-12-25 with release 4.8.1. In each block of 10 ms:

| | M5 | Cloud |
|---|---|---|
| 32 voices, direct effect and HRTF (nearest, bilinear) | 0.10, 0.19 ms | 0.15, 0.23 ms |
| 8 voices with reflections (parametric, convolution, hybrid) | 0.18, 0.53, 0.73 ms | 0.28, 0.69, 1.02 ms |
| Working out the reflections of 8 sources (4,096 rays, 8 bounces), on one other thread | 28 to 35 ms | 25 to 36 ms with Embree, 73 to 83 without |

The time is affordable. The library is 25 MB on macOS, 40 on Linux and 53 on Windows, more than everything else the engine ships.

## Decision

- **`MainframeEngine.SteamAudio` is a NuGet package of its own**, of the engine's version. Games without it pay nothing.
- **The engine has a seam, `AudioSpatializer`,** that gets each positional voice after its volume and filters, and its direction. The engine does not know Steam Audio, and a game can write another one.
- **Only the HRTF is used of the direct path.** Distance and walls are the engine's already (ADR 0416), work without the package, and sound the same with it.
- **The spatializer is the player's choice at run time,** as nobody can tell headphones from loudspeakers.
- **The library is Valve's own build,** downloaded by a script with a pinned hash, instead of built by `natives.yml`: a build needs Intel's IPP and Embree and gives the same. It is not in Git LFS, where every checkout would pay for 120 MB.
- **Blocks of 128 samples** inside, whatever the device asks for: 2.7 ms late instead of 10.

## Ruled out

- **Inside the engine,** as ADR 0314 has it: every game would grow by 25 to 53 MB for each platform.

## Consequences

- Building the package needs the network once.
- The macOS library is only signed ad hoc. A notarized game signs it with its own identity, as it does the engine's.
- On macOS the nearest measured direction is always taken. Interpolated ones have no delay between the ears there in 4.8.1: CI's Mac heard a click at the same sample in both. Look again with a new release.
