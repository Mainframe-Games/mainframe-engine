# ADR 0311 — Ragdoll3D drives take their targets from writes to the simulating parts' nodes

- **Date:** 2026-12-20
- **Status:** accepted
- **Docs:** docs/physics/physics-joints.md (Ragdoll drives and partial simulation), docs/animation/animation.md (Runtime IK:
  `TwoBoneIk3D`), memory/plans/2026-12-20-procedural-hit-reactions.md; issue #313

## Context

#313 (MOTH): box-limbed robots without a `Skeleton3D` need hit reactions per limb, blended with the walk and aim
animation: a knee shot drops the body onto that knee and it recovers; a shoulder shot swings the arm back. Their death
ragdoll is a `Ragdoll3D`, which was all-or-nothing and had no drives. Active ragdolls (ADR 0235) need a skeleton,
because the simulator's drive target is the bone pose the animation set, kept apart from the bodies.

A `Ragdoll3D` part is both the body and the animated node: there is no second pose for a target. Something had to say
where a simulating part should be.

## Decision

- **While a part simulates, a write to its own position or rotation is its animated pose, not a move.** An
  `AnimationPlayer` that keeps playing (or code) sets the drive targets the same way it moves a kinematic part.
  `RigidBody3D.KeepsAnimatedPose` (internal, set by the ragdoll on simulating parts) records each written component (one
  still equal to what physics last wrote was not written, so a rotation-only track keeps the position). The ragdoll puts
  the physics pose back before each step and in `OnProcess` at `ProcessPriority` 1000, so the body is what is drawn.
  A parent move is still a teleport, and the restore checks for one that happened in the same frame as a write.
- **One drive per joint between two parts**, reusing ADR 0235's `BoneDrive3D` / `PoseDrive`: the target is the parts'
  animated relative rotation, so it needs no parent order among flat siblings. One hold, on `HoldPart` (default: the
  first part). The properties mirror `PhysicalBoneSimulator3D`'s Drive group (same defaults).
- **Partial simulation is a list of parts**, `StartSimulation(parts)` / `StopSimulation(parts)`, like
  `PhysicalBonesStartSimulation(bones)`. `Simulating` means some part simulates.
- **Runtime IK is a node, `TwoBoneIk3D`**, on a chain of `Node3D`s or on three bones of its parent `Skeleton3D`, with the
  offline `TwoBoneIk.SolveMid` math. Like the simulator, it remembers what it wrote so it never solves from its own
  output.

## Ruled out

- **A separate target per part** (`SetPartTarget`, or a "pose source" node hierarchy mirrored by name). This would add an
  API or a second copy of the character, and an `AnimationPlayer` could not drive it with the tracks it already has.
- **Teleporting on a write while the drive strength is 0** and keeping the write as a target only when it is above 0. Fading the
  strength to 0 would then make the animation teleport the limp limb.
- **Per-part strengths and a physics blend weight** (Unreal's `SetAllBodiesBelowPhysicsBlendWeight`): simulating only
  the hit limb gives per-limb control, and the parts are the visuals, so there is nothing to blend with. Add them when a
  game asks.

## Consequences

- A write to a simulating part's node no longer teleports it (it did before). Use `RigidBody3D.Teleport`.
- A ragdoll that is ready (not in the editor's edit mode) has one internal drive node per joint and a hold, off at
  strength 0, as active ragdolls do. Steps allocate nothing (`RagdollDriveAllocationTests`).
- `Ragdoll3D` now processes at priority 1000. A node that writes a simulating part after that, at a higher priority,
  is drawn at its write for one frame.
