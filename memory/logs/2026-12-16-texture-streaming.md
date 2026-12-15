---
summary: >-
  Texture streaming phases 2 and 3 (#264, ADR 0302 amended): KTX2 mips stream under rendering.textureBudgetMB with
  one-level swaps read on the job workers (loose files or the encrypted pack), a pure residency planner, and terrain
  layer arrays streamed whole up to 8192². Job workers now start warm so sporadic jobs allocate nothing.
---

# 2026-12-16: Texture streaming phases 2 and 3

Branch `claude/texture-streaming-2-3-ddff15` (cut from the block-compression branch, #280, merged to main before the
PR). Plan: `memory/plans/2026-12-15-texture-streaming.md`. Design page: `docs/design/texture-streaming.md`.

## What changed

- `Rendering/Streaming/TextureResidencyPlanner` (policy, pure) and `TextureStreamer` (registration, job reads into a
  64 MiB mapped staging ring, swaps through `UploadQueue` stream ops, `TextureStreamingStats`).
- `Core/Content/ContentFileHandle` + `ContentFiles.OpenHandle`: positional reads of loose files and pack entries.
- `GpuImage.Replace`, `GpuTexture.CreateFromLevels`, `UploadQueue` level copies; `TextureGpu.TryStream` in
  `MeshGpuResources`; `Texture2D.ImportSettings.Streaming` (`.mfmeta` `streaming`).
- `rendering.textureStreaming` / `textureBudgetMB` in `project.mfproj`, `RenderServer.TextureStreaming` /
  `TextureBudgetMB` / `TextureStreamingStats`.
- Terrain: `TerrainLayerPacker.Streaming.cs` (per-layer KTX2 sources), `MeshRenderer.TerrainSplat` builds streamed
  arrays (no managed pixels), `LayerTextureSize` up to 8192 (whole packs stop at 4096).
- Dev overlay Textures panel: budget, bias, in flight, reads; real resident levels for streamed terrain.
- `JobScheduler`: warm worker start, no `Array.IndexOf`.

## Learned

- A thread's first `Monitor.Wait` allocates 384 B on .NET 11, and the first `Array.IndexOf<T>` creates
  `EqualityComparer<T>.Default` (88 B). A job scheduled now and then (streaming's reads) reaches some workers for the
  first time inside the allocation gate's window, so both now happen at worker start.
- `vkCmdCopyImage` between images with different base levels must take each region's extent from the source's own
  level, not from level i of the full chain: the drop path hit a validation error until it did.
- Rules 2 and 3 of the proposal's planner could deadlock: a stale level 0 under the budget kept every new gain waiting.
  A waiting gain now evicts stale entries one level each, least recently requested first.
- A freed entry must wait for its frame's reads before its file handles close.
- A terrain tiled at 4 m with 1024² layers asks only for its tail from a 1.5 m-high camera looking at walls; the walk
  test tiles at 8 m so the arrays stream.

## Still open

- Phase 4 (per-layer terrain residency) skipped: on the M5 four 8K layers ask for level 0 (1195 MiB) and run at
  level 1 (299 MiB, bias 1) in the default budget; per-layer tiers would not help with every layer near the camera.
- The terrain's request uses the chunk's AABB distance, so a first-person camera inside the near chunk always asks for
  level 0. A per-texel distance would ask for less.
- The human checklist: Walkaway's walk with real 8K layers, pops at walking speed, a Windows run.
- A 64-handle file LRU if a game streams thousands of files.

## State changes

- None for `docs/milestones.md` (no row for #264). `current-state.md`: texture streaming phases 2–3 shipped (KTX2 mips
  under `rendering.textureBudgetMB`, terrain arrays up to 8192²; phase 4 skipped), ADR 0302 amended; gotcha: a job
  worker's first `Monitor.Wait` allocates, so workers warm up at start.
