# Projects, GameHost and the editor link

## Purpose

How a game is laid out and run without an `Engine` subclass, and the engine-side pieces the editor builds its
project workflow on (M10 E4): the project file, `GameHost`, input actions, log routing, the editor link used by
out-of-process play, collectible loading of game assemblies for code reload, and the `mfgame` template. The editor UI
that drives them lives in its own repository, [mainframe-editor](https://github.com/Mainframe-Games/mainframe-editor)
([Editor → Projects](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#projects)).

Decisions: [project file + GameHost](../../memory/decisions/0090-project-file-and-gamehost.md),
[log sinks](../../memory/decisions/0091-structured-log-sinks.md),
[editor link](../../memory/decisions/0092-editor-link-protocol.md),
[collectible game assemblies](../../memory/decisions/0093-collectible-game-assemblies.md),
[template engine reference](../../memory/decisions/0094-game-template-engine-reference.md).

## Key types

| Type | File | Notes |
|---|---|---|
| `ProjectSettings` (+ `WindowSettings`, `PhysicsProjectSettings`, `AudioProjectSettings`, `LocalizationProjectSettings`, `RenderingProjectSettings`, `SavesProjectSettings`) | [Project/ProjectSettings.cs](../../MainframeEngine/Src/Project/ProjectSettings.cs) | the contents of `project.mfproj`; `Load`, `Parse`, `Save`, `ToJson`, `ToEngineOptions` |
| `ProjectSettingsFormat`, `ProjectMigration` | [Project/ProjectSettingsFormat.cs](../../MainframeEngine/Src/Project/ProjectSettingsFormat.cs) | reader/writer, `format` migrations |
| `GameHost : Engine`, `GameHostOptions`, `GameSession` | [Project/](../../MainframeEngine/Src/Project/) | runs a project; command line; the testable session logic |
| `UserSettings`, `UserSettingsSection` | [Project/UserSettings.cs](../../MainframeEngine/Src/Project/UserSettings.cs) | the player's `settings.json`: audio, input, display, language ([below](#user-settings)) |
| `InputMap`, `InputAction`, `InputBinding`, `InputState`, `Input` | [Scene/Input/](../../MainframeEngine/Src/Scene/Input/) | actions; per-tree polled state (`SceneTree.Input`); static facade |
| `Log`, `LogEntry`, `ILogSink`, `ConsoleLogSink`, `FileLogSink`, `JsonLinesLogSink`, `MemoryLogSink` | [Debugging/](../../MainframeEngine/Src/Debugging/) | structured log routing |
| `UserDataPaths`, `EngineInfo` | [Core/](../../MainframeEngine/Src/Core/) | per-user folders; engine version |
| `SaveServer`, `SaveSchema<T>`, `SaveInfo`, `SaveSlotInfo`, `SaveResult`, `SaveLoad<T>`, `SaveOptions` | [Saves/](../../MainframeEngine/Src/Saves/) | save games: slots, `.mfsave` files, async writes, recovery |
| `ISaveStorage`, `LocalSaveStorage`, `ICloudSaveBackend`, `CloudSaveMeta`, `CloudSaveFile`, `SaveConflictPolicy` | [Saves/](../../MainframeEngine/Src/Saves/) | storage seam; local files; the cloud hook (M13 backends) |
| `EditorLinkProtocol`, `EditorLinkClient`, `EditorLinkServer`, `EditorLinkLogSink` | [EditorLink/](../../MainframeEngine/Src/EditorLink/) | game ↔ editor channel |
| `GameAssemblyLoader`, `Debouncer`, `DebouncedFileWatcher` | [Project/](../../MainframeEngine/Src/Project/) | code reload support |
| `mfgame` template | [Templates/MainframeEngine.Templates](../../Templates/MainframeEngine.Templates/) | `dotnet new` project template |

## A game project

```text
MyGame/                      ← dotnet new mfgame -n MyGame --engine-version X.Y.Z (the MainframeEngine package)
├─ project.mfproj            ← ProjectSettings (copied next to the app)
├─ Assets/                   ← icon, audio buses, a sample shader
├─ MyGame/MyGame.csproj      ← class library: components, systems, Game.Setup (generator as analyzer)
├─ MyGame.Desktop/           ← exe: return GameHost.Run(args, MyGame.Game.Setup, typeof(MyGame.Game).Assembly);
```

`MyGame.Desktop` is the game's desktop *head*: the executable for Windows, macOS and Linux. The planned mobile heads
(`MyGame.Android`, `MyGame.iOS` — [mobile](../proposals/mobile.md)) sit next to it over the same library. The desktop project
copies `project.mfproj` and `Assets/**` to its output; engine content and natives come through the engine project
reference, as for the Demo. The editor loads `MyGame.dll` (the library), never a head; Play builds and runs the desktop
project (`GameProjectLayout.DesktopProjectOf`). Projects made before the rename have `MyGame.Launcher`, which the editor
still finds when there is no `*.Desktop` project.

## `project.mfproj`

JSON in the [scene-format](../assets/scene-serialization.md#file-format) conventions (UTF-8, LF, indented, comments and trailing
commas tolerated). Only values that differ from the defaults are written, except `format`, `name` and
`engineVersion`; whole sections are omitted when default.

```jsonc
{
  "format": 5,
  "name": "Space Game",
  "engineVersion": "0.4.2",                    // the engine the project was created with / upgraded to
  "userDataName": "SpaceGame",                 // the user data folder's name (default: name); keep it stable
  "mainScene": "scn_0123456789ab",             // UID or Assets/ path
  "assemblies": ["SpaceGame"],                 // game assemblies (types registered before scenes load)
  "isDemo": true,                              // this build is the game's Steam demo (see Demo builds)
  "steam": { "appId": 480, "demoAppId": 481, "devAppIdFile": true, "restartThroughSteam": true },
  "window": { "title": "Space!", "width": 1920, "height": 1080, "vsync": false, "maxFps": 144, "icon": "Assets/icon.png" },
  "physics": {
    "ticksPerSecond": 120, "maxStepsPerFrame": 8,
    "3d": { "gravity": [0, -20, 0], "substeps": 2, "velocitySteps": 12, "positionSteps": 3,
            "allowDeactivation": false },
    "2d": { "gravity": [0, -500], "pixelsPerMeter": 64, "substeps": 8, "allowSleep": false, "continuous": false }
  },
  "input": {
    "jump": { "bindings": ["key:Space", "pad:A"] },
    "move_left": { "deadzone": 0.25, "bindings": ["key:A", "axis:LeftX-"] }
  },
  "audio": { "enabled": true, "busLayout": "Assets/Settings/AudioBusLayout.mfres", "sampleRate": 44100, "bufferMs": 20 },
  "localization": { "defaultLocale": "es", "sourceLocale": "en", "fallbacks": ["es"], "directory": "Assets/locale", "domain": "messages" },
  "rendering": { "exposure": 1.1, "shadows": "Low" },
  "ui": { "scaleMode": "ScaleWithScreenSize", "referenceResolution": [1920, 1080], "matchWidthOrHeight": 1, "minScale": 0.5 },
  "loading": { "async": true, "screen": "Assets/UI/loading.rml" }, // ADR 0183: the start scene loads behind a loading screen
  "saves": { "maxBytes": 16777216, "backups": 2, "compression": "none", "thumbnails": true,
             "thumbnail": { "width": 320, "height": 180 } },
  "navigation": { "workers": 2 }                       // G3.10: lanes for async path queries
}
```

- **Versioning.** `format` is `ProjectSettingsFormat.Current` (7; format 1 had a top-level `steamAppId`, which the
  1 → 2 migration moves to `steam.appId`; the 2 → 3 migration writes `ui.scaleMode: "ConstantPixelSize"` into projects
  that have none, so their UI keeps its size; the 3 → 4 migration moves every `Content/…` path value to `Assets/…`,
  the content folder's new name, ADR 0197; the 4 → 5 step changes nothing: it guards the `export` presets from older
  editors, ADR 0229; 5 → 6 generates the `packKey`, ADR 0240; 6 → 7 changes nothing: it guards the `navigation` section,
  G3.10). Older files run through `ProjectMigration` steps
  (`From` → `From + 1`, each editing the `JsonObject`) before they are read; newer files are rejected ("update the
  engine"). `engineVersion` is advisory: `GameHost` warns when its major/minor differs from `EngineInfo.Version`
  (development builds `0.0.0-*` never warn).
- **Window mode**: `window.mode` (`maximized` default, `windowed`, `fullscreen`, `exclusiveFullscreen`; optional key, no
  migration) → `EngineOptions.WindowMode`, applied once the window is placed, so restoring a maximized window returns to
  `width` × `height` centred. A player's saved `display.mode` wins (`UserSettings.WindowMode` falls back to the project's).
  Automated runs (`--hidden`, `--max-frames`, `--screenshot`, `--loading-screenshot`, `--record`) and `--windowed` open
  windowed at the project's size, so captures keep their size (a game that sizes its own window from a flag passes
  `--windowed`: the Forest's launcher does for `--resolution` and `--benchmark`, since un-maximizing is asynchronous). Engine subclasses (the editor, tests) default to windowed. The editor's
  Project Settings show it under Window.
- **Rendering**: `exposure` → `IVulkanContext.Exposure`, `shadows` → `RenderServer.ShadowQuality`, `antiAliasing`
  (`None` default, `Fxaa` or `Taa`; ADR 0154, ADR 0166) → `IVulkanContext.AntiAliasing`, `taaSharpness` (0–1, default
  0.25, written only when it differs; the sharpen after TAA) → `IVulkanContext.TaaSharpness`, `taaSupersampledHistory`
  (bool, default false, written only when on; TAA's history at twice the output, ADR 0304) →
  `IVulkanContext.TaaSupersampledHistory`, `pipelinedFrames` (bool, default false: frames are recorded on a
  [thread of their own](../rendering/pipelined-frame.md), ADR 0437) → `Engine.PipelinedFrames`, `waterSsr` (`Off`,
  `Low` default, `High`: refracting water's screen-space reflections, ADR 0173) → `RenderServer.WaterSsr`,
  `waterSsrMaxDistance` (metres, default 0: the tier's; finite, ≥ 0, written only when it differs; ADR 0299) →
  `RenderServer.WaterSsrMaxDistance`,
  `volumetricFogQuality` (`High` default: half resolution and 24 steps; `Medium`: quarter and 12; ADR 0276) →
  `RenderServer.VolumetricFogQuality`, `cloudQuality` (`Volumetric` default: the clouds' quarter-resolution ray march;
  `Layer`: the sky shader's 2D layer; ADR 0297) → `RenderServer.CloudQuality`, and ADR 0174's
  render scaling under Godot's names: `scaling3DMode` (`Bilinear` default, `Fsr`, `Taau`, `Dlss`, which is `Taau` where [DLSS](../rendering/post-processing.md#dlss) cannot run) → `IVulkanContext.Scaling3DMode`,
  `scaling3DScale` (0.25–1, default 1: native) → `IVulkanContext.Scaling3DScale`, `fsrSharpness` (0–2 stops, default 0.2)
  → `IVulkanContext.FsrSharpness`, and `meshLodThreshold` (pixels of projected error a mesh level of detail may show, default
  1, 0 = full detail; G6.4) → `RenderServer.MeshLodThreshold`, `textureStreaming` (default false) and `textureBudgetMB`
  (default 1024, at least 16) → `RenderServer.TextureStreaming`/`TextureBudgetMB` ([Texture streaming](../rendering/texture-streaming.md),
  ADR 0302) (optional keys: no migration; [Post-processing → Render and output resolution](../rendering/post-processing.md#render-and-output-resolution)), all applied
  by `GameHost.OnLoad`. The editor's Project Settings show them under Rendering.
- **UI** (`UiProjectSettings`, ADR 0181; [Game UI → Scaling](../ui/game-ui.md#scaling)): how every game UI follows the window
  — each page in its default `UiScaleMode.Project`, the developer overlay (F12) and the RmlUi debugger. `scaleMode`
  is `ScaleWithScreenSize` (the default for new projects: the UI is authored for `referenceResolution`, default
  `[1920, 1080]` pixels, and 1 dp = framebuffer ÷ reference, so 2560×1440 draws it at 1.333 and 4K at 2) or
  `ConstantPixelSize` (1 dp = the content scale, the engine's behaviour before format 3). `matchWidthOrHeight` (0 =
  width, 1 = height, default 1; between: a log-space blend, Unity's formula), `minScale`/`maxScale` (0 = no limit) clamp
  the result. `ToScaling()` → `UiServerOptions.Scaling` (`GameHost.CreateUiOptions`); change it at run time with
  `UiServer.Scaling`. The editor's Project Settings show it under UI.
- **Loading** (`LoadingProjectSettings`, ADR 0183; [Async loading](#async-loading-and-the-loading-screen-adr-0183)): `async`
  (default true) makes `GameHost` load the start scene on a worker thread behind a loading screen; `screen` is the
  screen's document (`.rml` binding the `loading` data model), null (default) the engine's
  (`LoadingScreen.DefaultSource`), `""` none. Optional keys, no migration.
- **User data** (`userDataName`, Godot's `config/custom_user_dir_name`): the name of the game's per-user folder
  (`GameHost.UserDataDirectory`: logs, saves, settings); when unset, `name` is used (`ProjectSettings.UserDataFolderName`).
  Set it once and keep it, so renaming the project or its window title never orphans player data; the template sets it
  to the project name at creation, and the Demo has one. An optional key: no format bump (older engines warn and ignore it).
- **Saves** (`SavesProjectSettings`, [Save games](#save-games)): `maxBytes` (the largest payload, uncompressed, default
  16 MiB), `backups` (previous versions kept per slot, 0–16, default 2), `compression` (`"none"` default or `"gzip"`),
  `thumbnails` (default false; true makes `ToEngineOptions` turn on `EngineOptions.EnableFrameCapture`, which slows some
  drivers, so it is opt-in) and `thumbnail.width`/`height` (default 320×180). `SaveOptions.FromProject` reads them.
  Optional keys, no migration.
- **Export presets** (`export`, G5; [Game export](../export/game-export.md#preset-schema-projectmfproj--export)): an array of
  `ExportPreset`s for File › Export and `mf-export` (`name`, `platform`, `rid`, `output`, `configuration`, `demo`,
  `steam`, `version`, `icon`, publish options, `include`/`exclude` globs, macOS signing). Format 5 added the section;
  the step 4 → 5 changes nothing, it only makes an older editor refuse the file instead of dropping the presets on save.
  Exported builds carry no presets.
- **Pack key** (`packKey`, G19 phase 3, [ADR 0240](../../memory/decisions/0240-committed-pack-key.md)): 32 random bytes in
  base64 that exports encrypt `Assets.mfpak` with, committed with the project. Format 6's step 5 → 6 generates it;
  until the file is saved `ProjectSettings.PackKeyUnsaved` is true and exports refuse to encrypt (`pack-key-missing`).
  The editor saves it when it opens such a project, and `mf-export --init-pack-key` saves one from scripts. Exported
  builds carry no key.
- **Errors** are `InvalidDataException`s naming the file and the setting (`'project.mfproj': window.width must be an
  integer.`); unknown keys log a warning and are ignored.
- **Physics**: `ticksPerSecond` → `EngineOptions.PhysicsTicksPerSecond` (the tree's fixed tick), `3d`/`2d` → the
  `PhysicsSettings3D`/`2D` the engine builds `PhysicsServer3D`/`2D` with (gravity, substeps, solver, sleeping,
  determinism), `maxStepsPerFrame` → `SceneTree.MaxPhysicsStepsPerFrame` at `GameSession.Start`.
- **Audio bus layout**: a reference to the `.mfres` resource ([Audio](../audio/audio.md#buses)) the `AudioServer` loads; missing
  → the built-in default layout, invalid → the default with an `[ERROR]`.
- **Localization** (`LocalizationProjectSettings.ToOptions()` → `EngineOptions.Localization`, `defaultLocale` →
  `EngineOptions.Locale`): the engine constructor calls `Tr.Configure` with them before any game code runs, so the
  catalog folder, domain, source locale and fallback chain are the project's. `defaultLocale` is used when catalogs
  exist for its chain (itself, its parents or the fallbacks), else the OS language under the same rule, else the source
  locale; `--locale` (the player's choice) overrides it. Fallbacks never apply to the source language itself.
- **Shadows** (`RenderServer.ShadowQuality`, applied in `GameHost.OnLoad` before any visual exists): `Off` runs without
  shadow maps (`ShadowsEnabled = false`); `Low`/`Medium`/`High` apply `ShadowQualitySettings.For(level)` to the shadow
  system — atlas size, PCF filter, cascade limit and per-map resolution limit
  ([shadow quality levels](../rendering/shadow-system.md#quality-levels)). `High` is the shadow system's defaults.
- **Steam** (`SteamProjectSettings`, the editor's Steamworks section; [Steamworks](../networking/steamworks.md#project-settings)):
  `appId` (full game) and `demoAppId` (the demo's own Steam app). `ProjectSettings.SteamAppId` is the one this build
  uses — `demoAppId` when `isDemo`, else `appId`; 0 leaves Steam off — and becomes `EngineOptions.SteamAppId`.
  `devAppIdFile` (default true) lets development runs start Steam without being launched by it; `restartThroughSteam`
  (default false) makes shipped builds started outside Steam relaunch through it.

### App name and icon (ADR 0182)

`name` is the game's player-facing name and `window.icon` (a PNG, `Assets/…`) its icon, everywhere:

- **Run time.** The window title when `window.title` is unset, the user data folder (`GameHost.UserDataDirectory`), and
  `window.icon` → `EngineOptions.IconPath` (the SDL window/taskbar icon on Windows and Linux; on macOS the Dock icon of
  an unbundled run — a bundled one keeps its `.icns`, see [Release → Game executables](../export/release.md#game-executables-adr-0182)).
- **Build time.** [`build/MainframeGame.props`](../../build/MainframeGame.props) reads `name`, `window.icon` and
  `version` (the first such strings in the file; JSON escapes are not decoded) into `MainframeAppName`,
  `MacAppDisplayName`, `MacAppIcon` and `MacAppVersion`: the macOS development bundle `bin/<cfg>/net11.0/<name>.app`,
  `Product` and the executable's `AssemblyTitle` (Windows file description). Desktop projects override them (an `.icns`
  on Apple's icon grid in `MacAppIcon`, an `.ico` in `ApplicationIcon`).
- **Exports.** [Game export](../export/game-export.md) names the `.app` and the executable from `name` and takes the icon from
  `window.icon` unless a preset sets its own ([Release → Games](../export/release.md#games)). The props' searches for `window.icon`
  and `version` stop at the `export` section, whose presets have icons and versions of their own.

Renaming a game moves its user data folder (settings, saves, logs) with it unless `userDataName` pins the folder's
name (new projects set it). The editor's Project Settings already edit `name` and `window.icon`.

### Demo builds

`isDemo` (Application › Demo Build) marks the game's **Steam demo** build, as opposed to the full game:

- **Compile time.** Every project of the game imports the engine's
  [`build/MainframeGame.props`](../../build/MainframeGame.props) (the template's `Directory.Build.props` does, as does
  `Examples/Demo`'s). It reads
  `isDemo` from the nearest `project.mfproj` and, when true, adds `DEMO` to `DefineConstants`, so game code separates
  the builds with `#if DEMO` / `#if !DEMO` (cut content, a "buy the full game" screen). A build overrides the file with
  `-p:MainframeDemo=true|false`: `dotnet publish MyGame.Desktop -c Release -p:MainframeDemo=true` makes the demo from
  the same checkout as the full game.
- **Run time.** The props also stamp every game assembly with `[AssemblyMetadata("MainframeDemo", "true|false")]`.
  `GameHost.Run` sets `ProjectSettings.IsDemo` from it (`GameHost.BuiltAsDemo`; the entry assembly first), so the
  running game agrees with how it was compiled even when `-p:MainframeDemo` differs from the copied project file.
  `GameHost.IsDemo` is the runtime check; Steam starts with the demo app id; the log says `Demo build (Steam app N)`.
- **Exports.** An export preset's `demo` passes `-p:MainframeDemo=true|false` and writes `isDemo` into the exported
  `project.mfproj`, so one project ships the full game and its demo with no manual edit (two presets, e.g. "Windows
  (Steam)" and "Windows (Steam demo)"; [Game export](../export/game-export.md)).
- The editor builds and loads the game with the project's `isDemo`; save the setting and Play (or Build & Reload) to
  switch. Projects created before `MainframeGame.props` add the import to their `Directory.Build.props` by hand.

## GameHost

```csharp
// MyGame.Desktop/Program.cs
return GameHost.Run(args, MyGame.Game.Setup, typeof(MyGame.Game).Assembly);   // systems and entities
return GameHost.Run(args, typeof(MyNode).Assembly);                           // or nodes: mainScene in project.mfproj
```

`GameHost.Run` parses the command line, loads the project (`--project`, else `project.mfproj` next to the app),
adds a `FileLogSink` (`{user data}/{name}/logs/{name}.log`), loads the game assemblies (the ones passed plus
`ProjectSettings.Assemblies`, by name) and runs a `GameHost`. Exit code: 0, 1 (failed start, e.g. the main scene
does not load), 64 (bad command line), 70 (unhandled exception) or the game's own; [Run reports](../tools/run-reports.md#exit-codes) has them all.

| Flag | Effect |
|---|---|
| `--project <path>` | project file or folder |
| `--scene <uid\|path>` | start this scene instead of `mainScene` (editor "play current scene") |
| `--editor-port <n>` | connect the editor link to `localhost:n` |
| `--headless` | no window, renderer or audio device: a dedicated server (`HeadlessHost`, below) |
| `--max-frames <n>` · `--fixed-fps <n>` · `--hidden` · `--no-vsync` · `--validation` | headless/CI runs |
| `--time-scale <x>` | start with `SceneTree.TimeScale` x (0–100; Godot's `Engine.time_scale`): smokes speed through slow parts. With `--fixed-fps n` each update is still 1/n s of real time (the same step count) and x/n s of game time |
| `--no-log-file` | no log file |
| `--locale <name>` | start in this locale (overrides `localization.defaultLocale`) |
| `--screenshot <file.png>` | save the frame `--max-frames` ends on (frame 60 without it) as a PNG |
| `--frame-capture` | allow `SceneTree.CaptureFrame` (a game's own screenshot harness; implied by `--screenshot`) |
| `--screenshot-at <frames>` · `--screenshot-dir <dir>` | save a PNG at each of these updates (`60,240`) as `<dir>/frame-000060.png` (default `screenshots`); rejected with `--headless` |
| `--seed <n>` | seed `GameRandom`, the game's random numbers ([Seeded runs & input replay](../input/input-replay.md)) |
| `--record-input <file.mfinput>` · `--replay-input <file.mfinput>` | record the input devices to a file, or replay one in place of the devices (sets `--fixed-fps`, `--seed`, `--scene` from the file, `--sync-load`). Both together write the replay to a new file with this run's state hashes |
| `--watch-out <file.jsonl>` · `--watch <file.json>` | write watched values per update and the run's events as JSON Lines; the second names the values (default: every moving physics body). `mfe upgrade baseline` uses them ([Keeping the game the same](../upgrade/2.0/sameness.md#recording-a-baseline)) |
| `--state-at <tick>` · `--state-out <file.jsonl>` | write every component of every entity before this tick, then quit ([Seeded runs & input replay](../input/input-replay.md#state-hashes)) |
| `--report <file.json>` · `--fail-on <list>` · `--budget cpu=<ms>,gpu=<ms>` · `--timeout <s>` · `--log-json <file.jsonl>` | say whether the run worked: a JSON report, exit codes with a meaning, a JSON log. `mfe run` passes them ([Run reports](../tools/run-reports.md)) |
| `--debug-port <n>` | let `mfe debug` hold, step, read and change the running game, on this port of 127.0.0.1 (0: a free one); Debug builds only ([Debug link](../tools/debug-link.md)) |
| `--music <song>` · `--music-view <view>` | open Studio with this song and no scene; closing it ends the game. Debug builds with Studio only ([Studio's window](../audio/daw.md)) |
| `--watch-code` | build and reload the game's code when a source file is saved; Debug builds only ([Code reload](../tools/code-reload.md)) |
| `--dev-overlay` | start with the developer overlay (F12) shown (QA captures) |
| `--sync-load` | load the start scene synchronously, without the loading screen (as `loading.async: false`; before/after timings) |
| `--async-cells` | read the cells of [streamed worlds](world-streaming.md) on workers although the frame rate is fixed: a benchmark flight with the frame times of the played game |
| `--loading-hold <s>` | keep the loading screen up at least this long before the scene enters (QA of its look) |
| `--loading-screenshot <file.png>` | save the loading screen's first frame at or past half progress (QA) |
| `--record <file.mp4>` | record gameplay (live; offline with `--fixed-fps`) with the user's ffmpeg and write `file.mp4.mfcap.json`; starts on the first update, so loading is recorded; implies frame capture; rejected with `--headless` ([Gameplay recording](../tools/recording.md)) |
| `--record-scale <n>` | fixed content scale for the recording (a 1920×1080-point window at 2 is 4K, if the display can hold it) |
| `--ffmpeg <path>` | the ffmpeg to record with (else `MAINFRAME_FFMPEG`, `PATH`, common install folders) |
| `--profile` | the [frame profiler](../tools/profiler.md) records from the first frame (`ProfilerOptions.RecordFromStart`) |
| `--profile-trace <file.json>` | record, and write a Chrome trace (Perfetto) on exit, or after `--profile-frames` frames and then quit ([Profiler → Trace export](../tools/profiler.md#trace-export)) |
| `--profile-frames <n>` | loaded frames the trace keeps (loading frames excluded, like `--max-frames`); needs `--profile-trace` (a bad command line without it) |
| `++ …` | everything after `++` is the game's (`GameHost.UserArgs`, Godot's `OS.get_cmdline_user_args`), never parsed by the host |

Anything else before `++` is left in `GameHostOptions.Remaining` for the game. `GameHost.IsDebugBuild` is true when the
game's first assembly was compiled in Debug (developer keys), `GameHost.IsHeadless` under `--headless`. Nodes ask the host to quit with
`SceneTree.Quit(code)`; `GameHost.Project` is the running project's settings (its `version` for build stamps).

Startup: `ProjectSettings.ToEngineOptions()` (window, VSync, physics settings and tick, audio, localization, Steam) +
the flags + `CreateUiOptions` (the UI scale, hot-reload folders) → `Engine` constructor (`Tr.Configure`) → `GameSession` (connects the editor link first) → `OnLoad`:
`base.OnLoad()`, the `SaveServer` (`GameHost.CreateSaveServer`: `LocalSaveStorage` in `{user data}/saves`, registered last
so it is disposed — and flushed — first on close), frame cap, exposure, shadow quality; then, on the **first update** (the window is up: SDL shows it
after `OnLoad`, ~0.3 s on macOS, and Godot readies its scene with the window already there) and with that update's
delta discarded (`Engine.DiscardFrameDelta`, so start-up time never reaches the game; with `--fixed-fps` the frame keeps the fixed delta like every other, as Godot's first frame does: ADR 0135), `GameSession.Start`: input map → `Tree.Input.Map`, `MaxStepsPerFrame`, then
`Tree.ChangeSceneToFile(--scene ?? mainScene)` and the game's [setup](#a-game-of-systems) — or, by default, `GameSession.StartAsync` (below). Each frame
`GameSession.Update` applies editor commands and reports status. `GameHost` can be subclassed (call the bases); subclassing `Engine` directly still works (the editor and render-test host do).

The profiler's settings are `EngineOptions.Profiler` (`ProfilerOptions`: `RecordFromStart`, `GpuTimings`,
`DetailedGpuZones`, `HistoryFrames`, `EventCapacity`, `MaxGpuZones`, `SpikeSlots`, `TrackAllocations`, `AudioThread`;
[Profiler → Options](../tools/profiler.md#options)). The `--profile*` flags set `RecordFromStart` and grow `HistoryFrames` and
`EventCapacity` to hold the trace's frames.

### A game of systems

A game hands `Run` a setup ([ADR 0351](../../memory/decisions/0351-a-game-of-systems.md)). It is called once, after the input map and the player's settings are in place and before the
first frame, also with `--headless`:

```csharp
return GameHost.Run(args, static game =>
{
    PlayerSystems.AddSystems(game.Schedules);
    EnemySystems.AddSystems(game.Schedules);
    Level.Spawn(game.World);
}, typeof(PlayerSystems).Assembly);
```

`GameSetup` has the `World`, its `Schedules`, the `ProjectSettings` and the `Tree`. The project needs no `mainScene`.
With a [scene](../assets/entity-scenes.md), the setup waits until it is loaded and finds them in the world: `game.World.Resource<SceneEntities>()["player"]`.
Systems read the input and quit through [resources of the world](ecs.md#in-a-scene-tree).

What the setup makes is there for the whole game: the scenes change beside it. So this is the place for what used to be an autoload, such as a score, the music or a
menu bar: a resource, entities and the systems of both. The Demo's [nav bar](../tools/demo.md#navigation) is one. `Res<SceneEntities>` tells such a system when the
scene is another one, and its `Path` which.

### Async loading and the loading screen (ADR 0183)

The start scene loads asynchronously by default, so the window shows a loading screen from its first frame instead of
staying black and unresponsive (macOS's beachball) until the scene is ready. On the first update `GameHost` calls
`GameSession.StartAsync` (input map at once, then `SceneTree.ChangeSceneToFileAsync`) and shows a
`LoadingScreen` (`loading.screen`, else the engine's branded one) over everything:

```mermaid
flowchart LR
    W["worker: ResourceLoader.Load"] --> P["worker: meshes of terrain, trees and forests"]
    P --> D["ImagePrefetch: decode images, build coverage mips (thread pool)"]
    D --> E["main: the scene replaces the current one (entities, then the setup)"]
    E --> U["main: warm-up frames behind the screen (GPU resources, pipelines)"]
    U --> F["Done: the screen fades out and closes"]
```

Meanwhile the main loop runs normally (window events, audio, the screen's RCSS animations); only the warm-up frames,
where the new scene creates its GPU resources behind the screen, are long. `SceneLoad` reports `Stage`, `Progress`
(weighted stages, monotonic) and `StageText`; see [Scene serialization → Asynchronous loading](../assets/scene-serialization.md#asynchronous-loading-adr-0183)
for the API and [Game UI → Loading screen](../ui/game-ui.md#loading-screen-adr-0183) for the document.

- **Frames count once the game is on screen.** `SceneTree.IsLoading` is true while a load runs or a loading screen is
  shown (fading out included); the engine decides per frame, when its update begins, and frames that were loading do
  not count for `--max-frames` (`Engine.LoadedFrameCount`), `--screenshot` or `--bake-lighting`'s update. So captures
  and timings start after the fade: with `--fixed-fps` a capture lands warm-up + fade frames (~30) later in scene time
  than with `--sync-load`.
- **A failed load** logs `[Project] Could not start scene …` and quits with exit code 1, like the synchronous start.
- **Start-up times** are logged: `[GameHost] First frame presented N ms after the process started` and `Start scene on
  screen N ms … (loaded asynchronously in S s)`. The Forest on an M5 (cached bakes, 1920×1080): the first frame at
  ~1.3 s (was ~10.3 s: the window stayed black through the valley build and the first frame's uploads) and the game
  playable at ~9.4 s (was ~12.8 s); the image prefetch removed ~4.5 s of main-thread decoding and mip building.
- `--headless` (no UI) and the editor's Reload Scene keep loading synchronously; `--sync-load` or `loading.async: false`
  restore the old start.

### Headless (`--headless`, ADR 0120)

`GameHost.Run` with `--headless` runs a `HeadlessHost` instead of a `GameHost` (no `Engine`: no SDL window, Vulkan,
canvas, UI or dev overlay): its own `SceneTree` with `MultiplayerApi`, both physics servers, a `SaveServer` (no
thumbnails) and, when the project has audio, an `AudioServer` on the null device (buses and players work, nothing is
heard). It runs the same
`GameSession` (input map, `--scene`/`mainScene`, setup) and loops at `window.maxFps`, else the physics rate:
`GameSession.Update`, `Tree.Tick`, then the queued canvas draws (Godot runs `_draw` headless too). `--fixed-fps`
and `--max-frames` apply. Ctrl+C / SIGTERM raise `SceneTree.CloseRequested` (the game's chance to save), then quit.
`GameHost.IsHeadless` tells game code (Godot's `DisplayServer.get_name() == "headless"`). Pages show
nothing there; their values can be set and read as ever.
Each `HeadlessHost.Step` is one profiler frame (CPU lanes and counters, no GPU zones), so `--profile` and
`--profile-trace` work on dedicated servers too.

### UI hot reload

Debug engine builds (`UiServerOptions.DefaultHotReload`) hot-reload the game's `.rml`/`.rcss` from the project sources:
`GameHost.Run` hands the desktop project's game assemblies to the `GameHost` constructor, and `GameHost.CreateUiOptions` turns
their `[AssemblyMetadata("MainframeContentSource", …)]` folders (`UiServerOptions.SourceDirectoriesOf`) into the UI's
source directories, so saving a document in the project's `Assets/` reloads it in the running game. The `mfgame`
template's `MyGame.csproj` records its sibling `Assets/` folder under that key in Debug builds only; Release builds and
installed games load from the output folder. The other files of the game are watched in the same folders ([Hot reload](../assets/hot-reload.md)). An explicit `EngineOptions.Ui` (tests, engine subclasses) is left alone.

## User settings

The player's options live in `{user data}/settings.json` (`UserSettings.FileName`, in
`UserDataPaths.GetDirectory(ProjectSettings.UserDataFolderName)`): one [`ConfigFile`](../assets/scene-serialization.md#config-files-configfile)
holding the typed sections the engine applies itself and the game's own sections (`UserSettings.Config`).

```json
{
  "format": 1,
  "audio":   { "volume": { "Master": 1.0, "Music": 0.7, "SFX": 0.85 }, "mute": ["Voice"] },
  "input":   { "interact": ["key:F", "pad:X"] },
  "display": { "mode": "fullscreen", "size": [1600, 900], "vsync": true, "maxFps": 0, "uiScale": 1.25, "shadows": "High" },
  "locale":  { "language": "es" },
  "game":    { "subtitles": true, "fov": 80 }
}
```

- **Every key is optional** and means "the project's default" when missing, so the file never pins a value the player
  did not change: setting a value equal to the project's (`window.vsync`, `window.maxFps`, `rendering.shadows`; volume
  1, UI scale 1, windowed) erases its key, and emptied sections go. `WindowSize` is null for the project's size.
- **Input** holds the full binding list (the [text form](#input-actions)) of only the actions whose bindings differ from
  `project.mfproj`, order included (slots). `UserSettings.DefaultInput` is a clone of the project's map taken before the
  overrides; `StoreInput(map)` records the live map after a rebind, `ApplyInput(map)` applies the overrides. An action
  added in a game update keeps its defaults; actions that no longer exist, unknown buses and non-list values are dropped
  from the file with a warning, unparseable bindings are skipped.
- **Values:** `GetBusVolume`/`SetBusVolume` (0..1, [`AudioBus.UserVolume`](../audio/audio.md#buses)), `IsBusMuted`/`SetBusMuted`
  (`AudioBus.Mute`), `WindowMode` (`Windowed`, `Maximized`, `Fullscreen` = borderless, `ExclusiveFullscreen`),
  `WindowSize` (windowed, points), `VSync`, `MaxFps`, `UiScale` (0.75–2, [`UiServer.UserScale`](../ui/game-ui.md#scaling)),
  `Shadows` (`RenderServer.ShadowQuality`) and `Language` (`Tr.SetLocale`). Hand-edited garbage reads as the default
  with one warning per key; a damaged file is quarantined and the backup restored (`ConfigFile.Load`).

**When values are applied:**

1. **Before the window exists.** `GameHost.Run` loads the file right after the project (and after the log file is set
   up, so a damaged file is reported there) into `UserSettings.Current` and passes it to the `GameHost` constructor,
   which runs `UserSettings.PatchEngineOptions` on `ToEngineOptions()`: `VSync`, `WindowSize` and `Locale`, before the
   command-line flags (which win). The window opens at the player's size and the first frame is in their language.
2. **In `GameSession.Start`/`StartAsync`, before the setup** (`GameSession.UserSettings`; `UserSettings.Apply(tree)`
   after the input map is installed), so the game's setup sees the player's values: input overrides, bus volumes and mutes,
   window mode, VSync and frame cap (when set), UI scale and shadows. Shadows Off works here: no visual has created GPU
   resources yet.
3. **Live.** `Apply` attached the tree, so every setter (and `Reset(section)`) applies at once and raises
   `Changed(UserSettingsSection)` when something changed. Saving is explicit: `Save()` writes durably
   (`DurableFile`, one backup) and logs, rather than throws, on a full disk.

`ShadowQuality` switches live between Low, Medium and High; a switch to or from Off once visuals exist is saved and
`UserSettings.ShadowsNeedRestart` turns true until the next start (a settings menu shows "applies after restart").
`HeadlessHost` loads the file for `Config` only (`HeadlessHost.UserSettings`, `UserSettings.Current`) and applies nothing:
it has no window, audio device or input. Games read their own sections through `Config` (cache the values: it is a JSON
tree, not a per-frame store); `GameHost` loads it without game migrations, so a game that versions its sections reads
`Config.Version` itself.

**Window modes on SDL.** `IWindowControl.Mode` calls SDL directly (`WindowModeFlags`): `Fullscreen` is
`SDL_SetWindowFullscreen(SDL_WINDOW_FULLSCREEN_DESKTOP)` (borderless at the desktop's resolution, Godot's
`WINDOW_MODE_FULLSCREEN`), `ExclusiveFullscreen` is `SDL_WINDOW_FULLSCREEN` after `SDL_SetWindowDisplayMode(NULL)` (the
display mode closest to the window's size; there is no mode list yet), `Maximized`/`Windowed` leave fullscreen and
maximize or restore. Silk.NET 2.23's own `WindowState.Fullscreen` is exclusive (`SDL_WINDOW_FULLSCREEN`), and its
`WindowState.Normal` only restores, which does not leave fullscreen. The `Fullscreen` shortcut means borderless.
`IWindowControl.VSync` forwards to `IRenderer.VSync` and `IWindowControl.MaxFps` to `Engine.MaxFPS`.

**Focus (#314).** `IWindowControl.GrabFocus()` raises the window and asks for keyboard focus (`SDL_RaiseWindow`, which
activates the app on macOS) and `RequestAttention()` flashes it until it is focused (`SDL_FlashWindow`: the Dock icon
bounces, the taskbar button flashes). `GameHost` calls `GrabFocus` once on its first update when the window does not
have focus and the run is a player's (not `--hidden`, no `--max-frames`), so a game started from a shell that is not in
front comes forward. macOS 14+ may refuse an app that is not in front (cooperative activation), so the window can
still open behind; then capture waits for focus ([Cameras & input → Window focus](../input/cameras-and-input.md#input)).
Games hear focus changes through `SceneTree.WindowFocusChanged` and read `Input.IsWindowFocused`.

**Files dropped from the OS.** `SceneTree.FilesDropped` (Godot's `Window.files_dropped`) is raised once per drop with
every path and the pointer's position in window points (`FilesDroppedEvent`). It comes from SDL's `DROPFILE` events,
which Silk.NET collects until `DROPCOMPLETE` and raises as `IWindow.FileDrop`; SDL gives no position, so the engine reads
the global pointer minus the window position. There is no drag-over event, so nothing can highlight a target before
the drop. The editor's video mode takes them into its media pool and timeline.

## Input actions

`InputMap` holds named actions (`InputAction`: deadzone, bindings, and for settings menus an optional `label`, a
conflict `group` and `rebindable: false` for a locked action; see
[Cameras & input → Rebinding](../input/cameras-and-input.md#rebinding-g44)). `InputBinding` is a key, a mouse button, a
gamepad button or one direction of a gamepad axis, on any pad or one pad index; its text form is used in the project
file: `key:Space`, `mouse:Left`, `pad:A`, `pad1:Start`, `axis:LeftX-`, `axis:RightTrigger+` (stick Y is SDL's: positive
down).

Every `SceneTree` has an `InputState` (`tree.Input`), fed by `SceneTree.PushInput` **before** the UI and the systems (an
event the UI consumes still updates polled state, so keys never stick). The engine points the static `Input` at its
tree's state:

```csharp
if (Input.IsActionJustPressed("jump")) Jump();
var move = Input.GetVector("move_left", "move_right", "move_up", "move_down"); // length ≤ 1
```

Systems take `Res<InputState>` for this, and `ActionInput` events for what neither the UI nor another system took ([Input of systems](ecs.md#input)).

- Strength: 1 for keys/buttons; axes past the deadzone rescale 0..1; an action takes the strongest of its inputs.
- "Just pressed/released" follow Godot 4: true in the process frame after the change, and in `FixedUpdate` only
  for the first physics step after it; a change made during a physics step (`ActionPress` from `FixedUpdate`)
  counts from the next step, and a tap released again before that step still reads as just pressed
  ([ADR 0129](../../memory/decisions/0129-godot-just-pressed-timing.md)).
- `ActionPress`/`ActionRelease` simulate input; `ReleaseAll` clears everything (focus loss). Editing or replacing the
  map rebuilds the action table (held inputs stay pressed, without an edge). Polling and event handling do not
  allocate.

## Log routing

`Log.Debug/Info/Warning/Error/Fatal/Write` build a `LogEntry` — level, UTC time, category (from the `"[Category] "`
prefix, or explicit with `Write`), message, caller member/file/line, and its **source** (`LogEntry.Source`: `engine` for
call sites in the engine checkout's `MainframeEngine*` projects, `game` for everything else, from the caller file;
[ADR 0141](../../memory/decisions/0141-log-source-tag.md)) — and pass it to each `ILogSink` in `Log.Sinks`
(`AddSink`/`RemoveSink`; copy-on-write, no lock). `Log.LogLevel` filters first: a filtered `Log.Debug($"…{x}")`
formats and allocates nothing (per-level interpolated-string handlers, invariant culture). A throwing sink is reported
on stderr and skipped; a sink that logs does not recurse.

| Sink | |
|---|---|
| `ConsoleLogSink` (`Log.ConsoleSink`, default) | `[12:00:00.123] ⚙️ Engine [INFO]  Audio: message` / `[12:00:00.130] 🎮 Game   [INFO]  Net: message` (`🎮 Game   [INFO]  message` without a category; the tag's word and the level start at fixed columns, cursor moves rather than padding, so the columns line up however wide the terminal draws the emoji); grey timestamp, `⚙️ Engine` purple, `🎮 Game` green, the rest in the level's colour. Redirected output, or a console that is not UTF-8, prints `[Engine]`/`[Game]` like the file, call site while `Level.Verbose` is set |
| `FileLogSink` | UTF-8, LF; `Write` only queues — a background thread writes, flushing within 1 s and at once after errors (`Flush()` on demand); a full queue drops entries and logs how many; previous runs kept as `.1.log`, `.2.log`… (`MaxFiles`), rotates at `MaxBytes` (a failed rotation is retried after 30 s); a second process logging to the same folder writes `{name}-{pid}.log` (the owner holds `{name}.log.lock`); I/O failures reported once on stderr; `ForUser(game)` writes to `UserDataPaths.LogDirectory(game)` |
| `MemoryLogSink` | ring of the last N entries; `Snapshot()`, `CopySince(sequence)` for incremental panels; no allocation once full |
| `EditorLinkLogSink` | queues entries on the editor link |

File log lines read like the console's, with a UTC date (`[2026-10-05T12:00:00.123Z] [Game]   [INFO]  Net: …`). The log folder is
`{user data}/logs` ([User data](#user-data)).

## User data

`UserDataPaths`: `%APPDATA%\{game}`, `~/Library/Application Support/{game}`, `$XDG_DATA_HOME/{game}`
(`~/.local/share`); `MAINFRAME_USER_DATA` overrides the base folder (tests, CI, portable installs).
`GameHost.UserDataDirectory` is the running game's folder, named by `userDataName`, else `name` (created on use), and
`GameHost.UserDataPath("saves/x")` a path inside it. Nothing the game writes goes next to the app, which may be
read-only. What the game reads from its own `Assets/` (level data, tables) goes through `ContentFiles`, not `File`, so
it keeps loading when an export packs `Assets/` ([Content file system](../assets/asset-pipeline.md#content-file-system)).

```text
{user data}/                 GameHost.UserDataDirectory
├── saves/                   SaveServer (LocalSaveStorage)
│   ├── slot1.mfsave          header line + payload
│   ├── slot1.mfsave.bak1     previous save (rolling, saves.backups copies)
│   ├── slot1.png            optional thumbnail
│   ├── slot1.mfsave.corrupt-20261008T101500123Z   a damaged copy, kept for support
│   └── .sync.json           the last synced hash per slot (with a cloud backend)
├── crashes/                 CrashReporter: report bundles, the session sentinel, native dumps
└── logs/                    FileLogSink
```

## Crash reports

`GameHost.Run` installs `CrashReporter` right after the file log (`crash.enabled`, default on; [Crash
reporting](../tools/crash-reporting.md)): a fatal exception writes a bundle to `{user data}/crashes` first, then `Log.Fatal`, then a
guarded shutdown (a second exception is logged, never thrown over the first). A session sentinel
(`session-<pid>.json` + a held `.lock`) is removed at the end of the run; one left behind becomes an `UncleanExit`
report with the previous log's tail on the next start. Once the first scene is on screen, `CrashPrompt` offers earlier
reports (`crash.prompt`), or with `crash.upload.mode` `consented` and the player's agreement they are sent. The
`crash` section: `enabled`, `prompt` (`ask`/`none`), `logEntries` (200), `maxReports` (10), `gpuBreadcrumbs` (true),
`nativeDumps` (`off`/`triage`/`mini`/`heap`: a shipped desktop game relaunches itself as a child with the runtime's dump
variables, ADR 0221) and `upload` (`url`, `format` `sentry-envelope`/`zip`, `mode` `ask`/`consented`, `includeLog`,
`includeDumps`). The player's consent is `crash.uploadConsent` in `settings.json` (`UserSettings.CrashUploadConsent`).
Headless runs install it too and log pending reports instead of prompting.

## Save games

`SaveServer` (`Tree.Servers.Get<SaveServer>()`, registered by `GameHost` and `HeadlessHost`) saves the game's own data
type in named slots. There is no automatic scene serialization (Godot has none either): a save is a game record,
serialized through the game's source-generated `JsonTypeInfo<T>` — no reflection, so it works trimmed and under iOS AOT.

```csharp
public sealed record CrateSave(List<CrateState> Crates, int Spawned);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, IncludeFields = true)]
[JsonSerializable(typeof(CrateSave))]
internal sealed partial class GameSaveJson : JsonSerializerContext;

static readonly SaveSchema<CrateSave> Schema = new(GameSaveJson.Default.CrateSave, version: 2,
    new JsonMigration(1, static root => root["spawned"] ??= root["crates"]!.AsArray().Count)); // v1 had no counter

var saves = Tree!.Servers.GetRequired<SaveServer>();
var result = await saves.SaveAsync("slot1", snapshot, Schema, new SaveInfo("Level 2 — 14 crates", Progress: 0.4, Thumbnail: true));
var load = saves.Load("slot1", Schema);  // LoadStatus.Ok / RecoveredFromBackup → load.Data
foreach (var slot in saves.ListSlots()) { /* slot.Description, slot.PlayTime, slot.ThumbnailPath, … */ }
```

- **API.** `SaveAsync`/`Save` (blocking, for quit and pause paths), `Load` (blocking, behind a loading screen)/`LoadAsync`,
  `ListSlots` (headers only, newest first, cached until the next write), `Exists`, `Delete` (the slot, its temp file,
  backups and thumbnail; damaged and conflict copies are kept), `CaptureThumbnail`, `Flush(timeout)`, `PlayTime`, the
  `Saved` event. Slot names are `[a-z0-9_-]{1,64}` (`SaveServer.IsValidSlotName`); anything else throws
  `ArgumentException`, and games show their own labels from `SaveInfo.Description` (at most 1 024 characters).
  `SaveResult` is the slot, `SaveStatus` (`Ok`, `TooLarge`, `IoError`, `Cancelled`), the error, the written header
  (`SaveSlotInfo`) and `CloudTooLarge`; `SaveLoad<T>` is `LoadStatus` (`Ok`, `RecoveredFromBackup`, `NotFound`,
  `Corrupt`, `TooNew`, `IoError`), the data, the header of the copy that loaded and the error.
- **File format.** A `.mfsave` is UTF-8 in two parts: line 1 is a compact JSON header (at most 64 KiB, ending with `\n`),
  the rest the payload JSON, optionally gzip. Builds before ADR 0249 wrote `.msave`: the server renames those files (and
  their `.tmp`, `.bakN` and `.corrupt-…` copies) once at start, unless the new name is taken. Both are readable in any editor:

  ```json
  {"kind":"mainframe-save","format":1,"slot":"slot1","version":2,"savedUtc":"2026-10-08T10:15:00.000Z","playTimeSeconds":5423.5,"description":"Physics 3D — 14 crates","progress":0.4,"device":"brogan-mbp","game":"Mainframe Demo","gameVersion":"1.2.0","engine":"0.9.3","compression":"none","payloadBytes":18234,"sha256":"9f2c…","thumbnail":"slot1.png"}
  ```

  `format` is the engine's container (`TooNew` when newer), `version` the game's payload (`SaveSchema.Version`; older
  payloads run the schema's `JsonMigration`s, newer are `TooNew`). `payloadBytes` and `sha256` describe the stored
  (possibly compressed) bytes. A listing reads the header line with one small buffered read and `Utf8JsonReader`, never
  touching the payload: a slot with a 50 MB payload lists in well under 5 ms. The header fields are a superset of M13's
  `SaveMeta` (slot, description, play time, modified time, device, progress), so cloud backends map them one to one.
- **Write path.** `SaveAsync` serializes on the calling (main) thread at once — the bytes are the snapshot, so the game
  may change its state on the next line — and checks `saves.maxBytes` (`TooLarge`, nothing written). One worker per
  server (a single-reader `Channel`) hashes (SHA-256), optionally gzips, builds the header and writes: the thumbnail
  first (`slot1.png`; a lost one is cosmetic), then `ISaveStorage.WriteDurable` (`DurableFile`: temp file, flush to
  disk, `saves.backups` rolling backups, replace; [Scene serialization → Durable writes](../assets/scene-serialization.md#durable-writes-durablefile)).
  Queued saves of the same slot that have not started are coalesced: the newest wins, every caller gets that result and
  `Saved` is raised once per write.
- **Completion.** Results go into a `ConcurrentQueue`; `SaveServer.Process` (a frame server, main thread) drains it,
  completes the task and raises `Saved`. The engine has no `SynchronizationContext`, so completing from `Process` makes
  an `await` in game code continue on the main thread.
- **Load and recovery.** The header is checked (`kind`, `format`, `version`), then `payloadBytes` and `sha256`; the
  payload is decompressed (the size limit includes the decompressed size), migrated and deserialized. On any failure
  (truncated, bad checksum, bad JSON, a failed migration) the file is renamed `slot1.mfsave.corrupt-{utc}` (never
  deleted, so a player can send it to support), then the `.tmp` of an interrupted write and `.bak1` … `.bakN` are tried
  in order: the first valid copy is restored as the slot and returned as `RecoveredFromBackup` with its own header
  ("Restored the save from 10:02"). No valid copy: `Corrupt`. A `TooNew` file is left untouched. A successful load sets
  `PlayTime`.
- **Threading and allocation.** Saving and loading allocate freely. `Process` advances `PlayTime` while the tree is not
  paused and checks a pending count: **0 B** when idle (allocation gate). Storage is touched by one thread at a time (a
  lock around every call: the worker, the cloud worker, or the caller of a blocking method). Call the methods from the
  main thread. `Dispose` (engine close, after `SceneTree.CloseRequested`) calls `Flush(5 s)`, so a quit right after
  `SaveAsync` still writes the save; mobile's `OnApplicationPause` will call `Flush` too.
- **Thumbnails.** `SaveInfo.Thumbnail`, or an earlier `CaptureThumbnail()` (e.g. as the pause menu opens, before it
  covers the game), captures the frame with `SceneTree.CaptureFrame`; the save waits for it (at most 2 s, or until a
  `Flush`), and the worker crops it to the thumbnail's aspect, box-filters it to `saves.thumbnail` (320×180) and encodes
  it with `Png.EncodeRgba8`. A blocking `Save` uses an already captured frame only. Without frame capture
  (`saves.thumbnails` false) requests are ignored with a one-time warning.
- **Storage seam.** `ISaveStorage` (`List`, `OpenRead`, `WriteDurable`, `Delete`, `GetModifiedUtc`, and `Move` with a
  copy-and-delete default) is what consoles or tests replace; `LocalSaveStorage(root)` is the desktop one and creates its
  folder on the first write. Paths are relative to the root, `/`-separated.
- **AOT safety.** The engine csproj enables the trim and AOT analyzers (`EnableTrimAnalyzer`, `EnableAotAnalyzer`), and
  `MainframeEngine/.editorconfig` makes their diagnostics (IL2026, IL3050, …) errors in `Src/Saves/` and silences them
  elsewhere, since the rest of the engine still reflects over game types. A reflection-based `JsonSerializer` call in the
  save code fails the build.

### Cloud saves (the M13 seam)

`SaveServer.Cloud` takes an `ICloudSaveBackend` (`Name`, `MaxBytes` per slot, `ListAsync`, `UploadAsync(slot, file,
thumbnail)`, `DownloadAsync`); the Steam Cloud, iCloud and Play Saved Games backends are [M13](../proposals/mobile-services.md).
Backends store whole `.mfsave` files, so the file format needs no change; `CloudSaveMeta.FromFile` reads a file's header
for their listings.

- **Local first.** Local storage is the source of truth. After every local write the same bytes are uploaded, best
  effort, retried `SaveOptions.CloudRetries` times with a doubling `CloudRetryDelay`; uploads run one at a time on a
  cloud worker and coalesce per slot. A file over the backend's `MaxBytes` stays local and `SaveResult.CloudTooLarge`
  says so.
- **Sync.** `SyncAsync()` (at start-up, on resume, from a "cloud" button) compares the remote headers with the local ones
  against `saves/.sync.json`, the payload hash of each slot at its last sync. A slot changed on one side is copied to the
  other (a slot deleted locally since the last sync is not brought back); a slot changed on both is a conflict that
  `ConflictPolicy` settles: `MostRecent` (`savedUtc`), `HighestProgress` (`progress`, ties by time) or `Manual`, which
  raises `ConflictDetected(local, remote)` on the main thread and waits for `ResolveConflict(slot, keepLocal)`. The losing
  copy is kept as `slot1.mfsave.conflict-{utc}`. Downloaded files are checked (header and checksum) before they replace
  anything, and a slot that changes locally while a download is in flight is left for the next sync.
- **Steam Auto-Cloud** needs no code: configured on the Steamworks partner site, it syncs `{user data}/saves/*.mfsave`.

## Editor link

```mermaid
sequenceDiagram
    participant E as Editor (EditorLinkServer)
    participant G as Game (GameHost + EditorLinkClient)
    E->>E: listen on localhost:0 → Port
    E->>G: launch MyGame.Desktop --scene <uid> --editor-port <Port>
    E->>G: Welcome (protocol), on accept
    G->>E: Hello (protocol, pid, project, engine version)
    loop while running
        G-->>E: Log entries · Status (state, frame, fps, scene) every 0.5 s and on change
        E-->>G: Command: Stop · Pause · Resume · ReloadScene [scene] · Ping · StartRecording [path] · StopRecording · ProfilerStart [args] · ProfilerStop
        G-->>E: Recording (Started · Stopped · Failed)
        G-->>E: ProfileMarkers · ProfileFrame · ProfileDropped (between ProfilerStart and ProfilerStop)
        E-->>G: Command: WatchMusic · UnwatchMusic · SetMusicParameter · TriggerMusicStinger · GoToMusicSection · ReloadMusic (protocol 8)
        E-->>G: Command: RequestArchetypes · RequestEntities · RequestEntity (protocol 7)
        G-->>E: Archetypes · Entities · Entity (each on request)
        G-->>E: Music (playing adaptive music, while watched: ≤ 10 Hz, on change)
    end
    G->>E: Status Stopping · Goodbye (exit code)
```

- **Wire format** (`EditorLinkProtocol`): `u32 length` (type byte + payload, ≤ 1 MiB) · `u8 type` · payload,
  little-endian; strings `u32` byte count + UTF-8 (strict). Oversized log text is truncated to fit. A malformed frame
  closes the connection. `EditorLinkProtocol.Version` is checked from the hello (version 3 added the welcome, version 4 the recording commands and message, version 5 the crash report and the profiler messages and commands, version 6 adaptive music, version 7 entities, version 8 music of entities; version 9 took the tree of nodes out).
- **Game side** (`EditorLinkClient`): a background thread connects (and reconnects with back-off when the editor goes
  away), sends a hello per connection and waits for the editor's welcome; only then does the connection count
  (`IsConnected`, `ConnectionCount`) and drain queued logs (batched up to 64 KB), the latest status and the goodbye.
  A connection with no welcome within `WelcomeTimeoutMilliseconds` (2 s) is closed and retried with the back-off,
  with the logs still queued. A reader thread queues commands, which `GameSession.Update` applies on the game loop.
  Nothing on the game loop blocks: when more than `QueueCapacity` (4096) entries wait, new ones are dropped, counted and reported as
  `LogDropped`.
- **Editor side** (`EditorLinkServer`): an accept thread of its own (not the thread pool's: a game not welcomed within
  2 s reconnects, and a busy pool left the stale connection listed) polls the non-blocking listener every 100 ms (a
  blocking accept would never return to `Dispose`) and writes the welcome to each new connection before listing it; several games at once (each message carries a `GameId`; local `Connected`/
  `Disconnected` markers); `TryRead` from the editor's main thread; `SendCommand(command)` to all or
  `SendCommand(gameId, command)`; `Disconnect(gameId?)`. Each game has its own send lock and a 2 s send timeout, so a game that stops reading is dropped without stalling the others. Received logs beyond 100 000 unread messages are dropped and
  counted.
- **Commands in the game**: Stop → `Quit(Ok)`; Pause/Resume → `Tree.Paused`; ReloadScene → re-read cached scenes from
  disk (`ResourceLoader.RefreshCachedScenes`) and `ChangeSceneToFile` the given scene or the current one (what the
  game's setup spawned stays); Ping → status now. Ask for what is in
  the world with the commands under Entities below; `RequestTree` and `Tree` are gone (protocol version 9).
- **Recording** (protocol version 4, [Gameplay recording](../tools/recording.md#recording-from-the-editor)). Editor → game:
  `StartRecording` (command argument: the `.mp4` path) and `StopRecording`. Game → editor: a `Recording` message,
  `u8 state (0 Started, 1 Stopped, 2 Failed), str path, f32 elapsed seconds, i64 dropped frames, i64 duplicated frames,
  str error`. `GameSession.AttachRecorder` wires the host's `GameRecorder` to it; a start that throws is answered
  `Failed` with the reason (a recorder still finalising included), a start while already recording is answered `Started`
  with the running recording's path, and a recorder that stops with an error is sent as `Failed`. A `--record` start
  that fails on the first update is reported `Failed` (`GameSession.ReportRecordingFailed`) before the game quits with
  its error code; the session then waits up to about 3 s for the link to connect so the report and the goodbye reach
  the editor. The editor gives a stopped game that is recording or saving 2 min 15 s to exit (the game's own two-minute
  finalise cap plus a margin) instead of the usual 3 s, and refuses to record games whose hello reports a protocol below 4. Unlike the latest-wins
  status, recording events are **queued** in `EditorLinkClient` (`MaxQueuedRecordings` 64, never coalesced) and written
  before the goodbye. The editor treats a recording as failed by itself only when the game's link is gone. A game must
  have been started with `--frame-capture` (the editor always does) for a mid-session start to succeed.
- **Crash reports** (protocol version 5, [Crash reporting](../tools/crash-reporting.md#editor-game-crashes-and-its-own)). Game →
  editor: `CrashReport = 9`, `str reportJson, str bundleFolder` (`report.json` at most 256 KB; a larger one is not sent).
  `GameSession` registers an `EditorLinkCrashSink` while the link is up; on the way down it waits up to 1 s for the link
  (a crash in the first frames can beat the connection) and for the frame to be written after the queued logs, before
  the goodbye. The editor raises `PlayService.Crashed` once the process has exited.
- **Profiler** (protocol version 5, [Profiler → Editor link messages](../tools/profiler.md#editor-link-messages)). Editor → game:
  `ProfilerStart = 9` (argument `gpu=1;spike=33.3;freeze=0`) and `ProfilerStop = 10`. Game → editor: `ProfileMarkers = 10`,
  `ProfileFrame = 11` and `ProfileDropped = 12`. `GameSession` starts a `ProfilerStreamer` that holds the profiler and,
  each update, copies frames whose GPU zones have arrived into one of `EditorLinkClient.ProfileBlockCount` (8)
  preallocated blocks; the link thread serialises them. With no free block the frame is dropped and counted: the game
  never waits for the editor.
- **Adaptive music** (protocol version 8, [Adaptive music, As built: A6](../audio/adaptive-music.md#as-built-a6)). Editor →
  game: `WatchMusic = 11`, `UnwatchMusic = 12`, `SetMusicParameter = 13` (`player\nparameter\nvalue`: `Entity.Bits` as a decimal
  number, and a number or a label), `TriggerMusicStinger = 14` and `GoToMusicSection = 15` (`player\nname`), `ReloadMusic = 16`
  (`mus_uid\nprojectFolder`). Game → editor: `Music = 13`, up to 8 playing `MusicPlayer`s (entity, its name in the scene file, `mus_` and
  `sng_` UIDs, section, bar, beat, seconds, pending section and seconds, parameter values, layer gains), latest-wins,
  at most every 0.1 s while watched and only on change. `GameSession` hands the commands to `MusicLink`; `ReloadMusic`
  reads the new bake from the editor's project folder on a worker and switches each player at its next pass. A
  version 5 game drops its link on an unknown command and versions 6 and 7 name nodes of 1.x, so the editor sends these only to
  games whose hello reports 8 or later (`PlayInstance.CanMusic`).
- **Entities** (protocol version 7). What the dev overlay's [Entities panel](../tools/dev-overlay.md#entities) shows, on request. Editor → game: `RequestArchetypes = 17`; `RequestEntities = 18`
  (`archetype\nskip`: an archetype's id, or -1 for all entities, and how many to pass over); `RequestEntity = 19` (`Entity.Bits` as a decimal number). Game → editor: `Archetypes = 14` (at most 200: id, entities, chunks,
  bytes, component names), `Entities = 15` (at most 1000: handle and name in the scene file) and `Entity = 17` (the components and their fields as text; none when it has gone). The latest answer of each kind waits next to the
  status. An argument that makes no sense is answered with nothing in it. Ask only games whose hello reports `EntitiesVersion` (7) or later: older ones drop their link on a command they do not know.
- **Sockets inherited by child processes.** macOS has no `SOCK_CLOEXEC`/`accept4`: .NET calls `socket()`/`accept()`
  and then sets `FD_CLOEXEC` separately, and `Process.Start` forks, so a child started in between (the editor runs
  `dotnet build`, whose build servers outlive it, and games) holds the socket for its whole life. Two consequences
  are handled:
  - A listener the editor closed keeps completing handshakes into its backlog while such a child lives. Nobody reads
    them, so a game that counted the handshake as a connection would write its logs into the void. Hence the welcome.
  - .NET unblocks a blocking call before closing a socket only when the descriptor has `FD_CLOEXEC` (one without may
    be shared). A blocking accept on a descriptor without it makes `TcpListener.Stop()` spin forever. The async
    accept is cancelled instead. A fork-race leak sets the flag on the editor's copy, so this only guards
    descriptors that something made inheritable.

## Game assemblies and code reload

```csharp
var dll = GameAssemblyLoader.FindBuildOutput("MyGame/MyGame.csproj")!; // newest bin/Debug/<tfm>/MyGame.dll
using var loader = new GameAssemblyLoader(dll);
loader.Load();                    // collectible context; its [Export] types register
// … edit scenes using game types …
// save open scenes, despawn what uses game types, then:
if (!loader.Unload()) Log.Warning("game code still referenced");   // collected (GC-verified) or not
loader.Load();                    // the rebuilt dll; re-instantiate the scenes
```

- The engine and every assembly the host already has are shared with the default context; the game's private
  dependencies load into its context from the build folder (`.deps.json` when present). Files are read into memory,
  so the build can overwrite them.
- `Unload` releases what would pin the context: type and replication registrations (with M9's translatable-property
  metadata, which lives in `ResourceTypeInfo`), cached resources of game types and cached scenes' inline tables holding
  them (`ResourceLoader.ReleaseTypesOf`) and — for game code
  that forgot to clean up — handlers of game code left on `Tr.LocaleChanged` and on any live `SceneTree`'s events
  (`Tr.ReleaseCodeOf`), and in the game UI (`UiServer.ReleaseCodeOf`): data models still bound to game delegates,
  owners or types are disposed, documents closed since the last UI frame are destroyed (their element listeners) and
  queued RmlUi handles are released. Each forced removal logs a warning naming the handler or model. `Tr`'s catalogs
  and format caches hold only strings. It then unloads and runs the GC until a weak reference to the context dies (default 5 s);
  `LastUnloadedContext` stays alive when something leaked.
- Keep game objects out of long-lived locals of the code that unloads (Debug builds extend temporaries to the end of
  the method): touch them in separate methods.
- While a type is missing, a resource of it loads as a `MissingResource` with its data and is saved back
  byte-identically; the reloaded assembly restores the real type. A scene with a component that is missing does not load.
- `DebouncedFileWatcher` (a `FileSystemWatcher` + `Debouncer`) raises one `Changed` batch per burst of file changes —
  for the editor's "rebuild needed" badge (sources) and reload trigger (build output).

## Template

`Templates/MainframeEngine.Templates` is the `dotnet new` template package `MainframeEngine.Templates` (nuget.org,
released with the engine at the same version; the published editor ships a copy for New Project) with `mfgame`:

```bash
dotnet new install MainframeEngine.Templates                # or, from a checkout: Templates/MainframeEngine.Templates/content/mfgame
dotnet new mfgame -n MyGame                                 # the MainframeEngine package of the template's version
dotnet new mfgame -n MyGame --engine-version 1.2.0          # another release (needed with the checkout's source template)
dotnet new mfgame -n MyGame --engine-source project --engine-path /path/to/mainframe-engine   # engine work
dotnet run --project MyGame/MyGame.Desktop
```

| Option | |
|---|---|
| `--engine-source` | `package` (default): a `PackageReference` to `MainframeEngine` and `MainframeEngine.Studio` ([Distribution via NuGet](../export/distribution-nuget.md)), whose `buildTransitive` targets bring the generator, natives, engine content and the build integration. `project`: project references into a checkout, and the game imports `build/MainframeGame.props` and `build/Localization.targets` from it |
| `--engine-path` | with `project`: the engine checkout (absolute, or relative to the new project) |
| `--engine-version` | recorded in `project.mfproj`; with `package`, the package version (`MainframeEngineVersion` in `Directory.Build.props`), so it must be a release. Default: the `MainframeEngine.Templates` package's own version (stamped at pack time), `0.0.0-dev` in the source template; the editor passes its own |
| `--studio` | Debug builds of the game have [Studio](../audio/daw.md#adding-studio-to-a-game), the music editor. Default: without. An existing game gets it from `mfe add studio` |

The game's `Directory.Build.props` sets `ImportDirectoryPackagesProps=false`: a game inside a repository that uses central
package management keeps its own versions.

A new game's `project.mfproj` spells out the defaults it starts from: a 1280×720 VSync window, 60 Hz physics with
5 steps per frame and Earth gravity, `Assets/Settings/AudioBusLayout.mfres` (shipped: Master → Music, SFX, UI, Voice),
`en` as the source locale with catalogs in `Assets/locale` (the desktop project sets `LocaleContentRoot=../Content` for
`Localization.targets`, from the package or imported from the checkout, so a `.po` added there is compiled and shipped) and `High` shadows.

The game library is a [game of systems](#a-game-of-systems): `Game.Setup` adds the systems. The level is a [scene of entities](../assets/entity-scenes.md), `Assets/Scenes/Main.mfscene` (a camera, a light, a floor, a spinner that the arrow keys
speed up), and `Crate.mfscene` is what Space drops copies of.

Its `SaveGame` (`MyGame/Src/SaveGame.cs`, a world resource) shows the
[save API](#save-games) in about 60 lines: a `SaveData` record with a source-generated `JsonSerializerContext` (no
reflection: trimming- and AOT-safe) and a `SaveSchema`, `Save()` (`SaveAsync`) and `Load()` over
`Tree.Servers.GetRequired<SaveServer>()` into its `Data`, a load when it is made, and a blocking `Save` of the `autosave` slot
on `SceneTree.CloseRequested`. Saves still queued when the game ends are written first. M12's `OnApplicationPause` is where it will also
save on mobile.

`just template-smoke` (`build/template-smoke.sh`) installs the template into a private hive, creates `SmokeGame` with `--studio`
against the checkout, builds it warnings-as-errors and runs it for 30 hidden frames with `--screenshot`, failing on any
`[ERROR]` in its log, a missing screenshot, or a spinner or crate that its systems and the physics did not move. `just template-smoke-package` does the same with the NuGet packages
packed into a local feed: the template comes from the packed `MainframeEngine.Templates` and the game references
`MainframeEngine` ([Distribution via NuGet](../export/distribution-nuget.md#tests)). CI's `template` job runs both on lavapipe.

## Testing

Unit suites in [Tests/MainframeEngine.Tests/Project](../../Tests/MainframeEngine.Tests/Project/),
[Debugging](../../Tests/MainframeEngine.Tests/Debugging/) and [Scene/InputMapTests.cs](../../Tests/MainframeEngine.Tests/Scene/InputMapTests.cs):

| Suite | Covers |
|---|---|
| `SaveServerTests`, `SaveThumbnailTests`, `SaveCloudTests` ([Saves/](../../Tests/MainframeEngine.Tests/Saves/)) | round trip, the header line, gzip, slot-name validation, header-only listing of a 50 MB payload (< 5 ms, ≤ 4 KiB read), listing order and cache; truncated, flipped byte, bad JSON and failed migration → `RecoveredFromBackup` with `.corrupt-*` kept, recovery from `.tmp`, `TooNew` (format and version) untouched, `TooLarge`, migration, same-slot coalescing, `Flush` and flush on dispose, completion on the thread that calls `Process`, play time only while unpaused, `Delete`, **0 B idle `Process`**; thumbnail capture, scaling and PNG, `CaptureThumbnail`, no capture; uploads (same bytes, retries, too large), sync both ways, local deletes, every conflict policy against `FakeCloudSaveBackend` |
| `JsonMigrationsTests`, `DurableFileTests` | the shared upgrade loop; durable writes, backup rotation, a crash between any two steps then recovery |
| `ProjectSettingsTests` | defaults write only the identity, every setting round-trips and re-writes identically, LF, hand edits, unknown keys, every error message, migration chains/gaps, save/load by file or folder, `ToEngineOptions`, version comparison |
| `InputMapTests` | binding text forms, map edits, edges in process and physics, multiple inputs, deadzones/rescale, `GetVector`, per-pad bindings, UI-consumed events, simulation, `ReleaseAll`, live map changes, event helpers, the static facade, 0 B |
| `InputRebindingTests`, `InputCaptureTests`, `InputBindingNameTests` | slots per device class, every conflict policy, groups, locked actions, any-pad overlap, resets, `Version`; capture (next frame, opening click, repeats, reserved inputs, axis threshold, timeout, handled events, 0 B); display names, translation, extraction |
| `LogRoutingTests`, `LogSinkTests`, `UserDataPathsTests` | entries, categories, explicit categories, filtering, **0 B when filtered** (and to a memory sink), invariant culture, failing/recursive sinks, console format; memory ring/`CopySince`, file format, run and size rotation; per-OS folders |
| `EditorLinkProtocolTests`, `EditorLinkConnectionTests` | every frame round-trips, back-to-back frames, bad lengths, malformed bodies, truncation; streaming in order, commands, goodbye, reconnect after the editor restarts (queued logs delivered) or drops the link, logs held until the welcome (an unanswered connection is retried), a stalled editor (never blocks, drops reported exactly), no editor at all, garbage peers, several games by id |
| `EditorLinkInheritedSocketTests` (macOS/Linux) | a child process holding the listener: `Dispose` returns when the editor's descriptor is inheritable; a closed listener only a child holds gets no logs and no connection count, and the logs reach the next editor once |
| `GameHostOptionsTests`, `GameSessionTests`, `GameSessionEditorLinkTests` | flags and overrides (the loading flags); the setup, `--scene`, missing scene, `StartAsync` (the scene once loaded, then the setup; a missing scene fails the load), reload from disk, commands; a session against a real `EditorLinkServer` |
| `SceneLoadTests`, `LoadingScreenTests`, `ImagePrefetchTests` (ADR 0183) | see [Scene serialization → Asynchronous loading](../assets/scene-serialization.md#asynchronous-loading-adr-0183); the `loading-screen` render golden (moltenvk, lavapipe) |
| `ProjectServersTests`, `ProjectLocalizationTests` | a project file's gravity moves a body at its tick rate, `maxStepsPerFrame` reaches the tree, the referenced bus layout is the one the audio server mixes with; `defaultLocale` + fallbacks drive `Tr`, `--locale` overrides |
| `GameUnloadLeakTests` | a game type with `[Export(Translatable)]` re-translated on a locale switch, and a game HUD (data model, data event, element listener, a raw model never disposed) — with forgotten `Tr`/`SceneTree.LocaleChanged` subscriptions — unload and are **collected** with no UI frame in between |
| `GameAssemblyLoaderTests`, `DebouncerTests` | Roslyn-compiled game assemblies: load → tick → save/load scenes with inline game resources → unload → **collected** → rebuild in place → reload with values kept; `MissingResource` round trip while unloaded; leak detection; private dependencies; build-output discovery; debounce and the real watcher |
| `ProfilerCommandLineTests`, `ProfilerLinkTests` ([Profiling/](../../Tests/MainframeEngine.Tests/Profiling/)) | the `--profile*` flags record from the first frame, a headless run writes its trace after `--profile-frames` and quits; profiler messages and commands round-trip, an oversized frame keeps its shallowest depths, a slow link drops frames without the game waiting, a session streams between `ProfilerStart` and `ProfilerStop` |

## Known issues

- Shadow quality cannot switch between `Off` and the other levels after visuals exist (no shadow system to create
  or drop at run time); `Low`/`Medium`/`High` switch at any time.
- The template's sample scene has a fixed UID (unique within each game, the same across games).
- Game-registered `Codecs.Register` codecs are not removed on unload.
- The editor link has no authentication (loopback only).

## Related docs

[Editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md) · [Engine lifecycle](engine-lifecycle.md) · [Cameras & input](../input/cameras-and-input.md) ·
[Scene serialization](../assets/scene-serialization.md) · [Distribution via NuGet](../export/distribution-nuget.md) ·
[Release](../export/release.md) · [Profiler](../tools/profiler.md) · [Testing](../tools/testing.md)
