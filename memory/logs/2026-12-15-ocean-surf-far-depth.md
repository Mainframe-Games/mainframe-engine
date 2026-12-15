---
summary: >-
  The water scene copy keeps level 0's view depth in fp32 (an R32F image, the copy pass's second target, set 3 binding
  1 as a sampled image without a sampler), and surf bands are filtered over the pixel's footprint, so the open
  ocean's surf holds up from 70 m to 2300 m (ADR 0298 follow-up). The `ocean` goldens were re-recorded; the other
  water goldens did not move.
---

# 2026-12-15: Ocean surf beyond 200 m

Branch `feature/ocean-surf-far-depth`, on `main` after #277. Small follow-up of the open ocean (#277, ADR 0298, `Next`
of `2026-12-15-ocean-water.md`).

## What changed

- `WaterSceneTextures`: an `R32_SFLOAT` image at level 0's size; level 0 is drawn by its own two-attachment render pass
  (chain level 0 + the fp32 depth); `WaterSet` binding 1 points at it. `PipelineState.ColorAttachments` (default 1)
  lets `PipelineBuilder` build the copy's MRT pipeline.
- `MeshRenderer.Water`: set 3 gains binding 1 (`SampledImage`); the fallback set points it at the white 1×1.
- Shaders: `Water/SceneCopy` writes `SV_Target1`; `include/water_scene.slang` declares `sceneDepth0` and
  `sceneDepthAt(p, 0)` reads it; `WaterScene.vk.frag` takes the column and the bent lookup's depth from it (spray's
  soft edge too, through `sceneDepthAt`). The chain's alpha stays fp16 for the coarser levels (SSR).
- `include/water.slang`: `waterFoam` splits out `waterFoamFromMask`; where the band phase changes by more than 0.1
  across a pixel, 16 stratified phases across it (a period at most) are averaged, each one's foam. Paths without surf
  compute what they did; the coverage blend is #277's final one (`smoothstep(0, 1, log2 texels)`).
- `ocean-surf`: frames 21-31 straight above the reef at 70 m (ten band phases with foam, one without) and 40-59 at
  2300 m (ten pairs with and without foam, the camera 0.8 m further along X each pair); `CheckSurf` compares the mean
  brightening over the pixels whose centres see x 30-75 m (`OceanMetrics.FoamAmountByCentres`), ±25 %.
- Docs: `water.md` (copy, bindings, Surf distance, Not yet, tests), `materials-and-meshes.md` (binding budget), ADR
  0298's consequences.

## Decisions

- A sampled image without a sampler: one more image in the water-scene fragment stage, no more samplers (MoltenVK's
  16-sampler limit is the one that binds).
- The far check uses the mean brightening (as `CheckCoverage`), not a thresholded share: at 8 m per pixel each pixel
  mixes foam and water.
- Filtering the bands was needed as well as the fp32 depth: at 8 m per pixel (lavapipe's 480 × 270; MoltenVK renders
  the host at 960 × 540 on a HiDPI display) a band about 1 m wide, 5-8 m apart, lands in the few pixels whose centres
  fall on it. The foam, not the mask, is averaged: the coverage curve is convex.

## Dead ends

- fp32 depth alone: MoltenVK matched (0.21 vs 0.21) by luck: frames 30 and 40 differed in 12 pixels. Lavapipe gave 0.22
  vs 0.08.
- Measuring over x 41-64 m with `FoamAmount`: at 3 pixels across, pixels straddling the window's edge diluted the
  mean; a single band phase at 70 m and a single camera position at 2300 m each moved the result by 30-40 %. Hence
  pixel centres, ten phases, ten sub-pixel offsets, and a camera straight above the reef (an oblique view's Fresnel
  brightened the water under the foam).

## Verified

- Reef surf mean brightening, 70 m → 2300 m: 0.18 → 0.20 on MoltenVK (960 × 540; 0.16 at 480 × 270) and 0.18 → 0.16 on
  lavapipe (Docker). With the fp16 depth: 0.23 → 0.00; with unfiltered bands: 0.18 → 0.12 and 0.32.
- On `main` after #277: `just build`, Release `-warnaserror -p:CompileShaders=false`, `just format-check`,
  `just shaders-check`, `just workflow-check`: pass. `just test`: 4055 passed, 3 skipped. `just test-render`
  (MoltenVK): 278/279, the failure `ocean`'s golden (a pointer left by the rebase), then the ocean and water render
  tests 23/23 with the re-recorded goldens. Lavapipe (`build/linux/run.sh render`, water, ocean and
  post tests): 38/38, twice, every compared frame with a golden.
- The re-recorded `ocean` goldens (both drivers) inspected against `main`'s: differences only over the surf (0.04 to
  0.19 % of pixels beyond ±4): continuous bands instead of the fp16 depth's steps.
- After merging `main` with clouds (#278) and block compression (#280): the same seven gates pass; `just test` 4123
  passed, 3 skipped; `just test-render` (MoltenVK) 297/298, the failure `water-fall` frame 30 (0.54 % > 0.5 %: river
  glints and foam specks moved with the fp32 depth), re-recorded and inspected (no visible change), then passing.
  Lavapipe, water, ocean and post tests: 38/38, every compared frame with a golden.
- Binding budget: the water-scene fragment stage is 17 sampled images and 13 samplers, counted as
  `FragmentStageStaysWithinTheBindingBudget` does (mesh 15 + copy 2). It is within MoltenVK's limits but one image over
  the Android baseline's 16, because of the cloud field (#278) together with the fp32 depth. The binding redesign after
  SSR is to bring it back.

## Not verified

- Visual quality on real hardware at the strategy camera (Walkaway).

## State changes

- None.

## Next

- None.
