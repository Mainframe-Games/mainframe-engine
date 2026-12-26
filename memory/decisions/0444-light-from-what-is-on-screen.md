# ADR 0444 — Surfaces on screen light each other, through the occlusion image's second layer

- **Date:** 2026-12-26
- **Status:** accepted
- **Docs:** docs/rendering/screen-space-gi.md, docs/rendering/post-processing.md#ambient-occlusion-binding

## Context

Bounced light came from baked probes only: nothing that moves, no lamp and nothing built at run time lit its
surroundings. The owner wants the Forest to have the bounced light of a custom engine's showcase (screen-space, then
voxel), with looks before frames above 60 fps on an RTX 3070 Ti. The roadmap has it as G22g.

The lit shaders needed one more input, and the terrain splat's fragment stage already reads 16 images, the most the
baseline allows.

## Decision

- **A visibility bitmask of 32 sectors** (Therrien, Levesque and Gilet 2023), not a horizon: foliage is thin, and with
  a horizon one twig hides everything behind it.
- **Its own march, not GTAO's.** The radii differ (0.8 m against 4 m in the Forest), and SSAO's result stays exactly as
  it was when this is off.
- **Light from the reflections' colour history.** The chain of ADR 0299 now also runs for this, without its trace.
- **Set 0 binding 5 becomes an array.** Layer 1 is the light. The effect writes both layers of an image of its own, a
  copy of the occlusion and the light, so SSAO and the contact shadows do not know about it and pay nothing when it is
  off. The other choice, a third layer of the reflections' chain, is not bound for the terrain and for water.
- **Off by default**, per world, in `PostProcessProfile`.
- **The multi-bounce fit of the occlusion is off while this is on**, or the light would count twice.

## Consequences

- Every surface shader has to be compiled again: the type of binding 5 changed.
- Light from off screen is still the probes' job, and the next step (voxel GI, G22j).
- A second blur with taps 4 texels apart replaces a temporal pass; TAA averages the pattern, which turns every frame.
