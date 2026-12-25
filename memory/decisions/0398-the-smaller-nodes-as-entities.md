# ADR 0398 — The smaller nodes as entities

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/2d/sprites-of-entities.md#groups, docs/2d/spine-of-entities.md#on-the-2d-canvas, docs/rendering/render-world.md#billboards, docs/rendering/scene-grid.md#grids-of-entities, docs/audio/audio.md#emitters-as-entities, docs/engine/ecs.md#input, docs/physics/physics.md#bodies-of-entities

## Context

Before the node tree goes (#380), each node type needs something for entities or a reason to have nothing. After terrain, water, trees and probes, the small ones were left: `Sprite3D`, `Grid3D`, `AudioPlayer`, `CanvasGroup` and
`ClipChildren`, `Skeleton2D` with `Bone2D`, `SpineSprite`, `InputRebinder`, `RayCast3D`, `RemoteTransform2D`, markers, and 2D bodies with several shapes.

## Decision

- **No component where others will do.** A `Sprite3D` is a `MeshInstance` of a quad with a new `FacesCamera`, which works for every mesh. A `SpineSprite` is the same `SpineFigure` with a `LocalTransform2D` instead of a `LocalTransform`. Several
  shapes are one `CompoundShape2D`, as in 3D. A marker is a place with a name.
- **No component for work.** `RayCast3D`, `InputRebinder` and `RemoteTransform2D` do something rather than are something. Systems do it, with world resources; the converter says which.
- **A group is a component on the parent** (`SpriteGroup`), and what is in it is found through `Parent`. Clipping is a flag of the group, as both draw into a picture first. Like `CanvasItem`s, groups in groups belong to the outermost.
- **A 2D bone is any entity** that has a `CanvasBone`, which names its skeleton and number. So bodies are bones without copying their places.
- **The weights are on the drawing, the bones on the entity,** so characters that look alike share one drawing.

## Consequences

- `SpriteGroup.Visible` hides what is below it, which nothing else does for entities.
- With groups in a world, each thing on the screen looks up its parents once a frame. Without any, nothing is looked up.
- A billboard is turned per view on the main thread and is a draw of its own; thousands are for particles or multimeshes.
- `SubViewport` (since: ADR 0399) and the multiplayer nodes are left.
