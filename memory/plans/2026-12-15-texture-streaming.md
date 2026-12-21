# Plan: Texture mip streaming under a budget (texture streaming phases 2 and 3)

**Status:** done
**Docs:** [Texture streaming proposal](../../docs/proposals/texture-streaming.md) (phases 2–3),
[Texture streaming](../../docs/rendering/texture-streaming.md) (phase 1), [Texture compression](../../docs/assets/texture-compression.md),
[Terrain](../../docs/worlds/terrain.md), [Dev overlay](../../docs/tools/dev-overlay.md), issue #264, ADR 0302
**Started:** 2026-12-15

## Goal

With `rendering.textureStreaming` on, KTX2 `Texture2D`s (stored mips, more than 256 px, bound by a `StandardMaterial3D`)
load their tail with the scene and stream finer levels from loose files or the encrypted pack on `Jobs`, swapping in
a new image one level at a time under `rendering.textureBudgetMB`. Terrain splat arrays stream as whole arrays from
per-layer KTX2 files, and `LayerTextureSize` reaches 8192 while streaming.

## Not in scope

- Phase 4 (per-layer residency through size tiers), unless the M5 measurement misses the budget.
- Sparse residency, GPU feedback, softer pops (`SampleBias` fades), the macro bake from the cooked tail.
- Streaming PNG/JPEG sources with no KTX2 file (they stay whole and count as unstreamed).

## Steps

- [x] 1. Settings: `rendering.textureStreaming` (off) / `textureBudgetMB` (1024) in `project.mfproj`;
  `RenderServer.TextureStreaming`, `TextureBudgetMB`, `TextureStreamingStats`; requests on when streaming is on;
  `.mfmeta` `"streaming": false`. Verified by: `ProjectSettings` round-trip test.
- [x] 2. `TextureResidencyPlanner` (pure): tail floor, keep-while-room, LRU drops then a shared bias with 90 %
  hysteresis, one level per swap, in-flight and pending-free bytes, upload cap. Verified by: the phase 2 policy
  scenarios as unit tests.
- [x] 3. Plumbing: `ContentFiles.OpenHandle` (positional reads, loose files and packs, 0 B); `UploadQueue`
  `CopyImageLevels`, `UploadImageRegion` from a caller's buffer, `FinishImage`; `GpuImage.Replace` shells.
  Verified by: KTX2 level-range reads from an encrypted pack test; render tests stay green.
- [x] 4. `TextureStreamer` in the mesh renderer: tail at upload, staging ring (64 MiB, mapped), reads on `Jobs`
  (≤ 4 MiB chunks, 16 MiB a frame), swaps at the end of `PrepareFrame`, freed textures drop their reads.
  Verified by: `texture-streaming` render test (`ResidentMipsFollowTheRequestedLevel`, one level per swap, budget).
- [x] 5. Terrain (phase 3): per-layer KTX2 sources (own file with level skip, cooked file, texture cache entry, solid),
  four arrays streamed as one entry, no managed pixels; `LayerTextureSize` up to 8192 when streaming.
  Verified by: terrain streaming checks in the render host; `LayerTextureSizeAllows8192WhenStreaming`.
- [x] 6. Dev overlay: real resident level, "KTX2 with stored mips" in streamable, budget / in-flight / bias rows.
  Verified by: `DevOverlayPanelsTests`.
- [x] 7. Allocation gate scene `texture-streaming-walk` (moving camera, small budget: swaps and drops in gated
  frames). Verified by: 0 B on main thread and workers, no validation messages.
- [x] 8. M5 measurement: 8K terrain layers in first person against the budget. Numbers in the design page and PR.
- [x] 9. Docs: proposal phases 2–3 move into `docs/rendering/texture-streaming.md` with Changes from the proposal; ADR
  0302 amended; asset pipeline, terrain, dev overlay, project keys; landing page and README; log.
- [x] 10. Gates, then one push and the PR (depends on #280).

## Done when

- The planner tests, the `texture-streaming` render test (moltenvk and lavapipe goldens) and the streaming walk's
  allocation and validation gates pass.
- Every gate in `.agents/workflow.md` passes; the PR has the M5 numbers and the open-question answers.

## Open questions

Answered with the proposal's recommendations: streaming off by default, budget 1024 MB (not automatic); reads on
`Jobs`; one level per swap with no fade; 0.5 s lookahead and 2 s eviction delay as constants; no supercompression.
