---
summary: >-
  Issue #301: unshadowed omni and spot lights are binned on the CPU into a 16 × 9 × 24 froxel grid (set 0 binding 11),
  so 200+ small lamps all light the ground; the lights UBO keeps only the shadow casters. ADR 0306.
---

# 2026-12-20: clustered lights

Branch `feature/clustered-lights`. Issue #301 (from solarpunk-colonysim#28): with 200 omni lights of range 12 m, only
the 16 nearest the camera lit the ground.

## What changed

- `LightEnvironment`: the UBO prefix holds lit shadow casters only; ADR 0217's selection ranks them; unshadowed lights
  are clustered. `ShadedPointCount` partitions the list when no selection ran (tree-less code).
- `LightClusters` (new, `Src/Lighting/`): CPU binning with per-slice sphere bounds, counting sort, 0 B.
- `FrameContext`: binding 11 (storage buffer) in both set-0 layouts, a buffer per slot and view made on first use, a
  zero header otherwise; `WriteCamera` keeps the matrices, `WriteLights` bins. `PipelineBuilder.WriteStorageBuffer`.
- Shaders: `include/light_clusters.slang`; clustered loops in `lights.slang` (Blinn-Phong and PBR) and `water.slang`.
- Limits: `MAX_CLUSTERED_LIGHTS`, `CLUSTER_GRID_X/Y/Z`, `MAX_CLUSTER_ITEMS`.
- Tests: `LightClusterTests` (every visible point a light reaches finds it through the shader's lookup, culling,
  tightness, the UBO split, 0 B); render test `ClusteredLightsTests` (200 lamps + 4 spots, golden, allocation gate);
  `LightSelectionScene`'s self-check now checks the split; `ShadowPlannerTests` expects the casters to close up.

## How other engines do it

Doom 2016 (16 × 8 × 24, log slices), Persson's CPU build (Avalanche), Unreal's compute light grid (64 px × 32 slices, 32
lights per cell), Godot 4's rasterized cluster bitmasks. Details in `docs/design/lighting.md#how-other-engines-do-it`.

## Open

- No benchmark: the allocation-free build is covered by the unit test and the render test's gate; a timing benchmark
  would count only on the baseline machine.
- Clustered lights are not in the volumetric fog; binning is single-threaded; past the limits lights drop in list order.
- Other sessions in flight (#296 ocean, #297 clouds, #302 shadow cache, #305 world lines) may also add set-0 bindings:
  11 is taken here (shared notes).

## State changes

- `state: add "Unshadowed omni/spot lights are clustered (16×9×24 froxels, CPU-binned, set 0 binding 11); the UBO holds shadow casters (ADR 0306)."`
