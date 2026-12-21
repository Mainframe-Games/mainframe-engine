# ADR 0307 — Reflection probes share set 0 binding 2 with the sky's radiance

- **Date:** 2026-12-20
- **Status:** accepted
- **Docs:** docs/rendering/reflection-probes.md, docs/proposals/reflection-probes.md, docs/rendering/sky.md,
  docs/rendering/rendering-features.md (Binding budget), memory/plans/2026-12-20-reflection-probes.md; issue #308

## Context

#308 (from solarpunk-colonysim#35): where SSR misses, glass and water fall back to the sky's radiance, so at night a glass
dome among lit buildings reflects the night sky. The smallest hook asked for is a `ReflectionProbe3D` with `Extents`,
`BoxProjection` and `Update()`, one probe per object. The probes' captures need a texture the lit shaders sample, and
the mesh fragment stage already binds 16 of the 16 images MoltenVK and the Android baseline allow
(`ImageBasedLightingTests.FragmentStageStaysWithinTheBindingBudget`); set 0 binding 11 is claimed by clustered lights
(#301) and 12 is the cloud field.

## Decision

- **Binding 2 becomes a cube array**: cube 0 the sky's prefiltered radiance, cubes 1..N the world's probes, all of the
  sky's size and mips. A world without probes binds a one-cube array view of the sky's own radiance (or of the black
  fallback): no new image, no extra cost, the same pixels. A world with probes binds a `ReflectionProbeAtlas` whose
  cube 0 is copied from the sky after each bake. Unreal and Godot keep probes in a cube array too, next to the sky.
- **One probe per point**, the smallest box holding it, faded to the sky over `BlendDistance`; boxes axis-aligned. Up
  to `MaxReflectionProbes` (8) per world, their boxes in `FrameData`.
- **Captures at run time, one face a frame**, drawn as a sub-viewport draws its world (no post, shadows or probes) with
  a mirror-free camera, blitted into the cube with x flipped; prefiltered with the sky's own GGX pass. Re-captured on
  `Update()` and, with `UpdateMode.SunStep`, on a `DayNightCycle`'s sun step (as the light probes' relight, ADR 0300).

## Ruled out

- **A new set 0 binding**: every image slot of the mesh fragment stage is taken; freeing one (the irradiance cube as SH
  in the UBO) changes every lit golden and is its own change.
- **Per-object probe selection** (an instance field): it needs the instance stream and the mesh renderer's culling to
  know the probes; a per-pixel search over eight boxes is simpler and blends at the box edge.
- **Rendering the six faces in one frame**: six frame views out of eight would starve sub-viewports, and the cost of a
  capture spreads better over six frames (Unreal's real-time sky capture time-slices the same way).
- **A mirrored capture camera**: a reflection matrix flips triangle winding, and the scene pipelines' culling is fixed;
  the blit's flipped offsets undo the mirror instead.

## Consequences

- `radianceMap` is a `SamplerCubeArray`; shaders sample `float4(R, 0)` for the sky. Game surface shaders with committed
  SPIR-V must be rebuilt (`just canvas-shaders`) after the engine bump.
- `FrameData` grows from 848 to 1248 bytes.
- The atlas costs (1 + capacity) sky-sized cubes per world with probes (about 1 MB a cube at 128², 4 MB at 256²).
- No shadows and no probe-to-probe blending in this first version; both are additive later.
