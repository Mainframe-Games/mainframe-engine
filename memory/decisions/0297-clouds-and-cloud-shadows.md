# ADR 0297 — Clouds on the physical sky: one baked field, two tiers, the shadow as its own factor

- **Date:** 2026-12-15
- **Status:** accepted
- **Docs:** docs/rendering/clouds.md, docs/rendering/sky.md#clouds-adr-0297, docs/rendering/lighting.md

## Context

The physical sky (ADR 0154) had no clouds, and nothing in the engine could stand in for them. Walkaway
(`Mainframe-Games/solarpunk-colonysim#12`, engine issue #257) runs the physical sky with a day/night cycle (ADR 0292)
over an archipelago seen from a high strategy camera, and its storm could only thicken the fog and dim the sun. It asked
for clouds a game animates from clear to overcast, lit by the sun and the moon, whose shadows move over the ground, and
that work from the ground and from 2000 m above them. The proposal (PR #266, `docs/design/future/volumetric-clouds.md`,
now `docs/rendering/clouds.md`) took two tiers and a shared field; the owner's brief took its recommended answers and set
the cost targets: the Layer tier ≤ 0.1 ms in the sky and ≤ 0.1 ms of shadow, the Volumetric tier ≤ 1.5 ms, on the M5 at
3024 × 1898.

Facts of the engine that shaped it:

- The sky's lighting capture runs only the sky's fragment shader, and `SkyParams` (the sky's push constants) is full at
  128 B. Cloud inputs had to come from set 0, which the capture's six sets share.
- The lit shaders call the shadow-map function only when the view has shadow maps, then scale it by the light's
  `ShadowOpacity`. A cloud shadow folded into it would vanish without shadow maps and at opacity 0.
- The fragment stage's binding budget (ADR 0285; MoltenVK and the Android 2022 baseline: 16 samplers and 16 sampled
  images) had 11 samplers and 14 images in the mesh layout. Set-0 bindings 10–11 belong to the screen-space reflections
  (#259).
- The volumetric fog (ADRs 0171, 0276) already has a quarter-resolution march, a temporal pass and a depth-aware
  composite.

## Decision

1. **One field, baked.** The clouds are one layer whose density at a world XZ is a coverage remap of a tiling noise
   (three octaves of value noise, `CloudField.Noise`), scaled by `Sky.CloudScale` and drifted by `Sky.CloudOffset`. The
   noise is baked once per process over one period into a 512² `R16_UNORM` texture, bound at **set 0, binding 12** with
   a linear, repeating sampler, and read with one hardware bilinear tap (`cloudFieldAt`, mirrored by
   `CloudField.Sample`). The sky, every shadow and the march read it; `CloudField` is its C# mirror and a render test
   holds them together.
2. **Flat `Cloud*` exports on `Sky`,** in a "Clouds" group beside "Night", off by default; the drift reuses
   `WorldEnvironment.WindDirection` with a new `CloudWindSpeed` in m/s, integrated into `CloudOffset` by
   `WorldEnvironment.OnProcess`. Clouds exist only on the physical sky.
3. **Six `FrameData` rows** (720 → 816 bytes) carry the layer, the field, and the sun's and the moon's illuminance and
   direction at the clouds; all zero without clouds, so every cloud function returns before its tap. The moon is
   `Sky.CloudMoonIlluminance`, which the `DayNightCycle` sets from its stylized moon.
4. **The cloud shadow is its own factor** on every directional light, after the `ShadowOpacity` lerp and outside the
   shadow-map test: `lights.slang`, `foliage_lighting.slang`, `water.slang` (and the water scene and spray shaders), the
   volumetric fog's march. It follows a light to the layer's middle and takes `exp(−optical depth)` there.
5. **Two tiers, a project setting.** `rendering.cloudQuality` (`RenderServer.CloudQuality`): `Volumetric` by default,
   `Layer` the fallback.
   - Layer: the sky shader draws a sheet at the layer's middle on a sphere about the planet; hidden from above.
   - Volumetric: `VolumetricCloudsEffect`, a `BeforeTonemap` effect at order 40 (before the fog): a quarter-resolution
     march through the shell between two spheres about the planet (from below, inside or above), 32 steps and 4 light
     taps, the fog's temporal pass, then a depth-aware composite blended straight into the scene colour
     (`BlendMode.PremultipliedKeepAlpha`). The sky skips its sheet (`cloudSun.w` = 1).
6. **The capture always draws the Layer tier,** with the drift quantized to `CloudScale / 16` in its bake key, so the
   ambient light and reflections follow the clouds and a drifting layer re-bakes about every 250 m.

## Ruled out

- **The noise computed in the shaders.** Phase 1 did that. Measured at 3024 × 1898 (on a GPU shared with other render
  runs, so roughly), the twelve hashes and blends per tap cost about 3 ms in the sky pass and 1.5 ms of shadow in the
  scene pass, against 0.1 ms targets. A texture tap makes the cost a memory read.
- **The proposal's binding 10 and an `R8G8` texture.** Bindings 10–11 went to the screen-space reflections; 8 bits
  band the coverage remap's edge (it spans a quarter of the noise's range); the second (detail) channel is not needed,
  because the march's detail is 3D.
- **The field as a sampled image without a sampler,** read with four loads like the terrain macro texture. It saves a
  sampler, but measured twice the cost of a hardware tap (Layer tier about +1.4 ms against +0.9 ms in the scene pass);
  the samplers have room (12 of 16, 13 on terrain, and the screen-space reflections add none).
- **Folding the cloud shadow into the shadow-map function.** It would be lost without shadow maps and at
  `ShadowOpacity` 0, and the moon would need its own path.
- **A separate `R16F` cloud-depth target and a 64³ detail volume** for the march. The fog's temporal pass reprojects at
  a fixed distance (4 km, the clouds'), and the fog's 32³ noise erodes the clouds well enough; both saved a target and
  memory.
- **The fog's composite and `CopyToSceneColor`.** Writing a full-resolution composite and copying it back costs two
  full-resolution passes; blending into the scene colour costs one (about 0.5 ms less at 3024 × 1898).
- **Drawing the Volumetric tier into the capture.** Six faces of a march per re-bake, for ambient light the sheet
  already gives closely.

## Consequences

- Set 0 holds one more combined image sampler: the mesh layout's fragment stage is at 15 images and 12 samplers (terrain
  15 and 13; `ImageBasedLightingTests.FragmentStageStaysWithinTheBindingBudget`). The screen-space reflections' sampled
  image (#259, binding 10) brings the images to 16, the baseline's limit: the next set-0 image needs room made first.
- Every lit shader pays one bilinear tap per directional light while a world has clouds, and nothing without them.
- The shadow follows the 2D field: it matches the Volumetric tier's coverage, not its 3D detail.
- The cost targets are not met on the measuring machine (`docs/rendering/clouds.md#cost`, measured on a GPU shared with
  other render runs): the Layer tier adds about 0.5 ms to the sky and 0.35 ms of shadow at 3024 × 1898, the Volumetric
  tier about 2.1–2.5 ms, where one full-resolution pass (the tonemap) measures 0.8–0.9 ms. Each tier is within about a
  pass or two of that floor; a quiet re-measure is a human check. `RenderServer.VolumetricCloudsGpuMilliseconds` reports
  the Volumetric tier's three passes.
- Golden scenes: `clouds` (Layer) and `clouds-volumetric`, 18 variants each, goldens for noon, sunset and night.

## Revisit when

- A game needs the clouds' 3D detail in their shadows (a shadow map rendered from the volume), clouds in the light
  shafts' mask, or a storm over one region (`CloudWeatherMap`).
- The Android baseline's 16 sampled images bind: the cloud field could share a texture with another set-0 image.
- A game's camera flies far enough that the atmosphere should follow its altitude (`Sky.AltitudeMeters` is fixed).
