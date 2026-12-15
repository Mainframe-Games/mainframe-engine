---
summary: >-
  Open ocean (G8c.10, G8c.11, #258, ADR 0298): WaterMaterial3D gets 12 Gerstner waves from the wind (normals at every
  distance, displacement up close), hex-tiled ripples, macro variation, Toksvig roughness, foam that holds its coverage
  with distance and surf bands; Ocean3D draws it on a camera-centred clipmap and answers wave-height queries. Every new
  export defaults off; existing water and terrain goldens unchanged.
---

# 2026-12-15: Open ocean

Branch `feature/ocean-water`. Medium work from the approved proposal (`memory/plans/2026-12-15-ocean-water.md`);
supersedes proposal PR #271.

## What changed

- Shaders: `include/ocean_waves.slang` (the wave sum, its parameters in the material block's foliage slots),
  `include/hex_tiling.slang` (moved from `TerrainSplat.vk.frag`), `include/water.slang` (`waterSurface`,
  `waterRipplesOcean`, foam coverage `kFoamCoverage`, surf bands, `RibbonEdgeFoam`), `Water.vk.vert` (displacement, the
  rest-XZ varying `outBase`), the three water fragment shaders read it.
- `WaterMaterial3D`: 12 exports (Waves, Surface, Foam groups), packed by `MaterialParams.From`.
  `WaterTextures.FoamCoverage`.
- `OceanWaves` (CPU replica, `HeightAt` by 8 fixed-point steps), `Ocean3D` (five `MultiMesh` patch variants, skirts on
  outer and hole edges, snapping, level skipping, queries), `SceneTree.ShaderTime`/`ShaderTimePeriod` (advanced by
  `Engine` and `HeadlessHost` before the tick).
- `MultiMeshGpu`: an unchanged instance count rewrites the buffer through the upload queue instead of a new buffer.
- Tests: `OceanWavesTests`, `Ocean3DTests`, `WaterMaterial3DTests` additions; render host scenes `ocean-*` and
  `OceanRenderTests` (13 tests, goldens `ocean_frame0010/20/30` and `ocean-waves_frame0030` on both drivers).
- Docs: `docs/design/water.md` § Open ocean (moved from the proposal, with its changes), `future/water.md` keeps
  G8c.12 only, `materials-and-meshes.md`, README, landing page, AGENTS.md, ADR 0298.

## Decisions

- Questions 2–8 of the proposal take the recommended answers (ADR 0298 lists them): `WindResponse` 0; hex-tiling
  opt-in on both layers; no shallow-water damping; one grid per node following the active camera; public
  `SceneTree.ShaderTime`; `ColumnDepth` = `FallbackDepth`; distance foam ocean-only.
- Four ring variants and a full patch instead of the GPU Gems blocks, fix-ups and trims.

## Dead ends

- **Cracks with outer skirts only.** A coarser ring's inner edge cannot follow the finer level's waves; where it
  stands above, the camera sees under the finer level. The first cracks test missed it: a red clear colour is never
  visible under a procedural sky. A red floor 40 m down under absorbing water shows it; skirts on each ring's hole edge
  fix it (verified: 45–57 red pixels per frame without them, 0 with them).
- **Allocation gate, 616 B/frame.** `MultiMeshGpu` created a new `GpuBuffer` on every transform change, and a variant
  whose count reached 0 lost its render mesh (`GetRenderMesh` returns null), so its GPU mesh was freed and uploaded
  again when it came back. Fixed by the in-place upload and by hiding unused variants.
- **Surf at 2300 m read ≈ 0.** The refraction copy's view depth is fp16 (2 m steps at 2300 m), coarser than a 1.2 m
  surf column. Surf is tested at 70 m; coverage with distance on a `Custom0` foam plane. Follow-up: an fp32 level-0
  depth in the scene copy.
- **Foam coverage 1.46× off with distance.** Thresholding the blend of the two flow samples narrowed its spread;
  thresholding each sample first fixes it. The coverage metric also has to be in linear light (sRGB biased it).
- **Foam under-covered at 2–16 texels per pixel.** The first coverage blend ran from 2 to 16 texels per pixel, but
  thresholding a mip-averaged foam texture already loses coverage at mip 1. CI's lavapipe (480 × 270, so twice the
  footprint) read 7.90 at 5 m against 11.16 at 2300 m. Blending over 1–2 texels per pixel gives 11.08 (scale 1) and
  11.71 (scale 2). Local check before pushing: run `ocean-coverage` with `--scale 1`, lavapipe's size.
- **Tiling metric.** Gerstner waves correlate with themselves (0.56 at 2300 m), so the metric runs with waves off; a
  sun off the vertical biased the wind test's structure tensor (55° instead of 90°); straight down, the glint was too
  small to show today's repeat until roughness 0.25 and a high-pass relative to the local mean.
- **Queries.** Three inversion steps and markers projected at y = 0 put the check off by centimetres; 8 steps and the
  markers' real positions fix it.
- **Performance shortcuts that did not help:** skipping faded ripple layers and stopping the wave loop at the first
  filtered wave changed nothing at 4K from 2300 m (the ripples stay sharp there). Kept: they cost nothing and help at
  lower resolutions.

## Verified

- On the branch merged with `origin/main` (#272–#274): `just build` and Release `-warnaserror -p:CompileShaders=false`
  (0 warnings), `just format-check`, `just shaders` + `just shaders-check` (171 shaders, 0 stale), `just workflow-check`:
  pass. `just test`: 4024 passed, 3 skipped. `just test-render` (moltenvk): 275/275, no missing goldens; existing
  water and terrain goldens unchanged; the four new ocean goldens inspected.
- `OceanGridHasNoCracks` fails with the skirts flattened (45–57 red pixels per frame) and passes with them.
- `just docs-build`: pass.
- Lavapipe in Docker (`just render-tests-linux --filter FullyQualifiedName~OceanRenderTests`): 13/13; foam 11.07 at
  5 m, 11.16 at 2300 m. Its four ocean goldens recorded and inspected.

## Not verified

- No per-pass GPU timing (the host has no water zone). Frame time at 4K, strategy view from 2300 m, MoltenVK
  Release: 14.0 ms today's look, 24.8 ms with the ocean exports (`AntiTiling` and waves about 4.5 ms each); at 1080p
  8.4–9.2 ms either way.
- No `OceanWaves` benchmark in `baseline.json` (recorded on a quiet machine only).
- The human checklist (Walkaway's `IslandView`, the swell's feel, surf reading as surf, TAA, the horizon glint).

## State changes

- G8c (World building): open ocean G8c.10–G8c.11 shipped (#258, ADR 0298); G8c.12 waits for a game.

## Next

- Follow-up: fp32 view depth for level 0 of the water scene copy, so surf bands hold beyond 200 m.
- Walkaway: switch its sea plane to the G8c.10 exports, or to `Ocean3D`, after the next engine release.
