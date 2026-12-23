# ADR 0381 — The engine's own screens without nodes

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/ui/game-ui.md, docs/ui/ui-of-entities.md

## Context

The settings menu, the loading screen and the crash prompt were `UiDocument` and `UiLayer` nodes. The nodes go in the last ECS phase, and a game of systems had no way to open the menu.

## Decision

- **They are `UiOverlay`s**: plain objects with a `UiScreen` and a `UiView`, which the scene tree gives a frame, input and a change of language. One version serves games of nodes and of systems.
- **An overlay sees input before everything else**, the newest one first, and goes on while the tree is paused.
- **Systems open the menu with a resource**, `SettingsScreen`, as they pause with `GamePause`. Its `Open` is true for as long as the menu is there, so a system also learns that the player closed it.
- **Capturing a key is a class of its own** (`InputCapture`), which the menu and the `InputRebinder` node use.

## Alternatives

- **Entities with a `UiPage`**: a page shows values and reports actions. The menu has lists it builds, choices that write back and a capture that must see input before the UI. It would also stand in the game's world, where a game's queries and saves find it.
- **A second menu for games of systems**, with the node kept until the end: two copies of 700 lines to keep the same.

## Consequences

- The three types are no nodes or documents any more. Code that used them as such changes ([MF2012](../../docs/upgrade/2.0/patterns.md#MF2012)).
- `UiOverlay` is for the engine only. A game's own screens are `UiPage`s.
- A game of systems that writes its own rebinding menu has no capture to use yet.
