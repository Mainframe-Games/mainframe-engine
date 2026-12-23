# ADR 0334 — IK chains are solved with the poses; ragdoll drives wait for Jolt

- **Date:** 2026-12-23
- **Status:** accepted
- **Docs:** docs/animation/animation.md, docs/proposals/ecs-migration.md

## Context

Issue #368 wants `TwoBoneIk3D` and the drive targets of ragdolls as systems. An IK on a skeleton read and wrote bones one at a time, and
each read after a write worked out the matrices of the whole skeleton again, about five times a chain.

## Decision

- **An IK on a skeleton joins the poses that wait** (ADR 0332). In its update it notes the target, the pole and the weight in the
  skeleton's space. The first read of any pose has every skeleton worked out as one job: the clip's pose, then its chains in the order they
  asked, then the matrices.
- **A chain works out only the bones above its end.** Every bone's matrix is worked out once, at the end.
- A clip's pose asked for after a chain that waits has the chain solved first, so the order of updates still decides.
- An IK on a chain of nodes solves in its own update, as before.
- **Ragdoll drives stay in the simulator's physics step.** For 20 active characters they are about 45 of 800 µs; the rest is the physics
  library. Their targets go to the library one joint at a time, and that code is replaced when active ragdolls move to Jolt's motors
  (#396), in bulk with the bodies (#372).

## Alternatives

- **A job of its own for IK.** A second fork and join a frame, and a rule for what happens between the two.
- **Drive targets computed on workers now.** At most 5 % of an active ragdoll's cost, in code that Jolt replaces.

## Consequences

- `DistanceToTarget` has the waiting chains solved, like reading a bone.
- A chain whose end is not below its middle bone, or that below its root, now warns and does nothing. Before, it turned bones without
  reaching the target.
