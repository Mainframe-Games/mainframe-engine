# Proposal: reflection probes that can be relit through the day

**Status:** built (2026-12-20, issue #308). Current state: [Reflection probes](../rendering/reflection-probes.md); decision:
[ADR 0307](../../memory/decisions/0307-reflection-probe-atlas-in-binding-2.md)
**Milestone:** none (a game's issue: Mainframe-Games/solarpunk-colonysim#35)

## Problem

Where screen-space reflections miss (off screen, behind the camera, grazing angles from a strategy camera), glass and
water fall back to the sky's prefiltered radiance (`SkyRadiance`, ADR 0150). At night a glass dome among lit buildings
reflects the night sky, not the city around it. There is no local reflection source between SSR and the sky.

## Goals

- `ReflectionProbe3D`: a node with `Extents`, `BoxProjection` and `Update()` that captures the scene around it into a
  cube, prefiltered like the sky, and that glass, water and every PBR surface inside its box reflect instead of the sky
  where SSR misses.
- Re-captured on demand: `Update()`, and when a `DayNightCycle`'s sun steps (`UpdateMode.SunStep`), so the reflections
  follow the day like the light probes' bounce does (ADR 0300).
- No change for a world without probes: the same images (goldens unchanged), the same fragment-stage binding counts.
- 0 B per frame, no validation warnings.

## Non-goals

- Several probes blended per pixel (Godot's clustered blend, Unreal's tiled one). One probe, blended over the sky at
  its box edge, is what the issue asks for to start.
- Rotated boxes. The box is world-aligned, like `LightProbeVolume`'s grid.
- Probe ambient (Godot's `ambient_mode`, Unreal's capture normalisation by the lightmap). Diffuse stays the sky's and
  the light probes'.
- Shadows in the capture (the main view's cascades are fitted to its camera). Lights light the capture unshadowed.
- Baking probes to disk. Captures are made at run time, like the sky's.

## How others do it

- **Unreal**: Box and Sphere Reflection Capture actors render the scene into cubes of `r.ReflectionCaptureResolution`
  (128 by default), prefiltered with GGX into mips, stored in one `TextureCubeArray`; a box capture parallax-corrects
  the reflection vector against its box. Captures are sorted by size (the smaller wins) and blended per pixel over the
  sky light. They are static unless recaptured; the sky light itself can recapture in real time, time-sliced over
  frames. With Lumen, captures are the fallback where Lumen reflections have no hit.
- **Godot 4** `ReflectionProbe`: `size`, `origin_offset`, `box_projection` (off by default), `intensity`,
  `blend_distance`, `update_mode` Once or Always. Probes live in a reflection atlas (a cube array of
  `reflection_atlas/reflection_count` cubes at `reflection_size`), filtered with the sky's GGX filter, blended per
  pixel in the clustered pass, the sky filling what the probes leave.

Both keep the probes in a cube array next to the sky, select by box, prefer the smaller box and parallax-correct box
probes. Both capture with the probes themselves left out of the capture's lighting.

## Design

**The node.** `ReflectionProbe3D : Node3D` in `Lighting/Probes/`: `Extents` (half size, m), `BoxProjection` (false,
Godot's default), `BlendDistance` (m, how far inside the box edge the probe fades to the sky), `Intensity`,
`UpdateMode` (`Once`: on entering the tree and on `Update()`; `SunStep`: also whenever the `DayNightCycle` named by
`DayNightCycle`, else the scene's first, steps its sun), `Update()` and `CaptureCount`. It registers with its
`World3D`.

**The binding.** Set 0 has no free image slot in the mesh fragment stage (16 of 16, `rendering-features.md#binding-budget`).
Binding 2, the sky's radiance cube, becomes a `SamplerCubeArray`: cube 0 is the sky, cubes 1..N the probes. A world
without probes binds a one-cube array view of the sky's own radiance (or of the black fallback), so nothing else
changes. A world with probes binds its `ReflectionProbeAtlas`: one cube-array image of the sky radiance's size and
mips, whose cube 0 is copied from the sky's radiance after each sky bake (a `vkCmdCopyImage` of six mips). The atlas
holds a power of two of probe cubes up to `MaxReflectionProbes` (8, `limits.json`) and grows by recreating itself.

**The data.** `FrameData` grows by one info row (x = probe count, y = the mask of box-projected probes) and three rows
per probe: box min and cube index, box max and blend distance, capture position and intensity. The render server
packs them once per frame per world, smaller boxes first.

**The shaders.** `environment.slang`'s `reflectionProbe(worldPos, R, roughness)` returns the first probe whose box
holds the point (box-projecting `R` when asked) and its weight (its distance inside the box over `BlendDistance`).
`lights.slang`'s PBR loop and `water.slang`'s sky reflection blend it over the sky reflection (after the light probes'
specular occlusion, which the capture already contains), before SSR.

**The capture.** One probe at a time, one face per frame, in `RenderOffscreen` after the sub-viewports, in the next
free frame view: the world drawn as a sub-viewport draws it (sky, meshes, visuals, water, labels; no post, no shadows,
no reflection probes) into a `SceneColorFormat` target of the atlas's size, with a mirror-free 90° camera, then blitted
into a capture cube with x flipped (cube faces are left-handed; blitting the flip keeps the scene pipelines' culling).
After the sixth face the capture cube gets its mip chain and the sky's GGX prefilter (`SkyPrefilter.vk.frag`) writes
the probe's cube in the atlas. The old capture is shown until then.

## Scenarios

- **Given** a world without reflection probes, **when** it renders, **then** the image is unchanged (every golden
  passes) and the mesh fragment stage still binds 16 images and 12 samplers.
- **Given** a mirror sphere inside a probe's box with a red wall on +X, **when** six frames have rendered, **then** the
  sphere's +X side reflects red where the sky alone would show the sky.
- **Given** a probe that captured a red wall, **when** the wall turns green and `Update()` is called, **then** within
  six frames the reflection is green, and `CaptureCount` went up by one.
- **Given** a probe with `UpdateMode.SunStep` and a `DayNightCycle`, **when** the sun steps, **then** the probe is queued
  for a new capture; **when** the sun does not step, **then** it is not.
- **Given** a point outside every probe's box, **when** it shades, **then** it reflects the sky as before.
- **Given** two overlapping probes, **when** a point is inside both, **then** the smaller box's probe is used.
- **Given** a capture in progress, **when** frames render, **then** the per-frame paths allocate nothing and there are
  no validation warnings.

## Tasks

1. `limits.json` `MAX_REFLECTION_PROBES`; `FrameData` rows (C# and `frame.slang`); binding 2 as a cube array
   (`environment.slang`, `fog.slang`, the radiance and fallback views); goldens unchanged.
2. `ReflectionProbe3D`, `World3D` registration, packing and ordering (unit tests).
3. `ReflectionProbeAtlas` (atlas image, sky copy, capture target and cube, prefilter) and the render server's capture
   and binding.
4. `reflectionProbe()` in the shaders, used by the PBR loop and water.
5. Render tests (a probe's reflection, a recapture), the Demo, docs, ADR.
