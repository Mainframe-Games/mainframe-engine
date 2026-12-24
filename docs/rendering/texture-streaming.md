# Texture streaming

**Status:** phases 1–3 shipped, [ADR 0302](../../memory/decisions/0302-texture-mip-requests.md): mip requests and
measurement (phase 1), `Texture2D` streaming from KTX2 under a budget (phase 2), terrain layer arrays streamed whole up to
8192² (phase 3). Phase 4 (per-layer terrain residency) is still the [proposal](../proposals/texture-streaming.md), and is not
needed by the M5 measurement below. Asked for by [#264](https://github.com/Mainframe-Games/mainframe-engine/issues/264)
(Walkaway).

## What it does

With `rendering.textureStreaming` off (the default), every texture is resident with its whole mip chain, and the dev
overlay's **Textures** panel measures what streaming would save. With it on:

- a KTX2 texture with stored mips (its own `.ktx2`, an export's cooked file or the per-machine texture cache, ADR 0301)
  loads its **tail** with the scene: every level of 256 px or less;
- the renderer works out, on the CPU, the finest level each texture needs on screen (the request signal below);
- finer levels are read on the job workers, from loose files or from the encrypted `Assets.mfpak`, and swapped in one
  level at a time, under `rendering.textureBudgetMB`;
- a block-compressed terrain splat material streams its three layer arrays whole, from per-layer KTX2, and may then use
  `LayerTextureSize` up to 8192.

```json
"rendering": { "textureStreaming": true, "textureBudgetMB": 1024 }
```

At run time `RenderServer.TextureStreaming` and `RenderServer.TextureBudgetMB` (at least 16) change the same things, for
a graphics settings menu. `RenderServer.TextureStreamingStats` is the last frame's `BudgetBytes`, `ResidentBytes`,
`StreamedBytes`, `UnstreamedBytes`, `InFlightBytes`, `PendingReads`, `BudgetBias`, `OverBudget` and `StreamedTextures`.
A `.mfmeta` `"streaming": false` keeps one texture whole (`Texture2D.ImportSettings.Streaming`).

Requests are worked out while streaming is on, or while the Textures panel is shown and expanded
(`RenderServer.TextureRequests`, internal). With both off they cost nothing.

## Request signal

`MeshRenderer.Prepare` makes the request of every node that passed culling, in every view it prepares (the main view and
3D sub-viewports), one call per node (`MeshRenderer.TextureRequests.cs`). The maths is in `TextureMipRequest`
(`Rendering/Streaming/`), pure and unit-tested. Shadow passes add nothing: they sample what is resident.
What the [GPU culls](gpu-scene.md#texture-streaming) makes its requests a few frames later, from the nearest instance of each mesh and materials.

For each surface whose material is a `StandardMaterial3D`, and each of its albedo, normal, emission and ORM textures:

- `d` = distance from the camera to the node's world AABB (a `MultiMeshInstance3D`'s whole bounds). With lookahead,
  `d' = max(near, d − speed × 0.5 s)`. `speed` is the main camera's smoothed speed (`CameraSpeedTracker`, time constant
  0.2 s; a jump faster than 150 m/s is a cut and resets it). Sub-viewports look ahead by nothing.
- `metresPerUv` = `sqrt(Σ triangle area / Σ UV0 area)` of the surface in model space (`TextureMipRequest.MetresPerUv`),
  computed when its `MeshGpu` uploads (`MeshGpu.MetresPerUv`, per surface). Skinned instances use the bind pose (their
  views share the source's). A surface without UVs or area has 0 and asks for the coarsest level.
- `t` = texels per metre = `size × uvScale / (metresPerUv × s)`. `size` is the texture's longer side, `uvScale` the larger
  component of the material's `UvScale`, `s` the node's largest axis scale.
- `p` = pixels per metre at `d'` = `LodSelection.PixelScale(projection, renderHeight) / d'` (half the render height ×
  `1 / tan(fovY / 2)`), the 3D render height after scaling; orthographic, the scale alone.
- requested level = `clamp(floor(log2(t / p) + 0.001), 0, levels − 1)`. The slack absorbs float error on exact powers of
  two (tan 45° is 0.99999994 in floats).

A texture's request for a frame is the finest over its uses (`TextureGpu.RequestedLevel`, `RequestFrame`). A texture
not drawn keeps its last request and frame.

### Terrain

The splat shader samples world XZ ÷ `TilingMeters`, not the chunk mesh's UVs, so a `TerrainSplatMaterial3D` asks per
layer: `t = LayerTextureSize / TilingMeters`, or ÷ (`TilingMeters × FarTilingScale`) when the chunk's lookahead distance
is past `FarDistance`. Triplanar uses the same density. Requests are kept per layer on the material's shared
`TerrainSplatArrays` (`LayerRequests`, `LayerRequestFrames`; ADR 0296's tiles drawing one material ask into the same
arrays, each chunk with its own terrain's mask); the arrays' request is the finest layer's.

A layer counts for a chunk only when `TerrainData.ChunkLayerMask(chunkX, chunkZ)` has it: the layers whose weight is
over 8/255 in some cell of the chunk. Masks are made on first use from the splat maps (CPU bytes) and made again after
any splat write touches the chunk (painting, `SetWeights`, `SetCells`, undo). Another mesh drawn with a splat material
asks for layer 0 without a terrain (what the shader shows) and for every layer under one.

## What streams

A texture streams when streaming is on, its `mipmaps` and `streaming` settings are on, it is larger than 256 px, a
`StandardMaterial3D`-family material binds it and its stream source is a one-layer KTX2 with the full chain and the
expected level sizes. The source is, in order: the texture's own `.ktx2`, the export's cooked file
(`Tools/MainframeEngine.Export/TextureCook.cs`), or the texture cache's entry for its compressed format (encoded on first
use if missing). Everything else (PNGs with compression off, code textures, viewports, spatial shader materials, UI)
loads whole as before and counts as **unstreamed** in the budget.

Terrain arrays stream when streaming is on and the splat material uses block compression (ADR 0301). Each layer's map
comes from:

- the texture's own chain (its KTX2, cooked file or cache entry) when it is a square of `LayerTextureSize` × 2^k: the
  first k levels are skipped;
- otherwise a cache entry encoded once at `LayerTextureSize` (variant `terrain{size}`), with the whole-pack resample rules;
- the albedo array's height alpha always comes from its own cache entry (variant `terrainheight{size}|…`), made from the
  layer's height (else albedo, else ORM) source;
- a missing texture is a 4×4 solid block repeated (the whole pack's default colours).

Sources are prepared on the thread pool (`TerrainLayerPacker.PrepareStreamedAsync`), like the whole pack. Without a
texture cache (an encoded layer must be written somewhere), or when a source fails, the material packs whole.
`LayerTextureSize` is clamped to 8192 and to the device's `maxImageDimension2D`; whole packs stop at 4096
(`TerrainLayerPacker.WholeSize`). Streamed arrays hold no managed pixels.

## Residency

`TextureResidencyPlanner` (`Rendering/Streaming/`) is the policy: pure CPU, unit-tested without a device. Each frame
`TextureStreamer` hands it every entry (a texture, or one splat material's three arrays as one entry whose level bytes
are summed) with its chain, resident level, request and whether a swap is in flight, plus the budget, the unstreamed
bytes and the bytes waiting in the deletion queue. It picks at most one one-level swap per entry:

1. The tail is always resident.
2. Within budget, entries move finer towards their request, and resident levels stay: a coarser request drops nothing
   while there is room.
3. Over budget, entries finer than they want drop, least recently requested first. An entry not requested for 120 frames
   (about 2 s) wants only its tail.
4. When the wanted levels still do not fit, `BudgetBias` rises one level a frame (every request one level coarser). It
   falls when the requests one level finer fit in 90 % of the budget.
5. A gain needs the budget to hold what is resident, unstreamed, in flight and waiting to be freed, plus the new image.
   Gains start largest level gap first, then most recent request, up to 16 MiB of new levels a frame.
6. A gain waiting for room makes it from entries finer than they want, least recently requested first, one level each
   (a stale level 0 under the budget would otherwise block every new request).

Every swap moves one level, including the first fill after a load. The lookahead (0.5 s along the camera's motion) is
the request signal's; the eviction delay (2 s) is the planner's 120 frames.

## Swapping an image

Vulkan sparse residency is not on MoltenVK, so a swap creates a new image:

- **Gain.** The streamer reserves the new level's bytes in its 64 MiB persistently mapped staging ring and schedules
  reads of whole block rows, at most 4 MiB each and 16 MiB a frame, as one `Jobs.Schedule` per frame
  (`ReadJob`, profiler marker "Texture streaming: read"). Each read goes through `ContentFileHandle.Read(offset, span)`:
  `RandomAccess` on a loose file, or a seek and in-place AES-CTR decrypt on a stored pack entry, 0 B either way. One
  handle per source stays open for the entry's life. The next frame's `PrepareFrame` lands the finished reads: the
  `UploadQueue` copies the kept levels from the old image (`vkCmdCopyImage`) and the new level from staging, at the next
  frame start with its usual barrier batches.
- **Drop.** A smaller image gets the kept levels by GPU copy, in the same frame.
- **Swap.** The texture's `GpuImage` shell is reused (`GpuImage.Replace`): the image, view and allocation change, the
  sampler (created once for the full chain) does not. `Generation` bumps, material sets rewrite as for any upload, and
  the old image goes to the deletion queue. Nothing managed is allocated.

Turning streaming off at run time fills every entry to level 0, one level a frame. A freed texture's reads are dropped
when they land.

## Textures panel

The dev overlay's `textures` section (`DevOverlayTextures`), **collapsed** by default, between GPU memory and Audio:

- texture count (streamable), resident MiB;
- streamable resident MiB against what streaming would keep of them, and the streamed total (everything else counts
  whole);
- the ten largest textures (a terrain's three layer arrays count as one), with full size, resident size and requested
  size;
- every terrain layer with its requested size;
- with streaming on: the budget and its bias ("over" when the bias cannot fit the requests), the bytes in flight and the
  reads under way (`TextureStreamingStats`). A streamed texture's resident size is its real resident level, and a
  streamed terrain's layers show the arrays' resident size.

"What streaming would keep" is phase 2's rule with this frame's requests: a streamable texture from its requested level,
at least its tail (levels of 256 px or less); a texture not requested in the last 120 frames (about 2 s), its tail
alone. Phase 1 calls a texture streamable when it is a file texture (not code-made, viewport or GPU-sourced) with a mip
chain, larger than 256 px, KTX2 or block-compressed (stored mips), and was drawn by a `StandardMaterial3D`; terrain
arrays when `LayerTextureSize` > 256. Bytes
are each image's allocation size, split per level by its share of the texels (format-agnostic, so block-compressed
images from #263 need no change).

It refreshes at the overlay's 4 Hz through reused rows (`TextureReport`, `MeshRenderer.CollectTextureReport`); names
are cached per texture (`TextureGpu.DisplayName`).

## Cost

- Streaming off and panel hidden or collapsed: nothing (no request walk, no refresh).
- Streaming on: 0 B per frame on the main thread and the job workers, swaps and evictions included
  (`TextureStreamingTests.StreamingFramesAllocateNothingWithAMovingCamera`). The planner sorts in place; the read job
  is one cached `IJobChunk`; reads and level copies go into reused arrays and the upload queue's own ops.
- Panel shown: 0 B per frame (`TextureRequestTests.RequestFramesAllocateNothingWithTheTexturesPanelOpen`, and the
  showcase's gate with every panel expanded). Report rows are allocated the first time a list grows; names once per
  texture.
- CPU: per visible node, one AABB distance and a `log2` per texture slot (four for a `StandardMaterial3D`, one per
  painted layer for a terrain chunk); a chunk's mask is rebuilt once after a splat write touches it (`64²` cells × up
  to 12 layers for a 64 m chunk at 1 m).

## Tests

- `TextureMipRequestTests` (unit): the proposal's numeric scenarios (`RequestedMipFollowsDistance`,
  `RequestedMipFollowsUvDensityScaleAndNodeScale`, `RequestsLookAheadAlongCameraMotion`,
  `TerrainLayerRequestUsesTilingAndBand`), UV density, bytes and tail.
- `TerrainChunkLayerMaskTests` (unit): `PaintingUpdatesTheChunkLayerMask`, faint weights, the third map.
- `TextureRequestTests` (render): the `texture-requests` scene checks quads at 2 m and 8 m, a texture shared with a
  20 m quad (`SharedTextureTakesTheFinestRequest`), a scaled quad and a `UvScale` 4 quad, a quad behind the camera
  (`CulledSurfacesRequestNothing`) and a painted terrain (`TerrainLayerAbsentFromVisibleChunksRequestsNothing`) against
  the formula at the driver's render height, plus the panel's report; validation-clean; 0 B per frame with the panel open.
- `TextureResidencyPlannerTests` (unit, phase 2's policy scenarios against the pure planner): the tail first, gains one
  level per swap up to the request, `LevelsStayWhileTheBudgetHasRoom`, `OverBudgetDropsLeastRecentlyRequestedFirst`,
  `OverBudgetRaisesTheBiasUniformly` and its hysteresis, `SwapsCountTheOldImageUntilFreed`, the upload cap, a budget
  lowered at run time, `StaleLevelsMakeRoomForAWaitingRequest`.
- `StreamedTerrainLayerTests` (unit): 8192 allowed and whole packs at 4096; sources from a layer's own chain (levels
  skipped), from one cached encode (a PNG normal, the heights) and solid blocks; no cache, no stream.
- `PackTests.StreamedLevelsReadAsRangesOfAnEncryptedPackEntry`, `TextureStreamingSettingsTests` (the `rendering` keys
  and the render server's checks), `JobSchedulerTests.AWorkersFirstJobAllocatesNothing` (unit).
- `TextureStreamingTests` (render, both golden sets):
  - `ResidentMipsFollowRequestsOneLevelPerSwapInsideTheBudget`: the `texture-streaming` scene, two 2048² RGBA8 KTX2
    walls whose levels are flat colours, a 32 MB budget. Every frame the scene checks that a new entry starts at its tail,
    that no entry moves more than one level a frame and that resident plus in-flight bytes stay inside the budget. Facing
    wall A, A reaches its request; after the turn, B reaches level 0 while A drops to make room (the golden is B's
    level-0 colour).
  - `StreamingFramesAllocateNothingWithAMovingCamera`: the `texture-streaming-walk` scene turns between the walls every
    2.5 s over a streamed splat terrain (1024² layers from PNGs, cache-encoded) with the Textures panel open, 48 MB:
    0 B over 300 gated frames of swaps and evictions, validation-clean; the terrain's arrays reach their request with no
    managed pixels.
- `texture-streaming-8k` (render host, not a gate): the M5 measurement below.

## Changes from the proposal

Phase 1:

- **Requests run only while the Textures panel looks** (`RenderServer.TextureRequests`), not every frame: phase 1 has no
  other consumer. Phase 2 turns them on with `textureStreaming`.
- **The walk is inside `MeshRenderer.Prepare`'s loop, after culling**, one call per node, instead of a second walk of
  the draw list: the node's world bounds are already there, and it covers every view `Prepare` runs for.
- **The API stays internal** (`TextureGpu.RequestedLevel`, `TerrainSplatArrays.LayerRequests`, `TextureReport`). The public
  `TextureStreamingStats` waits for phase 2, when it has residency to report.
- **Phase 1's "streamable"** drops the KTX2 condition (no KTX2 loader yet): the panel shows what streaming would save once
  the textures are KTX2.
- **Chunk layer masks are lazy**: per chunk, rebuilt on first use after a splat write marks it stale, instead of
  eagerly after each stroke.
- **Recency is 120 frames**, not 2 s, and a camera cut is a jump over 150 m/s (no camera-cut API reaches the mesh
  renderer).
- **Next-pass materials** request nothing (only `StandardMaterial3D` surfaces and splat terrains do).
- **A 0.001 slack** in the level's `log2`, so exact powers of two land on the level the scenarios expect.

Phases 2 and 3:

- **No initial fill.** Every swap moves one level, also right after a load; the proposal's jump during a `SceneLoad` was
  not needed (the tail is on screen from the first frame and a level lands every frame or two).
- **A gain's level is read in pieces** of whole block rows (at most 4 MiB, 16 MiB a frame), so one 8K level does not
  need its 64 MiB in one frame; a drop is a GPU copy that lands in the same frame. There is no separate
  `UploadImageLevel` op: the upload queue's stream op copies the kept levels and the staged pieces together.
- **Stream sources** are the texture's own KTX2, the export's cooked file or the texture cache, not only "KTX2 from
  #263's importer": a PNG with compression on streams from its cache entry.
- **One file handle per source**, open while the entry lives. The 64-handle LRU was not built (a scene with thousands of
  streamed textures would need it against the per-process file limit).
- **Staleness frees room.** A gain waiting for room makes it from entries finer than their (stale) request, least
  recently requested first; the proposal's rules 2 and 3 could leave a stale level 0 under the budget blocking every
  new request.
- **Non-standard materials ask for level 0** when they bind a streamed texture (they do not say which UVs they sample),
  so it fills in.
- **Turning streaming off** fills every entry in to level 0, one level a frame, instead of reloading.
- **Terrain heights** come from their own cache entry per layer (`terrainheight{size}`), not cooked into the export: the
  export cooks textures, not packed layers. A layer whose own chain fits is not re-encoded.
- **The macro bake** still reads the layer sources: it bakes once at load from the decoded images, and reading the
  cooked tail instead saves little.
- **No `Plan2000Textures` benchmark** in `baseline.json`: the planner's cost is covered by the allocation gate and the
  M5 frame times below.
- **Job workers start warm** (`JobScheduler.WorkerEntry`): a worker's first `Monitor.Wait`, thread statics and the
  `EqualityComparer` that `Array.IndexOf` creates were counted in whichever gated frame first gave it a job; jobs that
  run now and then, like streaming's reads, reach some workers long after the others.

## M5 measurement (phase 3)

`texture-streaming-8k` (render host, MacBook Pro M5, MoltenVK, 1920×1080 at scale 1, 2026-12-16): a 512 m terrain with
four 8192² layers (BC7 albedo and ORM, BC5 normal, BC4 heights; 4 m tiling), walked in first person at 1.4 m/s and 1.7 m
eye height, default 1024 MB budget, 1200 frames at a fixed 1/60 s.

| | |
|---|---|
| Arrays, full chain (4 layers × albedo, normal, ORM, height) | 1195 MiB |
| Requested level (finest layer) | 0: the camera is inside the near chunk's bounds |
| Resident | from level 1, 299 MiB; `BudgetBias` 1, `OverBudget` true |
| Tail to resident level 1 | 26 frames (4 swaps, about 300 MiB read at 16 MiB a frame) |
| Frame time after settling | median 8.5 ms, p95 9.0 ms (frames 60–1199) |
| First frame | 5.4 s: cold texture cache, the heights encoded from decoded BC7 |
| Validation messages | none |

Full 8K layers do not fit the default budget in first person: four of them want 1195 MiB at level 0 (six would want about
1.75 GiB), and the bias serves them at level 1, 4K-equivalent detail, at a quarter of that. Phase 4 (per-layer residency)
would not change this: every layer is painted near the camera, so every layer asks for level 0. A game that wants level 0
raises `textureBudgetMB`, as the measurement shows the swaps themselves cost nothing per frame. **Phase 4 is skipped.**

## Related

- [Proposal: phase 4](../proposals/texture-streaming.md), [Terrain](../worlds/terrain.md), [Dev overlay](../tools/dev-overlay.md),
  [Rendering features](rendering-features.md#binding-budget), [Materials & meshes](materials-and-meshes.md).
