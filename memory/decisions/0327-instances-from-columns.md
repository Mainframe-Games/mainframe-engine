# ADR 0327 — Instances are written from the columns when the frame starts recording

- **Date:** 2026-12-23
- **Status:** accepted
- **Docs:** docs/rendering/render-world.md#writing-instances

## Context

Culling (ADR 0326) copied every seen instance's matrix into a list, and the first pass that drew the view copied the list into
the instance buffer on the main thread, asking each node for its previous matrix when there was a depth prepass. Issue #363 asks
for 100,000 instances in 150 µs on the M5.

## Decision

- **Culling notes the row, not the matrix.** Workers copy from the column into the mapped buffer once.
- **All views are written when recording starts**, before any game code of the frame's passes runs. The buffer of the frame slot is
  only free from then on, and rows are only sure to stay in place until then.
- **The previous matrix is a column**, kept when a node is read. An instance has motion only in the frame its matrix changed, so
  nothing is stored for the ones that stand still, and no node is touched.
- **Light clusters** work out each light's tiles on the workers and build the lists on the main thread. **Decal masks** were already
  worked out by the culling jobs.
- Lights and decals stay nodes in lists until phase 4 of the ECS migration: there are at most a few thousand, and picking them
  is not where the time goes.

## Alternatives

- Write during culling: one step less, but the frame slot's buffer may still be in use by the GPU then.
- Keep the previous matrix only for instances the prepass drew, as nodes did: needs a write per drawn instance and frame.

## Consequences

- An instance that comes into view while moving has its real motion vector in its first frame; before, it had none.
- 64 bytes more per instance, read only in the frame it moves.
- A view cannot draw its meshes if instances came or went between preparing and writing; the engine's own frame never does that.
