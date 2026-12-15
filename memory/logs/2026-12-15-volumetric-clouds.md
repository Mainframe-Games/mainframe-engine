---
summary: >-
  Clouds and cloud shadows on the physical sky (#257, ADR 0297): Sky.Cloud* exports, one baked cloud field at set 0
  binding 12, cloud shadows as their own factor on every directional light, the Layer tier in the sky shader and the
  capture, the Volumetric tier (a quarter-resolution march blended into the scene colour), rendering.cloudQuality, the
  Demo's Sky & Clouds scene. Cost targets missed on a shared GPU; measured numbers in docs/design/clouds.md#cost.
---

# 2026-12-15: Volumetric clouds and cloud shadows

Branch `claude/volumetric-clouds-0a0373` (cut from `feature/proposal-volumetric-clouds`, proposal PR #266). Plan:
`memory/plans/2026-12-15-volumetric-clouds.md`. Phases 1 and 2 of the proposal; phase 3 skipped.

## What changed

- Phase 1 (fad031db): `Sky` "Clouds" exports, `CloudOffset` integrated by `WorldEnvironment.OnProcess`,
  `CloudMoonIlluminance` set by `DayNightCycle`; `CloudField` + `include/clouds.slang`; six `FrameData` rows (816 B);
  `layerClouds` in `Sky.Physical.vk.frag`; `cloudShadow` in `lights.slang`, `foliage_lighting.slang`, `water.slang`,
  `WaterScene`, `Spray`, `VolumetricFogMarch`; the capture's cloud rows and bake key; the `clouds` render scene; the
  Demo's `sky_clouds` scene; `sky.md` and `lighting.md`.
- Phase 2: `VolumetricCloudsEffect` (march, the fog's temporal pass, a blending composite,
  `BlendMode.PremultipliedKeepAlpha`); the field baked into a 512² `R16_UNORM` texture at set 0 binding 12 (a combined
  image sampler) for every tier; `rendering.cloudQuality` → `RenderServer.CloudQuality`; `Format.R16Unorm` in
  `FormatInfo`; the `clouds-volumetric` scene and `VolumetricCloudsTests`; ADR 0297; `docs/design/clouds.md` (the
  proposal moved there with "Changes from the proposal"); README, landing page (a Clouds card, the Showcase entry, the
  `cloud` icon), AGENTS.md.

## Decisions

- The proposal's recommended answers, all taken: flat `Cloud*` exports on `Sky`; `WindDirection` + `CloudWindSpeed`;
  the atmosphere's altitude unchanged; `Volumetric` the default tier; the 1.5 ms target accepted; clouds lit by the
  cycle's moon; a G6.7 row under Rendering.
- Binding 12, not 10 (the screen-space reflections own 10–11).
- The field baked, not computed: the procedural noise measured about 3 ms in the sky and 1.5 ms of shadow at
  3024 × 1898.
- A combined image sampler, not a sampled image read with four loads: half the cost; samplers at 12 of 16 (13 on
  terrain). The screen-space reflections' binding 10 is a sampled image without a sampler, so with both merged the mesh
  layout is at 16 sampled images and 12 samplers.

## Dead ends

- Four `Load`s and a manual bilinear blend for the field (to save a sampler): +1.3–1.5 ms in the scene pass against
  +0.87 ms with a hardware tap.
- A cheaper one-multiply hash for the procedural noise: still about 3 ms; the cost was the octaves, not the hash.
- The fog's composite + `CopyToSceneColor` for the clouds: the composite alone measured 1.8 ms; blending into the scene
  colour and two early-outs brought it to 1.2 ms.
- Measuring with the `--profile` averages while other sessions ran render tests: a zone's mean doubled from run to run.
  A temporary probe patch (per-zone min / p10 / p50 over 500 frames, not committed) gave stable numbers.
- A 1344 B allocation in the first Volumetric allocation run: never reproduced in nine later runs (instrumented and
  not), so it was a contended run, not the clouds.

## Verified

- Render tests: `Cloud*` 16/16 (goldens `clouds_frame0010–0012` and `clouds-volumetric_frame0010–0012`, inspected:
  white noon clouds, red sunset, moonlit night), both allocation gates 0 B, validation clean.
- Unit tests: `Rendering.Cloud*` 18/18, the binding budget test (15 images / 12 samplers; terrain 15 / 13).
- Demo.Tests 147/147; `just l10n-check`.
- The gates: see the PR.

## Not verified

- The cost on a quiet machine: every measurement shared the GPU with other sessions' render runs.
- Lavapipe goldens (CI records them).
- The proposal's human checklist (repeated in the PR): the look at native resolution, a storm animated to overcast, the
  re-bake pop, ghosting under fast camera turns.

## State changes

- `docs/milestones.md` → Rendering, add a row after G6: "| G6.7 Clouds and cloud shadows on the physical sky: a cloud
  layer animated from clear to overcast, Volumetric (a quarter-resolution march) and Layer tiers, shadows on every
  directional light, clouds in the sky's lighting capture | ✅ (ADR 0297) |" and a link to `design/clouds.md` in its Design doc column.
- `memory/context/current-state.md`: Rendering, add "Clouds (ADR 0297): `Sky.Cloud*` on the physical sky, the baked
  field at set 0 binding 12, `rendering.cloudQuality` (Volumetric default, Layer); cost targets missed on a shared GPU
  (`docs/design/clouds.md#cost`)."

## Next

- Re-measure the cost table on a quiet M5 (`--profile --size 3024x1898` on `clouds` 0/4 and `clouds-volumetric` 0).
- If Walkaway's budget needs it: a `Medium` cloud tier (⅛ resolution) and a half-resolution composite.
- After #259 merges: the budget test's counts (both PRs change them) and the 16th sampled image.
