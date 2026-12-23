# ADR 0361 — Labels, markers and panels of entities

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/ui/labels-of-entities.md, docs/ui/ui-of-entities.md

## Context

UI in the 3D world was three nodes: `Label3D`, `UiMarker3D` with its host, and `UiPanel3D`. Components hold no strings, many labels look alike, and all three have a renderer that must not exist twice.

## Decision

- **A component says what is its own, a resource what is shared.** `TextLabel` and `UiMarker` have the text, the colour or the value; `LabelStyle` and `MarkerStyle` have the rest.
- **Fixed text is a `StringName`, text made up at run time is in `LabelTexts`.** Names stay in memory for good, which is right for "Guard" and wrong for the damage of every hit. The first is translated,
  the second shown as it is.
- **A panel is a page with a `UiPanel`.** Values and actions are the same whether a page is over the game or on a wall, and the entity's `MeshInstance` shows it, so culling, shadows and
  own meshes need nothing new.
- **One implementation.** `LabelRun` (glyphs), `MarkerRows` (placing and rows) and `PanelHost` (context, texture, pointer) are taken out of the nodes, which keep their API and use them.

## Alternatives

- **All settings in the component**: a label would be over 100 bytes, and changing a style would mean changing every label.
- **The text as bytes in the component**: a fixed length that is too short for some and wasted on others.
- **A panel component with a source of its own**: a second way to give a document values and to hear its buttons.

## Consequences

- `UiServer.Panels`, `FocusedPanel` and `HoveredPanel` give nodes only; those of entities are in `UiPages`.
- The engine adds a `MeshInstance` to an entity with a panel, a component that the game has not written.
