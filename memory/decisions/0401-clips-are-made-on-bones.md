# ADR 0401 — Clips are made on bones, not on a node

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/animation/animation.md#humanoid-map-g1c

## Context

The authoring tools (`PoseBaker`, `PoseEditor`, `ClipDescriber`, `AnimationChecks`, motion databases, BVH import) posed a `Skeleton3D`, and `mfe anim` built nodes around it: a model with an
`AnimationPlayer`, a walker on a `CharacterBody3D`, a scene for the contact sheet. None of it needs a node, and all of it stood in the way of deleting the tree (#380).

## Decision

- **The tools work on `HumanoidRig.Pose`,** the `SkeletonPose` that a `Skeleton3D` and a `Skeleton` of an entity both have. The rig of a node still works, so callers keep their code until the nodes go.
- **`Rig.CreatePose()` gives a tool bones of its own,** without a world.
- **`ModelImporter.ImportEntities` gives `mfe` the model as entities.** The contact sheet draws those in the poses it samples, and `mfe anim gait` walks a `Walker` on a `Character3D`: what a game of systems runs, so what is checked is what is played.
- **A rig of `Node3D` joints has no pose** and is refused, as before.

## Consequences

- A script bakes to the same hash on a node and on bones (a test holds that), and the contact sheets are the same to the pixel.
- `mfe anim gait` records one tick later in the stride than it did with the node. Apart from that shift the bones' rotations are the same.
- The importer still builds nodes first and converts them. That is the next step.
