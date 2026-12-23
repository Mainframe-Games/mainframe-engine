# ADR 0328 — Transforms propagate subtree by subtree over a derived hierarchy index

- **Date:** 2026-12-23
- **Status:** accepted
- **Docs:** docs/engine/transforms.md

## Context

Issue #364 asks for transform components and a parallel propagation of 100,000 changed entities in 250 µs on the M5. The ECS
migration proposal planned `Parent` and `Children` components and one parallel pass per depth level.

## Decision

- **`Parent` is the only hierarchy component.** `Hierarchy` derives the children from it. It notices changes by itself, through the
  column's change ticks and a count, so any way of writing `Parent` works: `Add`, commands, a loaded scene.
- **The index is in breadth-first order**, which makes the descendants of neighbouring entities neighbours on every level. Jobs
  take runs of subtrees and go down through all levels, instead of all jobs meeting at the end of each level.
- **The index points into the chunks** instead of keeping copies. When rows move, only the entities in chunks that got rows are
  looked up again; the index itself stays.
- **Results are compared before they are stored.** Change ticks work per chunk, so one moving entity makes about a thousand
  others be worked out again. The comparison stops that from reaching their children and the renderer.
- **Propagation is the end of `PostUpdate`**, not a system with a name to order against: nothing in that schedule can run after it
  by mistake.

## Alternatives

- A `Children` component: needs a list outside the chunks or links between siblings, and hooks to keep it equal to `Parent`.
- One pass per level: a deep, narrow hierarchy then wakes the workers once per level for little work.
- Building the index in place when one entity is attached: worth it only if games attach entities every frame in worlds with very
  many attached ones. Building it for 100,000 took about 3 ms on a cloud machine.

## Consequences

- Attaching or detaching costs time proportional to all attached entities, once per frame in which it happens.
- `ChildrenOf` is as of the last `PostUpdate`.
