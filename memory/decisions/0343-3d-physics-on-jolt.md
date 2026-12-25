# ADR 0343 — 3D bodies, areas, characters and queries on Jolt

- **Date:** 2026-12-24
- **Status:** accepted
- **Milestone:** Jolt J1 (issue #393)
- **Docs:** docs/proposals/jolt-physics.md, docs/physics/physics.md#jolt, docs/export/natives.md

## Context

`mfjolt` (ADR 0341) could add bodies, step them and cast rays. The nodes ask more of a physics library, all of it in `PhysicsBackend3D` (ADR 0342).

## Decision

- **`JoltBackend3D`** implements the whole seam: bodies, contacts, areas, characters and queries. `mfjolt` 0.2 has the calls for it.
- **State is mirrored.** After a step the poses and velocities of the bodies that were awake come over in one array, and those of bodies that just fell
  asleep in a second. Getters read the copy; setters write both. A body without changes costs no call.
- **Areas have no body.** Each asks once a step what overlaps its shape, as on Jitter2, so the rules of ADR 0198 stay in one place. Bodies tell which
  others they touch only when their contact monitor is on.
- **Scale goes into the shape**, not into Jolt's `ScaledShape`: queries stay as cheap as for an unscaled one, and unevenly scaled round shapes are
  allowed (as hulls). A body with several shapes is a compound that turns about the body's origin, as in Godot.
- **Edges are sharp** (a convex radius of 0). With Jolt's default of 5 cm the edge of a kerb is round, and a character without `MaxStepHeight` climbs one
  it should stop at. 1,000 resting boxes step in 0.70 ms with sharp edges and in 0.87 ms with round ones.
- **Queries skip two things of Jolt's.** Its broad phase takes a lock shared by all threads per query, and its narrow phase counts references to each
  shape. Both guard against changes during a query, which the engine rules out: queries run between steps. Without them 10,000 rays cost 1.5 ms
  instead of 2.3 ms in the cloud. The lock can only be left out by reaching into Jolt's private members, which `shim/world.cpp` does by explicit
  instantiation, so an update of Jolt that moves them does not compile.
- **Friction is the larger of the two bodies'**, as on Jitter2; Jolt's own rule is the geometric mean.
- **Workers follow the work:** one for every 300 bodies that are awake.
- **The switch is the environment variable `MAINFRAME_PHYSICS=jolt`,** not a project setting and not Debug-only as the proposal said: the benchmarks need it
  in Release, and no project file has to be migrated when it goes in J5.

## Consequences

- The tests of bodies, queries, edge cases and allocations run on both backends without different tolerances. On Jolt the step allocates nothing on any
  number of threads, so its gate excludes nothing.
- A height map is a triangle mesh for now; a `HeightFieldShape` comes with J2.
- Joints log one error on Jolt until J3.
