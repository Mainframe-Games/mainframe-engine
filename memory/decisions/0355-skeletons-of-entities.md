# ADR 0355 — A skeleton is one component, its pose an object of the world

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/animation/entities.md

## Context

Nothing without a node could show a character. `Skeleton3D` held the bones, their pose, and the work that waits for a reader, all in one node. The proposal said that deep rigs stay arrays in one component, and asked whether a bone ever needs to be an entity.

## Decision

- **Bones are not entities.** `Skeleton` is the component; `BoneAttachment` puts an entity on a bone, which is all that games need of one.
- **The pose is `SkeletonPose`, taken out of `Skeleton3D`**, which now has one too. Skinning, and later the clips and the gait, work on the pose, so nodes and entities run the same code until the nodes go.
- **Poses live in `EntitySlots` of the world resource `Skeletons`**, not in the chunks: their length differs per rig. Systems write different poses from different threads without locks.
- **What many share is a `Rig`**, a resource. `Skeleton3D` keeps its bones as exports of its own.
- **`Skinned` is a component beside `MeshInstance`** and names the skeleton's entity. One skeleton can bend several meshes, which may be anywhere in the world.
- **Bones place entities at the start of the transform propagation**, whether schedules run it or the game does, so an attachment is never a frame late.
- **`StringName`**: a component cannot hold a string, and bones, clips and events are known by name in files. It is a number for a text, like `AudioBusName`, which stays for the buses.
- **A palette that did not change is not dispatched again** after both this frame's and the last frame's vertices hold it. The nodes still skin every frame.

## Alternatives

- **An entity per bone**: 60 entities with parents per character, for transforms nobody but the skin reads.
- **Bones in the component**: a fixed maximum, or chunks of a size that depends on the rig.
- **`Skeleton3D` inside the slot**: it is a node with a name, signals and a tree, and it is to be deleted.

## Consequences

- Skins of entities outside every view are bent too, as those of nodes are. Shadows are culled after the skinning, so leaving them out needs the shadow passes to be planned first.
- An attachment keeps position, rotation and scale. The shear of a bone below a non-uniformly scaled one is lost, which a node's transform kept.
