# ADR 0440 — Edit mode holds the game, and lives with the debug server

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/tools/edit-mode.md, docs/proposals/in-game-editor.md

## Context

ADR 0317 planned edit mode for a tree of nodes, in an assembly `MainframeEngine.InGameEditor`, with `SceneTree.Paused` to stop the game. Since then the nodes are gone, and the debug link (ADR 0434) brought an
assembly that only Debug builds have and a way to hold a game without its knowing.

## Decision

- **In `MainframeEngine.DevTools`.** One assembly to keep out of exports, one switch (`MainframeDevTools`), one check in `template-smoke`. The engine finds `EditMode` by name.
- **Its document is embedded.** Assets of a package end up in every build of a game; a resource goes where its assembly goes.
- **It holds the game and does not pause it.** `Paused` is the game's: menus open on it and `ProcessMode` decides what runs on. Holding leaves no trace in what the game does afterwards.
- **It takes the devices before the recorder.** The game does not see that input, so an `.mfinput` recording has none of it. What a replay or the debug link sends still arrives.
- **The list and the selection are of entities**, a tree by `Parent`. Rows are made for what fits on the screen, not for the world.
- **A click selects the entity that was drawn**, a second one what it is attached to. Going to the top first would select a whole level when a building is meant.

## Ruled out

- **`IInspectorSource` over nodes and entities:** there is only one kind of thing to inspect now.
- **Pausing by time scale 0:** systems run on with a step of 0, and some divide by it.

## Consequences

- IE5 (#415) comes down to adding and removing components, and goes with the inspector (#412).
- The tool sees the game only between frames, as the debug server does.
