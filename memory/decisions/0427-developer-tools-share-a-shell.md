# ADR 0427 — Developer tools share a shell in DevTools

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/tools/tool-shell.md

## Context

Studio's DAW needs what the old editor's workspace gave it: menus, tooltips, messages, a file picker, a theme, icons, and canvases inside documents (issue #386). Edit mode has a document of its own and will need some of the same.

## Decision

- **One base, `ToolShell`, over the engine's `UiOverlay`**, in `MainframeEngine.DevTools`, internal. Edit mode is one, the DAW will be another. Everything of the old workspace that is not about songs stays behind.
- **Documents are embedded and served under a folder** (`mf-tools/…`) by the UI's file interface. Before, edit mode pasted its style sheet into its document, which cannot carry images. Files in the package would end up in games' exports.
- **A drawn picture has a world of its own** with one entity, outside of the game's: the game's queries, state hashes and lists of entities do not see it.
- **The undo history stays where it is**, against what the proposal said: `UndoRedo` is part of Studio's core, since `mfe music edit` needs it without a window, and edit mode's own forgets changes to entities that are gone.
- **The icons are an atlas of the ones in use** (75 of Tabler's), drawn by a browser instead of Inkscape.

## Ruled out

- **Public types for games to build tools on:** no game asked, and the shell would then be bound to keep its API.
- **An `IToolShell` interface**, as in the proposal: there is one implementation, and tests run it without a GPU.
