# Making games without the editor

A game is made, run, debugged and exported with the engine alone. The editor's Game mode is frozen
([ADR 0291](../../memory/decisions/0291-editor-game-mode-frozen.md)) and nothing here needs it. The plan for the editor
is [Editor phase-out](../proposals/editor-phase-out.md).

## The tools

| Task | Tool |
|---|---|
| New project | `dotnet new mfgame -n MyGame --engine-version X.Y.Z` (the `MainframeEngine.Templates` package; [Projects & GameHost](project-and-gamehost.md)) |
| Day to day | [Mainframe Harness](https://github.com/Mainframe-Games/mainframe-harness): the project's Claude Code sessions, docs, Git and `just` recipes in one window |
| Play | A `just` recipe run from the harness, or `dotnet run --project MyGame.Desktop -- --scene Assets/Scenes/Level.mfscene` (`GameHost` flags in [Projects & GameHost](project-and-gamehost.md)) |
| Debug | Any .NET debugger on `MyGame.Desktop` (Rider, Visual Studio, VS Code with the C# extension) |
| Build a scene | Node code, or `.mfscene` JSON ([Scene serialization](../assets/scene-serialization.md)); scenes generated from code as the Demo does (`--write-scenes`, [Demo](../tools/demo.md)) |
| Project settings | Edit `project.mfproj` (versioned JSON, migrated on load) |
| Export | `mf-export` / `just export` with the presets in `project.mfproj` ([Game export](../export/game-export.md)) |
| Profile | F12 dev overlay → Profiler ([Developer overlay](../tools/dev-overlay.md)); `--profile-trace` for a Chrome trace ([Profiler](../tools/profiler.md)) |
| Record gameplay | `--record <file.mp4>` ([Recording](../tools/recording.md)) |
| Animation clips | The `animate` skill and `mfe anim …` ([Animation](../animation/animation.md#the-mfe-cli)) |
| Localization | `mf-l10n` ([Localization](../localization/localization.md)) |

## A day's loop

1. Change node code, from a Claude Code session in the harness or in your own editor.
2. Run the game on the scene you are working on (`--scene`) to try it; attach a debugger to step through it.
3. `mf-export --preset <name>` when a build is due.

## Not covered yet

A live preview of a scene or a `.rml` document while it is edited: run the game with `--scene` instead (Debug builds
hot-reload `.rml`/`.rcss`, [Game UI](../ui/game-ui.md)).

The editor's Terrain, Tiles, Sprites and Trees panels paint content by hand. Without them, those are built in code
(`Terrain3D`, `TileMapLayer`, `SpriteFrames`, `Tree3D` properties) or as JSON. Whether they need a tool of their own is
an open question in [Editor phase-out](../proposals/editor-phase-out.md#open-questions).
