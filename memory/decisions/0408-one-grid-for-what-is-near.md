# ADR 0408 — One grid for what is near

- **Date:** 2026-12-25
- **Status:** accepted
- **Milestone:** Scaling S8 (issue #446)
- **Docs:** docs/engine/nearby-entities.md

## Context

Games ask what is near a place all the time. The engine had no answer except physics queries, which need a body per entity and cost a tree walk with exact shapes. Avoidance had a hash grid
of its own, built on one thread.

## Decision

- **Entities opt in** with `Findable`, which has their layers. Everything with a transform would put a city's walls into the grid of its people.
- **Built from nothing before each fixed step**, by a parallel counting sort. Keeping a grid up to date costs a check per entity and a structural change to follow; with everything moving it
  saves nothing. Systems see the start of the step, so what they find does not depend on their order.
- **The buckets of a row of cells are next to each other** (hash of Y and Z, plus X). A query reads a run of items per row instead of a bucket per cell.
- **One class for 3D and 2D**: the canvas has Z 0, and the build notes which cells are used, so the third dimension costs nothing.
- **Avoidance has its own instance** of the class, not the shared grid. It runs after the systems have moved the agents, over agents and round obstacles by number, whether they are `Findable`
  or not. The shared grid would give it positions one step old. Its results are the same to the bit as with its former grid.
- **Points, not sizes.** Who needs shapes asks the physics.

## Consequences

- Area triggers stay with the physics' sensors, and audio still goes through its emitters one by one: virtual voices (#402) can use the class when they are built. Network interest by cell (#448)
  will.
- A game with no `Findable` pays for two empty queries per step.
