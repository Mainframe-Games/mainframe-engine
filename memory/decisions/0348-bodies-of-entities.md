# ADR 0348 — Bodies and characters of entities share the space with the nodes', and only what changed is synced

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/physics/physics.md#bodies-of-entities, docs/proposals/ecs-migration.md

## Context

Issue #372 wants bodies and shapes as components, at no more cost for 1,000 boxes than the nodes have. Jolt keeps its own memory, so a sync is needed both ways. Until the
nodes go, games have bodies of both kinds, which must touch each other.

## Decision

- **One space.** The entities of the tree's root are in the space of its nodes. A body is a slot in `JoltBackend3D`, which belongs to a node's record or to an
  entity; an entity's has no object on the heap.
- **Into the simulation by chunk, out of it by body.** Before a step, `EntityBodies3D` goes over the chunks somebody wrote since the last one and compares the rows with
  what the simulation has. After it, it writes the bodies that were awake. Still bodies cost nothing per body.
- **No commands for movement.** A transform or a velocity that differs from what the last step left was written by the game. A dynamic body is then put there, a kinematic one gets the
  velocity that takes it there in one step, as with nodes.
- **`LocalTransform` holds the pose of the last step, `GlobalTransform` the one to draw.** The propagation blends the two last steps, from what `BodyVelocity3D` remembers. The
  blend had to be in the propagation: one written before it would be overwritten, one written after it would leave attached entities behind.
- **An attached body follows its parent**, whatever its mode. Taking the `Parent` away lets a dynamic one fall.
- **Characters move in the step, not by a call.** `Character3D` has the settings and the state, `BodyVelocity3D` the velocity. The rules of `MoveAndSlide` went into
  `CharacterMover3D`, which the node and the entities both use. It only reads the simulation, so the entities' moves are one job; their bodies are driven after it, on one thread.
- **A hit's `Collider` can be null** and `Entity` says which entity it was (MF2011).

## Alternatives

- **A body per entity as a `BodyRecord3D`**: less code, but an object on the heap for each and a walk over all of them in every step.
- **Entities only in a space of their own**: the migration could then not go scene by scene.
- **Tags for the mode**: a crate that is picked up would change its archetype twice; as a field, it only gets a new body.

## Consequences

- Nodes' areas and contact signals do not report entities yet, and entities have no joints. Contact events come with the events of phase 6.
- A character of entities moves after all systems of `FixedUpdate`: a system sees where it was a step ago. A node still moves where its code says so.
- A kinematic body should be moved in `FixedUpdate`. Moved every frame, it is drawn unevenly.
