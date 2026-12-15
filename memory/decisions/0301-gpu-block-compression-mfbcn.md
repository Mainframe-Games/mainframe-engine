# ADR 0301 — GPU block compression (BC7/BC5/BC4) through `mfbcn`, KTX2 loaded as stored

- **Date:** 2026-12-15
- **Status:** accepted
- **Milestone:** none yet (game-pulled, ADR 0290: Walkaway, issue #263); the owner places it
- **Docs:** docs/design/texture-compression.md, docs/design/natives.md, docs/design/game-export.md#texture-cook

## Context

Every texture reached the GPU as RGBA8, mips blitted on the GPU. Walkaway's terrain (six Poly Haven 2K layers in three
RGBA8 arrays) costs 384 MiB of GPU memory, 1.5 GiB at 4K. The engine had no encoder, no container for compressed
data and did not enable `textureCompressionBC`. The proposal (#270) listed the encoder options and open questions; the
owner approved an in-house native shim over bc7enc_rdo before the work started, with Compressonator's `CMP_Core` as the
fallback if bc7enc's 4-mode BC7 looked visibly worse.

## Decision

- **Encoder:** `Native/Bcn` builds `mfbcn` over bc7enc_rdo's portable `bc7enc`, `rgbcx` and `bc7decomp` (submodule,
  MIT; its Apache-2.0 `bc7e.ispc` is not built), like `mfmeshopt` (ADR 0256): our C ABI (`mfbcn_encode`/`_decode` by
  block rows, BC1/BC3/BC4/BC5/BC7, flags for perceptual error and alpha-tested textures), export lists, a CTest smoke
  test and a `natives.lock` component. The managed side (`TextureCompression`) encodes over block rows on the job
  workers. Phase 0 on the M5: a 2K BC7 map in 0.9–1.4 s on 10 workers at uber level 1, 43.7–50.3 dB, crops
  indistinguishable from the source, so bc7enc was kept.
- **Opt-in per texture:** `.mfmeta` `compression`: `none` (default), `auto`, `bc7`, `bc5`, `bc4`, resolved per slot
  (albedo BC7 sRGB, normal BC5, data BC7 UNORM; canvas always RGBA8). Mips are built on the CPU first.
- **KTX2** (pure C#, no supercompression) loads as stored; it is also the cache and export format.
- **Normal maps** are read with `unpackNormal` (z from x and y), so BC5 and RGBA8 read alike.
- **Device support:** `textureCompressionBC` is enabled when present; a device without a format skips encodes and
  decodes stored blocks on the CPU.
- **Per-machine cache** next to the pipeline cache (`TextureCache`), keyed on the source and settings.
- **Terrain:** a fourth BC4 height array; the three other arrays copy each layer texture's blocks when its size is the
  layer size times a power of two; packing on the thread pool. RGBA8 terrains keep height in the albedo's alpha.
- **Exports cook** `<image>.<slot>.ktx2` per used slot and drop the source; exports keep `mfbcn` (its decoder covers
  devices without BC and slots the cook missed).
- **Open questions** took the proposal's recommendations: compressed arrays keep their compressed chain in RAM; ORM in
  BC7 UNORM.

## Ruled out

- Compressonator `CMP_Core`: all BC7 modes, but a larger tree; not needed after phase 0's quality check.
- The ISPC `bc7e` and Intel's ISPC compressor: ISPC on every CI leg; the latter lacks BC5.
- Basis Universal / UASTC: below direct BC7 quality on desktop, and mobile already chose astcenc (ADR 0100).
- libktx: the KTX2 subset is a few hundred lines of C#.
- A managed encoder (BCnEncoder.NET or a port): a new package, slower BC7, unknown trim/AOT status.
- Height in BC7 albedo alpha: 4× instead of 3.4×, but every albedo layer would be a per-material packed image with no
  blocks to copy, and exports would need a terrain cook.
- Committed `.ktx2` files next to sources: hundreds of MB in LFS; every machine can encode.
- `compression: auto` as a new sidecar format's default: games opt in until the cost is known on Windows and Linux.

## Consequences

- One more native component to rebuild on three OSes. Adding it changed `Native/CMakeLists.txt`, an input of every
  component, so `natives.lock` verification flags every binary until a `natives.yml` run refreshes all RIDs; this PR
  commits only the macOS build (local), so Windows and Linux stay RGBA8 (with a warning) until then.
- The terrain splat set has a fifth image (15 sampled images in the fragment stage with sets 0 and 1).
- `Texture2D` and the mesh renderer know slots: uploads are keyed by texture, colour space and slot.
- An export of a project with compressed textures ships no source images for them; a texture used in a slot no scene
  names is re-encoded on the player's machine with a warning.
