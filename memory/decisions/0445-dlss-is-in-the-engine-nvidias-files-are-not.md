# ADR 0445 — DLSS is part of the engine, NVIDIA's files are not

- **Date:** 2026-12-26
- **Status:** accepted
- **Docs:** docs/rendering/post-processing.md#dlss
- **Changes:** ADR 0174, which left DLSS out as closed

## Context

The owner wants DLSS in 2.0, in the engine itself and not as another package. On their RTX 3070 Ti under Linux, DLSS called from C# took 1.6 to 1.9 ms a frame at 1440p with network K. NVIDIA's licence lets a game ship the library, but not a product that only passes the SDK on, and this repository is public and MIT.

## Decision

- **`Scaling3DMode.Dlss` in the engine package.** The code that calls NVIDIA's library is ours and lives there. NVIDIA's files never enter the repository or the package: a command fetches them on the developer's machine.
- **It takes TAA's place in the frame**, through `TemporalUpscaler`. Everything after it does not know which of the two ran.
- **TAAU wherever it cannot run**, decided once at the start and said in the log. `ActiveScaling3DMode` tells a settings menu.
- **`TemporalUpscaler` is internal.** With DLSS in the engine no game has to plug one in. It can become public when somebody wants another upscaler.
- **The frame is drawn the same for both:** the same jitter, motion vectors and mip bias. DLSS wants the motion in pixels and pointing back, which is a factor, not another pass.
- **DLSS 5 is listed as planned, not as available:** there is no public SDK to call, so there would be nothing to test. A class for it now would be a guess.

## Ruled out

- **A package of its own** (the first plan): two installs for one setting, and the engine would need public types for it.
- **NVIDIA's files in the package or the repository:** see the licence above.
- **An output image that compute can always write:** on some cards that usage turns off compression, and only DLSS needs it.
- **A setting that fails where there is no NVIDIA card:** a project file travels between machines.
