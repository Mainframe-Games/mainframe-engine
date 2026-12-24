# ADR 0409 — Occlusion is tested against last frame's depth

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/rendering/gpu-scene.md#occlusion, docs/proposals/gpu-driven-rendering.md

## Context

On a street most of a city is behind the nearest houses, and the GPU scene (ADR 0410) still draws it. Hi-Z occlusion was planned as phase S6 (#444): one phase, against last frame's depth, and a second
phase only if its lag shows.

## Decision

- **One phase.** The pyramid is made after the depth prepass and read by the next frame's culling, with the view it was drawn with. Turning is exact; only moving can hide something for a frame that is
  seen from the new place, so nothing is tested after a step of more than 2 m, a cut or another camera.
- **In doubt it is drawn.** Partly outside last frame's view, across the near plane, too large on the screen: visible.
- **What moves is tested with bounds that also hold its last place.** The depth is a frame old, so an instance that moves away from the camera would be hidden by itself, every other frame. Not testing
  movers at all would draw every pedestrian behind the houses.
- **The pyramid is a storage buffer**, all levels one after the other, not an image with mips: `SceneCull` binds buffers only. It binds 12 of them now, one more than a kernel did before; the CPU culls on a device that allows fewer. Two dispatches
  with group-shared memory make eight levels, instead of a pass and a barrier for each.
- **Sizes round up**, so that a texel stands for exactly the pixels under it, and nothing is missed at odd sizes.
- **A flag of its own, off by default**: it needs the depth prepass, which costs where nothing is hidden.

## Consequences

- A wholly hidden instance appears a frame late.
- Shadow passes draw what they drew before.
- The CPU does not know how many instances were hidden.
