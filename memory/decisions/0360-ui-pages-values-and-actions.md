# ADR 0360 — UI of entities: pages, values and actions

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/ui/ui-of-entities.md

## Context

A node shows UI with a `UiLayer`, a `UiDocument` below it, a data model bound to its fields and C# handlers on elements. Entities have no fields to bind and systems no object to hang a handler on. RmlUi may only be called on the main thread, and systems run on the workers.

## Decision

- **An entity with a `UiPage` is a document on a layer of its own.** One component instead of two nodes. Each page has its own RmlUi context, so its names need not be unique.
- **Systems do not touch RmlUi.** They write named values in plain memory (`UiPages`), which the main thread shows just before the UI's frame. Setting the same value again is free, so a system can set all of them every frame and needs no knowledge of what changed.
- **What the player does is an event.** An element says so with an `action` attribute, in the document. One listener per page hears them all, also for elements that a `data-for` makes later, and nothing has to be registered.
- **`UiView` and `UiScreen` are the document and the layer without nodes**, taken out of `UiDocument` and `UiLayer`, which keep their API and forward to them.
- **A page without values waits a frame**, so a document does not first load without the variables that the next system run gives it.
- **`GamePause`** is a resource, since a menu has to pause the game and only the tree could.

## Alternatives

- **Bind components by name from the document** (`{{ player.health }}`): short, but it needs reflection or generated accessors for every component, and a rule for which entity is meant. It can be added on top of values.
- **`data-event-click` with callbacks**: every name must be registered before the document loads, and a callback is not a system.

## Consequences

- Two systems that both take `ResMut<UiPages>` do not run side by side. They are short.
- `StringName`s are kept for good, so `action` names should not be made up of data; `value` is for that.
