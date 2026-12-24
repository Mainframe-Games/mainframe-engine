# ADR 0406 — The render tests are scenes of entities

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/tools/testing.md, docs/rendering/particles-3d.md, docs/rendering/camera-and-environment-of-entities.md

## Context

The render tests are what says that a frame is right. They have to run on entities before the nodes can go (#381). Two thirds do since #583. The rest had behaviour in nodes, or asked for something
that only a node could do.

## Decision

- **Scenes stay described as nodes of 1.x,** which are data (ADR 0403), and are shown as the entities that `mfe scene upgrade` makes of them. Their goldens did not change.
- **Behaviour is a system,** drawing is a `CanvasDrawing`, a view into a texture is an `OffscreenView` with a world of its own.
- **`SceneTree.EmitParticle(entity, …)`** starts a particle by hand. ADR 0339 had left that to nodes. An emitter that does not emit, and never did, takes them as well, so an effect can be only by hand.
- **`OffscreenView.PickAsync` and `PickRegionAsync`** answer what is seen at a pixel or in a rectangle of a view. They resolve entities of the world that the view shows, and give tasks, not handles to poll.
- **`RENDER_ENTITIES` is gone,** and with it the tests that held a scene of nodes against its entities.
- **Joints of entities draw like those of nodes:** one description of the shapes (`JointShapes3D`, `JointShapes2D`) reads the components, which nodes are described through too. Limits, red when stretched,
  grey when broken, disabled or waiting.
- **`render-extraction` stays on nodes:** it holds the culling of the render world against asking every node, and goes with them.

## Consequences

- An entity with a `Parent` that was spawned since the last frame has no `GlobalTransform` yet. Code between two propagations (navigation, audio, probe bakes) took that as the origin: the first path of an agent
  in a scene began at (0, 0). `EntityPlace` now works such a place out from the entities above it.
- An emitter that starts again while it is told not to emit stays quiet. It used to emit for one frame.
- `mfe scene upgrade` takes an `AudioPlayer`: it was refused for having no place, which an `AudioEmitter` does not need.
