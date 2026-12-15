# Proposal: GPU block compression (BC7/BC5/BC4) and KTX2, including terrain layer arrays

**Status:** draft (owner review) · **Milestone:** none yet (game-pulled, [ADR 0290](../../../memory/decisions/0290-game-pulled-engine-scope.md);
the owner places it) · **Issue:** [#263](https://github.com/Mainframe-Games/mainframe-engine/issues/263), from
Walkaway (`Mainframe-Games/solarpunk-colonysim#18`) · **Depends on:** nothing new in the engine; a new native
dependency (an encoder) that needs the owner's approval ([Encoder dependency](#encoder-dependency)) · **Related:**
[Asset pipeline](../asset-pipeline.md#textures), [Materials & meshes](../materials-and-meshes.md#texture2d),
[GPU resources](../gpu-resources.md), [Native libraries](../natives.md), [Mobile → Asset pipeline](mobile.md#asset-pipeline)
(M12.5: ASTC/ETC2 in KTX2), [Terrain](terrain.md) (decision 6), #264 (texture streaming), #265 (terrain tiles)

## Problem

Every texture reaches the GPU as uncompressed 8-bit RGBA. A game cannot ship photographic textures at the sizes a
modern look needs.

What the code does today:

- **One format.** `GpuTexture.FormatFor` returns `R8G8B8A8_SRGB` or `R8G8B8A8_UNORM`, and nothing else
  (`MainframeEngine/Src/Rendering/Vulkan/Memory/GpuTexture.cs`). `FormatInfo.BytesPerPixel` has no block formats, and
  `UploadQueue.UploadImage` sizes uploads as `width × height × layers × bytesPerPixel`
  (`Rendering/Vulkan/Memory/UploadQueue.cs:111-140`).
- **Mips come from GPU blits.** `GpuTexture.Create` asks for a full chain only when the format supports linear blits
  (`SupportsLinearBlit`), and `UploadQueue` blits each level. Block formats cannot be a blit destination, so they need
  their chain built on the CPU first. A CPU path already exists, but only for one-layer RGBA8 images: `MipChain.Build`
  and `UploadQueue.UploadImageMips` (ADR 0172, `Src/Imaging/MipChain.cs`).
- **Images are decoded on every load.** The texture importer has no import step. `TextureImporter` returns
  `Texture2D.FromFile`, which decodes the PNG/JPEG with StbImageSharp (or `mfsvg`) whenever the pixels are needed
  (`Src/Resources/Import/AssetImporters.cs:67-75`, `Rendering/Resources/Texture2D.cs`). The asset pipeline has "no
  on-disk cache of imported data" ([ADR 0011](../../../memory/decisions/0011-json-scenes-no-binary-bake.md),
  [Asset pipeline → Import cache](../asset-pipeline.md#import-cache)). The only on-disk bake cache is the tree bakes'
  (`Src/Trees/Baking/TreeBakeCache.cs`, ADR 0172), in the user's cache folder next to the Vulkan pipeline cache.
- **No container for compressed data.** The pack format already stores `.ktx2` entries uncompressed and 16 KB aligned
  ([Packs](../asset-pipeline.md#packs)), but nothing reads KTX2.
- **The device does not enable BC.** `VulkanRenderer` enables `imageCubeArray`, `shaderSampledImageArrayDynamicIndexing`
  and `samplerAnisotropy`, but not `textureCompressionBC` (`Rendering/Vulkan/VulkanRenderer.cs:953-969`).
- **Normal maps are read as three channels.** Every normal-map read takes `.xyz`: `materialNormal` in
  `Assets/Shaders/include/material.slang:114`, `Terrain/TerrainSplat.vk.frag.slang:102`, and the foliage, impostor,
  water and faceted-terrain shaders. BC5 stores only red and green (blue samples as 0), so these reads would break.
- **Terrain layers are packed at run time.** `MeshRenderer.PrepareSplat` calls `TerrainLayerPacker.Pack` on the main
  thread whenever the layers' content changes (`Rendering/Meshes/MeshRenderer.TerrainSplat.cs:57-71`). The packer
  decodes every layer texture, resamples it to `LayerTextureSize`², copies the height into the albedo's alpha (from the
  height texture, else the albedo's own alpha, else the ORM's occlusion), and builds three RGBA8 `Texture2DArray`s:
  albedo (sRGB), normal and ORM (linear) (`Rendering/Terrain/TerrainLayerPacker.cs`).

The terrain is what blocks Walkaway. It is moving its island onto `Terrain3D` with six Poly Haven layers. ADR 0156 and
[Terrain decision 6](terrain.md#decisions) left BC7/ASTC to "the M12 KTX2 work". This proposal brings the desktop half
forward. The runtime it adds (the KTX2 reader, block sizes in `FormatInfo`, block uploads per mip) is the one
[Mobile → Asset pipeline](mobile.md#asset-pipeline) already describes, so it is written once and ASTC uses it later.

### Checking the issue's claims

| Claim in #263 | Finding |
|---|---|
| `Texture2DArray` and `TerrainLayerPacker` are RGBA8 | Correct. |
| The memory table (2K ≈ 0.4 GB, 4K ≈ 1.6 GB, 8K ≈ 6.4 GB per terrain, with mips) | **Correct for GPU memory.** 6 layers × 3 arrays × 2048² × 4 B × 4/3 = 384 MiB. Three caveats follow. |
| (memory, caveat 1) | **The CPU copy is extra.** A `Texture2DArray` keeps its level-0 pixels in managed memory for its lifetime (`_pixels`), because `Texture2DArrayGpu` re-uploads from them. That adds 288 MiB of RAM at 2K and 1.1 GiB at 4K. |
| (memory, caveat 2) | **8K is not reachable today.** `LayerTextureSize` is clamped to at most 4096 (`Rendering/Resources/TerrainSplatMaterial3D.cs:54`). Vulkan only guarantees `maxImageDimension2D` ≥ 4096; desktop GPUs and Apple GPUs give 16384. |
| (memory, caveat 3) | **Two tiles double the cost only when each tile has its own material.** The arrays belong to the material's `MaterialGpu` (`MeshRenderer._materials` is keyed by `Material`), so tiles that share one `TerrainSplatMaterial3D` share one set of arrays. |
| BC7/BC5/BC4 cut memory about 4× | **Correct for BC7 and BC5** (1 B/texel against 4). BC4 is 0.5 B/texel (8×). |
| `auto`: ORM → "BC7/BC4" | **BC4 cannot hold ORM.** BC4 has one channel; ORM has three. ORM is BC7 (or BC1 at 0.5 B/texel, with lower quality). BC4 suits one-channel data: height maps and masks. |
| `auto` chooses "by colour space and use" | **Colour space is not enough.** Normal maps and ORM are both linear. Only the slot (albedo, normal, data) tells BC5 from BC7, and the slot is known when the texture is uploaded, not when it is imported (`TextureGpu` is keyed by colour space today). |
| Cache the result "next to the source like the shader SPIR-V" | **A per-machine cache fits better.** Committed `.spv` files exist because `slangc` may be missing on a machine. The encoder proposed here ships with the engine package, as `mfmeshopt` does, so every machine can encode. Committing a 4K BC7 chain (~21 MiB) next to each PNG would add hundreds of MB to Git LFS. The tree bakes' cache is the precedent ([Design → Cache](#cache-and-exports)). Exports still cook, so players never encode. |
| Mips must be built before compression | **Correct.** The CPU mip path (`MipChain`) exists but needs to cover arrays and block output. |
| Apple Silicon supports BC through MoltenVK | **Expected, not yet checked here.** Metal on Apple-silicon Macs supports BC formats; iOS does not. Phase 0 reads `textureCompressionBC` and the BC7/BC5/BC4 format properties on the M5 and on lavapipe before anything is built. |

## Goals

- A texture's `.mfmeta` can ask for block compression: `"compression": "none" | "auto" | "bc7" | "bc5" | "bc4"`.
  `auto` resolves per slot: albedo/emission → BC7 sRGB, normal → BC5, data (ORM) → BC7 UNORM, and canvas/UI → none.
- Mip chains are built on the CPU before encoding, sRGB-correct (`MipChain`), coverage-preserving when
  `preserveAlphaCoverage` is set.
- `.ktx2` files load as is (no supercompression), in BC1/BC3/BC4/BC5/BC7 or RGBA8, with their stored mips.
- Before using a format, the engine checks the device supports it. A device without that format gets the texture
  decoded to RGBA8 on the CPU, with a warning.
- Encoded textures are cached per machine, so a second run does not encode again. Exports ship the encoded data, so
  players never encode.
- The `TerrainSplatMaterial3D` arrays use block formats, and their GPU memory drops 3.4–4× (see
  [Terrain arrays](#terrain-arrays)).
- Documented on the texture import page; tests check format and mip count, and a render test checks the look.

## Non-goals

- **ASTC and ETC2 encoding.** These stay with M12.5 (astcenc and etcpak as build tools, ADR 0100). The KTX2 reader and
  the block uploads built here are the parts M12.5 reuses.
- **BC6H and HDR.** `.hdr` sky panoramas stay `R16G16B16A16_SFLOAT`.
- **Basis Universal / UASTC transcoding, and KTX2 supercompression** (zstd, BasisLZ). Packs already Brotli-compress
  what pays.
- **GPU encoding** (compute BC7). A CPU encoder on the job workers is enough at import.
- **Texture streaming and memory budgets.** These are #264. This proposal keeps whole mip chains in KTX2 levels so
  streaming can read them by level later.
- **Larger terrains** (#265), and lifting the 4096 clamp on `LayerTextureSize` (that is #264's 8K work).
- **Compressing render targets, viewport textures, UI atlases or code-made textures** (`FromPixels`, `SetPixels`).

## Design

### From a caller's view

```json
{ "uid": "tex_7e57c4ec4e70", "importer": "texture",
  "settings": { "colorSpace": "auto", "mipmaps": true, "compression": "auto" } }
```

| `compression` | Albedo / emission slot | Normal slot | Data slot (ORM, masks) | Canvas, UI, sprites |
|---|---|---|---|---|
| `none` (default for format 2 sidecars) | RGBA8 | RGBA8 | RGBA8 | RGBA8 |
| `auto` | `BC7_SRGB` | `BC5_UNORM` | `BC7_UNORM` | RGBA8 |
| `bc7` | `BC7_SRGB` | `BC7_UNORM` | `BC7_UNORM` | `BC7_*` |
| `bc5` | (error: not colour) → RGBA8 | `BC5_UNORM` | `BC5_UNORM` (R, G) | RGBA8 |
| `bc4` | (error) → RGBA8 | (error) → RGBA8 | `BC4_UNORM` (R) | RGBA8 |

- **A bad value warns and falls back to the default.** This is what `TextureImportSettings.FromMeta` already does with
  bad values.
- **`colorSpace` still decides sRGB or UNORM.** BC7 has both variants, so a texture used in both kinds of slot is
  uploaded once per colour space, as today.
- **New KTX2 files.** A `.ktx2` file in `Assets/` imports through the same `TextureImporter` (a new extension) into a
  `Texture2D`. Its blocks are used as stored and `compression` is ignored. `colorSpace: auto` still picks sRGB or UNORM
  by slot, viewing the image in the other format of its sRGB/UNORM pair (BC7, BC1 and BC3 have both; BC4 and BC5 are
  UNORM only).
- **CPU pixels.** `DecodePixels` on a compressed texture with no source image (a KTX2 file, or an export without the
  PNG) decodes the blocks on the CPU. The result is lossy, so a warning says so once.

### Runtime: formats, uploads, device support

- **`FormatInfo`** gains block formats: block size in texels (4×4) and bytes per block (8 for BC1/BC4, 16 for
  BC3/BC5/BC7), `IsCompressed`, and `LevelBytes(format, w, h)`. `ToggleSrgb` gains the BC sRGB pairs.
- **`UploadQueue.UploadImageLevels(image, data, levelOffsets)`**: every layer and every mip, copied as stored. Regions
  are block-aligned, and a level smaller than a block (2×2, 1×1) still copies one whole block. There are no blits. It
  generalises `UploadImageMips` (ProvidedMips) to layers and block formats. Large uploads already get their own staging
  buffer (`UploadQueue.Stage`).
- **`GpuTexture.CreateFromLevels(ctx, CompressedImage, colorSpace, sampling)`** for 2D and 2D arrays. `CompressedImage`
  is a small CPU type: format, width, height, layers, levels, bytes and level offsets. The KTX2 reader, the encoder and
  the cache all produce it.
- **Device support.** The renderer enables `textureCompressionBC` when the device has it, the same way it treats
  `samplerAnisotropy`. `IVulkanContext.SupportsSampledFormat(format)` caches
  `vkGetPhysicalDeviceFormatProperties` (`SAMPLED_IMAGE` and `SAMPLED_IMAGE_FILTER_LINEAR` with optimal tiling).
- **Fallback.** When the device lacks the format, the blocks are decoded to RGBA8 on the CPU (the decoder in the same
  native shim, see below) and uploaded as today. A warning names the format once per run. No desktop target is expected
  to need this: phase 0 checks MoltenVK on the M5 and lavapipe, and Windows/Linux desktop GPUs all have BC. The
  fallback exists for the odd driver, and so that phase 1's tests can run it with forced capabilities.

### KTX2 reader

The KTX2 reader is pure C#, the one [mobile.md](mobile.md#asset-pipeline) plans: the header, the level index, and the
subset of the data format descriptor (DFD) that tells sRGB from linear. It reads through `ContentFiles`. It accepts
`vkFormat` BC1/BC3/BC4/BC5/BC7 (UNORM and SRGB) and `R8G8B8A8_*`, `supercompressionScheme` 0 only, 2D images with
array layers (no cube maps, no 3D), and any level count. It rejects everything else with an `InvalidDataException`
that names the file and the reason. A KTX2 writer, also pure C#, writes the cache and the export's cooked files. No
libktx: the subset is a few hundred lines.

If a KTX2 file has fewer levels than a full chain and `mipmaps` is true, the engine warns and uses only the stored
levels, because block formats cannot be blitted.

### Encoding at import

1. Decode the source image (as today, `DecodePixelsReadOnly`, so prefetched pixels are reused).
2. Build the mip chain on the CPU. `MipChain.Build` gains an "every layer" overload. Normal maps get a
   renormalising variant, so a BC5 normal's reconstructed z stays correct at low mips.
3. Encode each level in parallel over rows of blocks on the job workers ([`Jobs`](../jobs.md), #242), through the
   native shim. Encoding never runs on the main thread during a frame: it starts when the texture is created
   (`ImagePrefetch.OnTextureCreated` already starts work on a worker during async loads, ADR 0183). An upload that finds
   the encode unfinished waits for it, and the wait is logged with its duration.
4. Pad image sizes that are not a multiple of 4 by repeating the edge texels, so the blocks are full. The image keeps
   its real size.
5. Write the result to the cache.

`auto` needs the slot, which is known only at upload. The resolved format is therefore part of the cache key, and
each slot a texture is used in is encoded the first time it is used. When a material is set up, its slots are known:
`StandardMaterial3D` and the terrain material tell the prefetcher, so the usual case starts encoding during the load.

### Shaders: BC5 normals

Normal-map reads move to one helper in `include/common.slang`, `unpackNormal(float4 t)`. It returns
`(x, y, sqrt(saturate(1 − x² − y²)))` from `t.rg`, for every source format. Reconstructing z every time is simpler
than a per-material flag. For unit-length normal maps the result is the same, and it fixes RGBA8 normal maps that are
not quite unit length. Surface shaders get the helper through `mainframe.spatial`. The goldens with normal maps change
slightly, so they are re-recorded and inspected in phase 1.

### Terrain arrays

The arrays are built from each layer texture's compressed mip chain, copying blocks, instead of encoding the packed
RGBA8 at run time:

- **Matching sizes copy blocks.** When a layer texture is square and its size is `LayerTextureSize` × 2ᵏ, the array's
  layer takes its levels k and down, copied block for block. A 4K Poly Haven map on a 2K terrain skips one level. Other
  sizes are resampled, as today, and encoded through the cache, with a warning naming the texture.
- **Height gets its own array.** This is the choice the owner is asked to confirm ([Open questions](#open-questions)).
  Today height lives in the albedo's alpha, which makes every albedo layer a packed image that only exists for this
  material, so it can never be copied from the albedo's own encoding. A fourth array, `heightLayers`, holds the height
  as BC4. It is filled by the same rule as today: the height texture's red, else the albedo's alpha, else the ORM's
  occlusion, else 128. The albedo array becomes plain BC7 sRGB of the albedo files, normal is BC5, and ORM is BC7 UNORM.
- **Default layers.** A layer with no texture is filled with a solid colour. It is one encoded 4×4 block, repeated.
- **One format per array.** Every layer of an array has the same format. When BC is unavailable (no encoder, or no
  device support), all four arrays stay RGBA8, and the material samples `heightLayers` as RGBA8 `.r`.
- **Memory.** A compressed `Texture2DArray` keeps its compressed levels instead of RGBA8 pixels. That is a quarter of
  today's RAM, or less; whether to drop it after upload is an open question.
- **Packing off the main thread.** Packing moves into `TerrainLayerPacker.Defer`'s warm-up during loads. Outside a load
  (a layer edited while the game runs), `PrepareSplat` keeps the old arrays bound until the new ones are ready, instead
  of stalling the frame.

| Layer size | RGBA8 today (3 arrays, mips) | BC7 + BC5 + BC7 + BC4 height | BC7 RGBA albedo (height in alpha) + BC5 + BC7 |
|---|---|---|---|
| 2K | 384 MiB | 112 MiB (3.4×) | 96 MiB (4×) |
| 4K | 1536 MiB | 448 MiB (3.4×) | 384 MiB (4×) |
| 8K (needs #264) | 6144 MiB | 1792 MiB | 1536 MiB |

The binding cost: the splat set goes from 16 sampled images to 17 in the fragment stage ([Binding
budget](../materials-and-meshes.md#binding-budget-adr-0172-0175)). Desktop GPUs and Apple GPUs allow 256 or more, and
the sampler count is unchanged. 17 is over the Vulkan minimum of 16, which is also ABP 2022's (mobile, M12). The
alternative column keeps today's binding and gets 4×, but it encodes the packed albedo per material and gives exports
nothing to copy.

### Cache and exports

- **The cache** is `TextureCache` in `Src/Resources/Import/`. It lives in the user's cache folder next to the pipeline
  cache (`…/MainframeEngine/textures`; on macOS that is `~/Library/Caches/MainframeEngine/textures`).
  `MAINFRAME_TEXTURE_CACHE_DIR` overrides the folder, and `off` disables the cache. It is shaped like `TreeBakeCache`:
  - The entry name is the SHA-256 of the source identity (path, size, last write), the import settings, the resolved
    format, the slot, and the encoder's ABI and quality version.
  - The entry is a KTX2 file.
  - A missing or corrupt entry is a miss; a failed write only logs.
  - It is not content: it is written with `File` and read with a `// disk-io:` comment, as the tree bakes are.
- **Exports cook.** `ExportRunner`'s stage step gains a texture cook. For every staged image whose `.mfmeta` says
  `compression` other than `none`, it writes the encoded chains next to the source as `<image>.<slot>.ktx2`, using the
  cache when it can, and removes the source image from the stage. In the shipped game, `Texture2D` loads the cooked
  file for the slot asked for.
  - **Terrain needs no special cook**, because the arrays copy each texture's blocks (the height-array design). With
    the alternative design, an export would have to find and pack every `TerrainSplatMaterial3D`.
  - **When a cooked file is missing**, for example for a slot the cook did not foresee, the shipped game decodes
    another cooked file for that texture on the CPU and encodes again. It warns, so the export can add the slot.

### Encoder dependency

The engine has no BC encoder, and AGENTS.md says new dependencies are discussed first. The owner chooses; ADR 0301
(reserved) records the choice.

| Option | Licence | Formats | Build | Size, speed, quality |
|---|---|---|---|---|
| **bc7enc_rdo** (Geldreich): `bc7enc.cpp` + `rgbcx` + `bc7decomp`, in an in-house shim `mfbcn` | MIT or Unlicense (checked); its `bc7e.ispc` is Apache-2.0 | BC1–BC5, BC7 (portable encoder: 4 of the 8 BC7 modes); decoders for BC1–BC5 and BC7 | plain C++, no system deps; fits `Native/` as `mfmeshopt` does | small. Speed and quality are measured in phase 0. The ISPC `bc7e` (all modes, faster) is a later option that needs ISPC in `natives.yml` |
| **Compressonator** `CMP_Core` (AMD) in the shim | MIT | BC1–BC7 (all BC7 modes), more | C++, larger tree; only `CMP_Core` would be built | measured in phase 0 |
| **ISPC Texture Compressor** (Intel) | MIT | BC1, BC3, BC6H, BC7, ASTC (no BC4/BC5) | needs the ISPC compiler on all three CI legs | fast, high quality; misses BC5 |
| **Basis Universal** | Apache-2.0 | UASTC/ETC1S, transcoded at run time to BC7/BC5/ASTC/ETC2 | C++ encoder plus a transcoder that ships | one asset for desktop and mobile, but UASTC→BC7 is below direct BC7, and mobile already chose astcenc (ADR 0100) |
| **KTX-Software** (libktx) | Apache-2.0 | container, plus basisu and astcenc | large | not needed: the KTX2 subset is small in C# |
| **Managed** (BCnEncoder.NET from NuGet, or our own C# port) | permissive (to check) | BC1–BC7 | none native; a NuGet package needs approval too; trim/AOT status unknown | expected to be several times slower for BC7 in managed code; phase 0 measures it |

**Recommendation: an in-house `mfbcn` shim over bc7enc_rdo** (`bc7enc`, `rgbcx`, `bc7decomp`), following the
[Native libraries](../natives.md) rules:

- `Native/Bcn` with `include/mfbcn.h`;
- a submodule at a pinned commit;
- exports lists, CTest `mfbcn_smoke`, and `natives.lock`;
- universal macOS, win-x64 and linux-x64 builds;
- `MIT` notice in `THIRD_PARTY_NOTICES.md`.

The managed side follows `MeshSimplifier` (ADR 0256): `[LibraryImport("mfbcn")]`, one `NativeLibrary.TryLoad`, and an
ABI check. When the library is missing or incompatible, `TextureCompression.IsAvailable` is false and the importer
warns and keeps RGBA8; it does not throw.

Why this one:

- It has a permissive licence and no new toolchain.
- It covers BC4/BC5/BC7 and decoding (the device fallback, and `DecodePixels`) in one library.
- Its encoder is per block, so `Jobs` parallelise it without threads inside the native code.

Compressonator's `CMP_Core` is the runner-up if phase 0 shows that the 4-mode BC7 loses visible quality on Walkaway's
layers. The shim's C ABI hides which library is behind it.

The ADR 0100 precedent ("encoders are build tools only") was about mobile builds, where the app size limit binds.
On desktop, `mfmeshopt` already ships an import-time native in the engine package. Exports cook, so a shipped game needs only
`mfbcn`'s decoder, and only on a device without BC. Whether the export stage should drop `mfbcn` (today
`NativesPruner` drops only other platforms' natives) is an open question.

## Scenarios

### Phase 1: block formats on the GPU, KTX2 as is

- Given a KTX2 file with `vkFormat` BC7_SRGB, 2048², 12 levels and no supercompression, when `Ktx2Reader` reads it,
  then the `CompressedImage` reports BC7_SRGB, 2048×2048, 1 layer, 12 levels, and level 11 is one 16-byte block.
  Test: `Ktx2ReaderTests.ReadsFormatSizeLayersAndLevels`.
- Given that file imported from `Assets/` with a `.mfmeta` and used as a `StandardMaterial3D` albedo, on a device
  with BC7, when the frame renders, then its `GpuImage` is `BC7_SRGB_BLOCK` with 12 mip levels, and the upload used
  no blit. Test: render-host check `CompressedTextureTests.Bc7Ktx2UploadsWithItsFormatAndMipCount` (the issue's format
  and mip-count test).
- Given a KTX2 file stored as BC7_UNORM used in an albedo slot with `colorSpace: auto`, when it uploads, then the slot
  samples a `BC7_SRGB` view of the same image. Test: `CompressedTextureTests.ColourSpaceFollowsTheSlot`.
- Given a KTX2 file with zstd supercompression, a cube map or an unsupported `vkFormat`, when it loads, then an
  `InvalidDataException` names the file and the reason. Test: `Ktx2ReaderTests.RejectsWhatItCannotUpload`.
- Given a one-level BC7 KTX2 file with `mipmaps: true`, when it uploads, then it has one level and a warning says
  that block formats cannot generate mips. Test: `CompressedTextureTests.SingleLevelKtx2WarnsAndKeepsOneLevel`.
- Given a BC5 normal map and the same normal map as RGBA8 on two quads, when they render, then they match within the
  golden tolerance. Test: render test `texture-compression`.
- Given a device without BC7 (forced capabilities), when a BC7 KTX2 file uploads in phase 1, then an error is logged
  once and the slot draws its 1×1 fallback (phase 2 replaces this with CPU decoding). Test:
  `CompressedTextureTests.MissingFormatUsesTheFallbackSlot`.
- Given a KTX2 file as a terrain layer texture in phase 1, when the material packs, then that layer packs as the
  default layer and an error names the texture: the existing catch in `TerrainLayerPacker.Load`, because the texture
  has no CPU pixels until phase 2. Test: `TerrainLayerPackerTests.Ktx2LayerPacksAsDefaultUntilDecoding`.

### Phase 2: encoder, `.mfmeta` `compression`, cache

- Given a 2048² PNG with `"compression": "bc7"` and `mipmaps: true`, when it is encoded, then the result is BC7, 12
  levels, and level 1 is the sRGB-correct box filter of level 0 before encoding. Test:
  `TextureCompressionTests.Bc7HasAFullChainBuiltBeforeEncoding`.
- Given a texture with `compression: auto`, when it is used as albedo, as a normal map and as ORM, then it uploads as
  `BC7_SRGB`, `BC5_UNORM` and `BC7_UNORM`. Test: `TextureCompressionTests.AutoResolvesBySlot`.
- Given a texture with `compression: auto`, when it is used by a `Sprite2D` and a UI document, then it stays RGBA8.
  Test: `TextureCompressionTests.AutoLeavesCanvasAndUiUncompressed`.
- Given `"compression": "bc9"`, when the settings load, then a warning names the key and the value, and the setting
  is `none`. Test: `TextureImportSettingsTests.InvalidCompressionWarnsAndUsesTheDefault`.
- Given a 1000×600 PNG with `bc7`, when it is encoded, then the image is 1000×600 with 10 levels, and the padded edge
  blocks decode to the edge texels. Test: `TextureCompressionTests.EncodesSizesThatAreNotMultiplesOfFour`.
- Given `preserveAlphaCoverage` with `bc7`, when it is encoded, then each level's alpha coverage at the cutoff matches
  level 0's within the BC7 error. Test: `TextureCompressionTests.CoverageMipsSurviveEncoding`.
- Given a cold cache in a temp folder, when a texture is encoded twice in a row, then the second load reads the cache
  (`EncodeCount` stays at 1). Given the source is then touched, when it loads again, then it is encoded again. Test:
  `TextureCacheTests.HitMissAndInvalidation`.
- Given a corrupt cache entry, when the texture loads, then it is a miss, the texture is encoded again, and the entry
  is rewritten. Test: `TextureCacheTests.CorruptEntryIsAMiss`.
- Given `mfbcn` cannot load, when a `bc7` texture uploads, then one warning is logged and it uploads RGBA8 with GPU
  mips, as today. Test: `TextureCompressionTests.MissingEncoderKeepsRgba8`.
- Given a device without BC7 (forced capabilities), when a BC7 texture uploads, then it is decoded on the CPU to
  RGBA8, with one warning per format. Test: `CompressedTextureTests.MissingFormatDecodesOnTheCpu`.
- Given a compressed texture without a source image, when `DecodePixels` is called, then it returns the decoded
  RGBA8 and warns once that the pixels are lossy. Test: `TextureCompressionTests.DecodePixelsOfCompressedTexture`.
- Given an async scene load with a cold cache, when the scene's textures encode, then the main thread does not encode.
  The scene's first frame waits only for encodes that have not finished, and logs the wait. Test:
  `TextureCompressionTests.EncodingRunsOnWorkersDuringLoads`.

### Phase 3: arrays and the terrain

- Given a `TerrainSplatMaterial3D` with six layers of 2048² PNGs (`compression: auto`), `LayerTextureSize` 2048, and
  BC available, when it packs, then albedo is `BC7_SRGB`, normal `BC5_UNORM`, ORM `BC7_UNORM` and height `BC4_UNORM`.
  Each array has 6 layers and 12 levels, and the albedo layers' blocks equal each texture's own encoding. Test:
  `TerrainLayerPackerTests.PacksCompressedArraysByCopyingBlocks`.
- Given a 4096² layer texture and `LayerTextureSize` 2048, when it packs, then the layer takes the texture's levels 1
  and down, with no resampling and no encoding. Test: `TerrainLayerPackerTests.LargerPowerOfTwoSkipsLevels`.
- Given a 1500² layer texture, when it packs, then it is resampled and encoded through the cache, and a warning names
  it. Test: `TerrainLayerPackerTests.OtherSizesResampleAndEncode`.
- Given a layer with a height texture, one with alpha in its albedo, one with only an ORM and one with none, when it
  packs, then the height layers hold the height's red, the albedo's alpha, the ORM's occlusion and 128. This is
  today's rule, now in the height array. Test: `TerrainLayerPackerTests.HeightArrayFollowsTodaysPrecedence`.
- Given the six 2K layers, when the arrays are compressed, then their GPU bytes are 112 MiB, against 384 MiB as
  RGBA8. Test: `TerrainLayerPackerTests.CompressedArraysUseLessThanAThird`.
- Given one layer's texture changes while the game runs, when the material re-packs, then the old arrays stay bound
  until the new ones are uploaded, and no frame encodes on the main thread. Test:
  `TerrainSplatTests.RepackKeepsOldArraysUntilReady`.
- Given BC is unavailable, when it packs, then all four arrays are RGBA8 and the terrain renders as before. Test:
  render test `terrain-splat` (unchanged golden apart from the height move) and
  `TerrainLayerPackerTests.NoBcPacksRgba8`.

### Phase 4: exports

- Given a project with `compression: auto` textures used as albedo and as normal, when `mf-export` stages it, then
  the stage holds `<image>.albedo.ktx2` and `<image>.normal.ktx2`, and no `<image>.png`. Test:
  `ExportRunnerTests.CooksCompressedTexturesAndDropsSources`.
- Given that export runs, when the game loads the textures, then nothing is encoded (`EncodeCount` 0) and the
  formats match the dev build's. Test: `ExportSmokeTests.ExportedGameEncodesNothing` (with `just export-smoke`).
- Given a cooked texture used in a slot the cook did not produce, when it loads in the export, then it is decoded
  from another cooked slot, encoded again, and a warning names it. Test:
  `TextureCompressionTests.MissingCookedSlotReencodesWithAWarning`.

## Testing

- **Render tests** (goldens `moltenvk` and `lavapipe`, validation gate):
  - `texture-compression`: quads with BC7 albedo, BC5 normal, BC4 mask and a KTX2 file, next to their RGBA8 sources.
  - `terrain-splat-compressed`: the splat scene with compressed arrays.
  - The existing goldens with normal maps are re-recorded once, for `unpackNormal`, and inspected.
  - If lavapipe lacks a BC format (phase 0 says), its goldens cover the CPU-decode fallback, and the test says so.
- **Validation:** using a BC format without `textureCompressionBC` enabled would be a validation error, so the
  validation gate covers the device setup.
- **Allocation gate:** per-frame code does not change, and the render-host gate stays at 0 B. Encoding and uploads
  happen at load.
- **Native tests:** `mfbcn_smoke` in CTest checks the ABI version, BC7/BC5/BC4 encode then decode of a gradient
  within a PSNR floor, and that bad sizes and null buffers return errors.
- **Benchmarks:** `TextureEncodeBenchmarks` (BC7/BC5/BC4, 2048², all workers) and `Ktx2LoadBenchmarks`. These measure
  load-time cost and are not 0 B gates.
- **Gates:** the docs-only proposal runs `just workflow-check`. The phases run the full gate list in
  `.agents/workflow.md`, plus `natives.yml` for `mfbcn`.

## Human checklist

- [ ] Walkaway's six Poly Haven layers: BC7/BC5 against RGBA8 at first-person distance and from the overview camera
  (blocking, banding in ORM roughness, normal-map stair-stepping).
- [ ] The phase 0 encoder comparison: the owner looks at the crops and picks the encoder.
- [ ] A run on Windows (a desktop GPU) and on the M5 (MoltenVK), because the issue's acceptance names both.
- [ ] Load time of the Walkaway island with a cold cache and with a warm one: is the first run acceptable in
  development?

## Task list

- [ ] **Phase 0: spike** (branch, not merged). Measure before choosing:
  - Read `textureCompressionBC` and the BC7/BC5/BC4 format properties on the M5 (MoltenVK) and on lavapipe.
  - Encode Walkaway's layers with bc7enc (portable), bc7e (ISPC), Compressonator `CMP_Core` and BCnEncoder.NET:
    time on one thread and on all workers, PSNR, crops for the owner, and binary size per RID.
  - Record the owner's choice in ADR 0301.
- [ ] **Phase 1: block formats on the GPU and KTX2 as is** (no encoder):
  - `FormatInfo` block formats.
  - `UploadQueue.UploadImageLevels`, and `GpuTexture.CreateFromLevels` for 2D and 2D arrays.
  - `CompressedImage`.
  - Enable `textureCompressionBC`; add `SupportsSampledFormat`.
  - `Ktx2Reader` and `Ktx2Writer`.
  - `.ktx2` in `TextureImporter`.
  - The `unpackNormal` shader helper, with goldens re-recorded.
  - The fallback slot.
  - Docs: [Asset pipeline → Textures](../asset-pipeline.md#textures) and [Materials & meshes](../materials-and-meshes.md#texture2d).
- [ ] **Phase 2: encoder, `compression` and cache** (needs the dependency approved):
  - `Native/Bcn` (`mfbcn`) with `natives.yml`, `natives.lock` and the notices.
  - `TextureCompression` (managed binding, job-parallel encode, CPU decode).
  - The `compression` key in `TextureImportSettings`, with its sidecar-format default (open question).
  - The `MipChain` layers and normal variants.
  - `TextureCache`.
  - Slot-aware `TextureGpu` keys, and prefetch hints from materials.
  - Docs: [Native libraries](../natives.md).
- [ ] **Phase 3: compressed arrays and the terrain:**
  - `Texture2DArray` holding a `CompressedImage`, and `Texture2DArrayGpu` uploading levels.
  - `TerrainLayerPacker` block assembly and the BC4 height array (or the alternative the owner picks).
  - The `TerrainSplat` shader and set-layout change; the binding budget docs.
  - Packing off the main thread.
  - Docs: [Materials & meshes → TerrainSplatMaterial3D](../materials-and-meshes.md#terrainsplatmaterial3d-adr-0156).
- [ ] **Phase 4: exports cook:**
  - The texture cook in `ExportRunner`'s stage step.
  - `Texture2D` loading cooked slots.
  - `just export-smoke` covering a compressed texture.
  - Docs: [Game export](../game-export.md).
- [ ] When it ships, move this page into `docs/design/` (the `move` rule in `.agents/workflow.md`).

## Open questions

All of these are for the owner.

1. **Encoder dependency.** Which encoder is approved: `mfbcn` over bc7enc_rdo (recommended), Compressonator
   `CMP_Core`, the ISPC `bc7e` (adds ISPC to `natives.yml`), or a managed one? Phase 0's measurements come before the
   final choice.
2. **Ship the encoder in games?** The engine package carries `mfbcn` for development. Should exports prune it, given
   that cooked games only need its decoder for the rare no-BC device?
3. **Terrain height.** A fourth BC4 height array (3.4×, block copies, nothing terrain-specific in exports, 17 sampled
   images in the splat set) or height in BC7 albedo alpha (4×, today's binding, per-material encoding and a terrain
   cook in exports)?
4. **Default.** Should new sidecars (a new `.mfmeta` `format`, as ADR 0255 did for PBR) default to
   `compression: auto`, or stay `none` until a game opts in?
5. **Cache location.** A per-machine cache (recommended, like the tree bakes) or committed `.ktx2` files next to the
   sources, as the issue suggested (no encoder needed on other machines, but the repository grows)?
6. **RAM.** Should compressed `Texture2DArray`s drop their CPU copy after upload? They would then re-read the cache
   on a version change.
7. **ORM format.** BC7 UNORM (recommended, quality) or BC1 (half the memory, visible on smooth roughness gradients)?
8. **Milestone.** Which milestone row does this become, and does phase 1 alone (KTX2 as is) unblock Walkaway enough
   to ship before the encoder is approved?

## Related

- Issue [#263](https://github.com/Mainframe-Games/mainframe-engine/issues/263); #264 (mip streaming under a memory
  budget, toward 8K), which reads the KTX2 levels this writes; #265 (terrains over 2048 m), whose tiles share one
  material's arrays.
- [ADR 0011](../../../memory/decisions/0011-json-scenes-no-binary-bake.md) and
  [ADR 0100](../../../memory/decisions/0100-mobile-strategy.md) (cooked exports, astcenc and etcpak as build tools),
  [ADR 0156](../../../memory/decisions/0156-terrain-splat-material.md) (terrain splat; compression deferred),
  [ADR 0172](../../../memory/decisions/0172-ez-tree-foliage-quality.md) (CPU mips, the tree bake cache),
  [ADR 0183](../../../memory/decisions/0183-async-scene-loading-and-loading-screen.md) (prefetch),
  [ADR 0256](../../../memory/decisions/0256-meshoptimizer-shim-for-generated-lods.md) (native import-time shim pattern).
- [Mobile → Asset pipeline](mobile.md#asset-pipeline), [Terrain](terrain.md), [Native libraries](../natives.md),
  [Asset pipeline](../asset-pipeline.md), [Materials & meshes](../materials-and-meshes.md),
  [GPU resources](../gpu-resources.md), [Game export](../game-export.md), [Jobs](../jobs.md).
