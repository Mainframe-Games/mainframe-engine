# ADR 0451 — Kept edits are put into the source file, one value at a time

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/tools/edit-mode.md#keeping-changes, docs/assets/hot-reload.md, docs/proposals/in-game-editor.md

## Context

Step IE4 (#414). What a developer changes in edit mode is tried out in a game that runs on: things fall, walk and are spawned meanwhile. Some of it is to be kept, the rest taken back. `EntityScene.FromWorld` saves
a whole world, with everything the game did to it.

## Decision

- **The file is changed, not saved anew.** The source `.mfscene` or `.mfres` is read as JSON, the values that were changed are put in as the codecs write them, and it is laid out as always. The diff in git is what
  the developer did and nothing else.
- **The value written is the one that was set**, not the one that the entity has by now. A crate that fell after it was moved is saved where it was put.
- **One row for each thing that is different**, however many steps it took: rows come from the undo history each time, and are not kept beside it. What was undone or set back is no row.
- **Hot reload brings the game in line** (ADR 0441). Edit mode writes the source, and the reload copies it and applies the difference. So a pasted entity is replaced by the one that the file now has, and the next change to it
  has a place to go. There is one definition of where the source folders are.
- **What no file can hold goes into a list** (`edits/*.mfedits.json`, and the clipboard), with the reason: entities and materials made in code, parts taken out of a scene within the scene. The engine does not edit C#.
- **A deleted entity stays alive without components** until it is kept, so that everything that refers to it is right again after a revert.
- **Closing the game with changes left asks first.** `Engine` can put off a close, which Silk.NET cannot: `Engine.Run` has the loop itself. Only the window's button and `SceneTree.Quit` ask; `run.quit` of the debug link and the
  end of a run do not, and then the list is written.

## Consequences

- An older version of a component or resource in the file is refused: the file is to be saved with this version first.
- Comments in a scene file are lost, as with every save.
- Entities without an id are found by their place in the file. Parts of a scene or model within the scene need an id there.
- Scenes that the game spawns beside the level (enemies, bullets) are not written: a change to one of them would change all.
