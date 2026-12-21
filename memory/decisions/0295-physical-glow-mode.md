# ADR 0295 — Physical glow: a threshold-free, energy-conserving bloom as a mode of the glow

- **Date:** 2026-12-15
- **Status:** accepted
- **Docs:** docs/rendering/color-pipeline.md (Glow mode: physical bloom), docs/rendering/post-processing.md#the-profile

## Context

Walkaway (solarpunk-colonysim#15, engine #260) uses AgX with histogram auto exposure. Godot's glow (ADR 0124) is
threshold-based: high enough to bloom the sea and the sun, it puts halos round every sunlit roof and beach edge; low
enough to lose the halos, it disappears. The game asked for Unreal's default bloom: no threshold, every pixel blooming a
little in proportion to its brightness, stable as auto exposure adapts.

## Decision

- **A mode on the glow, not a new effect.** `GlowMode { Threshold, Physical }` and `GlowPhysicalIntensity` (0.04) on
  `PostProcessSettings` and `PostProcessProfile`. `GlowQuality.High` (ADR 0168) is already Jimenez's 13-tap downsample with
  a Karis-averaged first level and an energy-conserving tent upsample, and the tonemap already has Godot's Mix blend, so
  the physical bloom is those with fixed parameters.
- **One resolution step.** `PostProcessSettings.WithResolvedGlow()` maps `Physical` to High quality, `GlowBloom` 1
  (feedback 1: no threshold), no luminance cap, strength 1, all seven levels at weight 1 normalised (1/7 each: a wide, soft
  falloff), and Mix at `GlowPhysicalIntensity`. The render server applies it where it reads the world's settings (the
  root view and post-processed sub-viewports), so `GlowEffect`, the tonemap and the sub-viewport tonemap are unchanged.
  A record-struct copy: 0 B per frame.
- **After exposure.** The chain's first level already multiplies by exposure × auto exposure, as the tonemap does, and
  Mix is linear, so the bloom's share of the image does not move as exposure adapts. The Karis weights see exposed
  values, which auto exposure keeps in the same range from noon to night.
- **`GlowEnabled` stays the switch**, and the glow map (ADR 0277) still masks the bloom.

## Ruled out

- **A parallel bloom effect** with its own mip chain: seven more targets and two more pipelines for what the High chain
  already computes.
- **Exposing the level weights or a scatter setting in physical mode:** no game asked; the Threshold mode keeps every
  knob.
- **Additive blend at a small weight:** adds light; Mix moves it (energy conserving), as the issue asks.

## Consequences

- No shader, pipeline or target changes; the shaders and goldens of the Threshold mode are untouched.
- Physical mode ignores `GlowLevel1..7`, `GlowNormalized`, `GlowIntensity`, `GlowStrength`, `GlowMix`, `GlowBloom`,
  `GlowBlendMode`, `GlowHdrThreshold/Scale/LuminanceCap` and `GlowQuality` (documented on the enum).
- With a black glow map the Mix still takes its 4 % from the scene: the masked area darkens by up to the intensity.
