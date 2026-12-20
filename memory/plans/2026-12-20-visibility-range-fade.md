# Plan: dithered cross-fade at VisibilityRangeBegin/End (#309)

**Status:** done (log [2026-12-20-visibility-range-fade](../logs/2026-12-20-visibility-range-fade.md))

Medium work, owner away: the plan is pre-approved (no stop).

## Research

- Godot 4: `visibility_range_{begin,end}_margin` + `visibility_range_fade_mode` (`Disabled`, `Self`, `Dependencies`).
  With `Self` the band is centred on each end (`[end - m, end + m]`, ramp width `2m`); the fade value is per instance
  (8 bits in the instance flags) and Forward+ applies it. Forward+ only.
- Unreal: "Dithered LOD Transition" is a material opt-in (the discard costs early-Z); a per-primitive fade alpha
  against a screen-space dither in the depth, base and shadow passes; TAA turns the dither into a fade.
- The engine already cross-fades foliage levels per instance the same way (`include/foliage.slang` `distanceFade*`,
  ADR 0172): complementary keeps (`t < fadeIn && t >= fadeOut`) at one dither threshold, so two levels never overlap
  or leave holes. Reuse that convention and `ditherThreshold` (IGN under TAA, Bayer otherwise).

## Design

- `GeometryInstance3D.VisibilityRangeBeginMargin`/`EndMargin` and `VisibilityRangeFadeMode` (`Disabled`, `Self`).
  `Self` draws over `[begin - mb, end + me)` and fades over the centred bands; `Disabled` ignores the margins (no
  hysteresis). Pure `VisibilityFade(distance, …)` gives the `(fadeIn, fadeOut)` pair.
- Per draw, not per instance: `MeshInstanceData` stays 84 bytes (the `GpuInstanceSource` contract). A fading item is
  its own draw (batches break on the fade) and pushes its pair; fading items are few (only nodes in a band).
- A `kFade` specialization constant (id 2 in `Mesh.vk.frag` / `MeshDepth.vk.frag`, id 0 in the four shadow frags)
  adds the discard only to fade variants, so every other pipeline keeps early depth.
- Main and prepass: the mesh layout's existing 128-byte push range, offset 0. After a prepass the scene pass draws a
  fading surface EQUAL like a prepassed cutout (AGENTS.md frame order), but keeps its discard at the same threshold:
  a coplanar stand-in has the same depth, so EQUAL alone lets it cover the other's pixels (found by the render test).
- Shadows: the pair sits at offset 80 of the caster layouts: the 2D layouts gain a fragment-only range (the public
  `draw2D` vertex pushes stay valid), the point layouts' one range grows to 96 bytes (a stage may be in one range
  only). Every pass pushes (1, 0) first: validation counts the spec-constant-guarded read as a use. Casters dither with
  the stable Bayer pattern (no TAA in the shadow maps; the filter softens it).
- Supported: `StandardMaterial3D` (lit, unshaded, outlines, overlays, opaque/cutout/blend). Hard switch (documented):
  multimeshes, foliage (it has its own per-instance fade), terrain, water, impostors, spatial shaders, picking.

## Steps

1. Node API + pure fade function + unit tests (`VisibilityRangeFadeTests`).
2. `include/visibility_fade.slang`; `kFade` in the six frags; `just shaders`.
3. Pipeline key `Fade`, colour/prepass/caster pipelines, per-draw pushes, batch breaks, caster layout range.
4. Render test: a node and its stand-in at mid-band, both passes and shadows (`VisibilityFade*`).
5. Docs (`rendering-features.md`), log.

## Done when

- A `MeshInstance3D` with `End = 100, EndMargin = 10, Self` is drawn whole below 90 m, dithered between 90 and 110 m,
  gone from 110 m, in the scene, the prepass and the shadow maps; a stand-in with `Begin = 100, BeginMargin = 10`
  fills exactly the other pixels.
- 0 B per frame, no validation warnings; build, test, render tests (filtered), format, shaders gates pass.
