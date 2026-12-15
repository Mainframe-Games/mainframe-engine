---
summary: >-
  GlowMode.Physical (#260, ADR 0295): a threshold-free, energy-conserving bloom as a mode of the glow — the High
  (Jimenez) chain over all seven levels at equal weight, mixed in at GlowPhysicalIntensity (0.04) before the tonemap,
  built from the exposed image so it holds under auto exposure. No shader changes.
---

# 2026-12-15: Physical glow mode

Branch `feature/bloom-threshold-free`. Medium; plan `memory/plans/2026-12-15-physical-glow.md`.

## What changed

- `GlowMode { Threshold, Physical }` and `GlowPhysicalIntensity` (0.04) on `PostProcessSettings` and
  `PostProcessProfile` (exported, in `MovedPropertyNames`).
- `PostProcessSettings.WithResolvedGlow()`: Physical → `GlowQuality.High`, `GlowBloom` 1, cap `float.MaxValue`, strength
  1, levels 1..7 at 1 normalised, `GlowBlendMode.Mix` at the intensity. `RenderServer` applies it in `RootPostProcess`
  and for post-processed sub-viewports; `GlowEffect` and the tonemaps are unchanged.
- `GlowScene` counts 6–9, `GlowTests.PhysicalGlowBloomsEverythingALittleAndHoldsUnderAutoExposure` and
  `PhysicalGlowAllocatesNothingPerFrame`; golden `moltenvk/glow-physical_frame0006.png`. Unit tests in
  `PostProcessSettingsTests`.
- Docs: `color-pipeline.md` (Glow mode: physical bloom, tests), `post-processing.md` (the profile), README and the
  landing page's post-processing line. ADR 0295.

## Decisions

- ADR 0295: a mode resolved to existing settings, not a parallel effect; the High chain already is Jimenez's.

## Dead ends

- None. Gotcha: `Gates.AssertMatchesGolden` names the golden after the scene and frame, so a second golden of the same
  scene and frame must pass `goldenFile` (and is then copied from `new-goldens/` by hand, as `glow-map` was); the first
  `UPDATE_GOLDENS=1` run overwrote `glow_frame0006.png` until that was fixed (restored from git).

## Verified

- Measured (moltenvk, 640 × 480): bloom gain beside the emitter 42 codes, far corner 0.9; the scene × 16 under auto
  exposure within 0.7 codes at the emitter, beside it and far away; beside the dim square 2.1 codes (asserted ≤ 3).
- Gates: see the PR.

## Not verified

- No `lavapipe` golden for `glow-physical_frame0006.png`: Docker was not running here, so CI's lavapipe job warns and
  skips that comparison (its other checks run). Record it with `just render-tests-linux`.
- Not tried in Walkaway itself (needs an engine release).

## State changes

- None (no milestone row; feature from a game issue).

## Next

- Walkaway: after the next release, `GlowEnabled = true, GlowMode = GlowMode.Physical` and drop the threshold workaround.
