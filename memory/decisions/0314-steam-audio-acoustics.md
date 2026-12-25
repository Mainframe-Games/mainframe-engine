# ADR 0314 — Steam Audio for ray-traced acoustics in 2.0

- **Date:** 2026-12-21
- **Status:** accepted (dependency approved by the owner; adoption gated on the phase spike); where it lives and how it ships is superseded by ADR 0422
- **Docs:** docs/proposals/audio-2.md (Ray-traced acoustics with Steam Audio)

## Context

The engine pans in stereo with its own `SpatialSmoother` (ADR 0031) and has reverb per bus only. Large 2.0 games want
reverb that follows each room, sound that travels around corners and through doors, sounds muffled by walls by
material, and HRTF for headphones. Building ray-traced acoustics in-house is a large project; Valve's Steam Audio is an
open-source C library that does all of it on Windows, Linux, macOS (Intel and Apple Silicon), Android and iOS, and
processes buffers it is given rather than owning the device. AGENTS.md asks that new dependencies be discussed; the
owner approved this one on 2026-12-21 and wants it in 2.0.

## Decision

- Add Steam Audio (`phonon`) as a native dependency, shipped in `MainframeEngine/runtimes/<rid>/native` through
  `natives.yml`, called with `LibraryImport`. Every call lives in `Src/Audio/SteamAudio/`.
- SoundFlow stays the mixer. Steam Audio effects (direct, binaural, reflections) run per real voice on the audio thread
  in place of `SpatialSmoother`'s panning; the engine panner stays as the fallback.
- Rays come from the engine's physics through Steam Audio's custom ray tracer callbacks, or Embree on a static copy of
  the level. Static reflections and pathing are baked by `mfe audio bake`; real-time simulation runs on Steam Audio's
  own thread.
- Virtual voices (docs/proposals/audio-2.md) budget which voices get which effects.

## Ruled out

- **In-house ray-traced acoustics first:** the owner prefers owning code, but this is a research-sized project; Steam
  Audio can be replaced behind `Src/Audio/SteamAudio/` later if it falls short.
- **Middleware (FMOD, Wwise):** they replace the mixer and the engine's audio model, and carry commercial licences.
- **SoundFlow's `SurroundPlayer`:** ADR 0031 measured it unusable for panning.

## Consequences

- A new native per platform, built in CI. The licence text is checked and recorded before the natives land.
- The spike on the M5 (32 voices with HRTF, 8 with reflections) sets the per-voice budgets.
- Projects can turn Steam Audio off; then the engine panner and bus reverb behave as in 1.x.

## Revisit when

- The spike shows audio-thread cost the budget cannot absorb on the M5, or a target platform lacks a build.
