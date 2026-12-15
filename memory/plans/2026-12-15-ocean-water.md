# Plan: Open ocean (G8c.10, G8c.11)

**Status:** done (PR pending review)
**Docs:** [Water § Open ocean](../../docs/design/water.md#open-ocean), [proposal](../../docs/design/future/water.md#open-ocean) (owner decision 2026-12-15: a
12-wave Gerstner sum), [water](../../docs/design/water.md), [ADR 0149](../decisions/0149-terrain-trees-water-engine-features.md),
issue #258
**Started:** 2026-12-15

## Goal

A `WaterMaterial3D` sea plane holds up from 70 m to 2300 m (wave normals from the wind, hex-tiled ripples, macro
variation, Toksvig roughness, foam that keeps its coverage, surf bands), and `Ocean3D` displaces the same waves on a
camera-centred clipmap that answers `World3D.Water`. Every new export defaults off: existing water goldens do not move.

## Not in scope

- G8c.12 (whitecaps, shallow-water damping, FFT, per-view grids).
- Distance-stable foam for rivers and ponds (question 8: ocean-only now).

## Steps

- [x] Exports on `WaterMaterial3D`, packed into `Pbr.w` and the foliage block; `water.slang` helpers. Verified by:
      `WaterMaterial3DTests.OceanExportsRoundTrip`, `OceanPacking`.
- [x] `include/hex_tiling.slang` shared with `TerrainSplat.vk.frag`. Verified by: the terrain goldens unchanged.
- [x] `include/ocean_waves.slang`: 12 Gerstner waves, footprint filtering, Toksvig roughness; macro variation; foam
      coverage table and surf bands; `RibbonEdgeFoam`. Verified by: water goldens unchanged, the `ocean` render tests.
- [x] `OceanWaves` (CPU replica) and `SceneTree.ShaderTime` (also advanced by `HeadlessHost`). Verified by:
      `OceanWavesMatchSignificantHeight`, `LoopAtShaderClockWrap`, `FollowWind`, `TableMatchesShader`.
- [x] Vertex displacement and the `x₀` varying in `Water.vk.vert` (read by every water fragment shader). Verified by:
      `water-fall` golden unchanged, validation gate.
- [x] `Ocean3D`: clipmap rings, skirts, snapping, level skipping, queries. Verified by: `Ocean3DTests`, the `ocean`
      queries and cracks render tests, the allocation gate.
- [x] Docs: `water.md` (moved from the proposal with "Changes from the proposal"), `materials-and-meshes.md`, landing
      page, README, ADR 0298, log. Verified by: `just workflow-check`, `just docs-build`.

## Done when

- Every gate in `.agents/workflow.md` passes locally, the new goldens are inspected, and the PR is open with
  `Closes #258`.

## Open questions

- Questions 2–8 of the proposal: the recommended answers are taken and listed in the PR for the owner.
