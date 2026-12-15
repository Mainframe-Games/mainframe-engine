# Texture streaming

**Status:** phase 1 (mip requests and measurement) shipped, [ADR 0302](../../memory/decisions/0302-texture-mip-requests.md).
Phases 2–4 (streaming `Texture2D`s and terrain layer arrays under a budget) are still the
[proposal](future/texture-streaming.md); they need #263's KTX2 loader.
Asked for by [#264](https://github.com/Mainframe-Games/mainframe-engine/issues/264) (Walkaway).

## What it does

Every texture is still resident with its whole mip chain. Phase 1 measures what streaming would save: the renderer works
out, on the CPU, the finest mip level each material texture and each terrain layer needs on screen, and the dev overlay's
**Textures** panel shows resident memory next to what streaming would keep. Walkaway reads it before any residency code
exists.

Requests are worked out only while the Textures panel is shown and expanded (`RenderServer.TextureRequests`, internal):
off, they cost nothing.

## Request signal

`MeshRenderer.Prepare` makes the request of every node that passed culling, in every view it prepares (the main view and
3D sub-viewports), one call per node (`MeshRenderer.TextureRequests.cs`). The maths is in `TextureMipRequest`
(`Rendering/Streaming/`), pure and unit-tested. Shadow passes add nothing: they sample what is resident.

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

## Textures panel

The dev overlay's `textures` section (`DevOverlayTextures`), **collapsed** by default, between GPU memory and Audio:

- texture count (streamable), resident MiB;
- streamable resident MiB against what streaming would keep of them, and the streamed total (everything else counts
  whole);
- the ten largest textures (a terrain's three layer arrays count as one), with full size, resident size and requested
  size;
- every terrain layer with its requested size.

"What streaming would keep" is phase 2's rule with this frame's requests: a streamable texture from its requested level,
at least its tail (levels of 256 px or less); a texture not requested in the last 120 frames (about 2 s), its tail
alone. Phase 1 calls a texture streamable when it is a file texture (not code-made, viewport or GPU-sourced) with a mip
chain, larger than 256 px, and was drawn by a `StandardMaterial3D`; terrain arrays when `LayerTextureSize` > 256. Bytes
are each image's allocation size, split per level by its share of the texels (format-agnostic, so block-compressed
images from #263 need no change).

It refreshes at the overlay's 4 Hz through reused rows (`TextureReport`, `MeshRenderer.CollectTextureReport`); names
are cached per texture (`TextureGpu.DisplayName`).

## Cost

- Panel hidden or collapsed: nothing (no request walk, no refresh).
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

## Changes from the proposal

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

## Related

- [Proposal: phases 2–4](future/texture-streaming.md), [Terrain](terrain.md), [Dev overlay](dev-overlay.md),
  [Rendering features](rendering-features.md#binding-budget), [Materials & meshes](materials-and-meshes.md).
