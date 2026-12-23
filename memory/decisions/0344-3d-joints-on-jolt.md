# ADR 0344 — 3D joints and ragdolls on Jolt

- **Date:** 2026-12-24
- **Status:** accepted
- **Milestone:** Jolt J3 (issue #395), and most of J4 (#396)
- **Docs:** docs/physics/physics-joints.md#on-jolt, docs/physics/physics.md#jolt, docs/export/natives.md

## Context

The proposal maps each joint node to a constraint of Jolt's: `PointConstraint`, `HingeConstraint`, `SixDOFConstraint` and so on. Their motors and springs
share one row, their limits act only once they are passed, and a `SixDOFConstraint` measures swing and twist, not the Euler angles of
`Generic6DofJoint3D`. The nodes let a motor, a spring and a limit work on one axis at once (ADRs 0211, 0234).

## Decision

- **One constraint of our own**, `Joint` in `Native/Jolt/shim/joints.cpp`, for all types: three linear and three angular axes, each free, limited or
  locked, with a motor and a spring. Axes locked together use Jolt's parts for that (two or three rows solved at once).
- **Angular rows count the pin.** Jolt's `AngleConstraintPart` knows only the inertia about the centres of mass. For a small body on a long arm that is
  up to 150 times too little, and a limit overshot by tens of degrees. Our row takes the pinned anchor into account and the pin is solved after it.
- **Limits are speculative,** as in ADR 0234, and one that cannot be reached in the step is left out of the solver.
- **10 position steps for joined bodies.** With Jolt's 2 the anchors of a swinging chain came 5 cm apart. Anchors in place are skipped, and masses are
  worked out again only when an arm has turned, so ragdolls at rest pay little: 50 of them went from 1.83 to 0.92 ms.
- **`Pull` for drives and holds,** the counterpart of `PoseDrive`: the maximum is one of the whole force, not of each axis. Jolt's motors clamp per axis.
- **`PhysicsBackend3D` has seven joint calls.** `PhysicsSpace3D.Joints.cs` keeps the frames, breaking, exclusion and retries. Getters (`GetAngle`) use
  the poses instead of the constraints.

## Consequences

- The joint, ragdoll and drive tests and their allocation gate run on both libraries with the same tolerances. Two tests were rewritten because they
  depended on Jitter2's timing: contacts are reported from the poses after a step, so a crate that falls onto a shelf touches it one step before the shelf's
  weld breaks.
- `SixDofConstraintTests` tests the maths of the Jitter2 constraints and goes with them in J5.
- A long chain costs about twice as much as on Jitter2 (0.15 against 0.08 ms for 100 links in the cloud); ragdolls and driven characters cost less.
- J4 has left: 200 active ragdolls measured on the M5.
