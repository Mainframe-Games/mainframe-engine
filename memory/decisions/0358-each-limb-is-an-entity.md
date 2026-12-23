# ADR 0358 — Each limb that IK moves is an entity

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/animation/entities.md#ik

## Context

`TwoBoneIk3D` is a node per limb with paths to a target and a pole. An entity can hold one component of a type, and a character has up to four limbs with IK.

## Decision

- **A `BoneIk` sits on an entity of its own** and names the skeleton's entity. Without a `Target` its own place is the goal, so the common case is one entity to move.
- **It is solved with the poses**, just before the transforms: after every system had its say, in the job that works out the bones' places. There is no schedule to order it in.
- **Goals are read from the local transforms up to the root**, not from last frame's `GlobalTransform`, and a skeleton on a body where it is drawn between two steps. Otherwise a foot would slide on the ground by up to a step.
- **The solver is `BoneChain`**, taken out of `TwoBoneIk3D`, with its rule that a pose nobody wrote is solved from what it was before the IK.
- **Nothing changed, nothing solved**: with the same pose and goals the result stays, and the mesh is not skinned again.

## Alternatives

- **A fixed array of limbs in one component**: four sets of names and entities on every character, used or not.
- **A system in `PostUpdate`**: games would have to order theirs before it.

## Consequences

- Systems in `PostUpdate` see the pose without IK, and `Distance` is that of the last frame.
- IK of plain entities (a crane of three boxes) is a system of the game, with `TwoBoneIk.SolveMid`.
