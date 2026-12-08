# ADR 0291 — The editor's Game mode is frozen; Music and Video become their own apps

- **Date:** 2026-12-08
- **Status:** accepted
- **Docs:** [docs/design/future/editor-phase-out.md](../../docs/design/future/editor-phase-out.md),
  [docs/design/making-games-without-the-editor.md](../../docs/design/making-games-without-the-editor.md),
  [ADR 0289](0289-editor-and-showcase-repos.md), [ADR 0290](0290-game-pulled-engine-scope.md)

## Context

ADR 0289 moved the editor to its own repository and noted that the owner might phase it out one day. That day has
come for Game mode: the team builds games with the `mfgame` template, the VS Code extension (engine preview, Play and
Debug), the `mfe` CLI, code-built scenes and `mf-export`, and no longer opens the scene editor. Game mode still costs
an editor release, tests, goldens and QA on every engine bump, and engine code whose only caller is the editor (edit
mode, Simulate, `[EditorIcon]`, collectible code reload, object-ID picking).

The editor's Music and Video modes are still used, but they ship only inside the Game-mode shell.

## Decision

- **Game mode is frozen** from today: no new features and no fixes beyond keeping the editor building on an engine
  bump. A Game-mode test an engine bump breaks is skipped with a pointer to the proposal, not repaired.
- **Music mode becomes Mainframe Music**, a DAW, and **Video mode becomes Mainframe Video**, a video editor: each an
  app on the engine in its own repository with the engine as its `engine/` submodule (the ADR 0289 layout).
- **Game mode is deleted**, and `mainframe-editor` archived, once both apps have shipped and the team has worked
  without the editor.
- **Then the engine drops what only Game mode used.** The editor link becomes a tools link for the two apps. Until
  Game mode is deleted the engine keeps everything the frozen editor builds against.
- **Games are made and exported with the engine alone.** The engine never needs the editor to create, run or export a
  game (it does not today: `mf-export` references only `MainframeEngine`).

## Ruled out

- **Deleting Game mode now:** Music and Video would have no home until their apps exist.
- **Keeping the editor and moving engine code out now:** the frozen editor still builds against that code; moving it
  first means maintaining hooks for a product nobody develops.
- **A replacement scene editor** (in VS Code or elsewhere): no game is blocked on one (ADR 0290). Scenes are built in
  code or as `.mfscene` JSON and checked in the VS Code extension's preview.
- **Music and Video as two modes of one smaller app:** they share no workflow, and each would carry the other's
  dependencies (`mfplughost`, Whisper.net).

## Consequences

- Visual scene authoring goes away. Terrain, tile, sprite and tree painting have no replacement yet (the proposal's
  open questions).
- Two new repositories and releases replace one; each app copies the small shell it needs.
- Engine bumps get cheaper once Game mode is deleted, and the engine's process loop and mesh pipelines lose their
  editor-only paths.
- Docs, the README and the docs site stop presenting the editor as the way to make a game.

## Revisit when

- A game is blocked on visual authoring (level layout, terrain, tiles) that code and the VS Code preview cannot
  cover.
- Someone outside the team wants to use the engine and needs an editor to start.
