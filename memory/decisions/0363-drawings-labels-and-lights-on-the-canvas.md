# ADR 0363 — Drawings, labels and lights of entities on the canvas

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/2d/sprites-of-entities.md

## Context

After sprites (ADR 0362), a 2D game still needed nodes for what it draws with code, for text, for lights and for the tint and post-processing of its canvas. Most 2D nodes of the Demo are of its own type with an `OnDraw`.

## Decision

- **A drawing is a resource.** `CanvasDrawing` records the same `Draw…` calls as a node, entities show it by handle, and a class derived from it is what a node with an `OnDraw` becomes. Its properties are saved like those of any resource.
- **`OnDraw` runs on the main thread**, when the drawing is first shown and after `QueueRedraw`. The workers only read what it recorded.
- **`TextLabel` is for both worlds.** Which one it is in, its transform says. `LabelStyle` got a shadow for the canvas; `LabelBlock` lays out both.
- **`EntityCanvas` draws all of it.** A row is a sprite or a recorded list, so order, culling, batches and lights are written once, and tile maps can use lists too.
- **The look of the canvas is part of `SceneEnvironment`**, as `CanvasProfile`. A scene has one environment, which its file already holds.

## Alternatives

- **Shape components** (circle, rectangle, line): each a type with its own drawing code, and a game would soon need the next shape.
- **A label component for 2D**: the same text, style and `LabelTexts` a second time.
- **A canvas resource of its own**: a second thing to set, to save and to replace when scenes change.

## Consequences

- A drawing whose properties change must be told with `QueueRedraw`; a node does that in its setters.
- A game that sets a new `SceneEnvironment` for its 3D world has to take the `Canvas` over.
- 2D lights of nodes and of entities share the eight of a frame.
