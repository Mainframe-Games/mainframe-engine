# ADR 0365 — Particles of entities on the canvas

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/2d/sprites-of-entities.md#particles

## Context

Entities have particles in 3D (ADR 0339), but not on the 2D canvas, where `GpuParticles2D` draws among the canvas items.

## Decision

- **`ParticleEmitter2D` with a `ParticleEffect2D`**, the pair that 3D has: the settings are a shared resource, what differs is in the component. It also has a colour and `Visible`, as other things on the canvas do.
- **An emitter is one thing on the canvas.** `ParticleEmitters2D` leaves a draw list for each, and `EntityCanvas` sorts, culls and draws it by the place of the entity, also when its particles have been left behind.
- **`ParticleQuads`** makes the quads and sets up the GPU's draw for nodes and entities. `ParticleEmitterDriver`, the kernels and `CanvasParticle.vk.vert` are the ones of the nodes.

## Alternatives

- **One component for 2D and 3D:** the transform would say which one it is, but textures and meshes, the visibility box and the colour differ, and half of the fields would mean nothing.
- **Particles as entities with sprites:** a spawn and a despawn for each, and none on the GPU.
- **Sorting particle by particle:** nobody asked, and it would cost a row for each.

## Consequences

- Emitters on the CPU that share a texture and a look are one draw. On the GPU each is its own.
- `GpuParticles2D` always has the same seed for an amount. An entity with `Seed` 0 draws one from `GameRandom`, so two fires do not look alike; the converter keeps the node's.
