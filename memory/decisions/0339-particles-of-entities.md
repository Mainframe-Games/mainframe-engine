# ADR 0339 — Entities share a particle effect, and the tree simulates and draws them

- **Date:** 2026-12-23
- **Status:** accepted
- **Docs:** docs/rendering/particles-3d.md, docs/proposals/ecs-migration.md

## Context

Issue #370 wants particle emitters in entities. A `GpuParticles3D` has some twenty properties, a simulation with arrays or GPU buffers, and
is drawn as a visual of its world. Fifty campfires as entities have the same settings, and components hold no references.

## Decision

- **`ParticleEffect3D` is a resource with the node's settings**, and `ParticleEmitter3D` a component with a handle to it, plus what differs between
  emitters: emitting, speed, amount ratio, seed. `ParticleEffect3D.From(node)` takes the settings from a node.
- **The simulation stays out of the component**, in `ParticleEmitters`, which the tree runs after its last schedule, when transforms are final.
  It uses the nodes' `ParticleEmitterDriver`, so a node and an entity with one seed have the same particles, on both targets.
- **Emitters on the CPU are stepped as one job**, an emitter to a chunk. None reads another, so the result does not depend on the workers.
- **The renderer draws a `ParticleDrawSource`**, a small struct that the node and the entity both fill in, in place of the node.
- **`EntitySlots<T>`** is what audio, path finding and particles each had: an object outside the world for an entity, found through a slot number in its
  component, checked against the entity so that a copied component gets its own, and given back when the entity is gone.
- **`Finished` is true for one frame**, as `Countdown.TimedOut` is for one step.

## Alternatives

- **All settings in the component.** A row of over 100 bytes, copied to each campfire, that an edit of the effect does not reach.
- **Particles as entities.** A particle is 80 bytes in an array or on the GPU, and nothing asks for one of them.
- **A system in `Schedule.Extract`.** GPU emitters prepare buffers on the main thread, and the job is one of the tree's own steps.

## Consequences

- Entity emitters draw in the world of the tree's root, not in the worlds of sub-viewports.
- Blended ones draw after all blended visuals of nodes, not between them. This ends when nodes are entities.
- 2D emitters stay nodes until entities are drawn in 2D. `EmitParticle` is for nodes (for entities too since ADR 0406).
