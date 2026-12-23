# ADR 0322 — 2.0 keeps its own ECS instead of adopting Friflo

- **Date:** 2026-12-23
- **Status:** accepted
- **Docs:** docs/engine/ecs-comparison.md, docs/engine/ecs.md, docs/proposals/ecs-migration.md

## Context

The ECS proposal builds the core in-house and names the condition for giving that up: if it cannot get within 20% of
Friflo.Engine.ECS on the M5 for iteration and structural changes, 2.0 adopts Friflo behind the same `[System]` generator.
Issue #359 is that measurement.

## Decision

**The engine keeps its own ECS.** On the M5 (100 rounds, twice under the JIT and twice under NativeAOT):

- Iteration takes 0.96 to 1.06 times Friflo's time, from 100k entities with one component to 1M with two.
- Creating takes 0.44 to 0.64, deleting 0.42 to 0.51, adding or removing a component 0.87 to 1.00.
- Reading a component by handle takes 0.72 to 0.96.
- Running systems, adding, removing and respawning allocate 0 B.

Two changes from the measurements made the difference: large archetypes use 128 KB chunks (ADR 0324), and a step between
two archetypes keeps the exact list of columns to copy.

The comparison project and its two packages are removed. The engine never referenced them.

## Alternatives

- **Friflo behind the generator.** It is as fast, but no longer faster, and it would add a dependency on a storage layout
  and release schedule that are not ours. Jobs, change ticks per chunk and native chunk memory that can be copied straight
  into GPU buffers would have to be fitted around it.
- **Keep the comparison in the repository.** It would hold two packages up to date for a question that is answered.

## Consequences

- ECS phase 0 is done and phase 1 (render extraction, #361) can start on this core.
- `EcsBenchmarks` guards 0 B in CI and timings in `just bench`; nothing compares with other libraries any more. The program
  is in the history at commit fad77fc, should the question come back.
