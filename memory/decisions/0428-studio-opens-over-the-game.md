# ADR 0428 — Studio opens over the game, as edit mode does

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/audio/daw.md

## Context

The DAW of the old editor becomes a part of the engine (issue #387). The proposal gave it an interface to its host, `IMusicHost`, with a target for adaptive music in the running game. The owner decided that the DAW opens on its own, without a
scene, and never beside a running game.

## Decision

- **No `IMusicHost`.** The one host is `DawWindow`, a `ToolShell`. Panels and windows call it directly, and tests run it without a GPU.
- **Studio is a developer tool like edit mode** (`IEngineTool`): the engine finds it by name, the tree is held while it is open, and opening one closes the other. The game's voices are paused, so Studio plays on the game's audio device alone.
- **`--music <song>` starts a game with no scene and no setup.** A game whose setup is slow, or fails, does not stand in the way of its music. The run's frames are Studio's, so `--max-frames` and `--screenshot` work.
- **One song is open at a time.** Tabs came from the old editor's documents, which had scenes in them too. A song stays open while Studio is closed.
- **`MainframeStudio` in the game's props puts it into Debug builds**, for games that build against a checkout. The package does the same when it is referenced.
- **Settings are per machine** (`studio.json` in the folder for user data), as MIDI keyboards are.

## Ruled out

- **A keyboard shortcut to open it:** the owner wants none for now.
- **Driving the running game's music:** a later step in the proposal.
- **A bus of its own for Studio:** with the game's voices paused there is nothing to dim.
