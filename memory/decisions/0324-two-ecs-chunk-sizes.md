# ADR 0324 — ECS chunks in two sizes: 16 KB, then 128 KB

- **Date:** 2026-12-23
- **Status:** accepted; replaces "every chunk is the same size" in ADR 0319
- **Docs:** docs/engine/ecs.md#storage, docs/engine/ecs-comparison.md

## Context

The first comparison on the M5 (#359, a busy machine) had loops over 2 and 3 components at 1.17 to 1.30 times Friflo's
time for 100k entities and 1.38 to 1.70 for 1M. The limit is 1.20. A separate probe of the same loop, over memory laid
out by hand, showed the cause: at 1M rows, 128 KB chunks took 33 to 36% less time than 16 KB ones and came within about
9% of one contiguous array. Whether the chunks were allocated one by one or out of one block made at most 4% difference.

## Decision

- **An archetype's first eight chunks are 16 KB, all later ones 128 KB.** Most archetypes hold few entities and keep
  small chunks; the long loops run over the large ones.
- **Each size has its own pool**, shared by all archetypes of the world as before.
- **A job's unit of work stays about 16 KB**: schedules split a large chunk into eight slices, and slices next to each
  other in one job are handed to the system as one view. A system that runs on one thread gets whole chunks.

## Alternatives

- 128 KB for every chunk: a world with a thousand small archetypes would hold 128 MB, mostly empty.
- Growing one array per column, as Friflo does: growth copies the columns, so data moves and a frame can spike.
- Allocating chunks next to each other in slabs: the probe showed no gain worth having.

## Consequences

- A change tick covers up to 128 KB of rows, so `[Changed]` skips less in large archetypes.
- A row's address no longer follows from one layout per archetype. Moves use a list of columns made for each pair of chunk
  sizes; looking the offsets up per column cost removing a component about 10%.
