# ADR 0326 — Culling produces batches, on all cores

- **Date:** 2026-12-23
- **Status:** accepted
- **Docs:** docs/rendering/render-world.md#culling

## Context

With mesh instances in a render world (ADR 0325), every view still ran one loop over them on the main thread and added a
200-byte entry for every surface seen and every shadow caster, then sorted those. With 100,000 meshes and shadows that took about
20 ms on a cloud machine, nearly all of it listing casters no pass drew. Issue #362 asks for 600 µs on the M5.

## Decision

- **Instances with the same mesh and materials form a set, and culling counts them into batches** (set, draw, level of detail).
  The draw list holds one entry per batch. Nothing sorts instances any more: a batch has its place, and its instances follow.
- **Two parallel steps with a short serial one between.** Workers test and count; the main thread adds up, refreshes materials
  and assigns places; workers write. Nothing is locked or shared between workers.
- **Slices follow the chunks, not the threads**, so the frame is the same on any machine.
- **Shadow passes cull the columns themselves.** Which casters a pass needs is only known once the light is fitted, so listing
  them earlier means listing all of them.
- **What cannot be batched keeps the old path**, one instance at a time: per-frame nodes, blended surfaces, fading instances.

## Alternatives

- Parallel lists of draw entries, merged and sorted: keeps the old structure, but moves 20 MB per 100,000 instances and still sorts.
- One archetype per mesh and material, so that chunks are batches already: no counting, but every material change moves the
  entity, and worlds with many materials get many nearly empty chunks.
- Culling on the GPU (G21c): still planned. It needs instances grouped by draw as well, which sets provide.

## Consequences

- Draw calls stay as they were, but draws with equal keys may come in another order than before.
- A world where every mesh has its own material gets one set and one batch each, and gains only the parallel test.
- `MeshDrawItem` no longer names a node; per-instance data is in `MeshViewDraws.Instances`.
