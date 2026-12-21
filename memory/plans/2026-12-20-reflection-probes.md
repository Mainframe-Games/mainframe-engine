# Plan: reflection probes that can be relit through the day (#308)

**Status:** done
**Docs:** [Reflection probes proposal](../../docs/proposals/reflection-probes.md),
[Reflection probes](../../docs/rendering/reflection-probes.md), [ADR 0307](../decisions/0307-reflection-probe-atlas-in-binding-2.md)
**Started:** 2026-12-20

## Goal

A `ReflectionProbe3D` captures the scene around it, and PBR surfaces, glass and water inside its box reflect that
capture instead of the sky where SSR misses; `Update()` and a `DayNightCycle` sun step re-capture it.

## Not in scope

The proposal's non-goals: several probes per pixel, rotated boxes, probe ambient, shadows in the capture, baking.

## Steps

- [x] 1. `MAX_REFLECTION_PROBES` in `limits.json`; `FrameData` probe rows in C# and `frame.slang`; binding 2 a cube
  array (`environment.slang`, `fog.slang`, `SkyRadiance`'s radiance view, `FrameContext`'s fallback view). Verified by:
  `just build`, `just shaders`; `just test-render-filter Sky` passes unchanged.
- [x] 2. `ReflectionProbe3D` (Lighting/Probes), `World3D` registration, `ReflectionProbePacking` (order by volume,
  rows, the box-projection mask). Verified by: unit tests `ReflectionProbeTests`.
- [x] 3. `ReflectionProbeAtlas` (Rendering/Sky) and `RenderServer.ReflectionProbes.cs`: the atlas, the sky copy, the
  one-face-per-frame capture, the prefilter, the binding. Verified by: a render test runs without validation warnings.
- [x] 4. `reflectionProbe()` in `environment.slang`, used by `lights.slang` and `water.slang`. Verified by:
  `just shaders-check`, `just canvas-shaders`.
- [x] 5. Render tests `ReflectionProbeTests` (a probe's reflection vs. the sky, a recapture after `Update()`, 0 B per
  frame); goldens recorded and inspected. Verified by: `just test-render-filter ReflectionProbe`.
- [x] 6. Docs (`docs/rendering/reflection-probes.md`, rendering-features binding table, AGENTS.md, README, landing), ADR,
  log. Verified by: `just docs-build`.
- [x] 7. Gates: `just build`, Release build, `just test`, `just format-check`, `just shaders-check`. Verified by: each
  exits 0.

## Done when

- The proposal's scenarios hold, each through a test named in the log.
- Every existing golden passes unchanged; the binding-budget test still counts 16 images and 12 samplers.
- The gates exit 0.
