# ADR 0347 — Jolt is the 3D physics; Jitter2 is removed

- **Date:** 2026-12-24
- **Status:** accepted
- **Milestone:** Jolt J5 (issue #397)
- **Docs:** docs/proposals/jolt-physics.md, docs/physics/physics.md, docs/physics/physics-joints.md, docs/upgrade/2.0/patterns.md#MF2010

## Context

ADR 0313 decided the move. Since ADRs 0341 to 0346 everything the nodes do runs on Jolt behind a switch, and the same tests pass on both libraries. On the
M5 (1 or all threads, as the engine steps):

| | Jitter2 | Jolt |
|---|---|---|
| Terrain of 524k triangles, entering and the first step | 637 ms | 24 ms |
| 10,000 rays | 1,575 µs | 538 µs (one call), 2,000 µs (one by one) |
| 1,000 `MoveAndSlide` with a look ray | 1,257 µs | 565 µs |
| 1,000 procedural walkers | 968 µs | 879 µs |
| 1,000 awake boxes through nodes | 319 µs | 303 µs |
| Heap of 10,000 bodies, 9 and 3 workers | 8.5, 12.0 ms | 9.1, 9.1 ms |
| City, 100,000 static and 5,000 awake, 9 and 3 workers | 1.03, 1.20 ms | 1.49, 1.44 ms |
| 50 ragdolls, one thread | 581 µs | 479 µs |
| Chain of 100 pins, one thread | 49 µs | 104 µs |
| 200 active ragdolls, one substep, on the workers | not measured | 1.29 ms |

Jolt is behind where many separate small things are awake, and in long chains. The move is not a contest per case: it brings one thread pool, terrain and
queries at scale, results that are the same on every platform, and a step without managed allocations.

## Decision

- **Jitter2, its package, `JitterBackend3D`, the engine's constraints on it and the pool warm-up are deleted**, and so is `MAINFRAME_PHYSICS`.
- **The seam goes too** (ADR 0342). `PhysicsSpace3D` holds a `JoltBackend3D`. An abstract class with one implementation costs a virtual call per body and
  hides what is static.
- **Settings follow Jolt.** `SolverIterations` becomes `VelocitySteps` (10) and `RelaxationIterations` becomes `PositionSteps` (2). `MultiThreaded` and
  `Deterministic` go: Jolt uses the job workers, and its results do not depend on them. Project format 9 converts the numbers in proportion to the old
  defaults (6 → 10, 4 → 2, rounded up).
- **The Demo steps once per tick.** Its active ragdoll needed two substeps on Jitter2.
- **A convex shape's debug lines come from a hull of the engine's own** (`ConvexHull3D`), since they used Jitter2's.

## Consequences

- Behaviour changes in small ways: resting bodies sink up to 2 cm (1 cm before), stacks fall differently, and springs of joints are in the solver. Games
  retune by eye; `patterns.md` MF2010 lists what to look at. The upgrade sample's recorded 1.x run still passes its tolerances.
- Goldens of the three physics scenes were recorded again.
- The public API loses four settings and `GameHostOptions.WithInputReplay`'s parameter (it only set `Deterministic`).

## Revisit when

- A game steps thousands of separate awake bodies and the city case matters: Jolt's island and broad phase work there is the lead.
