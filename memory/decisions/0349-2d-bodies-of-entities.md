# ADR 0349 — 2D bodies of entities work as the 3D ones, with Box2D's ids and move events

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/physics/physics.md#bodies-of-entities-in-2d, docs/proposals/ecs-migration.md

## Context

Issue #373 wants for Box2D what [ADR 0348](0348-bodies-of-entities.md) made for Jolt: components for bodies, a sync that allocates nothing, one space with the nodes. In 3D, every body has a slot in
`JoltBackend3D`. In 2D, the space keeps a record for each node's body, and its queries kept their state in the space, so only one could run at a time.

## Decision

- **The same components and rules as in 3D**, on `LocalTransform2D`: one space, changed chunks in, awake bodies out, characters moved in the step.
- **Box2D's body id names a body**, also in what a character remembers about its floor: it has a generation, so one that is gone is noticed. The user data of the body is the record of
  a node, or the slot of an entity. The nodes' code did not have to move to slots.
- **What was agreed on is kept per slot** (position, rotation, velocity), and compared exactly. Reading them back from Box2D would not do: metres and a sine and cosine do not give the
  same pixels and radians again, and every body in a written chunk would look moved.
- **Writing back goes over Box2D's move events**, which it makes for every awake body anyway.
- **A kinematic body that moves by its velocity may not sleep**, and wakes what lies on it when it starts. Box2D puts slow ones to sleep on their way, and does not wake sleepers on a
  platform that starts.
- **A query's state is one object per thread** (`SpaceQuery2D`), so characters ask from the job workers. Box2D's trees are only read then.
- **`CharacterMover2D` has the rules of `CharacterBody2D`**, unchanged, for both.

## Alternatives

- **One generic sync for 2D and 3D**: the two libraries differ in what they need at every call; the shared part would have been the loop over the chunks.
- **A `BodyRecord2D` per entity**: an object on the heap for each.

## Consequences

- `KinematicCollision2D.Collider`, `RayHit2D.Collider` and `ShapeCastHit2D.Collider` can be null, as in 3D (MF2011).
- Areas, contact signals and joints leave entities out until the events of phase 6.
- Box2D.NET steps on one core and still allocates a little in its own step (ADR 0023).
