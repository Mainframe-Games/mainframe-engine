---
summary: >-
  #261 (ADR 0300): LightProbeVolume.GroundHeight (terrain-following over any heightfield), relightable bakes (hits and
  the sun's visibility along the cycle's path) and an amortised relight on the job workers, so probe bounce follows a
  DayNightCycle. Forest-scale costs measured on the M5.
---

# 2026-12-15: Probe bounce that follows the day/night cycle

Branch `feature/probe-relighting`. Large work: the proposal (`docs/design/future/probe-relighting.md`, PR #267) moved
into [Lighting](../../docs/design/lighting.md#relighting-with-the-daynight-cycle).

## What changed

- Phase 1: `LightProbeVolume.GroundHeight`, sampled on the main thread per column and hashed; a warning for a
  terrain-following volume with no ground. `ProbeBaker.Bake` takes the ground array.
- Phase 2: `Relight`, `RelightRays`, `DayNightCycle` on the volume; `ProbeSunPath`; `ProbeRelightData` (hits, path
  keys, dilation masks, raw coefficients); `ProbeBakeScene.SunTransmittance(point, direction, ctx)`;
  `Fingerprint(excludeLighting)`; `DayNightCycle.StepTimeOfDay`.
- Phase 3: `ProbeRelighter` (sweep, double buffer, publish with blur, idle on convergence); `SkyInto` and
  `ShL2Rgb.ProjectInto` (allocation-free); `LightProbeData.WriteBounce`; `Texture3DGpu.UploadRegion`,
  `UploadQueue.UploadImageRegion`; the render server's region upload; `RelightProbesPerFrame`.
- The stale-bake doc and log fix (a stale bake keeps rendering; only a missing one renders without probes).

## Decisions

- ADR 0300. Open questions taken at their recommended answers (see the ADR's Decision).

## Dead ends

- Idle after `Bounces` quiet sweeps left a noon residue at 17:00 (11.8 % off a fresh bake): the relight also waits for
  a sweep that changes the bounce by ≤ 0.5 %, and the reference bake needs 8 bounces (the relight converges to all).
- Per-channel RMS against the fresh bake failed on a dim green term (noise amplified): compare luminance per direction.
- A frame-bounded settle loop with 0 workers never took the sky (jobs run only on `Complete`): with no workers the
  relighter takes the sky the same frame.
- `HostRunner`'s `goldenFile:` argument skips recording: a new golden needs the default name.

## Verified

- `just build`, Release `-warnaserror`, `just format-check`, `just shaders-check`, `just workflow-check`: pass.
- `just test`: 4024 passed (3 skipped). `just test-render` (moltenvk): 259/259, existing goldens unchanged.

## Not verified

- The real Forest (showcase, `forest-bench` p50/p99 with a running cycle): the showcase pins a released engine; the
  measurement used an engine-side Forest-shaped scene (`ProbeRelightForestMeasurement`).
- No lavapipe golden for `probes-relight` yet.

## State changes

- `milestones: add row "#261 Probe bounce follows the day/night cycle (game-pulled, Walkaway)" ✅` — `LightProbeVolume.Relight` and `GroundHeight`, ADR 0300, [Lighting → Relighting with the day/night cycle](../../docs/design/lighting.md#relighting-with-the-daynight-cycle)
