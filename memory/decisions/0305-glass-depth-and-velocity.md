# ADR 0305 — Glass writes its own depth and motion vectors before TAA

- **Date:** 2026-12-19
- **Status:** accepted
- **Docs:** docs/rendering/post-processing.md (Motion vectors, TAA: glass), docs/rendering/materials-and-meshes.md,
  memory/plans/2026-12-19-taa-glass-depth-velocity.md; issue #293; PRs #292, #295

## Context

#293: the Demo's glass block on the banner, whose edge lines up with the checker pillar's side, shook under TAA on a 1×
display (49 of 255 a frame on its edge pixels, 0.3 without anti-aliasing). Glass writes no depth or motion vectors, so TAA
judged it by the opaque surface behind it. #292's temporal moments keep jittering edges still. #295 turned them off
under glass with a presence mark in the scene alpha, because the moments made a moving pane's colour trail behind it.
Turning them back on for glass stopped the shake and brought the trail back (656 pixels in `taa-ghost-glass`). TAA
had to know where the glass is and how it moves.

## Decision

- **Blended surfaces write their own depth and motion vectors** into the scene depth and velocity, after the scene pass,
  just before TAA resolves. This is Unreal's "Output Depth and Velocity" for translucent materials. TAA calls
  `PostEffectContext.RecordTranslucentDepthAndVelocity` first. That opens `ScenePrepass.TranslucentPass`, which loads both
  images and is compatible with the prepass. The pass draws the main view's blended surfaces with the prepass shaders,
  depth GREATER with writes, wherever they cover.
- **`StandardMaterial3D.OutputDepthAndVelocity`, on by default** (the owner's choice). A blended, depth-tested
  `StandardMaterial3D` with the flag blends with `BlendMode.Alpha`, so it carries no presence mark. With the flag off, the
  surface keeps #295's `AlphaMarked`. So do other blended surfaces, such as spatial shaders.
- **Effects before TAA still see what is behind the glass**: volumetric clouds and fog, SSR's history and depth of field.
  **Light shafts, which run after TAA, treat glass as solid** (accepted by the owner).
- Sub-viewports and water are unchanged.

## Ruled out

- **A softer mask for glass**, like FSR 2's transparency-and-composition mask, which changes only the clamp. It kept
  the moments under glass and stopped the shake (6 against 49), but a moving pane's trail came back.
- **Drawing glass after TAA**, like Unreal's "after motion blur" translucency. Its edges would not be anti-aliased, and the
  glass would need its own pass over the resolved image.

## Consequences

- The Demo's glass edge drops from 49 to 5.4. Strips seen through glass under a still camera go from 712 flickering
  pixels to 18 (`GlassUnderAStillCameraDoesNotFlicker`). A moving pane still leaves no trail.
- Each frame with TAA and visible glass pays one more small render pass.
- Light shafts stop at glass. A window that should let the sun through turns the flag off.

## Revisit when

- Light shafts through glass matter to a game: restore the depth after TAA, or keep the glass's depth in its own
  attachment.
- A sub-viewport with TAA shows glass.
