# Making games without the editor

A game is made, run, debugged and exported with the engine alone. The editor's Game mode is frozen
([ADR 0291](../../memory/decisions/0291-editor-game-mode-frozen.md)) and nothing here needs it. The plan for the editor
is [Editor phase-out](future/editor-phase-out.md).

## The tools

| Task | Tool |
|---|---|
| New project | `dotnet new mfgame -n MyGame --engine-version X.Y.Z` (the `MainframeEngine.Templates` package; [Projects & GameHost](project-and-gamehost.md)) |
| Play, debug | The [VS Code extension](https://github.com/Mainframe-Games/mainframe-engine-vscode-extension) (`mainframe-games.mainframe-engine-extension`): ▶ Play and 🐞 Debug build and start the game; with a `.mfscene` open, ▶ plays that scene |
| Run from a terminal | `dotnet run --project MyGame.Desktop -- --scene Assets/Scenes/Level.mfscene` (`GameHost` flags in [Projects & GameHost](project-and-gamehost.md)) |
| See a scene or a UI | The extension's Engine preview (the real engine, re-rendered on every change), Scene preview, and Draft preview for `.rml` |
| Build a scene | Node code, or `.mfscene` JSON ([Scene serialization](scene-serialization.md)); scenes generated from code as the Demo does (`--write-scenes`, [Demo](demo.md)) |
| Project settings | Edit `project.mfproj` (versioned JSON, migrated on load) |
| Export | `mf-export` / `just export` with the presets in `project.mfproj` ([Game export](game-export.md)) |
| Profile | F12 dev overlay → Profiler ([Developer overlay](dev-overlay.md)); `--profile-trace` for a Chrome trace ([Profiler](profiler.md)) |
| Record gameplay | `--record <file.mp4>` ([Recording](recording.md)) |
| Animation clips | The `animate` skill and `mfe anim …` ([Animation](animation.md#the-mfe-cli)) |
| Localization | `mf-l10n` ([Localization](localization.md)) |

## A day's loop

1. Write or change node code in VS Code.
2. Keep the Engine preview open on the scene you are working on; it re-renders after each save.
3. ▶ Play to try it, 🐞 Debug to step through it.
4. `mf-export --preset <name>` when a build is due.

## Not covered yet

The editor's Terrain, Tiles, Sprites and Trees panels paint content by hand. Without them, those are built in code
(`Terrain3D`, `TileMapLayer`, `SpriteFrames`, `Tree3D` properties) or as JSON. Whether they need a tool of their own is
an open question in [Editor phase-out](future/editor-phase-out.md#open-questions).
