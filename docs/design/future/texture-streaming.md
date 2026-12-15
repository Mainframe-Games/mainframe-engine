# Proposal: Texture mip streaming under a memory budget

**Status:** accepted; phase 1 shipped, moved to [Texture streaming](../texture-streaming.md) (ADR 0302). Phases 2–4
below are still future: they start after #263's KTX2 loader.
**Milestone:** none yet (the owner places it). Asked for by [#264](https://github.com/Mainframe-Games/mainframe-engine/issues/264)
(Walkaway, `Mainframe-Games/solarpunk-colonysim#19`). Needs [#263](https://github.com/Mainframe-Games/mainframe-engine/issues/263)
(KTX2 and block compression) first.

## Problem

Every texture is resident with its whole mip chain from the frame it is first drawn until it is freed. A game that
wants fine textures where the camera is and cheap ones elsewhere must pick one size for everything and pay for all of
it all the time.

Walkaway is the case. It has 8K Poly Haven sets for its six `TerrainSplatMaterial3D` layers and ships 2K. It plans a
first-person walk, where the camera gets close enough to the ground for fine layers to matter, while the same layers
cover the whole island at strategy zoom.

### What the code does today

- `Texture2D` file textures are PNG/JPEG/TGA/BMP (and SVG). `DecodePixels` decodes the whole image with StbImageSharp,
  and `TextureGpu.Update` uploads level 0. The other levels are GPU blits (`UploadQueue` records them), or a CPU chain
  for coverage-preserving alpha (`GpuTexture.Create2DFromMips`, ADR 0172). No file on disk holds a mip level.
- `TerrainLayerPacker.Pack` decodes every layer image on the main thread and resamples it to `LayerTextureSize`². It
  builds three RGBA8 `Texture2DArray`s (albedo with height in alpha, normal, ORM). `MeshRenderer.PrepareSplat` uploads
  them with GPU mips. Each `Texture2DArray` **keeps its level-0 pixels in managed memory** for as long as the material's
  GPU state lives. On Apple Silicon, CPU and GPU memory are one pool, so a terrain costs its arrays about 1.75 times.
- `GpuImage`/`GpuTexture` are immutable wrappers. A new upload means a new image, and `TextureGpu.Generation`/
  `Texture2DArrayGpu.Generation` make the material sets rewrite (`MaterialGpu`, `WriteSplatSet`). Streaming can use
  this path.
- `UploadQueue` (render thread only, 32 MiB staging ring) uploads level 0 of every layer, or a full RGBA8 one-layer chain.
  It has no level-range upload and no image-to-image copy. An upload over half the ring gets a temporary staging buffer,
  which is a managed `GpuBuffer` and a Vulkan allocation.
- Content is read through `ContentFiles`. In an export it comes from `Assets.mfpak`, where `.ktx2` is in the stored
  (not Brotli) list, 16 KB aligned. A stored entry's stream seeks and decrypts any range on its own (AES-CTR), with 0 B
  per read. Partial reads of a KTX2 file therefore already work in packs.
- `Jobs` (ADR 0293) has dedicated workers, and the allocation gates count what those workers allocate.
- The dev overlay's GPU memory panel shows allocator totals, but nothing per texture.

### What the issue gets wrong, or leaves out

1. **"Textures load their small mips first"** cannot happen with today's sources: a PNG or JPEG has only level 0, and
   decoding it is all or nothing (an 8K PNG decodes to 256 MiB). Streaming needs a container with stored levels that
   can be read one at a time. KTX2 is built for that: its levels are stored smallest first. So #263's KTX2 work is a
   **hard prerequisite**, more than "worth sequencing first". Block compression itself is optional for streaming (KTX2
   can hold RGBA8), but it makes a budget hold four times as much.
2. **8K layers cannot be built today:** `TerrainSplatMaterial3D.LayerTextureSize` is clamped to 4096
   (`Math.Clamp(value, 4, 4096)`, `Range = "64,4096,1"`). An 8K source is resampled to 4K. The issue's 8K row
   (6.4 GB) is the right arithmetic (18 images × 8192² × 4 B × 4/3), but no game can reach it yet.
3. **"`VK_EXT_sparse`"** does not exist. Sparse residency is core Vulkan 1.0, behind optional features
   (`sparseBinding`, `sparseResidencyImage2D`, `sparseResidencyAliased`). On the reference MacBook Pro M5, `vulkaninfo`
   (2026-12-15) reports all of them **false** for MoltenVK 1.4.1 and for KosmicKrisp (Vulkan SDK 1.4.341.1). Metal has
   sparse textures, but MoltenVK does not expose them. A sparse path would only run off the reference machine.
4. **Per-layer residency inside one array is not possible without sparse.** A `VkImage` has one mip count for all its
   layers. "A layer used only on distant cliffs stays at 1K" needs that layer in another image. The splat set has 2
   free image slots: the fragment stage is at 14 of 16 sampled images (`ImageBasedLightingTests`). Three more arrays
   do not fit. See [Terrain layers](#terrain-layers).
5. **A runtime virtual texture does not make first-person detail "cost only what is near"**, in the way the issue
   means. An RVT caches the *blended* result in pages. Rendering a near page still needs the source layers resident at
   the near mip. Tiling layers (4 m per repeat by default) are also used whole within a few metres. So tile-level
   streaming of the sources saves little, and residency per layer and per mip is the right grain. RVT saves shading
   cost, not source memory. The engine already has an RVT-lite: the terrain macro texture (ADR 0175).
6. Two small ones:
   - "Streams finer mips in and coarse-to-fine out": eviction drops the *finest* level first.
   - [Rendering features → Binding budget](../rendering-features.md#binding-budget) said the splat set "gives 16
     images and 15 samplers". The test asserts 14 and 12; phase 1 fixed the doc.

### How much detail the camera can see

At 75° vertical FOV, a 1898-px-tall view (the M5 window) shows about 1237 px per metre at 1 m. An 8K layer tiled every
4 m has 2048 texels per metre. The GPU then wants level 0 only within 1.2 m of the camera. Level 1 is wanted to 2.4 m,
and level 3 at 5 m. At eye height (1.7 m), the nearest visible ground asks for level 1 or 2.

In first person, then, the request set is mostly 4K and 2K equivalents, with full 8K only for layers tiled over
larger areas. At 16 m tiling, level 0 is wanted within 4.8 m. The streamer gives "full detail at the camera" by
construction, and the budget pays only for that. Estimates for six 8K layers × 3 maps:

| Resident from | RGBA8 | BC7/BC5 (#263) |
|---|---|---|
| level 0 (all) | 6.0 GiB | 1.5 GiB |
| level 1 | 1.5 GiB | 384 MiB |
| level 2 | 384 MiB | 96 MiB |

## Goals

1. **Mip streaming for `Texture2D`** from KTX2 sources. Each texture loads its tail (every level of 256 px or less) with
   the scene. The renderer works out the finest level each texture needs. Finer levels stream in off the render thread
   under `rendering.textureBudgetMB`, and levels drop finest first when the budget needs the room.
2. **A request signal on the CPU:** texel density from each surface's UV density, the material's UV scale, the node's
   scale and the distance to the camera. For terrain, density comes from each layer's tiling and band, and only for
   layers painted on visible chunks.
3. **Terrain layer arrays streamed per array**, from cooked per-layer KTX2. Each array's resident level follows the
   finest request among its layers. `LayerTextureSize` goes up to 8192.
4. **Pop limits.** After the initial fill, a texture gains or drops at most one level per swap. Requests look ahead
   along the camera's motion.
5. **`rendering.textureStreaming`** (on/off) and **`rendering.textureBudgetMB`** in `project.mfproj`, settable at run
   time on the `RenderServer`.
6. **A Textures panel in the dev overlay:** budget, resident, streamed and unstreamed MB, reads in flight, the budget
   bias, and the largest textures with their resident and requested sizes.
7. **0 B per frame** on the main thread and the job workers, swaps included. No validation messages.

## Non-goals

- **Sparse residency.** It is unavailable on the reference machine (see above). Reconsider with M11, where D3D12 has
  tiled resources.
- **A GPU feedback buffer** for phase 1 (see [Request signal](#request-signal)). It stays an option if occluded
  textures cost too much.
- **Runtime virtual texturing of the terrain.** It is a separate proposal, if shading cost (not memory) becomes the
  first-person limit. It would grow from the macro texture (ADR 0175).
- **Streaming PNG/JPEG sources.** They stay whole-resident and count as "unstreamed" in the budget. They become
  streamable when #263 caches them as KTX2.
- **Streaming `ShaderMaterial` (spatial) textures, UI, canvas, viewport and code-created textures.** A spatial shader
  does not say which UVs it samples with. The others are not mipmapped files.
- **Streaming meshes or audio.** Audio already streams.
- **Block compression and the KTX2 importer.** They belong to #263.
- **Terrains over 2048 m.** They belong to #265. Residency is keyed by the packed array, so a material shared by
  several terrains (#265's option 1) gathers requests from all of them with no extra work.

## Design

### From a game

```json
"rendering": { "textureStreaming": true, "textureBudgetMB": 1024 }
```

That is all a game sets. Textures stream when all of these hold:

- they are KTX2 with stored mips (from #263's importer or cache);
- their `mipmaps` setting is on;
- they are larger than 256 px;
- a `StandardMaterial3D`-family material or a `TerrainSplatMaterial3D` binds them.

Everything else loads as today. Missing keys take their defaults, so no migration is needed. At run time,
`RenderServer.TextureStreaming` and `RenderServer.TextureBudgetMB` change the same things, for a graphics settings menu.
`RenderServer.TextureStreamingStats` is a struct with:

- `BudgetBytes`, `ResidentBytes`, `StreamedBytes`, `UnstreamedBytes`, `InFlightBytes`;
- `PendingReads`;
- `BudgetBias` (levels);
- `OverBudget`.

A `.mfmeta` key `"streaming": false` keeps one texture whole: a texture the game reads at full detail from far away,
such as a sign the game zooms to.

### Request signal

**Recommendation: a CPU texel-density estimate in phase 1** (Unity's mipmap streaming approach), not a GPU feedback
buffer.

Each frame, `RenderServer.PrepareFrame` walks the main view's draw list after culling, plus any 3D sub-viewports.
Shadow passes are not walked: they sample what is resident. For every streamed texture slot of each drawn surface:

- `d` = distance from the camera to the node's world AABB, at least the near plane. With lookahead,
  `d' = max(near, d − speed × 0.5 s)`, where `speed` is the camera's smoothed speed.
- `ρ` = the surface's UV density: Σ world area / Σ UV0 area over its triangles, in model space. It is computed once
  when its GPU mesh is created and kept on `MeshGpu`. Skinned meshes use the bind pose. A `MultiMeshInstance3D` uses
  the node's AABB, not each instance.
- `t` = texels per metre = `size × uvScale / (sqrt(ρ) × s)`, where `s` is the node's largest world scale and
  `uvScale` is the material's `UvScale`.
- `p` = pixels per metre at `d'`. In perspective, `p = renderHeight / (2 d' tan(fovY / 2))`, using the 3D render
  height after `Scaling3DScale`. In orthographic, `p = renderHeight / size`.
- requested level = `clamp(floor(log2(t / p)), 0, levels − 1)`.

A texture's request for the frame is the minimum over its uses. A texture not drawn keeps its `LastRequestedFrame`.

**Terrain.** The chunk mesh's UVs are terrain-local (XZ ÷ `SizeMeters`), but the splat shader samples world XZ ÷
`TilingMeters`. So the splat material computes density from its layers, not the mesh: `t = LayerTextureSize /
TilingMeters`, or ÷ (`TilingMeters × FarTilingScale`) for a chunk whose nearest point is past `FarDistance`.

A layer counts for a chunk only when the chunk's **layer mask** has it. The mask holds layers with a weight over 8/255
anywhere in the chunk. It is computed from `TerrainData`'s splat maps (CPU bytes) when the terrain is built and after
each paint stroke. Triplanar uses the same density.

Per-layer requests are kept for the overlay. Phase 3 binds the minimum per array.

**Why not GPU feedback first:**

- It needs `fragmentStoresAndAtomics`, which the device does not enable today and which is optional in Vulkan 1.0.
- Every fragment shader, including ADR 0237's generated surface-shader passes, needs a texture id and an atomic per
  sample.
- Readback is `MaxFramesInFlight` frames late.
- Its results depend on the frame, so tests cannot pin them.

The CPU estimate is exact for terrain, whose UVs are analytic, and conservative for meshes: an occluded mesh still
requests. If that over-request costs too much, two later options are a feedback pass or the occlusion pyramid from
[GPU-driven rendering](gpu-driven-rendering.md).

### Residency, budget and eviction

`TextureResidencyPlanner` is pure CPU and unit-tested with no device, like `FreeListBlock`. Each frame it gets, per
streamed texture:

- the level count and bytes per level;
- the resident top level;
- the request and its last frame;
- whether a swap is in flight.

It also gets the budget, the unstreamed bytes and the bytes of old images still waiting in the deletion queue. It
returns at most `N` swaps for the frame. Its rules:

1. **Tail always resident.** Every level of 256 px or less (about 85 KiB for a BC7 chain) loads with the scene and is
   never dropped.
2. **Within budget, follow requests finer and keep what is resident.** Resident levels act as a cache: a coarser
   request does not drop anything while there is room.
3. **Over budget, drop first** from textures whose resident top is finer than their request, least recently requested
   first. Then drop from textures not requested for `EvictAfter` (2 s).
4. **Still over budget,** raise `BudgetBias` by one level. Every request is then one level coarser. The bias falls by
   one when the bias-free requests would fit in 90% of the budget (hysteresis).
5. **Pop limit.** A swap moves a texture by one level. The only exception is the initial fill, while a `SceneLoad` is
   active, which may jump straight to the request.
6. **Memory in flight counts.** A swap needs `budget − (resident + unstreamed + in flight) ≥ new image bytes`. The old
   image counts until the deletion queue frees it, `MaxFramesInFlight` frames later.
7. **Upload cap.** At most 16 MiB of reads and level copies are started per frame (about 1 GB/s at 60 fps). Requests
   are served finest-gain-per-byte first: the largest drop in level for the nearest textures.

### Swapping an image

Sparse residency is unavailable, so a texture with a new resident range gets a **new image**. It is the same shape as
an upload today, but allocation-free:

1. **Read (job).** The streamer reserves a range in its own persistently mapped `StreamingStaging` buffer (64 MiB,
   host-visible). It schedules one `Jobs.Schedule` per frame, one chunk per pending read of at most 4 MiB. The body is
   cached in a field. Each chunk reads its KTX2 level range straight into the mapped memory through a new internal
   positional read, `ContentFileHandle.Read(offset, span)`:
   - in a pack, `RandomAccess` on the pack handle with in-place AES-CTR, 0 B;
   - for a loose file, a `SafeFileHandle` kept in a 64-entry LRU, so file-descriptor limits hold.

   Handles are opened when the texture registers, on the loader thread.
2. **Complete (main thread, next frame's `PrepareFrame`).** The streamer completes the handle (normally finished long
   before) and creates the image with the new level range. It enqueues two new `UploadQueue` ops:
   - `CopyImageLevels`: the old image's retained levels into the new one, with `vkCmdCopyImage`;
   - `UploadImageLevel`: from a caller-owned buffer range into one level of every layer, with no staging copy.

   The upload queue records both at the next frame start, with its usual barrier batches.
3. **Swap.** `TextureGpu` (or `Texture2DArrayGpu`) points at the new image and bumps `Generation`. Material sets
   rewrite as today, and the old image goes to the deletion queue.
4. **No managed allocation.** Swaps do not create `GpuImage`/`GpuTexture` objects. A streamed texture holds its image,
   view and allocation in a reused internal shell (`GpuImage.Replace`, internal, for streamer-owned images only). The
   sampler is created once with `MaxLod` = the full chain, so it never changes. The view covers the resident range, so
   sampling clamps to what is there.

Images get smaller as well as larger: a drop creates the smaller image and copies the kept levels into it.

The frame order does not change:

- `PrepareFrame` gathers requests, plans, completes last frame's reads and starts swaps, then schedules this frame's
  reads.
- `BeginFrame` records the copies.

### Terrain layers

**Recommendation:** phase 3 streams the three arrays **as whole arrays**, and per-layer residency comes only if
Walkaway's measurement on the M5 misses the budget. A runtime virtual texture is not first.

- **Cooked layers.** With streaming, the packed layers come from per-layer KTX2 files instead of runtime packing:
  albedo with height in alpha (BC7 sRGB), normal (BC5) and ORM (BC7). They are cooked at the material's
  `LayerTextureSize` with stored mips. The cook is `TerrainLayerPacker`'s resample and height rules, written where #263
  writes its compressed cache. If #263 does not cover packed terrain layers, phase 3 adds that cook. The arrays then
  hold **no** managed pixels.
- **Residency per array.** All layers of an array share its resident top level: the finest request among the layers on
  visible chunks. A swap's `UploadImageLevel` reads that level from every layer's file. The planner treats the array as
  one texture whose level bytes are summed over its layers.
- **`LayerTextureSize`** may be 8192 when streaming is on. Without streaming it stays clamped to 4096, and it is always
  clamped to the device's `maxImageDimension2D`.
- **Macro bake** (ADR 0175) reads each layer's 32² level from the cooked tail instead of decoding the sources.
- **Why whole arrays are probably enough:** in first person at 4 m tiling, the finest request is level 1 or 2 (see
  [How much detail](#how-much-detail-the-camera-can-see)). Six 8K layers at level 2 are about 96 MiB in BC. At strategy
  zoom, requests are level 6 or coarser.
- **If they are not (phase 4, the owner's call):** a layer needs another image to have another resident size. Two size
  tiers × three maps is three more arrays (17 of 16 images). Two options:
  1. Re-pack the terrain into two maps per tier, (albedo, height) and (normal.xy, roughness, AO) as BC7, with metallic
     per layer instead of per texel. That is 2 tiers × 2 arrays + weights = 15 images.
  2. Wait for M11's bindless path.
- **RVT** would cache the blend around the camera and cut the up-to-4-layers × 9 hex fetches × 3 maps of the near band.
  It still needs the near source levels resident, so it is not a memory feature. It is a separate proposal built on the
  macro texture.

### Dev overlay

There is a new built-in panel, `textures` ("Textures"), collapsed by default:

- a budget bar (resident of budget MB);
- streamed, unstreamed and in-flight MB;
- pending reads and the budget bias;
- the ten largest textures with name, full size, resident size (for example "2048 of 8192") and requested size.
  Terrain arrays show per-layer requests.

It refreshes at 4 Hz through reused rows (`BindList`), with cached names, and its numbers come from the
`TextureStreamingStats` snapshot. With streaming off it still lists resident textures and what streaming would request,
which is phase 1's measurement.

## Scenarios

Phase 1 (request signal and measurement):

- Given a 1 m quad with a 1024² texture across its UVs, seen square-on by a 90° camera with a 1024-px-tall render,
  when the quad is 2 m away, then the texture's requested level is 2. At 8 m it is 4, and within 0.5 m it is 0.
  Test: `RequestedMipFollowsDistance`.
- Given the same quad with `UvScale` (4, 4), when it is 8 m away, then the request is level 6, because more texels
  share each pixel. A node scaled ×4 with `UvScale` 1 asks for level 2. Test:
  `RequestedMipFollowsUvDensityScaleAndNodeScale`.
- Given one texture on two meshes at 2 m and 20 m, when the frame is prepared, then its request is the finer of the
  two. Test: `SharedTextureTakesTheFinestRequest`.
- Given a textured mesh outside the frustum, when the frame is prepared, then it adds no request and its texture's
  `LastRequestedFrame` does not move. Test: `CulledSurfacesRequestNothing`.
- Given a camera moving at 10 m/s toward a quad 8 m away, when the frame is prepared, then the request is the level for
  3 m (0.5 s lookahead). Test: `RequestsLookAheadAlongCameraMotion`.
- Given a splat material with 8192² layers and layer 0 tiled at 4 m, and a 75° camera with a 1898-px-tall render,
  when the camera is 1.7 m above a chunk painted with layer 0, then layer 0's request is level 1. Past `FarDistance` it uses `TilingMeters × FarTilingScale`.
  Test: `TerrainLayerRequestUsesTilingAndBand`.
- Given a layer painted only on chunks outside the view, when the frame is prepared, then that layer requests nothing.
  Test: `TerrainLayerAbsentFromVisibleChunksRequestsNothing`.
- Given a paint stroke that adds layer 3 to a visible chunk, when the stroke ends, then the chunk's layer mask has
  layer 3 and the next frame requests it. Test: `PaintingUpdatesTheChunkLayerMask`.

Phase 2 (`Texture2D` streaming):

- Given `textureStreaming` on and a 4096² KTX2 texture with stored mips, when its scene finishes loading, then only
  its tail (256² and smaller) is resident before the first draw. Test: `StreamedTextureLoadsItsTailFirst`.
- Given that texture requested at level 1 with room in the budget, when frames pass, then its resident top level
  reaches 1, one level per swap, and never goes finer than 1. Test: `ResidentMipsFollowTheRequestedLevel` (render
  test; the issue's acceptance test).
- Given a texture resident at level 1 whose request becomes level 4, when the budget has room, then it stays at level 1.
  Test: `LevelsStayWhileTheBudgetHasRoom`.
- Given two textures over budget, one requested this frame and one last requested 3 s ago, when the frame is planned,
  then the older one drops first, one level per swap, until the total fits. Test:
  `OverBudgetDropsLeastRecentlyRequestedFirst`.
- Given requests whose total exceeds the budget with every texture in view, when the frame is planned, then
  `BudgetBias` rises until they fit, every request coarsens by the bias, and `OverBudget` is true. Test:
  `OverBudgetRaisesTheBiasUniformly`.
- Given a swap of a 64 MiB level, when the next frame is planned, then the old image still counts against the budget
  until the deletion queue frees it. Test: `SwapsCountTheOldImageUntilFreed`.
- Given a texture requested at level 0 while three levels are missing, after the scene load, when frames pass, then
  each swap adds one level. Test: `ResidentLevelGainsOneLevelPerSwap`.
- Given `textureStreaming` off, when a KTX2 texture loads, then its whole chain is resident, as today. Test:
  `StreamingOffLoadsFullChains`.
- Given `textureStreaming` on and a PNG texture, when it loads, then it is resident whole and counted in
  `UnstreamedBytes`. Test: `NonKtxTexturesStayResident`.
- Given a streamed texture inside an encrypted `Assets.mfpak`, when a level is read, then the bytes match the loose
  file's and the worker allocates 0 B. Test: `StreamedLevelReadsFromAnEncryptedPack`.
- Given a streamed texture with reads in flight, when it is freed, then its reads are dropped when they complete, its
  staging range is released and nothing is uploaded. Test: `FreedTextureDropsItsReads`.
- Given `RenderServer.TextureBudgetMB` lowered at run time, when the next frames are planned, then residency shrinks to
  the new budget. Test: `BudgetChangeAtRunTimeShrinksResidency`.

Phase 3 (terrain arrays):

- Given a splat material with six cooked 8192² BC7/BC5 layers, streaming on and a 512 MB budget, when the camera stands 1.7 m
  above a chunk of layer 0, then the three arrays are resident from level 1, and resident bytes stay within 512 MB.
  Test: `TerrainArraysFollowTheFinestLayerRequest`.
- Given those arrays at level 1, when the camera moves to 300 m and another streamed texture needs the room, then the
  arrays drop first: no layer requests finer than level 6. Test: `TerrainArraysYieldToTheBudget`.
- Given streaming on, when `LayerTextureSize` is set to 8192, then it is kept. With streaming off it clamps to 4096.
  Test: `LayerTextureSizeAllows8192WhenStreaming`.
- Given a streamed splat material, when it is packed, then its `Texture2DArray`s hold no managed pixels. Test:
  `StreamedTerrainArraysKeepNoCpuPixels`.
- Given a macro-textured terrain with cooked layers, when the macro bakes, then it reads each layer's 32² level from
  the cooked files and decodes no source image. Test: `MacroBakeReadsTheCookedTail`.

## Testing

- **Unit, no GPU:** the request maths and the UV density metric (`TextureMipRequestTests`); `TextureResidencyPlanner`
  (every phase 2 policy scenario runs against the pure planner); the KTX2 level-range reader on loose files and packs;
  the chunk layer masks.
- **Render tests** (`MainframeEngine.RenderTests`, both golden sets):
  - `texture-streaming`: a ground plane with a mip-coloured KTX2 texture (each level a flat colour), with the camera at
    three distances after settling. The goldens show the expected level bands. `ResidentMipsFollowTheRequestedLevel`
    reads the residency and asserts it as well.
  - `terrain-streaming` (phase 3): a small splat terrain with cooked layers, first-person and high cameras.
- **Allocation gate:** a render-host scene `texture-streaming-walk`, where the camera moves along a path over streamed
  textures and a streamed terrain with a budget small enough that swaps and evictions happen during the gated frames.
  0 B on the main thread and the job workers (ADR 0293's gate), with the Textures panel visible.
- **Validation gate:** the same scenes, with no messages. The level copies and swaps use barriers in the upload queue's
  batches.
- **Benchmark:** `TextureStreamingBenchmarks.Plan2000Textures` and `.Requests10000Draws`, both 0 B, added to
  `baseline.json`.
- **Docs:** a new `docs/design/texture-streaming.md` when phase 2 ships (this page moves there); the texture rows of
  [Asset pipeline](../asset-pipeline.md#textures), [Terrain](../terrain.md), [Dev overlay](../dev-overlay.md) and the
  `rendering` keys in [Project and GameHost](../project-and-gamehost.md); the landing page and README.

## Human checklist

- [ ] Walkaway on the M5 with 8K cooked layers: a first-person walk and strategy pans, within the set budget. No pop
      larger than one level is visible at walking speed (1.4 m/s) or at the fastest strategy pan.
- [ ] Near ground detail in first person matches the same layers fully resident (side-by-side screenshots).
- [ ] The Textures panel is readable and its numbers agree with the GPU memory panel.
- [ ] A Windows run of the Demo's streaming scene (a desktop GPU, another memory model).

## Task list

- [ ] **Phase 0 (prerequisite, #263, not this proposal):** KTX2 import and load with stored mips, smallest first, read
      level by level. Agree with #263 on the layout and supercompression (see Open questions).
- [x] **Phase 1, request signal and measurement** (shipped, [Texture streaming](../texture-streaming.md), with its
      changes from this proposal): UV density on `MeshGpu`; per-texture requests in `PrepareFrame`;
      chunk layer masks and terrain requests; lookahead; the Textures panel showing requested vs resident with streaming
      off. Tests above. Ships alone: it tells Walkaway what streaming would save before any residency code.
- [ ] **Phase 2, `Texture2D` streaming:**
      - `rendering.textureStreaming`/`textureBudgetMB`;
      - the tail at load;
      - `ContentFileHandle` positional reads;
      - `StreamingStaging` and job reads;
      - `UploadQueue.CopyImageLevels`/`UploadImageLevel`;
      - allocation-free swaps;
      - `TextureResidencyPlanner`;
      - `TextureStreamingStats`.

      Render tests, gates, benchmark, docs.
- [ ] **Phase 3, terrain arrays:** cooked per-layer KTX2 (unless #263 provides them); whole-array residency;
      `LayerTextureSize` up to 8192; the macro bake from the tail; no managed pixels. Measure Walkaway on the M5 and
      report the numbers against the budget.
- [ ] **Phase 4 (only if phase 3 misses the budget; the owner decides):** per-layer residency through two size tiers
      and a two-map terrain pack.

## Open questions

All for the owner unless noted.

1. **Defaults.**
   - `textureStreaming` is off in phase 2. Should it turn on by default once Walkaway signs off?
   - `textureBudgetMB` 1024, or automatic (half the largest device-local heap, at most 2048)? On Apple Silicon the heap
     is system memory, so "automatic" is large.
2. **Phase 1 alone.** Ship the measurement-only phase first, as proposed, or fold it into phase 2?
3. **#263's container** (for the owner and the #263 work):
   - KTX2 levels stored smallest first.
   - No supercompression for streamed textures, or Zstandard decoded on the worker into the staging range. The latter
     needs a decoder, which is a dependency question.
   - Does #263 also cook packed terrain layers? If not, phase 3 does.
4. **Phase 4 trade-off.** If per-layer residency is needed, is dropping per-texel metallic on terrain (per layer
   instead) acceptable, to fit the 16-image stage budget?
5. **Softer pops.** Is one level per swap enough? A later option fades each swap in with a per-texture `SampleBias`
   (core Vulkan). `SampleLevel`/`MinLod` clamps need `shaderResourceMinLod`, which is not in the Android baseline. The
   human check decides.
6. **I/O on `Jobs` or a dedicated reader thread.** Jobs are proposed: one pool, profiler lanes, gated allocations, and
   reads chunked to 4 MiB so a worker is never held long. A dedicated thread is the fallback if Walkaway's crowd sim
   shows contention.
7. **Lookahead and eviction timing** (0.5 s, 2 s): constants, or `rendering` keys?

## Related

- Issues: [#264](https://github.com/Mainframe-Games/mainframe-engine/issues/264) (this),
  [#263](https://github.com/Mainframe-Games/mainframe-engine/issues/263) (KTX2 and block compression, prerequisite),
  [#265](https://github.com/Mainframe-Games/mainframe-engine/issues/265) (worlds over 2048 m; residency is keyed by
  the packed array, so shared materials work).
- Decisions: [0005 in-house GPU allocator](../../../memory/decisions/0005-in-house-gpu-allocator.md),
  [0011 JSON scenes, no binary bake](../../../memory/decisions/0011-json-scenes-no-binary-bake.md) (cooked textures are
  #263's cache, not scene data), [0156 terrain splat material](../../../memory/decisions/0156-terrain-splat-material.md),
  [0172 alpha-coverage mips](../../../memory/decisions/0172-ez-tree-foliage-quality.md),
  [0183 async scene loading](../../../memory/decisions/0183-async-scene-loading-and-loading-screen.md),
  [0285 Vulkan 1.1 baseline](../../../memory/decisions/0285-s6-vulkan-1-1-baseline.md) (binding budget, 1.0 features),
  [0290 game-pulled scope](../../../memory/decisions/0290-game-pulled-engine-scope.md),
  [0293 job system](../../../memory/decisions/0293-job-system.md). ADR 0302 is reserved for the decision when this is
  accepted.
- Design: [GPU resources](../gpu-resources.md), [Materials & meshes](../materials-and-meshes.md),
  [Terrain](../terrain.md), [Asset pipeline](../asset-pipeline.md), [Jobs](../jobs.md),
  [Dev overlay](../dev-overlay.md), [Rendering features](../rendering-features.md),
  [GPU-driven rendering](gpu-driven-rendering.md), [Mobile](mobile.md).
