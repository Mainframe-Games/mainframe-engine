---
summary: >-
  GPU block compression (ADR 0301, #263): `.mfmeta` `compression` (BC7/BC5/BC4 by slot), `mfbcn` over bc7enc_rdo,
  KTX2 loaded as stored, a per-machine cache, compressed terrain layer arrays with a BC4 height array, and an export cook.
---

# 2026-12-15: GPU block compression and KTX2

Branch `feature/texture-compression` (proposal PR #270, issue #263 from Walkaway). Large work: the proposal's phases
0–4, one commit per phase. Design: `docs/design/texture-compression.md`; decision: ADR 0301.

## What changed

- Phase 0/1: `FormatInfo` block helpers, `CompressedImage`, `Ktx2` (pure C#, no supercompression), stored-level uploads
  (`UploadQueue.UploadImageLevels`, `GpuTexture.CreateFromLevels`), `textureCompressionBC` enabled,
  `IVulkanContext.SupportsSampledFormat`, CPU decode when a format is missing, `.ktx2` in `TextureImporter`,
  `unpackNormal` in every normal-map read.
- Phase 2: `Native/Bcn` (`mfbcn` over bc7enc_rdo, submodule at b9438627; osx binaries built locally),
  `TextureCompression` (CPU mips, block rows on the job workers, alpha-test weighting), `.mfmeta` `compression`,
  `TextureSlot`, uploads keyed by (texture, colour space, slot), `TextureCache` in the user cache folder, encodes
  started during scene loads (`ImagePrefetch.DeferEncode`).
- Phase 3: `Texture2DArray` from a `CompressedImage`; `TerrainLayerPacker.PackCompressed` (BC7/BC5/BC7/BC4 height,
  blocks copied from each texture's own chain, on the thread pool); the splat set's binding 7 and
  `TerrainSplatParams.Options.y`.
- Phase 4: `TextureCook` in the export's stage (`<image>.<slot>.ktx2`, source removed, `.mfmeta` kept;
  `AssetDatabase.Scan` indexes cooked sources); the Demo's checker texture asks for `compression: auto`.
- Docs: the proposal moved to `docs/design/texture-compression.md` with Changes from the proposal; asset pipeline,
  materials and meshes, terrain, GPU resources, natives, game export, mobile; THIRD_PARTY_NOTICES; README and landing
  page; AGENTS.md.

## Decisions

- The proposal's recommended answers for every open question (listed in the design doc and the PR).
- RGBA8 terrains keep height in the albedo alpha (a shader flag), so their memory and look do not change.
- `MFBCN_ALPHA_TEST` (alpha weight ×64) and moving alphas 8 units off the cutoff: without them BC7 lost 40 % of a
  cut-out texture's coverage at small levels.

## Dead ends

- A broadcast-swizzled image view for the RGBA8 height (albedo.a → .r): MoltenVK's portability subset has no
  image-view swizzle (validation error), so the shader picks the channel from a uniform instead.
- Alpha weight ×16: not enough to keep coverage; ×64 and ×256 both pass.
- Allocation gates failing in the full render suite: not this change. Bisected (baseline, each phase, origin/main all
  pass alone); the merged tree passes all 50 alone. They fail only while Docker's lavapipe run loads the machine.

## Verified

- Phase 0 (M5, MoltenVK and KosmicKrisp report BC): 2K BC7 in 0.9–1.4 s on 10 workers, 43.7–50.3 dB; BC5 21 ms;
  BC4 6 ms. Crops indistinguishable.
- New render tests: `texture-compression` (golden), `texture-compression-decode` (CPU fallback),
  `terrain-splat-compressed` (golden; 53.9 dB against the RGBA8 terrain golden).
- After merging origin/main (#272, #274): `just build`, Release `-warnaserror -p:CompileShaders=false`, `just test`
  (4056 passed, 3 skipped), `just test-render` on moltenvk (262/263; the TAAU resize test failed under load and passed
  twice alone), `just format-check`, `just shaders-check`, `just workflow-check`.
- Lavapipe (Docker): the affected tests pass with the new goldens. The foliage goldens (forest-mini, tree-clusters,
  tree-wind, tree-forest-g8e) were re-recorded on both drivers for `unpackNormal` (inspected: leaves a little flatter).
- `just export-smoke`: 12 scenes from the pack, `basic_3d` with the cooked checker at RMSE 0. It first found the cooked
  texture missing through model imports (fixed: `Texture2D.IsCookedSource`).

## Not verified

- Windows and Linux: no `mfbcn` binary yet (needs a `natives.yml` run), so they keep RGBA8 there. The lavapipe goldens
  of `texture-compression` and `terrain-splat-compressed` are that RGBA8 path; once linux-x64 has `mfbcn` they need
  recording again (BC7 there).
- Lavapipe's BC support (`textureCompressionBC`): not observed, since without `mfbcn` there is nothing to upload as BC
  on Linux.

## State changes

- None for `docs/milestones.md` (no row; the owner places #263). `current-state.md`: GPU block compression (BC7/BC5/BC4,
  KTX2, terrain arrays, export cook) shipped, ADR 0301; `mfbcn` binaries for win-x64 and linux-x64 pending
  (`natives.yml`).

## Next

- Run `natives.yml` on the branch and commit `natives-all` (every component's binaries: `Native/CMakeLists.txt` changed).
- Walkaway: set `compression: auto` on its terrain layers and models after the engine release.
- Texture streaming (#264) reads `Ktx2.ReadHeader` level offsets.
