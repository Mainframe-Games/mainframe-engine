# ADR 0302 — Texture streaming phase 1: CPU texel-density mip requests and a Textures panel, before any residency

- **Date:** 2026-12-15
- **Status:** accepted
- **Docs:** docs/design/texture-streaming.md, docs/design/future/texture-streaming.md (phase 4),
  memory/plans/2026-12-15-texture-mip-requests.md, memory/plans/2026-12-15-texture-streaming.md
- **Amended:** 2026-12-16, phases 2 and 3 (below)

## Context

Walkaway (`solarpunk-colonysim#19`) asked for texture mip streaming under a memory budget (#264): fine terrain layers in
a first-person walk, cheap ones at strategy zoom. The proposal (PR #268) splits it into phases. Streaming needs a
container with stored levels read one at a time: KTX2, which #263 is building now. The owner told us to implement the
proposals with their recommended answers; phase 1 ships alone (open question 2).

## Decision

- **A CPU request signal, not GPU feedback**: per drawn surface, texel density (UV density from the mesh, the material's
  `UvScale`, the node's scale) against pixels per metre at the AABB distance, with 0.5 s of camera lookahead; requested
  level = `floor(log2(texels / pixels))`. Exact for terrain, whose density is analytic: layer tiling and band, only for
  layers painted on the visible chunk (per-chunk layer masks from the splat maps).
- **Worked out in `MeshRenderer.Prepare` after culling**, one call per node, into fields on `TextureGpu` and
  `TerrainSplatArrays` (the material's shared layer arrays, ADR 0296).
- **Only while the dev overlay's Textures panel is shown and expanded** (`RenderServer.TextureRequests`). Phase 2 turns it
  on with streaming.
- **The panel shows resident MiB against what phase 2's rule would keep** (from the requested level, never below the tail,
  the tail alone when not requested for 120 frames), the ten largest textures with full, resident and requested sizes, and
  each terrain layer's request.
- **Internal API only** until phase 2 has residency to report.
- **Lookahead 0.5 s and the 2 s (120-frame) window are constants** (open question 7, the recommendation).

## Ruled out

- A GPU feedback buffer: needs `fragmentStoresAndAtomics` (not enabled, optional), a texture id and atomic in every
  fragment shader, results `MaxFramesInFlight` late and frame-dependent, so tests could not pin them.
- Requests every frame from the start: CPU for no consumer in phase 1.
- A second walk over the sorted draw lists: the per-node loop already has each node's world bounds.
- Folding phase 1 into phase 2: Walkaway wants the numbers before residency code, and phase 2 waits for #263.

## Consequences

- The Textures panel tells a game what streaming would save, per texture and per terrain layer, with no change to what
  is resident and no cost while the panel is closed.
- Occluded surfaces still request (conservative); if that over-requests in phase 2, a feedback pass or the occlusion
  pyramid are the options the proposal lists.
- Phase 2 reuses the requests as they are; its residency planner reads `TextureGpu.RequestedLevel`/`RequestFrame`.

## Revisit when

- Phase 2 starts (after #263's KTX2 loader): requests on with `textureStreaming`, the stats struct made public (done,
  see the amendment).
- The CPU estimate is visibly wrong for a game's meshes (heavily non-uniform UV density inside one surface).

## Amendment 2026-12-16: phases 2 and 3

#263's KTX2 and block compression shipped (ADR 0301), so streaming followed with the proposal's recommended answers.

- **`rendering.textureStreaming` (off by default) and `rendering.textureBudgetMB` (1024, a fixed default, not half the
  heap)**, also on `RenderServer`; `TextureStreamingStats` is public. Requests run whenever streaming is on.
- **What streams:** KTX2 with stored mips from the texture's own file, the export's cooked file or the per-machine
  texture cache; the tail (256 px or less) loads with the scene. Everything else counts whole as unstreamed.
- **Swaps create a new image** (no sparse residency on MoltenVK): kept levels copied on the GPU, the new level read in
  pieces of block rows (4 MiB, 16 MiB a frame) on `Jobs` into a 64 MiB mapped staging ring, through positional reads of
  loose files or the encrypted pack. The `GpuImage` shell is reused; 0 B per frame.
- **`TextureResidencyPlanner`, pure and unit-tested:** one level per swap always (no initial-fill jump), resident levels
  kept while there is room, over budget least-recently-requested drops then a shared bias with 90 % hysteresis, in-flight
  and pending-free bytes counted, and stale entries making room for a waiting gain.
- **Terrain arrays stream whole** (one entry for the three arrays), from each layer's own chain or a cache encode at
  `LayerTextureSize`; heights from their own cache entry. `LayerTextureSize` goes to 8192 when streaming, whole packs stop
  at 4096. Phase 4 (per-layer residency) is skipped: on the M5 four 8K layers in first person ask for level 0 (1195 MiB)
  and the budget bias serves them at level 1 (299 MiB) inside the default 1024 MB; per-layer tiers would not help, since
  every layer is painted near the camera.
- **I/O on the job workers**, not a reader thread; the workers now start warm so sporadic jobs allocate nothing in gated
  frames.
- **Pops:** one level per swap, no fade (open question 5 stays for the human check).

Ruled out: sparse residency (unavailable on the reference machine); a dedicated reader thread (one pool, profiler lanes,
gated allocations); jumping straight to the request after a load (one level a frame is fast enough and keeps the pop
rule simple); a 64-handle file LRU (deferred until a game streams thousands of files).
