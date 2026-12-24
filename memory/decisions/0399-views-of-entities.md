# ADR 0399 — Views into a texture for entities

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/rendering/camera-and-environment-of-entities.md#views-into-a-texture, docs/rendering/materials-and-meshes.md#offscreen-views-subviewport

## Context

`SubViewport` was the last visual node without anything for entities (#380). As a node it does two things at once: it draws into a texture, and its children live in a world of their own. In a world of
entities there are no children, and most uses want one or the other: a security camera shows the game's world, an item in the inventory must not.

## Decision

- **The picture is a resource, `OffscreenView`,** as materials, sprites and the UI refer to it. **Drawing it is a component, `RendersTo`,** so it starts and ends with an entity, as everything else that is shown.
- **With a camera on the same entity it shows the game's world.** Nodes could not do that: a `SubViewport` always had its own `World3D`.
- **A world of its own is a `World`,** made when it is first asked for. Not a tag or a layer in the game's world: queries of the game's systems would have to leave those entities out one by one.
- **Clips, particles and transforms run there without the game's systems.** An item should turn its idle clip without a setup of schedules; a game that needs more can run `Schedules` on that world itself.
- **The renderer keeps `SubViewport` as its idea of a view.** An `OffscreenView` has one that is in no tree. When the node goes, the class loses its base and nothing else changes.
- **In 2D, another look at the game's canvas has layer 0 alone,** because the other layers are the UI, which usually shows the view. A sprite that shows the view is left out: a target cannot be sampled while it is drawn.

## Consequences

- `EntityLighting`, the cameras and the particles of entities take a viewport or a `World3D` instead of the tree.
- A second look at the main world is culled and drawn again, but its instances, skeletons, sky and probes are worked out once.
- 3D views had been white on 2D sprites, nodes included. The canvas now samples them.
- No shadows in the views, as in reflection captures: the cascades belong to the window's camera.
