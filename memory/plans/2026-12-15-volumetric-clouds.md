# Plan: Clouds and cloud shadows on the physical sky

**Status:** done
**Docs:** [Clouds](../../docs/rendering/clouds.md) (the proposal of PR #266 moved there, its recommended answers taken),
[Sky](../../docs/rendering/sky.md), [Lighting](../../docs/rendering/lighting.md),
[Post-processing → Volumetric fog](../../docs/rendering/post-processing.md#volumetric-fog),
[Rendering features → Binding budget](../../docs/rendering/rendering-features.md#binding-budget)
**Started:** 2026-12-15

## Goal

A physical sky draws a cloud layer whose coverage a game animates from clear to overcast (#257). The clouds shadow
every directional light on every lit surface and in the volumetric fog, go into the sky's lighting capture, and drift
with the wind. Two tiers share one cloud field: the Layer tier in the sky shader (phase 1) and a quarter-resolution
Volumetric tier with temporal reprojection (phase 2, the default).

## Not in scope

- Phase 3 (the volume's shadow map, the light-shaft mask, `CloudWeatherMap`) and the proposal's non-goals.

## Changes from the proposal decided here

- **No weather-noise texture in set 0.** The fragment stage's image budget is 14 of 16 today and the SSR work (#259)
  takes bindings 10 and 11, both images: a cloud texture would make 17 (Android baseline). The 2D field is computed
  in `include/clouds.slang` (tiling value-noise FBM from an integer hash, three octaves) wherever set 0 is read: the lit
  shaders, the sky and the capture. Its C# mirror `CloudField` is the same arithmetic. The Volumetric tier bakes the
  same field into a 2D texture in its own set (with a 64³ detail volume), so the tiers still share one field.
- `FrameData` grows by six `float4`s (720 → 816 bytes), appended after the terrain rows: layer, field, sun illuminance
  + tier flag, sun direction, moon illuminance, moon direction.
- The moon's cloud light comes from `Sky.CloudMoonIlluminance`, a runtime property `DayNightCycle` sets beside
  `MoonColor` (no lookup of "the world's second light").

## Steps

Phase 1:

- [x] 1. `Sky` "Clouds" exports and runtime `CloudOffset`/`CloudMoonIlluminance`; `WorldEnvironment.OnProcess`
  integrates the offset; the six rows in `FrameEnvironment`, `FrameData` and `frame.slang`. Verified by:
  `CloudSettingsTests` (defaults off and zero, only physical packs, sizes and offsets), `CloudMotionTests`.
- [x] 2. `include/clouds.slang` and `CloudField` (noise, coverage remap, density, shadow). Verified by: `CloudFieldTests`
  (remap, covered fraction ≈ coverage, low-sun clamp, above-layer fade, tiling).
- [x] 3. The layer in `Sky.Physical.vk.frag` (sphere hit, opacity, sun/moon/ambient light, distance fade, hidden from
  above). Verified by: the `clouds` render scene's colour checks and goldens.
- [x] 4. `cloudShadow` in `lights.slang` (Blinn-Phong and PBR loops), `foliage_lighting.slang`, `water.slang`, the
  water bed/spray/waterfall suns and `VolumetricFogMarch`. Verified by: `CloudShadowTests` (overcast, no shadow maps,
  moonlight, fog, shader vs `CloudField`).
- [x] 5. The capture: cloud rows in `SkyRadiance`'s face blocks and the bake key with the quantized offset. Verified by:
  `CloudLayerTests.DriftRebakesTheCaptureSparingly`, the overcast ambient check, a key unit test.
- [x] 6. `clouds` render scene, goldens (moltenvk), allocation gate. Verified by: `just test-render` filtered, PNGs
  inspected.
- [x] 7. Demo scene with a coverage slider; docs (`sky.md`, `lighting.md`; the design page itself lands with phase 2). Commit phase 1.

Phase 2:

- [x] 8. `VolumetricCloudsEffect` (march ¼ res, the fog's temporal and composite), baked field texture at set 0 binding 12, the fog's 32³ detail
  volume; `PostEffectOrder.VolumetricClouds` = 40; GPU zone; `RenderServer.CloudQuality`/`VolumetricCloudsGpuMilliseconds`.
  Verified by: `VolumetricCloudsTests` (the `clouds-volumetric` scene: goldens, above, inside, tiers, convergence, 0 B).
- [x] 9. `rendering.cloudQuality` in `project.mfproj`, applied by `GameHost`. Verified by:
  `CloudSettingsTests.TheCloudQualitySettingRoundTrips`.
- [x] 10. Costs measured with `--profile` on the M5 at 3024 × 1898; ADR 0297; the design page moved into
  `docs/design/` with "Changes from the proposal"; landing page and README. Commit phase 2.
- [x] 11. Gates; PR.

## Done when

- Every scenario in the proposal's phase 1 and 2 lists has a passing test.
- The gates in `.agents/workflow.md` pass.
- The PR lists the measured costs and every open-question answer taken.

## Open questions

- The proposal's, answered with its recommendations (listed in the PR for the owner).
