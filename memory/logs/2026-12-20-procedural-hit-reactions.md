---
summary: >-
  Issue #313: Ragdoll3D gets drives towards the animated pose (one per joint, plus a hold on one part) and partial
  simulation (StartSimulation(parts)); writes to a simulating part's node are its animated pose, not a teleport
  (ADR 0311). A TwoBoneIk3D node solves two-bone IK at run time on Node3D chains or skeleton bones.
---

# 2026-12-20: Procedural hit reactions

Branch `feature/procedural-hit-reactions`. Large, with the proposal pre-approved:
[plan](../plans/2026-12-20-procedural-hit-reactions.md), [ADR 0311](../decisions/0311-ragdoll-drives-from-node-writes.md).

## What changed

- `Ragdoll3D`: the Drive group (`DriveStrength`, `DriveFrequency`, `DriveDampingRatio`, `DriveMaxTorque`,
  `HoldStrength`, `HoldPart`, `HoldFrequency`, `HoldDampingRatio`, `HoldMaxForce`, `HoldMaxTorque`). It has one internal
  `BoneDrive3D` per joint between two parts and one hold. `StartSimulation(parts)`, `StopSimulation(parts)` and
  `IsPartSimulating` were added. `Simulating` now means some part simulates. `ProcessPriority` is 1000.
- `RigidBody3D` (internal): `KeepsAnimatedPose`, `AnimatedPosition`/`AnimatedRotation` and `RestorePhysicsPose`.
  `CollisionObject3D` (private protected): `ApplyingPose`, `OnPhysicsPoseApplied` and `SetLocalPoseSilently`.
- `TwoBoneIk3D` (`Scene/Nodes3D/`): a target, a pole, an influence and the target's rotation. It works on a `Root`/`Middle`/`End`
  node chain or on three bones of its parent `Skeleton3D`. It runs at priority 900 and never solves from its own output.
- Tests: `RagdollDriveTests` (+ `RagdollDriveAllocationTests`) and `TwoBoneIk3DTests`.
- Docs: physics-joints.md "Ragdoll drives and partial simulation", animation.md "Runtime IK: `TwoBoneIk3D`", README,
  landing and AGENTS.md.

## Why there

The issue named three hooks. They share one gap: a `Ragdoll3D` part is both the body and the animated node, so a drive
has no target pose. Keeping writes to a simulating part's node as its animated pose lets the `AnimationPlayer` the game
already uses drive the reaction, so no second copy of the character and no new target API are needed (ADR 0311). The
drives reuse ADR 0235's `PoseDrive`. The IK reuses `TwoBoneIk.SolveMid` and the simulator's written-pose check.

## Dead ends

- With zero parts at ready, `Simulating = true` became false (it counted the dynamic parts), so parts added later were
  held. With every part, the state is now the one asked for; with a list, it is whether any part simulates.
- A 1 kg held shoulder let a 0.85 m arm sag 15°: a hold's stiffness scales with the held body's mass and inertia. The
  test holds a 10 kg torso, as a real character would.

## State changes

None.
