# Plan: clustered lights (#301)

**Status:** done
**Docs:** [Lighting → Clustered lights](../../docs/rendering/lighting.md#clustered-lights) (the proposal, pre-approved and
shipped, moved there), [ADR 0306](../decisions/0306-clustered-lights.md)
**Started:** 2026-12-20

## Steps

1. `limits.json`: `MAX_CLUSTERED_LIGHTS`, `CLUSTER_GRID_X/Y/Z`, `MAX_CLUSTER_ITEMS`. Check: `just build` regenerates
   `ShaderLimits.g.cs` and `limits.slang`.
2. `LightEnvironment`: unshadowed lit lights leave the UBO prefix (selection keys, `ShadedCount`). Check: unit tests
   for the split; ADR 0217's tests still pass.
3. `LightClusters`: CPU binning into a span. Check: unit tests (a light lands in the expected clusters, a light behind
   the camera in none, counting-sort offsets, 0 B on a second build).
4. `FrameContext`: binding 11 (storage buffer, both layouts, pool), per slot+view buffer, fallback header, built in
   `WriteLights` with the matrices `WriteCamera` stored. Check: render tests validation-clean.
5. `include/light_clusters.slang`, loops in `lights.slang` (both models) and `water.slang`. Check: `just shaders`.
6. Render test `ClusteredLightsTests` (200 lamps over a plane); `LightSelectionScene` self-check updated to the split.
   Check: `just test-render-filter Light`, golden recorded and inspected.
7. Docs (`lighting.md`, frame.slang comment, AGENTS.md), ADR, log. Check: gates.

## Done when

- 200 unshadowed lamps light the plane in the render test, validation clean, allocation gate clean.
- `just build`, `just test`, `just format-check`, `just shaders-check` pass; filtered render tests pass.
