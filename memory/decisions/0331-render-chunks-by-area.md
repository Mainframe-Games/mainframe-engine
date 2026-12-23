# ADR 0331 — Render chunks hold instances of one area

- **Date:** 2026-12-23
- **Status:** accepted
- **Docs:** docs/rendering/render-world.md#areas, docs/engine/ecs.md, docs/proposals/world-coordinates.md

## Context

Culling tested every instance of the world in every view and shadow pass. In a world of kilometres nearly all of them are far away, and
rows were in the order nodes entered, so a chunk's rows could be anywhere. Issue #441 asks for 100,000 instances in 1,600 cells culled
in 150 µs on the M5.

## Decision

- **The ECS can keep entities of one group in chunks of their own** (`World.SetGroup`, internal). A group is an archetype object with the
  same components, taken from a pool, so queries and row moves need no second path.
- **The render world groups by area:** blocks of 512 m along X and Z that split into cells of 64 m above 1,024 instances. Instances
  wider than a cell have one group, and an instance leaves its area 8 m past the border.
- **A chunk's shared values are read again when it changed**, by the worker that needs them, from the change ticks. Culling skips the
  chunk by them, for views, visibility ranges and shadow passes.

## Alternatives

- **Cells of 64 m only.** Simple, but 100,000 props spread over 20 km would take a 16 KB chunk each.
- **A tree or grid of bounds beside the columns.** A second structure to keep up to date, and visible rows would still be scattered in
  memory for culling and writing.
- **An area as a component** (Unity's shared components). It would show in every component set, and its values would need archetypes and
  their edges looked up by value.

## Consequences

- The order of rows is by area, not by when a node entered. Nothing depends on it: opaque draws are sorted by state, blended ones by
  depth.
- A split block stays split until it is empty.
- Lights and decals are still found by going through their lists.
