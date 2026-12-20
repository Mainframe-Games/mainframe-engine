---
summary: >-
  #308: ReflectionProbe3D, a box-projected local reflection source glass, water and PBR surfaces reflect where SSR
  misses. Set 0 binding 2 became a cube array (cube 0 the sky, 1..N the probes, ADR 0307); captures are drawn one face a
  frame like a sub-viewport and prefiltered with the sky's GGX pass; Update() and a DayNightCycle sun step re-capture.
---

# 2026-12-20: reflection probes that can be relit through the day

Branch `claude/reflection-probe-relight-1dcdd2`. Large work: proposal `docs/design/future/reflection-probes.md` (owner
pre-approved, away), plan `memory/plans/2026-12-20-reflection-probes.md`, ADR 0307.

## What changed

- `ReflectionProbe3D` (`Lighting/Probes/`): `Extents`, `BoxProjection`, `BlendDistance`, `Intensity`, `UpdateMode`
  (`Once`, `SunStep`), `DayNightCycle`, `Update()`, `CaptureCount`. Registers with `World3D.ReflectionProbes`.
- `DayNightCycle.Find(from, path)`: the cycle lookup `LightProbeVolume` had, shared with the probes.
- Binding 2 (`radianceMap`) is a `SamplerCubeArray`; `SkyRadiance`'s radiance view and `FrameContext`'s fallback are
  one-cube arrays, so worlds without probes render the same pixels (33 IBL/water/sky/SSR/cloud render tests unchanged).
- `ReflectionProbeAtlas` (`Rendering/Sky/`): the cube array, the sky copy into cube 0, the capture target and cube, the
  prefilter; `RenderServer.ReflectionProbes.cs`: one atlas per world, one capture face a frame per world in the next free
  view. `ReflectionProbePacking` sorts boxes by volume into `FrameData` (848 → 1248 bytes, `MAX_REFLECTION_PROBES` 8).
- Shaders: `reflectionProbe()` in `environment.slang`, blended in `shadeLightsPbr` and `waterSkyReflection` before SSR.
  `.spv`, `shaders.lock` and the surface shaders' `.mfspvlock` refreshed.

## Scenarios → tests

- World without probes unchanged: the existing goldens (Pbr, Water, SkyAndPost, LightProbeRender, SsrOpaque, DayNight,
  SubViewportPost, Clouds) pass; `ImageBasedLightingTests.FragmentStageStaysWithinTheBindingBudget` passes unchanged.
- Mirror inside a probe reflects its surroundings, the right way round: `ReflectionProbeTests.AMirrorInsideAProbeReflectsItsSurroundings`
  (pixel checks + golden).
- `Update()` re-captures within six frames: `UpdateRecapturesTheProbe`.
- `SunStep` queues only on a step: unit `SunStepModeQueuesACaptureOnlyWhenTheSunSteps`.
- Outside every box / no probe: `WithoutAProbeTheMirrorReflectsTheSky`.
- Smaller box wins: unit `PackingPutsSmallerBoxesFirstAndMarksBoxProjection`.
- 0 B per frame while capturing, validation clean: `CapturingEveryFrameAllocatesNothing`.

## Decisions made without the owner

- The binding: binding 2 as a cube array instead of a new binding (the fragment stage is at 16/16; 11 is #301's).
- Per-pixel selection (smallest box) rather than per object: the issue asked for "one probe per object"; per pixel is
  simpler and blends at the box edge.
- No shadows in the capture (the cascades belong to the main camera); `BoxProjection` off by default (Godot).
- `UpdateMode.SunStep` added so "relit through the day" needs no game code, following ADR 0300's relight.

## Not done

- lavapipe goldens (`reflection-probe_frame0010`, `_frame0024`): recorded from CI in phase 2.
- A Demo scene for probes.
- Game repos with committed surface-shader SPIR-V must run `just canvas-shaders` after bumping the engine.

## State changes

- `state: add "Reflection probes: ReflectionProbe3D, box-projected, re-captured on Update() or a sun step; set 0 binding 2 is a cube array, sky then probes (ADR 0307)."`
