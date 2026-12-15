# Plan: Physical glow mode (#260)

**Status:** done, see [log](../logs/2026-12-15-physical-glow.md)
**Docs:** [color pipeline](../../docs/design/color-pipeline.md), [ADR 0295](../decisions/0295-physical-glow-mode.md)
**Started:** 2026-12-15

## Goal

A threshold-free, energy-conserving bloom mode on the glow (Jimenez's mip chain, weight ~0.04, before the tonemap),
stable under auto exposure, documented next to the glow, 0 B per frame.

## Not in scope

- A separate bloom effect or new shaders: `GlowQuality.High` is already the Jimenez chain.
- Per-level weights or a scatter setting for the physical mode.

## Steps

- [x] `GlowMode`, `GlowPhysicalIntensity`, `PostProcessSettings.WithResolvedGlow()`; the profile's exports. Verified by:
      `PostProcessSettingsTests.PhysicalGlowResolves…`, `PostProcessProfileTests` (exported members).
- [x] The render server resolves the root view's and sub-viewports' settings. Verified by: the render tests below.
- [x] `GlowScene` counts 6–9 and `GlowTests.PhysicalGlow*` (bloom, × 16 stability, mid-bright halo, 0 B); golden
      `glow-physical_frame0006.png` inspected. Verified by: `just test-render`.
- [x] Docs (`color-pipeline.md`, `post-processing.md`, README, landing), ADR 0295. Verified by: `just workflow-check`.
- [x] Gates, log, PR.

## Done when

- The new tests pass, every existing golden passes unchanged, all gates in `.agents/workflow.md` pass and a PR is open.

## Open questions

- None blocking; see the PR.
