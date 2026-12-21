# Plan: Procedural hit reactions: Ragdoll3D drives and partial simulation, runtime two-bone IK (#313)

**Status:** done
**Docs:** [Ragdoll drives](../../docs/physics/physics-joints.md#ragdoll-drives-and-partial-simulation),
[Runtime IK](../../docs/animation/animation.md#runtime-ik-twoboneik3d), [ADR 0311](../decisions/0311-ragdoll-drives-from-node-writes.md)
**Started:** 2026-12-20

## Goal

MOTH's box-limbed robots (no `Skeleton3D`) react per limb when hit, blended with the walk and aim animation: a knee shot
makes the leg give way and recover, a shoulder shot swings the arm back and returns, and feet stay planted while kneeling
(issue #313). The owner pre-approved the proposal and this plan. The proposal ships in this PR, so its scenarios are
here and its content went straight into the design pages.

## Scenarios

- **Given** a `Ragdoll3D` whose parts an `AnimationPlayer` poses, **when** `StartSimulation([shin, foot])` runs,
  **then** that leg is dynamic and the other parts keep following their nodes.
- **Given** a simulating part and `DriveStrength` 1, **when** the animation writes its rotation every frame, **then** the
  body is pulled towards it within a few degrees and is never teleported to the written pose.
- **Given** a driven limb, **when** `DriveStrength` fades to 0 and back to 1, **then** the limb buckles under gravity
  and then recovers its animated pose.
- **Given** `HoldPart` = the torso and `HoldStrength` 1, **when** every part simulates, **then** the torso stays at its
  animated world pose; with the hold at 0 it falls.
- **Given** a `TwoBoneIk3D` on a hip, knee and foot chain of `Node3D`s with a target and a pole, **when** a frame runs,
  **then** the foot is at the target, the knee bends towards the pole and the bone lengths are kept; on skeleton bones
  as well.
- **Given** an influence of 0.5 and no animation re-posing the chain, **when** frames run, **then** the pose is the same
  every frame (the IK does not feed on its own output).

## Research

- Unreal's `UPhysicalAnimationComponent`: per-body `FPhysicalAnimationData` (local or world space, orientation and
  position strengths, max angular and linear force), `ApplyPhysicalAnimationSettingsBelow(bone)`, a `StrengthMultiplier`
  to fade them, and `SetAllBodiesBelowSimulatePhysics(bone)` for partial simulation. Its drive targets are the animated
  skeletal pose, kept apart from the bodies. A `Ragdoll3D` part is both, hence ADR 0311.
- Godot 4: `SkeletonModifier3D` subclasses run after the animation with an `influence`. `TwoBoneIK3D` takes root,
  middle and end bones, a target node and a pole node. It works only on skeleton bones.
- The engine already has the parts. ADR 0235's `BoneDrive3D` / `PoseDrive` give drives and holds as soft rows in the
  solver. `PhysicalBoneSimulator3D` has a written-pose check so it never chases its own output. `TwoBoneIk.SolveMid`
  is the offline solver.

## Not in scope

- Per-part drive strengths and a physics blend weight (see the ADR's Ruled out).
- IK chains longer than two bones, look-at, and IK on `Ragdoll3D` parts (they are flat siblings, not a chain).
- A Demo scene for hit reactions: the unit tests drive deterministic physics steps.

## Steps

- [x] 1. `CollisionObject3D`: `ApplyingPose`, an `OnPhysicsPoseApplied` hook and `SetLocalPoseSilently`. `RigidBody3D`:
  `KeepsAnimatedPose`, `AnimatedPosition`/`AnimatedRotation`, `RestorePhysicsPose`. Verified by:
  `WritesToASimulatingPartAreItsAnimatedPoseNotAMove`, `MovingTheRagdollStillTeleportsItsSimulatingParts`.
- [x] 2. `Ragdoll3D`: the Drive group, one `BoneDrive3D` per joint between parts plus the hold, `StartSimulation(parts)`
  / `StopSimulation(parts)` / `IsPartSimulating`, restores at priority 1000. Verified by: `RagdollDriveTests`, and
  `Ragdoll3DTests` unchanged.
- [x] 3. `TwoBoneIk3D` (node chain and skeleton bones, influence, pole, target rotation, the written-rotation check).
  Verified by: `TwoBoneIk3DTests`.
- [x] 4. 0 B gates: `RagdollDriveAllocationTests`, `TwoBoneIk3DTests.SolvingAllocatesNothing`.
- [x] 5. Docs: physics-joints.md, animation.md, README, landing, AGENTS.md; ADR 0311; log.

## Done when

`just build`, `just test` and `just format-check` pass; the Demo's physics joints and active-ragdoll tests still pass;
the scenarios above are covered by unit tests.
