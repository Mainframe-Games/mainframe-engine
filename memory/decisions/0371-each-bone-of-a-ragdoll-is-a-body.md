# ADR 0371 — Each bone of a ragdoll is a body entity

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/animation/entities.md#ragdolls

## Context

`PhysicalBoneSimulator3D` (ADRs 0212, 0235) is a node under a skeleton with a body node per bone and, made at run time, three internal joint nodes for each. Entities had skeletons (ADR 0355) and bodies (ADR 0348), and nothing between them.

## Decision

- **A body is an entity with a `RagdollBone`**, beside the `Body3D` and `Collider3D` that every body has. Rays, contacts, impulses, layers and mass work as for others, without an API of their own.
- **`Ragdoll` on the skeleton has what all bones share**, first of all `Simulated`. A system starts a fall by writing it. The ragdoll writes `Body3D.Mode` from it.
- **Joints and drives are no entities.** `EntityRagdolls3D` makes them in Jolt when a bone falls and removes them when it is held again. A crowd that stands has none.
- **Limits are measured from the skeleton at rest.** For a node it is the pose at the moment it was ready, which for an entity would depend on the frame it was spawned in.
- **The bodies have no `Parent`**, as an attached body does not fall. Instead they go with their skeleton.
- **The mixing of bodies into the pose is shared** with the node in `RagdollPose`, and what `Build` makes in `RagdollPart`.

## Alternatives

- **One component with all bodies in a shared resource**: smaller, but a hit would name the character and not the bone, and contacts, layers and mass per bone would need a second way.
- **Joints as entities**: they are coming for joints that a game places (doors, ropes). Here they would be three more entities per bone that nobody asks for.

## Consequences

- A character with a ragdoll has 10 to 20 more entities. Their transforms are written on the main thread in each fixed step while they follow the clips.
- `mfe scene upgrade` converts both node types.
