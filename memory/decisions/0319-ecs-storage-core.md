# ADR 0319 — The ECS storage core: native 16 KB chunks, archetypes by component set

- **Date:** 2026-12-22
- **Status:** accepted for phase 0; the in-house-or-Friflo decision stays with the spike (#359)
- **Docs:** docs/engine/ecs.md, docs/proposals/ecs-migration.md

## Context

2.0 moves the engine to a data-oriented ECS (docs/proposals/ecs-migration.md). Phase 0 builds the core in-house so the
spike can measure it against Friflo and Arch on the M5. The first piece (#356) is storage: the proposal fixes the
shape (64-bit generational handles, archetypes, 16 KB struct-of-arrays chunks, tags, span queries, 0 B per frame) and
leaves the details below open.

## Decision

- **Chunk memory is native** (`NativeMemory.AlignedAlloc`, 64-byte aligned), not pinned managed arrays. Columns are
  then at fixed addresses, cache-line aligned, and can later be copied straight into mapped GPU buffers. The cost is
  that `World` is `IDisposable`; a finalizer frees the chunks of a world that was dropped.
- **Every chunk is the same size** (replaced by ADR 0324: 16 KB, then 128 KB), whatever the archetype, so the world pools chunks and any archetype reuses them.
  The capacity per chunk is computed per archetype, after aligning each column for its type.
- **Chunks stay dense**: a removed row is filled from the last row of the archetype's last chunk. Loops never test for
  holes, at the price of row order changing on despawn. Nothing may rely on row order.
- **Tags are structs that implement `ITag`**, found with `typeof(ITag).IsAssignableFrom`, which trimming and NativeAOT
  allow. An empty struct has size 1 in C#, so size alone cannot tell a tag from a one-byte component.
- **Component ids are per process, assigned at first use** through `ComponentType<T>`. No reflection and no
  registration step; the generator can fix the order later (#358).
- **Structural changes are refused while a query is iterated**, by a counter the enumerator holds. This is the
  guarantee `Commands` (#357) builds on: iteration never sees a chunk move.
- **Queries are cached per filter by the world** and match archetypes, so iterating one costs no lookup and no
  allocation.

## Alternatives

- Pinned managed arrays for chunks: no dispose, but only 8-byte alignment is guaranteed and the pinned heap fragments
  when worlds come and go.
- Sparse sets per component: faster add and remove, slower multi-component iteration, which is the workload the
  migration is for.
- Tombstones instead of swap-remove: stable rows, but every loop pays a liveness test.

## Consequences

- A component set over 16 KB per entity cannot be stored; the error names the components. Large data belongs in server
  tables behind handles, as the proposal says.
- If the spike picks Friflo, this code is replaced behind the same `[System]` surface and this ADR is superseded.
