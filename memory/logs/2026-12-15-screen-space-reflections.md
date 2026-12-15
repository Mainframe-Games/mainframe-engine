---
summary: >-
  SSR (#259, ADR 0299): water traces a full Hi-Z chain to the screen edge with a back-face test
  (rendering.waterSsrMaxDistance caps it); opt-in opaque PBR SSR per world on one set 0 image (binding 10).
---

# 2026-12-15: Screen-space reflections

Branch `feature/ssr`. Proposal: PR #269, moved to [Screen-space reflections](../../docs/design/screen-space-reflections.md).

## What changed

- Phase 1: `rendering.waterSsrMaxDistance` (`RenderServer.WaterSsrMaxDistance`) and the `water-ssr-far` diagnosis
  (260 m and 1000 m, 20° and 48°). The `WaterSsrQuality` comment says 28 + 6 now (then the budgets).
- Phase 2: `include/hiz.slang` `hizTrace` (generic `IHizDepth`), the water copy a full chain (refraction still over 6
  levels), the back-face test in place of `facing`, tiers as budgets (Low 32, High 64), the cap 0 = the screen edge.
  `water-fall` golden re-recorded.
- Phase 3: `PostProcessProfile.SsrEnabled`/`SsrRoughnessCutoff`/`SsrMaxDistance`; `ScreenSpaceReflections`,
  `SsrPyramidEffect` (AfterPrepass 300), `SsrHistoryEffect` (BeforeTonemap 60), on main views and post-processed
  sub-viewports; set 0 binding 10; `FrameData` +32 bytes (848 with the clouds); `include/ssr.slang` behind `MF_SCREEN_REFLECTIONS`
  (`Mesh.vk.frag`, spatial surface shaders); `BlendMode.AlphaOnly`/`RgbOnly`; `RenderServer.SsrGpuMilliseconds`.
  New `ssr-opaque` render scene and `SsrOpaqueTests`.
- Half-resolution trace (the owner's choice after the inline trace missed its cost): `SsrTraceEffect` (AfterPrepass
  310, `Post/SsrTrace`, normal from the prepass depth) writes layer 1 of the chain, now a two-layer array at the same
  binding; `Post/SsrResolveDown` box-filters it; `ssr.slang` upsamples it with depth-aware weights. `ssr-opaque`
  golden re-recorded.

## Decisions

- [ADR 0299](../decisions/0299-hi-z-screen-space-reflections.md). Open questions took the proposal's answers (SSR,
  last frame's colour, screen edge, keep `waterSsr`, one PR, no Fresnel boost).
- One combined image at binding 10, not two: refracting water would have reached 17 sampled images.
- The owner chose a half-resolution trace in its own pass over the inline one (5.5–7.5 ms); its normal comes from depth.
- After the clouds' binding 12 (#278), refracting water and terrain splat bind a lean set 0 without bindings 7 and 10 (terrain macro, SSR): water stays at 16 images with #281's fp32 depth, terrain at 15 with #280's height array.
- `ssr-opaque` sets the High tier: Low's grazing near-camera misses are noise-dependent.

## Dead ends

- The history pass first used `BlendMode.ColorOnly` (a blend with a zero factor): the new image's NaN stayed through
  it and showed as a hatch. A colour write mask (`RgbOnly`) fixed it.
- Opaque rays hit their own surface in the first cells; a fixed start offset only moved the hit to the next cell at
  grazing angles. `passBackFaces` (pass crossings whose rebuilt normal faces along the ray) fixed it.
- The half-resolution trace first rebuilt its normal from the half-float chain: rows of the floor missed (banding).
  The full-precision prepass depth fixed it.
- The sub-viewport check first read its capture in the frame it was requested: the read-back arrives a few frames
  later.

## State changes

- `docs/milestones.md`: none (issue #259 has no milestone row).
- `current-state.md`: screen-space reflections shipped (ADR 0299): water's Hi-Z trace to the screen edge with a back-face
  test, `rendering.waterSsrMaxDistance`, opt-in opaque PBR SSR (`PostProcessProfile.SsrEnabled`), traced at half
  resolution (1.55–1.85 ms on the M5, target 1.0 ms).

## Next

- The half-resolution trace is still over its 1.0 ms target: a lower budget or a coarser start level are the next
  levers, if a game needs them.

## Verified

- `just build`, the Release `-warnaserror` build, `just format-check`, `just shaders` + `just shaders-check` (every
  committed `.spv`, `shaders.lock` and surface shader rebuilt), `just workflow-check`, `just docs-build`.
- `just test`: 4046 passed, 3 skipped (one run failed `LightProbeTests.FoliageLeavesPassTheirTranslucencyToTheBake`
  once; it passed alone and on the rerun; it is older than this work).
- `just test-render` on MoltenVK: 276 passed (an earlier run under load 32 failed three allocation gates at 696–808 B;
  they passed alone).
- Lavapipe (`build/linux/run.sh render`, water and SSR tests): 20 passed; `water-fall` and `ssr-opaque` goldens
  recorded there and inspected.
- Costs measured on the M5 (`docs/design/screen-space-reflections.md#cost`): the half-resolution trace is 1.55–1.85 ms
  (target 1.0 ms; all of opaque SSR +0.2–0.25 ms over off after the merges; the inline trace was 5.5–7.5 ms); with SSR off, nothing measurable is left compiled in.
