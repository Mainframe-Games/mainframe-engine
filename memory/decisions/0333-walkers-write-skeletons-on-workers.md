# ADR 0333 — Walkers write their skeletons on the workers

- **Date:** 2026-12-23
- **Status:** accepted
- **Docs:** docs/animation/animation.md#crowds-g1g2d, docs/proposals/ecs-migration.md

## Context

Issue #367 wants 1,000 procedural walkers in 1 ms on the M5, with `GaitCore` and foot state as components. The pose maths already ran
as one job for the whole crowd. The inertializer and the rig writes after it did not, and cost five times as much as the job. Most of
the rest of a frame was a fault in the physics queries, fixed on its own (#524).

## Decision

- **The job goes on to the inertializer, the bones and their matrices** when the rig is a `Skeleton3D`. Before the job the main thread
  does what a write needs of the tree: it finishes a requested pose and queues the skeleton's end of frame update.
- **One walker a frame writes a skeleton on a worker.** Others on the same skeleton, and rigs made of nodes, are written on the main
  thread after the job, in the crowd's order.
- **A rig works out only the canonical bones it has** or has something below. Most rigs have no fingers, which are 30 of the 55.
- **The gait state stays in the node.** As with playback (ADR 0332), it becomes a component in phase 6, when an entity without a node
  can show a skinned mesh. `GaitCore` and the feet are structs already.
- **The target is measured on the walking itself**, `LocomotionCrowdBenchmarks.Frame1k`. A frame with character controllers also has
  their `MoveAndSlide`, which waits for Jolt (phase 5).

## Alternatives

- **The feet's step on the workers too.** It casts rays and raises signals (`FootPlanted`), so game code would run on a worker or signals
  would come late. It is the smaller part now.
- **Components now, mirrored from the node.** A second copy that nothing reads.

## Consequences

- Bones are the same with `UseJobs` on and off; the test compares every joint and now matrices and a shared skeleton as well.
- A node that changes a walker's bones afterwards (IK, an attachment script) has the matrices worked out a second time.
