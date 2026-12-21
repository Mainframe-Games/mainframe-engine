# GPU block compression (BC7/BC5/BC4) and KTX2

**Status:** shipped ([ADR 0301](../../memory/decisions/0301-gpu-block-compression-mfbcn.md)) · **Issue:**
[#263](https://github.com/Mainframe-Games/mainframe-engine/issues/263), from Walkaway · **Related:**
[Asset pipeline → Textures](asset-pipeline.md#textures), [Materials & meshes](../rendering/materials-and-meshes.md#texture2d),
[Terrain](../worlds/terrain.md), [GPU resources](../rendering/gpu-resources.md), [Native libraries](../export/natives.md),
[Game export](../export/game-export.md#texture-cook), [Mobile → Asset pipeline](../proposals/mobile.md#asset-pipeline) (ASTC/ETC2 in
KTX2 later), #264 (texture streaming reads the KTX2 levels written here)

Textures can reach the GPU block-compressed instead of as 8-bit RGBA: BC7 and BC5 take 1 byte per texel against 4, BC4
half a byte. A texture opts in through its `.mfmeta`; `.ktx2` files load as stored; terrain layer arrays follow their
textures; exports ship the encoded chains, so players never encode.

## From a caller's view

```json
{ "uid": "tex_7e57c4ec4e70", "importer": "texture",
  "settings": { "colorSpace": "auto", "mipmaps": true, "compression": "auto" } }
```

| `compression` | Albedo / emission slot | Normal slot | Data slot (ORM, masks) | Canvas, UI, sprites 2D |
|---|---|---|---|---|
| `none` (default) | RGBA8 | RGBA8 | RGBA8 | RGBA8 |
| `auto` | `BC7_SRGB` | `BC5_UNORM` | `BC7_UNORM` | RGBA8 |
| `bc7` | `BC7_SRGB` | `BC7_UNORM` | `BC7_UNORM` | RGBA8 |
| `bc5` | warning → RGBA8 | `BC5_UNORM` | `BC5_UNORM` (R, G) | RGBA8 |
| `bc4` | warning → RGBA8 | warning → RGBA8 | `BC4_UNORM` (R) | RGBA8 |

- **The slot decides the format** (`TextureSlot`: `Albedo`, `Normal`, `Data`, `Canvas`;
  `TextureImportSettings.ResolveFormat`). The mesh renderer keys each upload by (texture, colour space, slot), so a
  texture used as albedo and as data is encoded once per format. Surface shaders give the slot through their texture
  hints (`hint_normal`, `source_color`).
- **A bad value warns** and uses the default, like every other import setting.
- **`colorSpace` still decides sRGB or UNORM** for formats with both (BC7, BC1, BC3); BC4 and BC5 are UNORM only.
- **`.ktx2` files** import through `TextureImporter` into a `Texture2D`. Their blocks are used as stored and
  `compression` is ignored; `colorSpace: auto` views the image in the other half of its sRGB/UNORM pair when the slot
  needs it. A KTX2 file with fewer levels than a full chain on a texture with `mipmaps` keeps its levels, with a warning
  (block formats cannot be blitted).
- **CPU pixels.** `DecodePixels` of a texture with no source image (a KTX2 file, or an export's cooked texture) decodes
  the top level's blocks, with a one-time warning that the result is lossy.

## Runtime

- **`FormatInfo`** knows the block formats: `IsCompressed`, `BlockBytes` (8 for BC1/BC4, 16 for BC3/BC5/BC7),
  `LevelBytes(format, w, h)` (whole 4×4 blocks: a 2×2 or 1×1 level is still one block), the BC sRGB pairs in
  `ToggleSrgb`, and `InColorSpace`.
- **`CompressedImage`** (`Src/Imaging/`): format, size, layers, levels and the bytes, level-major with the layers of a
  level together. The KTX2 reader, the encoder, the cache and the terrain packer produce it; it also holds RGBA8 chains.
- **Uploads.** `UploadQueue.UploadImageLevels` copies every level and layer as stored (no blits);
  `GpuTexture.CreateFromLevels` makes 2D and 2D-array textures from it.
- **Device support.** The renderer enables `textureCompressionBC` when the device has it.
  `IVulkanContext.SupportsSampledFormat(format)` caches `vkGetPhysicalDeviceFormatProperties` (sampled image and linear
  filtering, optimal tiling). Without the format, an encode is skipped (the texture stays RGBA8) and stored blocks (KTX2,
  cooked files) are decoded to RGBA8 on the CPU, each with one warning per format. MoltenVK and KosmicKrisp on the M5
  report BC support; `VulkanRenderer.ForcedUnsupportedFormats` forces the fallback in tests.

## KTX2

`Ktx2` (`Src/Imaging/Ktx2.cs`) is pure C#: the header, the level index and the part of the data format descriptor that
tells sRGB from linear. It reads through `ContentFiles` and accepts `vkFormat` BC1/BC3/BC4/BC5/BC7 (UNORM and sRGB) and
`R8G8B8A8_*`, `supercompressionScheme` 0 only (no Zstandard, no Basis), 2D images with array layers (no cube maps, no
3D), and any level count. Everything else is an `InvalidDataException` naming the file and the reason. Its API, kept
small for texture streaming (#264):

- `Ktx2.ReadHeader(span, name)` → `Header(Format, Width, Height, Layers, Levels[])`, each level's `(Offset, Length)` in
  the file, level 0 (the largest) first;
- `Ktx2.Read(path)` / `Ktx2.Read(span, name)` → a `CompressedImage`;
- `Ktx2.Write(CompressedImage)`: levels stored smallest first, as the specification recommends, each aligned to the
  block size; a basic DFD.

## Encoding

`TextureCompression` (`Src/Imaging/`) binds `mfbcn`, the in-house native shim over bc7enc_rdo
([Native libraries](../export/natives.md)):

1. The source is decoded as before (`DecodePixelsReadOnly`, so prefetched pixels are reused).
2. The mip chain is built on the CPU (`MipChain.Build`): sRGB textures average in linear light, normal maps are
   renormalised per level, and `preserveAlphaCoverage` keeps the alpha-test coverage. Coverage textures also have their
   alphas moved 8 units away from the cutoff (same side) and are encoded with alpha weighted 64×, because BC7's shared
   colour/alpha indices otherwise push alphas across the cutoff (a 16 × 16 level lost 40 % of its coverage in tests).
3. Every level is encoded over chunks of 8 block rows on the job workers ([Jobs](../engine/jobs.md)). Sizes that are not a
   multiple of 4 keep their size; their edge blocks repeat the edge texels. BC7 uses bc7enc's uber level 1 with
   perceptual (YCbCr) error for colour, per-channel error for data; BC4/BC5 use rgbcx's fast encoders.
4. During an asynchronous scene load the encode starts on the thread pool as the texture is first uploaded
   (`ImagePrefetch.DeferEncode`): the upload waits for a later frame instead of encoding on the main thread. Outside a
   load an upload encodes when it happens (a cache hit after the first run).
5. The result goes to the cache.

When `mfbcn` is missing or its ABI does not match, `TextureCompression.IsAvailable` is false: textures stay RGBA8 with
a warning, and stored blocks a device can sample still load.

## Shaders: BC5 normals

Normal-map reads go through `unpackNormal(float4 t)` in `include/common.slang` (public in `mainframe.math` for surface
shaders): `(x, y, sqrt(saturate(1 − x² − y²)))` from `t.rg`. BC5 has no blue channel, and an RGBA8 normal map gives the
same result when its normals are unit length. Mip levels of an RGBA8 map average normals into shorter vectors, which used
to tilt the shading further from the surface; they now read as the unit normal with the same x and y, a little flatter.
Foliage with dense leaf normal maps shows it most (its render-test goldens were re-recorded). Materials, foliage, water and the terrain splat use it; the decal atlas
(RGBA8), impostors (normal and depth packed) and the faceted terrain keep their own reads.

## Terrain arrays

A `TerrainSplatMaterial3D` whose layer textures all ask for compression (or are KTX2) packs four block-compressed arrays
(`TerrainLayerPacker.PackCompressed`): albedo `BC7_SRGB`, normal `BC5_UNORM`, ORM `BC7_UNORM`, and a new height array
`BC4_UNORM`, all with full mip chains.

- **Matching sizes copy blocks.** A square layer texture of `LayerTextureSize × 2ᵏ` gives its own encoded chain's
  levels k and down, block for block (from its KTX2 file, an export's cooked file or the cache). A 4K Poly Haven map on
  a 2K terrain skips one level. Other sizes, and textures without mipmaps, are resampled and encoded (cached per size),
  with a warning naming the texture.
- **Height has its own array**, filled by the old rule: the height texture's red, else the albedo's alpha (when it has
  transparent texels), else the ORM's occlusion, else 128.
- **Default layers** (no texture) are one encoded 4×4 block repeated over every level.
- **RGBA8 stays as it was.** Without compression (the default, a material that mixes compressed and uncompressed
  textures (warned), no encoder, or no device support), the three RGBA8 arrays keep the height in the albedo's alpha.
  The splat set always has a fifth image (binding 7): the BC4 array, or the albedo array again, and
  `TerrainSplatParams.Options.y` says which channel to read. With the frame and shadow sets the terrain samples 15
  images in the fragment stage, within the 16 of MoltenVK and Android's baseline
  ([Binding budget](../rendering/materials-and-meshes.md#binding-budget-adr-0172-0175), `ImageBasedLightingTests`).
- **Packing runs on the thread pool** (`TerrainLayerPacker.PackAsync`). A scene load starts it while it warms up
  (`TerrainLayerPacker.Defer`, the chunk waits); when a layer changes while the game runs, the old arrays stay bound
  until the new ones are ready. Only a terrain's first pack outside a load waits, and the wait is logged.
- **Memory.** A compressed `Texture2DArray` keeps its compressed chain (`Texture2DArray.Levels`) instead of RGBA8
  pixels; its layers cannot be read or replaced as RGBA8.

| Layer size, 6 layers | RGBA8 (3 arrays, mips) | BC7 + BC5 + BC7 + BC4 height |
|---|---|---|
| 2K | 384 MiB | 112 MiB (3.4×) |
| 4K | 1536 MiB | 448 MiB (3.4×) |

## Cache and exports

- **The cache** is `TextureCache` (`Src/Resources/Import/`), in the user's cache folder next to the pipeline cache
  (`~/Library/Caches/MainframeEngine/textures` on macOS). `MAINFRAME_TEXTURE_CACHE_DIR` overrides the folder, and `off`
  disables it. An entry is a KTX2 file named by the SHA-256 of the source's identity (path, size and last write, or its
  bytes when it comes from a pack), the import settings, the format, the slot (and a variant, for terrain layers
  resampled to a size), and the encoder's version and quality. A missing, mismatched or corrupt entry is a miss; a
  failed write only logs. It is not content: it is read and written with `File`, as the tree bakes' cache is.
- **Exports cook** ([Game export](../export/game-export.md#texture-cook)): `TextureCook` writes `<image>.<slot>.ktx2` for every
  staged image whose `.mfmeta` asks for compression, one per slot the staged scenes and resources use it in, and removes
  the source image unless something other than a material or terrain layer uses it (its `.mfmeta` stays, so the asset database still indexes its UID). In the shipped game `Texture2D`
  loads the cooked file for the slot it is uploaded for. The terrain needs no cook of its own: its arrays copy each
  texture's cooked blocks.
- **A missing cooked slot** (a texture loaded in a slot no scene names) is decoded from another cooked file and encoded
  again, with a warning that names it.

## Measured (phase 0, Apple M5, 10 job workers, Poly Haven 2K maps)

| Map | BC7 q0 | BC7 q1 (shipped) | BC7 q2 | PSNR at q1 |
|---|---|---|---|---|
| boulder diffuse | 931 ms | 1441 ms | 2407 ms | 43.7 dB |
| rock_moss diffuse | 506 ms | 1150 ms | 1887 ms | 50.3 dB |
| dead_tree_trunk diffuse | 590 ms | 878 ms | 2241 ms | 48.4 dB |
| boulder ARM (BC7 UNORM) | 703 ms | 926 ms | 1450 ms | 45.8 dB |

BC5 for a 2K normal map: 21 ms (41.6 dB); BC4: 6 ms (49.1 dB); BC1: 38 ms (36.9 dB). One thread is 3.9–7.0 s per 2K BC7
map. Side-by-side crops at q1 are indistinguishable from the source, so the 4-mode portable BC7 encoder was kept. The
compressed terrain render test differs from the RGBA8 one by 53.9 dB. `libmfbcn.dylib` (universal, stripped) is
824 KB.

## Changes from the proposal

- **Canvas and UI always stay RGBA8**, even with `bc7` (the proposal's table gave `bc7` there): canvas textures are not
  uploaded through the mesh renderer's slots, and sprites are usually small.
- **No "fallback slot".** Phase 1 planned to bind a fallback when a device lacks a format; with the decoder in the same
  shim the CPU decode is the only fallback.
- **Coverage textures get alpha weighting and an alpha margin** (above), found by `CoverageMipsSurviveEncoding`.
- **RGBA8 terrains keep height in the albedo's alpha** and bind the albedo array as the height image, so their GPU
  memory and look do not change (the proposal had all four arrays RGBA8). MoltenVK has no image-view swizzle, so the
  shader picks the channel from a uniform instead of a swizzled view.
- **A terrain is compressed when all its layer textures ask for it**, rather than by a setting of its own.
- **The terrain's binding cost is 15 sampled images, not 17**: the proposal counted from 16, but the shadow set's
  images were already shared, so the splat layout went from 14 to 15. ADR 0297's cloud field then added one more:
  16, the Android baseline's limit, with no room left on the terrain.
- **Exports find slots by property names** in the staged `.mfscene` and `.mfres` files (`Normal` → normal; ORM,
  roughness, metallic, occlusion, height, masks → data; the rest → albedo) on materials and terrain layers; a texture
  something else also holds (a sprite, a tile set) keeps its source too; a texture no file names cooks the slot its mode
  is for.
- **The open questions** took the recommended answers: `mfbcn` over bc7enc_rdo; exports keep `mfbcn` (the decoder serves
  no-BC devices and missing cooked slots); the BC4 height array; `compression: none` by default; a per-machine cache;
  compressed arrays keep their compressed chain; ORM in BC7 UNORM; the milestone is the owner's call.
