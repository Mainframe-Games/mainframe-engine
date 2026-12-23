# Proposal: Editor phase-out — Game mode frozen, Music and Video as their own apps

**Status:** accepted (2026-12-08)
**Milestone:** none

## Problem

The editor (`Mainframe-Games/mainframe-editor`, ADR 0289) has three modes: Game, Music and Video. The team no longer
builds games in Game mode: Mainframe Harness (Claude Code sessions, `just` recipes), the `mfe` CLI,
code-built scenes and `mf-export` cover the loop. Game mode still costs:

- engine code whose only caller is the editor: edit mode (`SceneTree.EditMode`/`EditModeScripts`,
  `Scene/Node.EditMode.cs`, ADR 0127), Simulate (`ViewportSimulation`, the guarded process loop in `SceneTree.Tick`),
  `[EditorIcon]` on 147 types, collectible code reload (`GameAssemblyLoader`, `TypeRegistry.UnregisterAssembly`), the
  editor camera override on `SceneViewport`, object-ID picking threaded through the mesh pipelines;
- a release, a test suite, render goldens and QA scripts to keep green on every engine bump;
- Music and Video, the two modes the team does use, live inside the Game-mode shell and ship only with it.

## Goals

- Freeze Game mode now: no new features, no fixes beyond keeping the editor building on an engine bump.
- A Mainframe music editor (a DAW): Music mode as its own app, built on Mainframe Engine.
- A Mainframe video editor: Video mode as its own app, built on Mainframe Engine.
- Games are made and exported with the engine alone: the template, Mainframe Harness, `mfe`, `mf-export`.
- Once Game mode is deleted, the engine holds no code whose only caller is the editor: it keeps hooks, the apps own
  the policy.

## Non-goals

- A replacement scene editor. Scenes are built in code or edited as `.mfscene` JSON and checked by running the game
  with `--scene`.
- New Music or Video features during the split: the apps start with what the modes do today.
- Removing the game-side link from exported games: it stays idle without its command-line flag (see Open questions).

## Design

### What a developer uses instead of Game mode

| Game-mode task | Without the editor |
|---|---|
| New project | `dotnet new mfgame` (template, `Templates/MainframeEngine.Templates`) |
| Play, debug | a `just` recipe from Mainframe Harness or `dotnet run -- --scene …`; any .NET debugger |
| See a scene or UI | run the game with `--scene` (Debug builds hot-reload `.rml`/`.rcss`) |
| Build a scene | node code, or `.mfscene` JSON; Demo-style `--write-scenes` generators |
| Project settings | edit `project.mfproj` (versioned JSON with migrations) |
| Export | `mf-export` / `just export` (references only `MainframeEngine`, not the editor) |
| Profile | the F12 dev overlay's Profiler section, `--profile-trace` (Chrome trace) |
| Animation clips | the `animate` skill and `mfe anim …` |

### The two apps

Each app is an `Engine` subclass with an RmlUi UI, like the editor today, in its own repository with the engine as
its `engine/` submodule (the ADR 0289 layout). Working names: **Mainframe Music** and **Mainframe Video**.

- **Mainframe Music** (superseded 2026-12-21 by [Studio](studio-package.md), an engine package; this app is not
  built) takes `MainframeEngine.Editor/Src/Music` (~22.5k lines), `Native/PluginHost` (`mfplughost`:
  VST3, MIDI, Vorbis) and its tests and goldens. It keeps the live link to a running game: watch, parameters,
  stingers, sections and reload after a bake (`EditorLink/MusicLink.cs`, protocol 6).
- **Mainframe Video** takes `MainframeEngine.Editor/Src/Video` (~8.3k lines), the `MainframeEngine.Video` library
  (MIT, from Cutback) and Whisper.net. It keeps reading the engine's `.mfcap.json` recording sidecar.
- Both modes lean on the editor shell today: `EditorWorkspace`, `EditorCommands`, the Output panel and FileSystem
  pickers. Each app gets its own small shell. Shared shell code is copied, not shared, until a third app needs it
  (ADR 0290's rule, applied to tools).

### The engine afterwards

The editor link becomes a **tools link**: the game side of the protocol the apps use (log streaming, status, music
commands, recording), not an editor protocol. Everything only Game mode used leaves the engine once Game mode is
deleted, not before: the frozen editor still builds against it until then.

| Engine code | After Game mode is deleted |
|---|---|
| `EditorLink/` (server, client, protocol, `MusicLink`, `FramedConnection`) | kept, renamed to the tools link |
| `ProfilerStreamer`, the profiler messages | removed unless an app reads them (Open questions) |
| Edit mode, `[Tool]`, `ViewportSimulation`, the guarded loop | removed; a generic hook stays only if an app needs it |
| `[EditorIcon]` | removed (an app that shows node icons keeps its own table) |
| `GameAssemblyLoader`, `TypeRegistry.UnregisterAssembly` | removed |
| `SceneViewport` camera override, editor-only gizmo paths | removed; debug drawing games use stays |
| Object-ID picking | kept opt-in or removed (Open questions) |
| `GameSession`'s editor path, `--editor-port`, `--frame-capture` | tools-link flags |

## Scenarios

Phase 1 (freeze):

- Given a new game from `dotnet new mfgame` on a machine without the editor, when `mf-export` runs its preset, then it
  writes the exported build. Test: `just template-smoke` (CI job "template") and `template-smoke-aot`.
- Given an engine bump in the editor repo, when it breaks a Game-mode feature, then the fix is the smallest one that
  builds and its tests are skipped with a pointer to this proposal, not repaired. Test: editor CI `just build`.

Phase 2 (Mainframe Music):

- Given Mainframe Music and a running game launched with the tools-link port, when the user changes an adaptive-music
  parameter, then the game's `AdaptiveMusicPlayer` follows it. Test: `ToolsLinkMusicTests` (new, in the app repo).
- Given a song bake in Mainframe Music, when it finishes, then the running game reloads the baked stems. Test:
  `ToolsLinkMusicTests.ReloadAfterBake` (new).
- Given a song saved by the editor's Music mode, when Mainframe Music opens it, then it plays and renders the same WAV.
  Test: the moved song render goldens.

Phase 3 (Mainframe Video):

- Given a recording made with `--record` and its `.mfcap.json`, when Mainframe Video opens it, then the trimming
  matches the editor's Video mode on the same file. Test: the moved `MainframeEngine.Video.Tests`.

Phase 5 (engine cleanup):

- Given the engine after cleanup, when its source is scanned, then no type, member or comment outside the tools link
  names the editor. Test: `EditorFreeEngineRuleTests` (new, like `FileExtensionRuleTests`).
- Given a game node that read `Tree.EditMode`, when it builds against the cleaned engine, then the build fails with
  the member gone, and the migration note says what to delete. Test: the Demo and the showcases build.

## Testing

- The engine's render tests and allocation gate after Phase 5: removing the ID pass and the edit-mode loop changes
  pipelines and the process loop, not output. Goldens must not change.
- `just bench` before and after Phase 5 on the baseline machine: the process loop and mesh pipelines get cheaper or
  stay the same.

## Human checklist

- [ ] Both developers make and ship a small game change for a week without opening the editor; gaps go into Open
  questions.
- [ ] Mainframe Music: VST3 instruments, MIDI keyboard input and live preview feel the same as Music mode.
- [ ] Mainframe Video: preview playback and export match Video mode.

## Task list

- [x] **Phase 1: freeze Game mode** (2026-12-08: [ADR 0291](../../memory/decisions/0291-editor-game-mode-frozen.md), [Making games without the editor](../engine/making-games-without-the-editor.md), the editor repo's notice; the milestone row waits for the state sync).
- [ ] **Phase 2: Studio.** Replaced (2026-12-21): Music moves into the engine as the opt-in `MainframeEngine.Studio`
  package instead of a Mainframe Music app, which is never built ([Studio](studio-package.md)); Music mode is removed
  from the editor when the package ships.
- [ ] **Phase 3: Mainframe Video.** New repo, its own shell, Video code and `MainframeEngine.Video` moved with history,
  its own release; Video mode removed from the editor.
- [ ] **Phase 4: delete Game mode.** When Phases 2 and 3 have shipped and the Human checklist's week holds: archive
  `mainframe-editor`, drop its release and the editor links from the docs site and README.
- [ ] **Phase 5: engine cleanup.** The table in [The engine afterwards](#the-engine-afterwards); the tools-link rename;
  `docs/design/` and `AGENTS.md` updated.

## Open questions

- Do terrain painting, tile painting, sprite slicing and tree editing (the editor's `Terrain/`, `Tiles/`, `Sprites/`,
  `Trees/` panels) need a non-editor replacement, or do games build those in code? The owner answers before Phase 4.
- Object-ID picking: keep it as an opt-in engine feature for games that pick with the mouse, or remove it until a game
  asks (ADR 0290)? The owner answers before Phase 5.
- Does any app read the profiler stream, or do the dev overlay and trace export cover profiling? The owner answers
  before Phase 5.
- Should exported games drop the tools link entirely (a build flag), or keep it idle behind its port flag? The owner
  answers before Phase 5.
- App names and whether each is free or sold. The owner answers before Phase 2.

## Related

- [ADR 0291](../../memory/decisions/0291-editor-game-mode-frozen.md): Game mode frozen.
- [Making games without the editor](../engine/making-games-without-the-editor.md).
- [ADR 0289](../../memory/decisions/0289-editor-and-showcase-repos.md): the editor and showcases moved to their own
  repos.
- [ADR 0290](../../memory/decisions/0290-game-pulled-engine-scope.md): games pull engine features.
- [ADR 0127](../../memory/decisions/0127-godot-edit-mode-scripts.md): edit-mode scripts.
- [Projects & GameHost](../engine/project-and-gamehost.md), [Profiler](../tools/profiler.md), [Recording](../tools/recording.md),
  [Adaptive music](../audio/adaptive-music.md).
