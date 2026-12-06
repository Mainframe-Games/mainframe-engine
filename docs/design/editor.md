# Editor

## Purpose

The Mainframe Editor (`MainframeEngine.Editor`, milestone M10) edits `.mfscene` files the way Godot does: a scene tree,
an inspector driven by the generated node metadata, a 3D viewport with picking and gizmos, undo/redo, all in a UI built
with the engine's own game UI stack (RmlUi). This page describes what ships: **E1 shell**, **E2 scene tree +
inspector + undo**, **E3 viewport**, **E4 projects** (Project Manager, New Project wizard, project settings, the
FileSystem panel, out-of-process Play, game code loading and reload) and **E5 polish** (signals, multi-select editing, 2D
editing, resource files and custom inspectors, editor settings). What is still open is in
[Future: editor](future/editor.md).

![The editor with the Demo's Basic 3D scene](../images/editor.png)

```sh
just editor                                  # the Project Manager (recent projects, New Project, Open)
just editor path/to/MyGame                   # open a project folder (or its project.mfproj)
just editor Examples/Demo/Assets/Scenes/basic_3d.mfscene   # open one scene (its project becomes current)
```

On macOS the app is called **Mainframe Editor** (Dock tooltip, bold app menu, Cmd+Tab) in development runs as well as in
the release `.app`: the build assembles `bin/<cfg>/net11.0/Mainframe Editor.app` and `dotnet run` starts the editor from
inside it ([release: macOS app name](release.md#macos-app-name)). Launching the bare `bin/…/MainframeEngine.Editor`
still works but shows the executable name.

Decisions: [0080 code-driven editor, edit mode, a SubViewport per tab](../../memory/decisions/0080-editor-code-driven-edit-mode.md) ·
[0081 one document per panel, data binding, generated inspector](../../memory/decisions/0081-editor-ui-documents-and-binding.md) ·
[0082 undo/redo](../../memory/decisions/0082-editor-undo-redo.md) ·
[0083 files before projects, crash safety, close interception](../../memory/decisions/0083-editor-files-projects-and-safety.md) ·
[0084 brand and window icons](../../memory/decisions/0084-brand-and-window-icons.md) ·
[0085 Tabler icon atlas](../../memory/decisions/0085-editor-icon-atlas.md) ·
[0086 `[EditorIcon]` and families](../../memory/decisions/0086-editor-icon-attribute-and-families.md) ·
[0087 tooltip widget](../../memory/decisions/0087-editor-tooltips.md) ·
[0088 tree create dialog](../../memory/decisions/0088-editor-create-dialog.md) ·
[0089 icons over text](../../memory/decisions/0089-editor-icons-over-text.md) ·
[0096 macOS app name](../../memory/decisions/0096-macos-app-name.md) ·
[0097 projects and code reload](../../memory/decisions/0097-editor-projects-and-code-reload.md) ·
[0098 Play pipeline](../../memory/decisions/0098-editor-play-pipeline.md) ·
[0099 FileSystem panel and reference fix-ups](../../memory/decisions/0099-filesystem-panel-and-reference-fixups.md) ·
[0101 E5 polish](../../memory/decisions/0101-editor-polish-e5.md).

## Structure

```mermaid
flowchart TB
    App["EditorApp : Engine<br/>Tree.EditMode = true · IEditorHost"] --> WS["EditorWorkspace [Tool]"]
    WS --> S["EditorSession<br/>open scenes, active tab, project folder"]
    WS --> PS["ProjectService<br/>project, game assembly (collectible ALC), reload"]
    WS --> PC["PlayController → PlayService<br/>dotnet build, game processes, EditorLinkServer"]
    S --> ES["EditedScene (per tab)<br/>root · file · UndoRedo · Selection · EditorCamera"]
    ES --> SV["SubViewport (own World3D)<br/>scene root + EditorGrid"]
    WS --> VC["ViewportController [Tool]<br/>camera, picking, gizmo, icons"]
    WS --> PL["UiLayer 0: panels<br/>menubar · toolbar · scene_tree · filesystem · viewport · inspector · output · splitters"]
    WS --> DL["UiLayer 50: dialogs<br/>popup menu · file picker · list picker · message box · connect signal · settings"]
    WS --> PM["UiLayer 40: Project Manager · New Project"]
    WS --> SP["UiLayer 100: splash"]
    WS --> C["EditorCommands (ids)<br/>menus · buttons · shortcuts · QA scripts"]
    VC -- "CameraOverride, OverlayLines" --> SV
    SV -- "ColorTarget → engine://editor-viewport" --> PL
```

| Type | File | Role |
|---|---|---|
| `EditorApp` | [EditorApp.cs](../../MainframeEngine.Editor/Src/EditorApp.cs) | `Engine` host: edit mode, window title/size, modifier keys, SDL close-request filter, automation hooks |
| `EditorWorkspace` | [EditorWorkspace.cs](../../MainframeEngine.Editor/Src/EditorWorkspace.cs) | Composition root node: builds the panels, dialogs, splash and viewport controller; layout sync; shortcuts; quit prompt; recovery copies |
| `EditorCommands` | [EditorCommands.cs](../../MainframeEngine.Editor/Src/EditorCommands.cs) | Every action by id (`file.save`, `edit.undo`, `gizmo.rotate`, …); failures are reported, never thrown |
| `EditorSession`, `EditedScene` | [Session/](../../MainframeEngine.Editor/Src/Session/) | Tabs, open/save/close, project folder; the per-scene edit operations |
| `UndoRedo`, actions | [Undo/](../../MainframeEngine.Editor/Src/Undo/) | History, merging, dirty tracking; set property, add, remove, reparent, rename, move, composite |
| `InspectorModel`, `InspectorProperty` | [Inspector/](../../MainframeEngine.Editor/Src/Inspector/) | Rows from `NodeTypeInfo`; editor kinds, parsing/formatting; `[CustomInspector]` |
| `SceneTreeModel` | [SceneTree/](../../MainframeEngine.Editor/Src/SceneTree/) | Flattened rows with expand state |
| `EditorCamera`, `TransformGizmo`, `ViewportController` | [Viewport/](../../MainframeEngine.Editor/Src/Viewport/) | Camera math, gizmo math, the viewport's per-frame work |
| `EditorLayout`, `FilePickerModel`, `OutputLog`, `AtomicFile` | [Layout/](../../MainframeEngine.Editor/Src/Layout/), [Files/](../../MainframeEngine.Editor/Src/Files/), [Output/](../../MainframeEngine.Editor/Src/Output/) | Pure models (unit-tested) |
| `ProjectService`, `ProjectCreator`, `RecentProjects`, `ProjectSettingsModel`, `DotnetSdk` | [Projects/](../../MainframeEngine.Editor/Src/Projects/) | The open project, game assembly load/reload, New Project (`dotnet new mfgame`), recent list, the settings dialog's model |
| `PlayService`, `PlayController`, `GameBuilder`, `GameLauncher` | [Play/](../../MainframeEngine.Editor/Src/Play/) | Build, launch, track and control game instances |
| `ProjectFileSystem`, `FileOperations`, `ReferenceFixer`, `Trash`, `ThumbnailCache` | [FileSystem/](../../MainframeEngine.Editor/Src/FileSystem/) | The FileSystem panel's model and file operations |
| `EditorSettings`, `CodeEditorLauncher`, `EditorTheme` | [Settings/](../../MainframeEngine.Editor/Src/Settings/) | Editor preferences, the external code editor, the accent overlay |
| `ProcessRunner` | [Tools/](../../MainframeEngine.Editor/Src/Tools/) | Child processes (`dotnet`) with line callbacks, timeout and a clean MSBuild environment; returns at exit even while MSBuild nodes it started hold the output open |
| Panels and dialogs | [UI/](../../MainframeEngine.Editor/Src/UI/) | One `EditorDocument` (a `UiDocument`) per RML file in [Assets/Editor](../../MainframeEngine.Editor/Assets/Editor/) |

## Edit mode and edited worlds

- The editor's scene tree runs with **`SceneTree.EditMode`**: only nodes whose type is marked `[Tool]` get
  `OnProcess`/`OnPhysicsProcess`/`OnInput`/`OnUnhandledInput`, and physics does not step (bodies stay where they were
  authored; collision shapes are still drawn). Enter/ready/exit callbacks run, so visuals, lights and cameras register
  with their worlds as usual, except for the game's own code (Godot's editor rule, ADR 0127): `Tree.EditModeScripts`
  marks the collectible game assembly's types, whose `OnEnterTree`/`OnReady`/`OnExitTree` fall back to their nearest
  engine base type's and whose `OnDraw` is skipped unless the type is `[Tool]`. The editor's own `EditorWorkspace` and
  `ViewportController` are `[Tool]` nodes. Panels and dialogs (`EditorDocument`s) are not, so their `OnProcess` never
  runs: per-frame work goes in a `Tick()` that `EditorWorkspace.OnProcess` calls (`TreePicker.Tick()`,
  `EditorSettingsDialog.Tick()`, …).
- **One world per tab**: each open scene lives under its own `SubViewport` (its own `World3D`: lights, sky, physics
  space). Only the active tab renders. A 3D tab's tonemapped colour target (`SubViewport.ColorTarget`), or a 2D tab's
  canvas target (a `Disable3D` sub-viewport drawn by the canvas renderer with the editor camera as its canvas transform
  and the grid, markers and gizmo as debug lines and gizmo shapes on top, ADR 0126/0127), is published to the UI as
  `engine://editor-viewport` and shown by an `<img>` in the viewport panel; the view's pixel size follows the panel.
- **The editor camera** is `SceneViewport.CameraOverride` — the scene's own `Camera3D`s and their `Current` flags are
  never touched.
- **Edit mode is silent** (ADR 0144): the editor runs an `AudioServer` (engine default bus layout; the project's layout
  is not applied, so a muted or ducked bus cannot silence previews; no device → the null device), but audio nodes are
  inert while `Tree.EditMode` is set — `AudioPlayback` (the three players) ignores `Play()` and `Autoplay`, and an
  `AudioListener3D` never takes the listener. Opening a scene never makes a sound; the editor plays sounds only through
  [Audio previews](#audio-previews). The edited scene is **shadowed**: its view sets `SubViewport.Shadows`, and
  since the editor's main world draws nothing, the shared shadow maps (Shadows v2: cascades, atlas, PCF) go to the
  active tab's view.
- **The current project** (see [Projects](#projects)) sets `AssetDatabase.Current` and `ContentPaths.ProjectDirectory`,
  so scenes' textures, models, sky and Spine folders load from the project sources. Opening a lone scene without a
  project makes its project current: the nearest ancestor folder holding a `project.mfproj`, else the folder above the
  scene's `Assets/`. Game node types come from the project's game assembly; a type that is not loaded is a
  `MissingNode`, kept intact and written back (the inspector says so).

## UI

| Panel | Document | What it does |
|---|---|---|
| Menu bar | `menubar.rml` | The C3 logo mark (About), File (New/Open Scene, New/Open Project, Project Manager, Save, Save As, Export…, Close, Quit), Edit (Undo/Redo with the action names, Undo History, Add Node, Instance Scene, Rename, Duplicate, Delete), View (frame, axis views, reset, 2D/3D view, grid, Switch to Video Mode), Project (Project Settings, Open User Data Folder, Build & Reload Code, Reload Code, Editor Settings, Close Project), Run (Play, Play Scene, Play and Record / Start Recording / Stop Recording, Run Another Instance, Pause/Resume, Reload Scene in Game, Stop), Help (Documentation, shortcuts, Check for Updates…, about) — every item with a leading icon and its shortcut; the scene's icon and name and an unsaved dot on the right. Video mode has its own tables: File, Edit, View, Video, Help ([Editor modes](#editor-modes)) |
| Toolbar | `toolbar.rml` | Icon tool buttons with tooltips: Select/Move/Rotate/Scale (Q/W/E/R), Global/Local (T, the icon switches world/cube), Pivot (median `point`, active `target`, individual `circles`; click cycles), Snap (Y) + move step, Frame (F), Grid (G), Preview Post-Processing (sparkles), Visible Navigation (route); Simulate (Alt+F6, `atom`; `player-stop` while it runs) and Pause Simulation; the play group — Play (F5), Play Scene (F6), Play and Record (F10, a red `point-filled` icon that is highlighted red (dark red fill, red border, white icon) while recording; its tooltip names what F10 does now), Pause (F7), Stop (F8), Build & Reload (Ctrl+Shift+B), Open User Data Folder (folder-user) — with a chip per running instance (status icon, label; click for its menu) and a build/reload/recording status (a red dot and `REC m:ss` while recording, `Saving recording…` while the file is finalised); on the right the Game\|Video mode toggle, Documentation (book, F1: the [docs site](docs-site.md) in the browser), the update badge and the fps / frame-time readout. Video mode swaps the left groups for the video toolbar ([Editor modes](#editor-modes)) |
| Scene tree | `scene_tree.rml` | The hierarchy with a type icon tinted by family per row (name and type in its tooltip); badges for configuration warnings (`NodeWarnings`), instanced sub-scenes (their insides are not listed) and scripts (game types; tool scripts); a lock (shown on hover, amber when locked: the viewport cannot pick, box-select or move the node; undoable) and an eye toggling `Visible` (undoable); expand/collapse, click / Cmd+click / Shift+click, drag onto a row's middle to reparent or onto its top/bottom edge to reorder (global transform kept), double-click/F2 rename, right-click menu with icons (add child, instance scene, rename, duplicate, move up/down, delete); Add/Instance as header icon buttons |
| Viewport | `viewport.rml` | Scene tabs (the root node's icon, title with `*` when dirty, file path tooltip, close ×, +), the 3D view, the view's mode with an icon in the corner, an empty-state hint |
| Inspector | `inspector.rml` | Header with the type's icon and family-coloured name (doc summary and base chain in its tooltip), editable name, Properties / Signals tabs, custom-inspector header, collapsible sections per declaring type (its icon) / `[ExportGroup]`, one row per `[Export]` with an icon before its name and a tooltip (below); also edits resource files ([Resource files](#resource-files-and-custom-inspectors)) |
| Output | `output.rml` | Engine `Log` messages (`OutputLog` is an `ILogSink`): level icon, time, category icon (subsystem; name in the tooltip), text, ×N for folded repeats, a link to the logging source line (opens `MAINFRAME_CODE_EDITOR`, VS Code or the system app). Header: per-level toggles with counts, filter field, Collapse Duplicates, Follow, Copy, Clear (filters and toggles persisted) |
| Profiler | `profiler.rml` | The bottom dock's second tab (G10, [Profiler → Editor Profiler tab](profiler.md#editor-profiler-tab)): source picker (each running game, or the editor itself), Record, Pause, Clear, GPU zones, spike threshold and auto-freeze, Save / Open trace; a 240-bar frame graph, a timeline of the selection (Main, other threads, GPU), the scope table and the frame's counters |
| Animation | `animation.rml` | The bottom dock's contextual Animation tab while an `AnimationPlayer` is selected or pinned (G1a, [Animation and skinning → Animation panel](animation.md#animation-panel)): transport, animation picker and library actions, length, loop, snap, method and audio tracks, zoom, pin; the track list, the timeline canvas (keys, rubber band, playhead) and the selected key's row. The inspector shows `key` buttons on animatable rows while it edits |
| File system | `filesystem.rml` | The project's files (Simplified: Assets and Scripts; or the whole folder) as a tree, list or thumbnail grid ([FileSystem panel](#filesystem-panel)) |
| Splitters | `splitters.rml` | Four drag handles (left dock, right dock, output, scene tree / file system) |
| Project Manager, New Project | `project_manager.rml`, `new_project.rml` | Layer 40 above the panels ([Projects](#projects)) |
| Settings dialogs | `project_settings.rml`, `editor_settings.rml`, `connect_signal.rml` | Project Settings, Editor Settings, Connect Signal |
| Dialogs | `tree_picker.rml`, `file_picker.rml`, `list_picker.rml`, `message.rml`, `popup_menu.rml`, `sheet_slicer.rml` | The create dialog (Add Node, New Resource, Instance Scene; below), modal file picker with file-type icons (open/save/folder, filters, Home/Project/Content places, overwrite confirmation), searchable list (node paths), message box / prompt with a title icon, popup menus, Select Frames (sprite sheet slicing, [Animated sprites](animated-sprites.md#editor)) |
| Tooltips | `tooltip.rml` | Its own layer above the dialogs ([Tooltips](#tooltips)) |
| Splash / loading window | `splash.rml` | Logo, "Mainframe Editor", "vX.Y.Z", status line, progress bar on the brand navy; shown while the editor starts, then fades. It never outlasts the loading, except a 1 s minimum on the very first launch. Opening a project or a scene shows it as the [loading window](#loading-window): the job's title, its step, a detail line, the elapsed time and Cancel (a panel over the dimmed editor once the editor is up) |

- **Theme**: `theme.rcss` + `dialogs.rcss`, a dark palette (base `#15171c`, panels `#1f2128`, accent `#3b82f6`) over
  the shared widget library's controls; all sizes in dp. The editor is a desktop tool: its UI server keeps
  `UiScaling.ConstantPixelSize` and every editor layer (panels, dialogs, project manager, tooltips, splash) is pinned to
  `UiScaleMode.Dpi`, so panels follow the display's scale, never the window size or a game project's `ui` setting
  ([Game UI → Scaling](game-ui.md#scaling), ADR 0181).
- **Layout**: `EditorLayout` computes every panel rectangle from the window size and the persisted sizes (left/right
  dock widths, output height, scene tree share), clamped to minimums; each document body is positioned in dp. Sizes,
  the window size and the output filter persist in **`~/.mainframe/editor_layout.json`** (user profile on every OS,
  written atomically; unreadable, newer or nonsensical files fall back to defaults).
- **Bottom dock tabs** (G10): the Output and Profiler panels share the output rectangle; an **Output | Profiler** tab
  strip in each one's header switches them (`BottomDockTab`, `EditorWorkspace.ShowBottomTab`; the active tab persists
  with the layout as `BottomTab`). There is no new layout rectangle. G2b adds the contextual **TileMap** and **TileSet**
  tabs (one `TileMapPanel`, `tilemap.rml`) while a tile map layer or tile set is edited; they are never persisted. G1a
  adds the contextual **Animation** tab (`AnimationPanel`, `animation.rml`) while an `AnimationPlayer` is selected or
  pinned; its edits are `AnimationEditAction`/`AnimationLibraryAction` steps in the scene's history.
- **Lists are data-bound** (no work on idle frames); the inspector is generated RML updated in place (see below).
- The F12 developer overlay ([Developer overlay](dev-overlay.md)) is off by default in the editor; F9 opens the RmlUi debugger (F8 is Stop, as in Godot).

### Keyboard shortcuts

Cmd (macOS) or Ctrl: N new · O open · S save · Shift+S save as · W close tab · Q quit · Z undo · Shift+Z / Y redo ·
D duplicate · A add node · Shift+A instance scene · Up/Down move in tree · Shift+B build & reload · Shift+E File ›
Export. Plain keys:
Delete/Backspace delete, F1 documentation (the [docs site](docs-site.md) in the browser), F2 rename, F frame, G grid,
Q/W/E/R tool, T local/global, Y snap, 1/3/7 front/right/top, F5 play (Shift+F5 another instance), F6 play the open
scene, Alt+F6 simulate / stop ([Simulate](#simulate)), F7 pause/resume, F8 stop, F9 RmlUi debugger, F10 play and record
(start/stop recording). Shortcuts are
unhandled input: a focused text field keeps its keys, and closed dialogs release focus.

Music mode has its own table (`EditorWorkspace.MusicShortcutFor`). The song tab's own keys come first
([Song tab](#song-tab-music-editor)): Space play/stop, R record, L loop, Home to start, Del, Cmd+C/V/D, arrows, Q.

| Keys | Music mode |
|---|---|
| Space · R · L · Home | play/stop · record · loop · to the start |
| Shift+Space · Alt+Shift+Space | play adaptively (an adaptive song) from its start section · from the section under the playhead |
| Delete / Backspace · Cmd/Ctrl+C, V, D · arrows · Q | the song tab's edits (clips, notes) |
| P · X | piano roll · mixer in the bottom pane (the open pane's key hides it) |
| F | the Browser: the project's songs and every plugin, on the right |
| A | the right panel's Adaptive tab (again: hides the panel) |
| T | fire the selected stinger (else the first) while the song plays adaptively |
| M · S | mute · solo the selected track (as in Logic; undoable) |
| Cmd/Ctrl+N, O, S, Shift+S, W, Q | new song, open song, save, save as, close tab, quit |
| Cmd/Ctrl+Z, Shift+Z or Y | undo, redo |
| Cmd/Ctrl+E | render |
| Cmd/Ctrl+B | bake an adaptive song (stems + `.mfmusic`) |
| F1 | documentation |

No gizmo, view, Play or Record keys: those are game mode's.

Video mode has its own table (`EditorWorkspace.VideoShortcutFor`; [Video editing mode](video-editor.md#modes)):

| Keys | Video mode |
|---|---|
| Space | play / pause |
| Home | to the start |
| Delete / Backspace | dissolve the region under the pointer |
| Cmd/Ctrl+O, S, Shift+S, W, Q | open, save, save as, close tab, quit |
| Cmd/Ctrl+Z, Shift+Z or Y | undo, redo (a drag in progress is cancelled first) |
| Cmd/Ctrl+E | export video |
| F1 | documentation |

Nothing else: no gizmo, view, Play or Record keys (F10 does nothing in video mode).

## Editor modes

The editor has three modes, **Game** (everything above), **Music** (songs: the music editor) and **Video** (a multi-track
timeline editor for the project's recordings and media), switched by the Game|Music|Video toggle near the right end of the toolbar or View › Switch to … Mode
(ADR 0192). The toggle's thumb stretches to the new mode (an RCSS transition on its edges); the window switches at once.
`EditorWorkspace.SetMode(EditorMode)`:

![Video mode: a narrated recording on a 9:16 timeline, a pause cut out, the first clip selected in the cut editor](../images/editor-video.png)

- **swaps the layout**: music and video mode hide the Scene tree, Inspector and FileSystem (and the Output unless that
  mode's View › Show/Hide Output is on, `MusicShowOutput` / `VideoShowOutput` in the layout file) and show their view
  under the tab strip over the whole window: the song panel (track headers, arrangement, piano roll or mixer) or the
  video view (media pool, Source and Timeline viewers, Inspector, notice line, tracks, cut editor);
- **swaps the menus** (Music: File, Edit, View, Song, Help; Video: File, Edit, View, Timeline, Help; Project and Run are
  game mode's) and the **toolbar group** (music mode: the song transport, `ToolbarPanel.UpdateMusic`);
- **filters the tab strip**: game mode shows scenes and UI previews, music mode song tabs, video mode timeline tabs. Tabs
  of the hidden modes stay open, each mode remembers its active tab, and a hidden song or video tab stops playing.
  Closing the last song or video tab stays in that mode, on its empty state;
- **persists the mode** (`EditorSettings.LastMode`), so the editor reopens in it.

Opening a song (`.mfsong`: File › New Song…, the FileSystem panel, File › Open in music mode, its Songs list) switches to
music mode. Songs belong to the game project (`EditorMode.UsesProject`): opening, switching or closing a project asks
about unsaved scenes and songs and closes both, and opening a project in music mode stays in music mode (the main scene
opens behind it). Without a song, music mode shows New Song, Open Song and the project's songs (newest first); without
a project, a Project Manager button. The editor reopens in music mode behind the Project Manager.

Timelines belong to the game project too (ADR 0241): without a project, choosing video mode opens the Project Manager
instead, and the editor reopens in video mode behind it. Opening a timeline (`.mftimeline`: File › Open Timeline…, the
FileSystem panel, the media pool) or the Recording saved dialog's Open in Video Editor switches to video mode; opening,
switching or closing a project asks about and closes timeline tabs as it does scenes and songs. The first use of a
project in video mode makes `Assets/Video/{Recordings,Media,Timelines}`; a project opened in game mode is left as it is.
Entering game mode with no project and no game tab opens the Project Manager. The video mode itself (media pool, viewers,
tracks, Premiere's keys, the cut editor, Cutback's tools on a clip, titles, transitions, fades, speed, captions, export
presets) is described in [Video editing mode](video-editor.md).

## Icons

**Icons over text** (Godot-style): every editor surface uses the shared icon atlas. A control shows an icon instead of a
label wherever the icon is unambiguous, and every icon-only control has a tooltip naming it, its shortcut and what it
does. Text stays where an icon cannot carry the meaning: menu item labels (which still get a leading icon), dialog
primary actions, inputs and values.

**Markup contract** (shared by every lane and panel):

```html
<span class="icon icon-player-play"/>                <!-- a Tabler icon by name, 16 dp, tinted #c9cedb -->
<span class="icon icon-sm icon-cube icon-3d"/>       <!-- icon-sm 14 dp / icon-lg 24 dp; family tint -->
<button class="tool-button" data-command="gizmo.translate"
        data-tooltip="Move (W) — translate selected nodes"><span class="icon icon-arrows-move"/></button>
```

| Family class | Colour | Used for |
|---|---|---|
| `icon-3d` | `#fc7f7f` red | Node3D and its subclasses, scenes, models |
| `icon-2d` | `#8da5f3` blue | Node2D and its subclasses |
| `icon-ui` | `#8eef97` green | UiLayer, UiDocument, RML/RCSS files |
| `icon-audio` | `#5eead4` teal | audio players and the listener, audio files |
| `icon-physics` | `#fbbf24` amber | collision objects (bodies, areas) and shapes |
| `icon-net` | `#c4a5ff` purple | NetworkNode |
| `icon-logic` | `#a3abbd` grey | Node, Timer, SubViewport, other plain nodes |
| `icon-resource` | `#e2e6ee` neutral | every Resource type |

Also: `icon-dir` (folders, `#e8c15a`), `icon-missing` (types not loaded, red), `icon-muted`, `icon-accent`, and the
level tints `icon-info`/`icon-warn`/`icon-error`/`icon-debug`. The colours are Godot's family hues lightened to read on
the `#1f2128` panels; selected rows keep the tint.

- **Atlas** ([0085](../../memory/decisions/0085-editor-icon-atlas.md)): [Tabler icons](https://tabler.io/icons) (MIT,
  outline; `name-filled` for filled ones). [`Assets/icons/icons.txt`](../../MainframeEngine.Editor/Assets/icons/icons.txt)
  lists the icons the editor uses; only their SVGs are vendored (`MainframeEngine.Editor/Icons/tabler`).
  `just editor-icons` ([make_atlas.py](../../build/editor-icons/make_atlas.py), needs Inkscape) renders one sheet SVG
  at 1x (16 px), 1.5x (24 px, `icon-lg`), 2x (32 px) and 3x (48 px) — white glyphs on a 20-unit pitch so linear filtering
  never bleeds — and writes `icons.rcss`: the sprite sheets (the 2x ones inside `@media (min-resolution: 1.5x)`, so
  Retina picks them) and one `.icon-NAME { decorator: image(i-NAME) }` class per icon. Outputs are committed; builds
  never need Inkscape. New name: add it to `icons.txt`, run `just editor-icons-fetch` (vendors the SVG from the npm
  package) and commit. Every RML document links `/Assets/icons/icons.rcss` before `theme.rcss`; tinting is RCSS
  `image-color`.
- **Types** ([0086](../../memory/decisions/0086-editor-icon-attribute-and-families.md)): `[EditorIcon("name", Family =
  …)]` on a node or resource type (engine or game), recorded by the generator in `NodeTypeInfo.Icon/IconFamily`.
  **`EditorIcons`** resolves the nearest base type that declares one (and the nearest family), caches the result weakly
  per type (game types unload) and resets on `TypeRegistry.Changed`: `For(Type|Node)`, `Family(Type)` (`icon-3d` …),
  `FamilyOf`, `Classes(Type|Node)` (`"icon icon-cube icon-3d"`, the same string instance every call), `ForFile(path)` and
  `FileFamily(path)` (scenes `movie`, resources `package`, images `photo`, audio, models, fonts, RML/RCSS, translations,
  shaders, C#, project and JSON files; folders `folder` + `icon-dir`). Every engine type has its own icon (Camera3D
  `video`, lights `sun`/`bulb`/`lamp`, WorldEnvironment `world`, MeshInstance3D `cube`, Sprite3D `photo`, SpineNode
  `bone`, audio players `volume`, AudioListener3D `ear`, bodies `box`/`ball-bowling`/`run`/`border-corners`, shapes
  `shape`, UI `stack-2`/`layout`, NetworkNode `network`, Timer `clock`, SubViewport `device-desktop`, Node `circle-dot`,
  Node3D/Node2D `axis-x`/`axis-y`; resources: meshes, `palette` materials, `photo` textures, `music` streams, shapes,
  `movie` scenes, `adjustments` bus layouts …).
- **Properties**: `PropertyIcons` picks the icon before a property's name — the member's own (`[Export(Icon = "…")]` or
  `[EditorIcon]`), a resource slot's resource type (tinted), a `NodePath`'s target node (or its `NodeType` hint), then a
  semantic icon by name (Position `arrows-move`, Rotation `rotate`, Scale `arrows-maximize`, Visible `eye`, `…Color`
  `palette`, Volume `volume`, Mass `weight`, `…Speed`/`…Velocity` `gauge`, Text `letter-t`, layers, process, shadows …),
  else the value kind (number `hash`, bool `toggle-left`, text `letter-t`, vector `axis-x`, enum `list`, flags
  `list-check`, array `brackets`, quaternion `rotate`, transform `transform`).
- **Gotcha**: RmlUi drops bare text that is a direct child of a flex container — wrap labels next to icons in a
  `<span>` (`<button class="with-icon"><span class="icon …"/><span>Home</span></button>`).

### Tooltips

`TooltipOverlay` ([0087](../../memory/decisions/0087-editor-tooltips.md)) is a document on its own UI layer (90: above
the dialogs, below the splash) whose body never takes the mouse. Any element of an editor document — or its nearest
ancestor — with `data-tooltip` shows a tooltip after **0.5 s** of hovering, or the same delay after it gets keyboard
focus (`:focus-visible`). Text format: `Title (Shortcut) — description`, further lines after `\n`: a bold title, the
shortcut as a key cap (Ctrl reads Cmd on macOS), the description muted. The box sits under the element and is kept
inside the window (above the element when there is no room below; measured one frame after layout). A click, key or
wheel hides it until the pointer moves to another element. Per frame it reads the hovered and focused element of the
dialog and panel layers and compares handles: idle frames allocate nothing.

### Create dialog

`TreePickerDialog` ([0088](../../memory/decisions/0088-editor-create-dialog.md)) serves **Add Node**, the inspector's
**New** resource button and **Instance Scene** (`PickerSources`: registered node types, the resource types a slot
accepts, the project's `.mfscene` files as a folder tree with Browse… for others). The entries form a tree
(`PickerTree`: inheritance, abstract types as italic structure-only rows; game types under their engine base with their
inherited icons), sorted by name. The search is fuzzy (exact > prefix > word start > substring > subsequence, shorter
names first; "mi3" finds MeshInstance3D), keeps every match's ancestors visible and selects the best creatable match.
**Favourites** (star a row) and **Recent** (the last 8 created) are persisted per dialog in the editor settings
(`PickerFavorites`/`PickerRecent` in `editor_layout.json`). The description pane shows the selection's icon and name,
its ancestor chain with icons and its doc summary. Double click or Enter creates; Up/Down move; Escape cancels.

## Inspector

`InspectorModel.Build(target)` walks the generated `NodeTypeInfo.Properties` (base types first) of a node or resource.
Rows are grouped into sections by `[ExportGroup]`, else by declaring type ("Node", "Node3D", "Light3D"…). The widget
comes from the value type and the `[Export]` hints:

| Kind | From | Widget |
|---|---|---|
| Bool | `bool` | checkbox |
| Integer / float | integer and floating types | text field (invariant culture) |
| Range | `Range = "min,max[,step]"` | slider + field; values clamp |
| Text, multiline | `string`, `Multiline` | field, text area |
| File / directory path | `File = "*.png,…"`, `Directory` | field + browse (stored project-relative) |
| Enum, flags | enums; `[Flags]` or `Flags = true` | dropdown; a checkbox per single-bit flag |
| Vector2/3/4 | `Vector2/3/4` | one field per axis (coloured X/Y/Z/W) |
| Quaternion | `Quaternion` | Euler degrees (X→Y→Z, like `RotationDegrees`) |
| Color | `System.Drawing.Color`, or a `Vector3`/`Vector4` named `…Color` (lights) | swatch + hex field; the swatch opens RGBA sliders |
| NodePath | `NodePath` (`NodeType` hint filters) | field + pick from the scene's nodes (stored relative to the node) |
| Resource | `Resource` subclasses | label with the resource's icon (a `link` icon for a file; "inline ×N" when the scene uses it in N slots) + Edit (fold), Load (file), New (the create dialog: types assignable to the slot), Clear and More (Save as .mfres, Make Unique, Open, Show in FileSystem: [Resource actions](#resource-actions)) icon buttons; inline resources and `.mfres` files expand into nested rows (up to 3 levels), their `[ExportGroup]`s as collapsible titles ([Resources in place](#resources-in-place)) |
| Array | `T[]`, `List<T>` | count, + Add, per-element fields (scalars) and remove; elements that are resources (a def's levels) get the resource buttons per element (Edit folds the element's properties in below the array under "Name [i]", Load, New, Clear) |
| Transform, unsupported | `Transform3D/2D`, others | read-only text |

- **Every row has an icon** before its name (`PropertyIcons`, [Icons](#icons)) and a **tooltip**: "Label — doc
  summary" (the member's `<summary>`, recorded by the generator), then the hints (range and step, file filter, folder,
  target node type, translated) and the member with its type (`RotationDegrees: Vector3`). Row actions (pick node,
  browse, resource edit/load/new/clear, array add/remove, colour picker) are icon buttons with tooltips.
- **The name column** fits the longest label (up to a cap) unless the splitter between names and values was dragged;
  the dragged width persists (`InspectorLabelWidth` in `editor_layout.json`), double-clicking the splitter returns to
  automatic. Long names end in an ellipsis; the tooltip has the full name.
- **Several selected nodes** edit together ([Multi-select editing](#multi-select-editing)); the **Signals** tab is
  described under [Signals](#signals).

- Edits go through the scene's undo history: text fields commit on Enter or focus loss (a field being edited commits
  to its own node before the inspector switches to another), checkboxes/dropdowns/buttons at once, slider drags as
  **one** merged entry. Invalid text is rejected and the field restored.
- After any change (undo, redo, gizmo drag — live while dragging) only values that changed are written into the
  existing elements; the RML is regenerated when the selection or a shape (array length, resource) changes.
- **`[CustomInspector(typeof(T))]`** classes implementing `ICustomInspector` (public parameterless constructor) can add
  header RML (elements with `data-action` call back), hide generated rows and act through the scene's history. The
  editor's own `MissingNodeInspector` explains missing types, `AudioBusLayoutInspector` edits bus layouts,
  `LightProbeVolumeInspector` shows a probe volume's bake state with a Bake Lighting button (ADR 0170), and
  `Tree3DInspector` a tree's preset, seed, style, LOD table, Bake and Bake Variants ([Procedural trees → Inspector](procedural-trees.md#inspector)). They are
  found in loaded assemblies that reference the editor, game assemblies included
  ([Resource files and custom inspectors](#resource-files-and-custom-inspectors)).

### Resources in place

ADR 0169, for a `WorldEnvironment`'s `PostProcessProfile` (or any resource):

- **Nested groups.** A nested resource's `[ExportGroup]`s are section titles (indented, `data-section="nested:Type/Group"`),
  **closed by default** like Godot's sub-resources; a click opens one (remembered per type and group for the session).
  Members outside a group are listed as before.
- **Resource files edit in place.** Edit (pencil) also opens a `.mfres` resource in the slot (the Forest's
  `forest.mfres`). Edits go through the scene's history like any row, apply at once (the render server reads the profile
  every frame) and the file is written when the scene is saved (`EditedScene.EditedResourceFiles`, keeping its UID), as
  Godot saves edited sub-resources. Imported assets (a `.cube` LUT, a texture, a model) keep their data in the source
  file and do not open.
- **Save as .mfres, Make Unique, Open, Show in FileSystem**: the row's More menu ([Resource actions](#resource-actions)).
- **New** creates a `PostProcessProfile` at once (one concrete type for the slot), expanded below.
- **The slot's row.** The resource's icon and name take the editor column's whole width; the icon buttons (Play, Edit,
  Load, New, Clear, More) sit beside the name while both fit and otherwise wrap onto a line of their own below
  it, right-aligned (`.prop-editor.res`: `flex-wrap`, the buttons in one `.res-actions` group). Only a name longer than
  the column is cut, with an ellipsis (`text-overflow`). The name's tooltip holds where the value lives — the file's
  full path (`Assets/PostProcess/forest.mfres`), "inline (saved in the scene)" or empty — and its type
  (`InspectorPanel.ResourceTooltip`).

## Undo / redo

Each tab has an `UndoRedo` of `IEditorAction`s (`Do`, `Undo`, `TryMerge`): `SetPropertyAction`, `AddNodeAction` (new
nodes, duplicates, instanced scenes), `RemoveNodeAction`, `ReparentAction`, `RenameAction`, `MoveInTreeAction`,
`CompositeAction` (multi-node edits, gizmo and handle drags), `ConnectSignalAction`/`DisconnectSignalAction`,
`SetGroupAction` (persistent groups: the viewport lock). While the scene simulates its history is locked
(`UndoRedo.IsLocked`): commits are dropped (one applied live is put back) and logged, undo and redo wait.

- Committing after undo cuts the redo branch; beyond 256 entries the oldest are dropped. Actions holding detached nodes
  free them when they leave the history (`IDiscardableAction`).
- Continuous edits merge by key until released (`EndMerge` on mouse up / commit / undo / save). Gizmo drags apply live
  and commit once on release.
- Delete keeps the subtree detached (owners, signal connections and index restored on undo); reparent restores the exact
  local transform on undo; duplicate packs the scene and re-instantiates the copies (unique names Box → Box2, nested
  instances stay instances, connections inside the copy belong to the edited scene).
- **Dirty state**: the history position against the saved one. Tab and window titles show `*`; closing a dirty tab, or
  the window (close button, Cmd+Q, the Dock's Quit — intercepted with an SDL event filter), asks Save / Don't Save / Cancel.
  Closing the window always works (`EditorWorkspace.OnCloseRequested`): open dialogs — the Project Manager, pickers,
  wizards, settings — are closed first (Project Settings asks about its unsaved edits); only an open message box must
  be answered first, and a load in progress finishes before the request is handled.
- Edit › Undo History lists every entry; choosing one undoes or redoes up to it.

## Viewport

| Input (over the view) | Action |
|---|---|
| Left click | select (Cmd/Shift: toggle): icons of lights/cameras/audio first, else the GPU object-ID pick (two frames later). A picked node inside an instanced sub-scene selects the instance; a locked node is not picked |
| Left drag on a range handle | edit a light's or audio player's range, a spot's cone angles, a game node's `[Export(Handle)]` float ([Range handles](#range-handles-and-the-handle-api)) |
| Left drag on a gizmo handle | move / rotate / scale every selected node around the pivot along that axis (centre: view plane / uniform), snapped when Snap is on (move step, 15°, 0.1) ([Multi-node gizmo](#multi-node-gizmo)) |
| Left drag on empty space | box selection (Shift adds, Cmd/Ctrl toggles) ([Box selection](#box-selection-and-lock)) |
| Esc / right click while dragging | cancel the gizmo, handle or box drag: everything goes back |
| Alt + left drag, middle drag | orbit around the pivot |
| Shift + middle drag | pan |
| Wheel | zoom (while flying: fly speed) |
| Hold right button | fly: mouse look + W/A/S/D/Q/E (Shift faster); the view says "fly" |
| F / 1 / 3 / 7 | frame the selection / front / right / top |

- **Gizmos** (`TransformGizmo`): constant on-screen size (points × pixel scale), hit-tested by screen distance to the
  drawn shafts, heads and rings, dragged by intersecting the mouse ray with the axis line (or the view plane), rotation
  from the accumulated screen angle around the pivot; local or global axes (scale is always local). Drawn into the view's
  `OverlayGizmos` (no depth test): 3-point anti-aliased shafts and rings, solid shaded cones and cubes, a centre disc,
  rings with faded far halves and a sector showing the turn while dragging; hovered handles wider and lighter, the
  dragged one yellow with the others faded ([Gizmos](gizmos.md)).
- **Editor-only visuals** (never saved): `Grid3D` (the analytic style: anti-aliased minor and major lines that follow the
  zoom, [Scene grid](scene-grid.md#analytic-style)), orange selection boxes (mesh bounds) or crosses, scene icons for
  lights, cameras and audio nodes (SVG badges ringed in the light's colour, on top) with each light's direction, cone and
  (selected) range, camera frusta and audio range spheres as anti-aliased lines ([Gizmos → Scene icons](gizmos.md#scene-icons)), collision shapes and joints
  (physics debug draw; edit-mode joints are grey at their nodes). The **selected joint** (ADR 0211) is drawn on top in
  the selection colour (`Joint3D/Joint2D.DrawDebug`: axis, limits, current angle or position) with a line to each body
  its paths name, or a red marker for a path that names none ([Physics joints](physics-joints.md#debug-draw-and-editor)).
- **Visible Navigation** (toolbar `route` button after Preview Post-Processing and View menu, `view.navigation`; on by
  default like collision shapes, G3a): `ViewportController.NavigationVisible`, applied every frame to the editor tree's
  `NavigationServer2D.DebugDrawEnabled`, draws the edited scenes' navigation grids (outline, cells, solid and dashed
  weighted cells) and agent paths and targets. A selected `NavigationAgent2D` draws its `TargetDesiredDistance` and
  `PathDesiredDistance` circles around its body and a line to its target ([Navigation → Editor](navigation.md#editor)).
- **Debug views** (View menu; G8e.1, ADR 0275): **Indirect Light Only** (`view.debug.indirect`, `sun-low`: the scene
  without its lights, only the sky, the light probes and the AO), **Ambient Occlusion** (`view.debug.ao`) and **Motion
  Vectors** (`view.debug.velocity`), one at a time (the active one shows a `check` and turns off when chosen again):
  `ViewportController.DebugView` → the scene's `SubViewport.DebugView`; the last two need Preview Post-Processing.
  **Show Light Probes** (`view.probes`, `bulb`): `LightProbeOverlay` draws the baked probes near the camera as crosses,
  brightness = sky visibility, tint = bounce ([Lighting → Debugging the probes](lighting.md#debugging-the-probes)).
- **Preview Post-Processing** (toolbar `sparkles` button and View menu, `view.post`; on by default; ADR 0169): the 3D view
  runs the edited world's post-processing (`SubViewport.PostProcessing`): its `WorldEnvironment`'s profile and lens with
  the open project's `rendering.antiAliasing`, `taaSharpness` and `exposure`, as the game shows them (TAA, SSAO, auto
  exposure, glow, shafts, grade, depth of field, film). The grid, gizmos, icons and selection boxes are drawn after the
  effects (neither graded, blurred nor jittered: [Post-processing → Sub-viewports](post-processing.md#sub-viewports)); 2D
  tabs have none. Off: the engine tonemap alone (faster on a large view). Auto exposure adapts over time in the view, as
  in the game.
- **View resolution** (Editor Settings › 3D view, `EditorSettings.ViewResolution`; Auto by default): the 3D view
  renders `ViewportController.ViewScale` pixels per point — the window's pixel scale ×
  `EditorSettings.ViewResolutionScale` — and the UI stretches its image over the view (bilinear). **Auto** renders one
  pixel per point: every pixel on a 1× display, a quarter of them on a 2× one (Unreal's DPI-based viewport scaling does
  the same); **Full** every display pixel; **75 %** and **50 %** of them on each side. Every effect of the post preview,
  the depth prepass and the scene pass scale with the view's pixels, so this is what keeps a heavy scene interactive
  (the Forest: [Performance](#performance)). `ViewPixels`, `LocalPixel`, picking, the gizmo (`TransformGizmo.PixelScale`
  = `ViewScale`) and hit radii work in view pixels, so handles keep their size in points; light/camera/audio icons and
  selection crosses are sized in display pixels. 2D tabs and a UI preview's backdrop always render every pixel. The
  look is the game's at the view's resolution: below Full the image is softer, and screen-space radii capped in pixels
  (GTAO's) reach as far as they would on a 1× display. A change applies on the next frame (the view's targets and post
  state are re-created, like a resize).

### 2D view

Scenes whose root is a `Node2D` open in an **orthographic view of the z = 0 plane** in pixels (y down, as in Godot; seen from −Z); View › 2D View /
3D View switches any tab ([0101](../../memory/decisions/0101-editor-polish-e5.md)). Middle or right drag (or Alt+left)
pans, the wheel zooms around the mouse, F frames the selection. A pixel grid (power-of-two steps at least 16 screen
pixels apart, every 8th brighter, coloured axes; anti-aliased gizmo lines 1, 1.5 and 2 points wide), Node2D markers, collision shape outlines and Camera2D frames are
drawn. Picking is on the CPU (rectangle and circle shapes, then node origins, then painted cells of `TileMapLayer`s,
then the drawn rects of `Sprite2D`s and `AnimatedSprite2D`s; later nodes are on top).
**Tile maps** (G2b, ADR 0226): while the selection is a `TileMapLayer` with a `TileSet`, a paint bar overlays the top of
the view (select, paint, line, rect, bucket, picker, eraser; random scatter, flips and turns, layer switcher, highlight,
grid), the left button paints and the right button erases with the tool (one undo entry per stroke), a ghost of the
brush follows the mouse, Godot's tile keys win over E/R only while a paint tool is active, and the contextual
**TileMap** (palette) and **TileSet** (sources, tiles, tile data, collision) bottom tabs appear: [Tile maps →
Editor](tile-maps.md#editor).
**Paths** (G13, ADR 0242): every `Path2D` draws its baked curve (its `DebugColor`, the selection colour when selected).
While the selection is a `Path2D`, the curve bar takes the paint bar's place (Select Points, Add, Insert, Delete; Close,
Reverse, Smooth) and the view edits its curve: drag points and mirrored tangent handles (Shift breaks the mirror),
Cmd/Ctrl+click adds, Cmd/Ctrl+drag a point pulls new handles, Insert splits a segment without changing its shape, a
right click or Delete removes a point; one undo entry per gesture (`CurveEditor`, [Paths → Editor](paths.md#editor)).
A `Path2D` or `Path3D` made with Add Node starts with an inline curve. In 3D views a selected `Path3D` gets the same
bar plus Tilt Handles (the selected point's tilt ring), Snap to Ground with a Height Above, and Fit to Ground (G13.6);
points drag in the plane facing the camera, Alt+drag moves one up and down.
`TransformGizmo2D` (3-point axis shafts with solid arrow heads and a free-move square, a rotation ring, scale handles
with solid squares; drawn into `OverlayGizmos`) shares the tool, space and snap
settings with the 3D gizmo; moves snap to whole pixels, or to the move step when Snap is on. 2D tabs render through
the canvas renderer (sprites, Spine, custom drawing, shaders) with the editor's shapes, markers and camera frames on top.

## Viewport tools

G7 ([0213](../../memory/decisions/0213-viewport-tools-gizmo-resources-handles.md),
[0214](../../memory/decisions/0214-box-selection-lock-and-simulate.md)): the gizmo moves several nodes, inline resources
become files and back, ranges are dragged in the view, a rectangle selects, nodes can be locked, and Simulate runs
physics and scripts without leaving the editor.

### Multi-node gizmo

The gizmo moves, rotates and scales **every** selected node. Its targets (`ViewportController.GizmoTargets` /
`GizmoTargets2D`) are the selected `Node3D`s (or `Node2D`s in a 2D tab) that are editable, inside the tree, visible and
not locked, minus those whose ancestor is also a target (it follows its parent, as in Godot and Blender); the list is
cached by scene and selection version (`Selection.Version`), so idle frames allocate nothing.

| Pivot (toolbar button, cycles; lasts for the session) | Gizmo origin | Rotate / scale around |
|---|---|---|
| Median Point (`point`, default) | average of the targets' global positions | that point |
| Active Node (`target`) | `Selection.Primary` (else the last target) | its origin |
| Individual Origins (`circles`) | median point; a small cross marks each origin | each node's own origin |

`TransformGizmo` stays a single-pose tool: the controller hands it the pivot's pose (the active node's rotation for the
axes) and `MultiGizmo.Apply` turns the dragged pose into each target's — translate adds the pivot's (snapped) delta, in
Local space along each node's *own* corresponding axis (Godot); rotate turns positions about the pivot; scale scales
positions about the pivot in the gizmo frame and multiplies each node's own scale per local axis (no shear, as in Godot).
In 2D one node keeps the old whole-pixel snapping of its position; several drag the pivot's delta from zero, so their
relative offsets survive. Release commits **one** `CompositeAction` ("Move 3 nodes", or "Move Crate" for one); **Esc**
or a **right click** during the drag puts every node back.

![Box selection with locked floor, plinth and camera: the ring's meshes selected, a Shift box held, the gizmo at the median](../images/editor-box-select.png)

### Resource actions

The resource row keeps Edit, Load, New and Clear and adds **More** (`dots-vertical`, "More — save, make unique, show the
file"), a popup with icons whose disabled items say why in their tooltip (`MenuItem.Tooltip`). The label shows where the
value lives: a `link` icon before a file's name, "Type (inline)", or "Type (inline ×3)" when the scene holds the same
inline resource in three slots (`EditedScene.SlotsHolding`). Nested resource editing is single-node, so the button is
hidden with several nodes selected.

| Item | Enabled when | What it does |
|---|---|---|
| Save as .mfres… (`device-floppy`) | inline, savable (not `PackedScene`), in a scene | file picker (`*.mfres`); a deep copy is saved (`ResourceSaver.Save`, a new `res_` UID, or the existing file's UID when it is overwritten after the picker's confirm) and **every** slot holding the inline resource gets the file, one undo step ("Save BoxMesh as crate.mfres"). Undo puts the inline object back (its `SceneLocalId` too, so the re-saved scene is byte-identical); the file stays, as in Godot. A path whose UID is loaded is refused |
| Make Unique (`copy`) | a `.mfres` file, or an inline resource used by more than one slot | `EditedScene.MakeUnique`: this slot gets `Duplicate(deep: false)`, one undo step ("Make BoxMesh Unique"); the file and the other slots keep the original |
| Make Unique (Deep) | as above, and the resource holds inline sub-resources | `Duplicate(deep: true)` |
| Open (`pencil`) | a `.mfres` file | `InspectResourceFile`: its own history, Save and custom inspector |
| Show in FileSystem (`folder`) | any file | `FileSystemPanel.Select` (expands its folders) |

Imported assets (a texture, a model, a sound, a LUT) are external but keep their data in their source file: Make Unique
and Open are disabled for them, with the reason in the tooltip. The rules are `ResourceActions` (unit-tested). An inline
`ZzfxStream` on a player is one Save as .mfres and one Open away from the [sound designer](#sound-designer).

![The resource row's More menu on a mesh](../images/editor-resource-menu.png)

### Range handles and the handle API

Every selected node with a handle provider shows its handles as small squares in the overlay lines (no depth test),
highlighted on hover and while dragged, with a label next to the mouse ("Range 4.20 m", `#handle-label` in
`viewport.rml`). Handles are hit-tested **before** the transform gizmo (grab distance: the gizmo's). A drag edits the
one node whose handle was grabbed: its properties' values are captured on press, the provider applies the drag live
through typed setters, release commits one `CompositeAction` ("Set Range on Lamp"), and Esc or a right click restores
them. Values clamp to the property's `[Export(Range)]`; with Snap on, distances snap to the move step and angles to the
rotate step. Locked nodes and simulating scenes show none. Idle frames allocate nothing (reused lists of structs; the
label text is built only on mouse moves while hovering or dragging).

| Node | Handles |
|---|---|
| `OmniLight3D` | Range: on a view-facing circle at the range, along the camera's right |
| `SpotLight3D` | Range at the cone's tip (along forward); Outer angle on the end circle's rim (towards the camera's right; angle = atan(offset / range), pushes the inner angle down); Inner angle on a dimmer inner circle (≤ outer) |
| `AudioPlayer3D` | Unit size on an inner circle; Max distance on the range sphere, hollow at 2 × unit size while 0 ("Max Distance: unlimited — drag to set"); unit size ≤ max distance |
| `AudioPlayer2D` | Max distance: a circle with a handle on +X |
| `PointLight2D` | Texture scale: the texture rectangle's right edge, along the node's +X (only with a texture) |
| Joints, `PhysicalBone3D` | Limits: hinge and 2D pin angles on an arc, slider/wheel translations, cone-twist spans, distance lengths ([Physics joints → Limit handles](physics-joints.md#limit-handles)) |

**API** (`MainframeEngine.Editor/Src/Viewport/Handles/`; the handle half of Godot's `EditorNode3DGizmoPlugin` — commit and
cancel are the editor's):

```csharp
public readonly record struct EditorHandle(int Id, Vector3 Position, Vector3 DragAxis, HandleStyle Style = HandleStyle.Square);

public readonly struct HandleDrag   // NodeOrigin, HandleStart, Axis, Along (no jump when grabbed off-centre), Point,
{ ... }                             // RayOrigin/RayDirection, Snap, SnapStep, AngleStep, Camera, Is2D;
                                    // SnapDistance(d), SnapAngle(deg)

public interface IHandleProvider
{
    void GetHandles(Node node, EditorCamera camera, Vector2 viewPixels, List<EditorHandle> handles); // per frame, no allocation
    ReadOnlySpan<string> Properties(Node node, int id);   // captured for undo and cancel
    string Describe(Node node, int id);                   // the label, while hovered or dragged
    void Drag(Node node, int id, in HandleDrag drag);     // live, through typed setters
    void Draw(Node node, EditorCamera camera, Vector2 viewPixels, DebugLines lines) { }  // optional: what the handles edit
}

[HandleProvider(typeof(OmniLight3D))] public sealed class OmniLight3DHandles : IHandleProvider { ... }
```

`HandleProviders.Find(type)` takes the nearest base type's `[HandleProvider]` class from every loaded assembly that
references the editor (game assemblies included; the scan is shared with `CustomInspectors`, `EditorPluginTypes`, and
reset on code reload), else the `HintHandleProvider` when the type has `[Export(Handle = …)]` floats; explicit providers
win. `HandleProviders.Clamp(node, property, value)` applies a property's `Range`. Angle handles (joint limits) use the
ray in `HandleDrag` to intersect their own plane.

**Game nodes** do not reference the editor: a float export asks for a stock handle —
`[Export(Range = "0,50,0.1", Handle = HandleHint.Radius)] public float AggroRadius { get; set; }` — `Radius` (a circle
around the origin, handle on the camera's right / +X in 2D) or `Length` (along the node's forward: −Z in 3D, +X in 2D).
The generator records it in `ExportHints.Handle`; `HintHandleProvider` reads and writes it with
`ExportPropertyInfo.TryGetFloat` / `TrySetFloat` (no boxing).

![Dragging the blue omni light's range: the handle on its view-facing circle and the label](../images/editor-range-handles.png)

`Decal` (G6.5) has a scene icon (`Assets/gizmos/decal.svg`, with its projection arrow) and `DecalHandles`: the projection
box, an arrow along −Y, and a handle on the +X, +Y and +Z faces that sets that `Size` component (the box stays centred).

![A Decal added under the blue light: its projection box and handles in the view, its textures and fades in the Inspector](../images/editor-decal.png)

`UiMarker3D` (G11) has a map-pin scene icon (`Assets/gizmos/marker.svg`) drawn at the marker's point (`WorldOffset` above
the node) with a dashed line down to the node; the badge picks and box-selects there. `Label3D` draws and picks like a
mesh ([World-space UI](world-space-ui.md#editor)). `UiPanel3D` renders in the view once per document load; its inspector's
icon button "Open document in UI preview" opens its first document's [UI preview](#ui-preview) at the panel's
`Resolution` (`UiPreview.FixedSize`, centred in the view area).

![A walker's nameplate marker selected: map-pin badges at the markers' points, the Label3D signs, the marker's Inspector](../images/editor-world-ui.png)

### Box selection and lock

A left press on empty space (no handle, no gizmo axis) that moves past the click distance draws a **rectangle** (an
RmlUi element over the view, `#box-select`: accent border, 15 % fill) in every tool. On release:

| Modifier at release | Result |
|---|---|
| none | replace the selection (an empty box clears it) |
| Shift | add |
| Ctrl / Cmd | toggle each node |

- **3D**: what the view shows in the rectangle — `SubViewport.RequestPickRegion(x, y, w, h)` copies the rectangle of the
  object-ID target with one `vkCmdCopyImageToBuffer` into a transient readback `GpuBuffer` (released through the
  deletion queue once read), read once the frame's fence has signalled; `TryGetPickRegionResult(handle, nodes)` appends
  the distinct nodes — plus the icon nodes (lights, cameras, audio, markers) whose origin is inside. A full 2560 × 1440
  view is about 15 MB for one frame on mouse release; idle frames never touch it. Occluded meshes are not selected.
- **2D**: on the CPU, the nodes whose world bounds the rectangle encloses (Godot's rule): collision rectangles and circles,
  sprites' rectangles, camera frames; other nodes by their origin.
- Hits go through `EditedScene.SelectableFor` (a mesh inside an instance selects the instance); the scene root, hidden,
  locked and duplicate nodes are dropped; the result is in tree order, so the active node is the last in the tree.
  `Selection` has `Set(list)`, `AddRange` and `ToggleRange`, each raising `Changed` once.

**Lock.** The Scene panel's lock toggle (`lock`, before the eye; on hover, amber while locked) puts the node in the
reserved persistent group `_editor_locked` (`EditorLock`; `EditedScene.SetLocked`, an undoable `SetGroupAction`).
Persistent groups are saved in the scene, so locks need no format change, are shared through version control (as
Godot's `_edit_lock_`) and survive instancing. Click picks, box selection, the gizmo and handles skip locked nodes; the
Scene panel and the inspector still edit them.

### Simulate

**Simulate** (toolbar `atom`, Run › Simulate, **Alt+F6**) runs the active scene's physics and game scripts inside the
view; **Stop** (the same button, now `player-stop`, or Alt+F6) brings back the authored scene exactly as it was; **Pause**
freezes the copy while the camera keeps moving. `SimulationController` (`EditorWorkspace.Simulation`):

1. Asks "Game code changed since the last reload: Build & Reload first?" when `ProjectService.NeedsRebuild` (Simulate uses
   the loaded game assembly); writes recovery copies of dirty scenes that use game code (the game runs in the editor's
   process).
2. `PackedScene.Pack(scene.Root)` — unsaved edits included, untitled scenes too — and instantiates the copy under a twin
   `SubViewport` with `Simulation = ViewportSimulation.Running` (its own world and physics space), rendered through the
   tab's editor camera and published as `engine://editor-viewport` instead of the edited view (which stops rendering). The
   game's `OnEnterTree`/`OnReady` run for real.
3. Stop frees the copy: the edited tree, its history and the selection were never touched (`SceneSaver.ToJson` is
   byte-identical).

While it runs: the scene's history is locked; gizmos, handles, box selection and scene-changing commands wait (saving
works); a click picks in the copy and selects the edited node at the same path; selection boxes draw on the simulated
counterparts; the inspector shows the counterparts' values live (10 Hz) and read-only under a banner "Simulating — values
are live and read-only" whose **Keep Transforms** button (`device-floppy`) reads the selected counterparts' `Position` and
`RotationDegrees`, stops, and applies them as one undo step ("Keep Transforms of 3 nodes" — drop rocks, keep where they
land). A game exception (caught by the engine, logged with the node path and the throwing source line, clickable in
Output) stops it with "Simulation stopped by …"; so do switching or closing the tab and a code reload ("Simulation stopped
for code reload.", before `ReleaseEditorReferences`, so the GC-verified unload still works). Shared external resources a
script changed are listed in Output on Stop.

| Runs | Does not run |
|---|---|
| Lifecycle, process and physics callbacks of every node in the copy, game scripts with or without `[Tool]` | `OnInput`/`OnUnhandledInput` (the project's input map is not installed: actions read false) |
| 3D and 2D physics of the copy's spaces only: bodies, areas, signals, `MoveAndSlide` | Audio (edit mode is silent: players advance silently) |
| Timers, tweens, deferred calls, `QueueFree`; Spine, particles, `AnimationPlayer` | Networking (`MultiplayerApi` refuses Host/Connect with a warning), Steam, autoloads, the game's cameras and UI layers |

The engine side is `SubViewport.Simulation` ([Scene graph & nodes](scene-graph-and-nodes.md#simulation-in-edit-mode)).
Stepping one physics frame while paused is not offered yet (0214).

![Simulating the Demo's Physics 3D scene: the dropper's crates stacked in the view, the pusher's inspector live and read-only](../images/editor-simulate.png)

### Viewport tool API

[ADR 0270](../../memory/decisions/0270-viewport-tool-api.md): a tool that takes over the 3D view while one node of its
type is the only selection (Godot's `EditorPlugin._handles` / `_forward_3d_gui_input`). The [Terrain dock](terrain.md#editing)
is the first; the river tool (G8c.4) and game plugins use the same API (`MainframeEngine.Editor/Src/Viewport/Tools/`).

```csharp
[EditorViewportTool(typeof(Terrain3D), Title = "Terrain", Icon = "mountain")]
public sealed partial class TerrainEditorTool : IEditorViewportTool
{
    bool Handles(Node node);
    void Activate(IViewportToolContext context, Node node);   // Scene, History, Camera, ViewPixels, SetCursorLabel
    void Deactivate();
    ViewportToolResult OnInput(in ViewportToolInput input);   // Press/Release/Motion/Wheel/KeyDown/KeyUp/Cancel + ray
    void Process(float deltaSeconds);                          // per frame while active (default: nothing)
    void DrawOverlay(DebugLines overlay);                      // on top of the view
    int DockVersion { get; }  string BuildDockRml();           // the inspector's tool tab
    void OnDockAction(string action, string? value);           // data-tool-action clicks
    void OnDockField(string field, string value);              // data-tool-field inputs (default: nothing)
    void SaveExternalData();                                   // before the scene file is written (default: nothing)
}
```

- **Discovery:** the editor plugin scan (`EditorPluginTypes`, with custom inspectors and handle providers), reset on code
  reload; `ReleaseEditorReferences` drops every instance. `ViewportTools` keeps one instance per tab and tool type until
  the tab closes. No tool is active in 2D tabs, while simulating, or in Music and Video mode.
- **Routing** (`ViewportController.Tools.cs`): navigation never reaches a tool (Alt+left, middle and right drags, the
  plain wheel, keys with Command); then a consumed left press captures the mouse until release (`DragKind.Tool`; Esc, a
  right click, a tab switch or deactivation send `Cancel` and the tool keeps what it applied); then handles, the gizmo
  and picking. Hover motion goes to the tool (a consumed hover hides the gizmo's hover), Shift/Alt + wheel and keys over
  the view too (a consumed key skips the workspace shortcuts; modifier keys always reach the workspace). The tool's node
  shows no transform gizmo. `SetCursorLabel` text follows the pointer in `#handle-label`.
- **Dock:** the inspector header's third icon tab (`#tab-tool`, the tool's icon and title as its tooltip), shown only while
  a tool is active and opened when one activates; it falls back to Properties when the tool goes. The body (`#tool-body`)
  is the tool's generated RML, rebuilt when `DockVersion` changes, except for a slider being dragged.
- **Save:** `EditorSession.Saving` runs after the project checks and before `SceneSaver.Save`; `ViewportTools` calls
  `SaveExternalData` on every instance of the tab; a throw fails the save (no file, the tab stays dirty).
- **QA steps:** `tool-action <action> [value]`, `tool-field <field> <value>`, `world-move x y z`,
  `world-drag x0 y0 z0 x1 y1 z1 [frames]`, `save-scene <project path>`; `add-node <type> [name] [parent|.]`.

## Projects

([0097](../../memory/decisions/0097-editor-projects-and-code-reload.md)) The editor works on a game project: a folder
with `project.mfproj` and the `mfgame` template's C# projects ([Project & game host](project-and-gamehost.md)).

- **Start-up**: a project argument (folder or `project.mfproj`, or `--project <dir>`) opens it; a scene argument opens
  that scene and makes its project current; neither (or `--project-manager`) shows the **Project Manager**.
- **Old `Content/` projects** (ADR 0197): opening a project that has `Content/` and no `Assets/` (made before project
  format 4) first asks **Rename and Open** or **Cancel** (`EditorCommands.AfterAssetsFolderCheck`, both at start-up
  and from Open Project). `AssetsFolderMigration` moves the folder and rewrites `Content/` path prefixes in the
  project's scenes, resources, UI, `.po`, `project.mfproj`, C# and MSBuild files (where it also rewrites
  `LinkBase="Content"` and `../Content</…>`). It skips build output and tool folders, and the Output panel lists the
  files it changed. Cancel leaves the project closed: the asset database scans only `Assets/`.
- **Old file extensions** (ADR 0249): a project with a file under `Assets/` that has a name from before the `.mf`
  rule (`.mscene`, `.mres`, `.mmusic`, `.msong`, `.meta`, `.probes`, `x.slang.spvlock`, `x.slang.layout.json`) is asked
  **Rename and Open** or **Cancel** next (`EditorCommands.AfterFileExtensionCheck`, after the `Content/` check).
  `FileExtensionMigration` renames those files (one whose new name is taken stays, with a warning) and rewrites the
  scene, resource, music, song and probe-data names in the same text files as the `Content/` migration. Cancel leaves the
  project closed. See [File extensions](asset-pipeline.md#file-extensions).
- **Project Manager** (`project_manager.rml`, UI layer 40): the recent projects (`~/.mainframe/recent_projects.json`,
  newest first; a missing folder is flagged and can be removed from the list); icon buttons with tooltips on the right of the header for New Project, Open Project (also File › Open Project: a file picker that lists and accepts only `.mfproj` files, never a folder, and opens the project of a `project.mfproj`) and Download Example (a menu: Mainframe Demo, Forest Demo); and a side panel with Open, Remove from List and the
  **.NET SDK check** (`DotnetSdk`: a .NET 11 or newer SDK is required; without one, a link to the download page).
  File › Project Manager returns to it. Each row shows the project's **icon**, `window.icon` of its `project.mfproj`
  (Godot's `application/config/icon`): `ProjectIconResolver` resolves it to an absolute PNG inside the project folder
  (anything else, a missing file or a malformed project means no icon, and the row keeps the folder glyph), caching by
  the modification times of `project.mfproj` and the icon, and reports a change once so the rows rebuild and
  `RmlCore.ReleaseTextures()` re-reads the image. New projects ship `Assets/icon.png` (the template default, the brand
  logo) with `window.icon` set, and the Demo has its own. Project Settings › Window › Icon previews the PNG (32 dp)
  beside its field. After the name, an **engine badge** shows what the project builds against
  (`ProjectEngineVersion.Read`, read from its MSBuild files once per Open, never per keystroke of the filter):
  `vX.Y.Z` for the `MainframeEngine` package (the template's `<MainframeEngineVersion>` in `Directory.Build.props`, or a
  literal `PackageReference`/`PackageVersion` version) and **source** for project references into an engine checkout.
  `engineVersion` in `project.mfproj` is not used: it records what the project was made with and can lag the package.
  An older package than the editor is amber, a newer one red; the tooltip says what opening it does.
- **Engine package version check**: opening a package project whose version differs from the editor's
  (`EditorCommands.AfterEngineVersionCheck`, after the `Content/` and file-extension checks, so from the Project Manager,
  Open Project and start-up alike) asks first, showing both versions; nothing is written unless the owner picks Update.
  An older project offers **Update and Open** (`ProjectEngineVersion.Upgrade` rewrites the `MainframeEngineVersion`
  property, literal `MainframeEngine` package versions and `engineVersion` in `project.mfproj`, the Output panel lists
  the files, and the build restores the new package), **Open Without Updating** and **Cancel**. A newer one is never
  downgraded: **Open Anyway** or **Cancel**. Current and checkout projects open without asking, and a development editor
  (`0.0.0-dev`) never asks.
- **New Project** (`new_project.rml`): name, parent folder, the engine source and a live validation
  (`NewProjectValidation`: a valid C# identifier, an empty or missing target folder, the engine, the SDK). The Engine row
  has two icon toggles:
  - **package** (`icon-package`): the `MainframeEngine` NuGet package of the engine the editor was built against (`EngineInfo.Version`, not the editor's own `EditorInfo.Version`),
    shown as "MainframeEngine X.Y.Z · NuGet package". It is the default in a release editor and needs no engine checkout.
  - **engine checkout** (`icon-folder-code`): a path field and Browse, prefilled with the checkout found above the
    editor or in `MAINFRAME_ENGINE_PATH`.

  Development builds (`0.0.0-dev`, `NewProjectValidation.IsPackageVersion` false) have no package: that toggle is
  disabled with a tooltip saying why, and the checkout is used.

  Create runs `dotnet new mfgame --engine-source package|project … --engine-version <EngineInfo.Version>`
  (`ProjectCreator.NewArguments`) from a private template hive (`~/.mainframe/templates`; the user's global templates
  are untouched), builds the game, then opens it. The template comes from:
  - the checkout, for a checkout game;
  - otherwise the copy published next to the editor (`Templates/mfgame`, `MainframeEngine.Editor.csproj`), with the
    checkout the editor runs from as the fallback in development.
- **Download Demo** (`download_demo.rml`, `DownloadDemoDialog`; the Project Manager's Download Example menu, one item per
  `ExampleProject`): fetches the [Demo](demo.md) or the Forest for the engine version the editor was built against and opens it. Below, the Demo
  stands for either: the Forest's asset and folder are `MainframeEngine.Forest` (`ExampleProject.AssetName`). The location (default `~/MainframeProjects`, created when
  missing) and the engine checkout (found above the editor, or `MAINFRAME_ENGINE_PATH`; without one Download stays
  disabled with the same explanation as New Project) are validated as you type; the demo goes to
  `<location>/MainframeEngine.Demo`, which must not exist or be empty. `DemoDownloader` streams
  `MainframeEngine.Demo-vX.Y.Z.zip` from the GitHub release of `EngineInfo.Version` (a development or prerelease build
  asks `ReleaseFeed`, the updater's `releases/latest` API call, for the latest release and downloads that release's
  `MainframeEngine.Demo-vX.Y.Z.zip`; `DemoRelease` holds the one base URL and the asset names) through the shared
  `EditorHttp` client into `~/.mainframe/downloads/`, with a progress bar and a size cap; `DemoArchive` extracts into a
  hidden staging folder beside the destination with zip-slip, symlink and 1 GiB guards and validates it (one top folder
  with `project.mfproj`, a desktop project, scenes); `EnginePathRewriter` points `MainframeEnginePath` of its
  `Directory.Build.props` at the engine checkout; then the folder is moved into place (same volume), the project opens
  like a New Project and joins the recent list. Cancel stops the download; a failure (no published demo, no network,
  disk) shows its message with Download still enabled to retry, and the zip and staging folder are always deleted, so
  the destination is never half written. Tests inject `EditorWorkspaceOptions.DemoHttpHandler` /
  `DemoDownloadsDirectory`.
- **`ProjectService`** opens a project: `EditorSession.OpenProject` (the asset database scans `Assets/`; opening writes
  nothing to the project, #222: no `.mfmeta` sidecars, an older `project.mfproj` migrated in memory only), `GameProjectLayout` finds the game library, desktop project (or a legacy `*.Launcher`) and solution, and the game assembly
  loads into a collectible `AssemblyLoadContext` (`GameAssemblyLoader`), built first when it is missing, older than its
  sources (a pull or branch switch since the last build: the scenes would open with the old code) or fails to load. When
  that build of stale code fails, the previous build loads and "rebuild needed" stays on. Its node and resource types join the create dialog, the inspector and `[CustomInspector]` discovery.
- **Code reload**: a debounced watcher on the build output reloads after any build (the editor's Build & Reload, F5,
  or an IDE's); a watcher on the sources shows "rebuild needed". Only scenes that use game code (`GameCodeScanner`:
  game or missing node/resource types, nested resources included) are serialized (unsaved edits included), freed, the
  old assembly unloaded and **verified collected**, the new one loaded and the scenes re-instantiated in the same tabs
  with their file, dirty state, selection and camera. Their undo history is dropped; other scenes keep theirs. A type
  the new build no longer has loads as `MissingNode` with its data. If the old context survives, `ReferencePathFinder`
  logs the reference path that keeps it alive.
- **Project Settings** (Project › Project Settings, `ProjectSettingsModel`): every section of `project.mfproj` —
  Application (name, main scene, game assemblies, Demo Build), Window, Input Map (actions, deadzones, bindings
  captured from the next key or mouse press, gamepad inputs from a list; each action's settings-menu label, rebinding
  group and a lock icon toggle for actions players cannot rebind), Physics 3D/2D, Audio, Localization,
  Rendering, UI (scale mode, reference resolution, match width or height, min/max scale; ADR 0181), Saves (below), Autoloads, Steamworks (App ID, Demo App ID, run outside Steam in development, relaunch through Steam). Each edit is undoable (the dialog's own history, Ctrl+Z inside it); invalid values are refused
  with a message; Save writes the file atomically and applies it to the session.
- **Saves page** (`saves` and `userDataName`, [Project & game host](project-and-gamehost.md#save-games)): User Data
  Name (its tooltip says why to set it once: renaming the project or its window title then keeps players' saves and
  settings; empty uses the name), the resolved User Data Folder (read-only, follows the edit) with an Open User Data
  Folder icon button, Max Save Size in MiB (`maxBytes`, above 0 and at most 2047), Backups (0–16), Compression
  (None/Gzip), Thumbnails and the thumbnail width/height (1–4096). Undoable like the other pages.
- **Open User Data Folder** (Project menu, the toolbar's folder-user button; Godot's name): opens the open project's
  `UserDataPaths.GetDirectory(UserDataFolderName)` — the folder `GameHost.UserDataDirectory` uses, honouring
  `MAINFRAME_USER_DATA` — in Finder / Explorer / the file manager (`OsShell.OpenFolder`, the folder itself, not
  revealed in its parent), creating it when missing (`ProjectService.OpenUserDataFolder`). Tests swap the opener through
  `EditorWorkspaceOptions.OpenFolder`.

### Loading window

([0238](../../memory/decisions/0238-editor-async-loading.md)) Opening a project (start-up, Project Manager, Open
Project) or a scene (FileSystem panel, File › Open, a start scene) is a job of `EditorLoader` (`Workspace.Loader`,
[EditorLoader.cs](../../MainframeEngine.Editor/Src/Projects/EditorLoader.cs)) and never blocks the main loop for long,
so the window keeps answering the OS (Mutter's "not responding" dialog asks after 5 s):

- **A job** runs its work two frames after the window shows (`Loader.Run(title, work)`; `RunWithSplash` forwards to
  it). The work may keep the job open: `Hold()` while the game code builds (`OpenProjectNow`), `Track(SceneLoad)` while a
  scene opens. A job started during another waits for it. Each frame the window shows the title ("Opening Forest…",
  "Loading forest.mfscene…"), the step ("Scanning assets", "Building game code", the scene's stages and its loadables'
  labels: "Generating the valley", "Growing trees", "Decoding textures", "Uploading to the GPU"), a detail line
  ("112 / 274 textures", "40 objects to upload", the scene file) and the elapsed seconds. The log line at the end gives
  the job's duration and its **longest frame** (`Loader.LastJob`; QA's `state` prints it).
- **Scenes open asynchronously** through `EditorSession.OpenAsync` → `SceneTree.InstantiateSceneAsync` (engine,
  [Scene serialization](scene-serialization.md#asynchronous-loading-adr-0183)): a worker reads and instantiates the scene
  and runs its `[Tool]` loadables in edit mode (the Forest's valley), textures decode on the pool; the scene then enters a
  new tab, which becomes active and warms up behind the window (`SceneLoadOptions.PaceWarmUp`: GPU resources spread over
  frames, late textures decoded on the pool) until the load completes. The synchronous `EditorSession.Open` stays for tests, code reload, recovery and
  scripted runs.
- **Cancel** (or closing the window) cancels the job: work not started is dropped, a scene load stops at its worker's
  next check (a tab it already made is closed), and the editor keeps what it had — an empty scene, or the Project
  Manager when nothing is open. A build runs to its end.
- **While a job runs** the window is modal, and code reload (the build-output watcher) waits until it ends, so no
  worker holds game objects while their assembly unloads.
- Without the splash (`EditorWorkspaceOptions.ShowSplash` off: tests, `--smoke`) jobs run at once and scenes open
  synchronously, as before.
- **The Forest** (Debug, RTX 3070 Ti, measured with `forest-open.qa`, since replaced by
  [Tests/QA/demo-open.qa](../../Tests/QA/demo-open.qa)): before, ~43 s with frames of 6.8 s (the valley), 9.9 s
  (texture decodes) and 4.8 s (the probe bake's scene); now ~16 s with no frame over ~1.1 s, and a reopen ~14 s under
  ~0.9 s.

## Play

([0098](../../memory/decisions/0098-editor-play-pipeline.md)) Games run **out of process**, connected over the editor
link ([Project & game host](project-and-gamehost.md)).

| Action | Key | What happens |
|---|---|---|
| Play | F5 | save the open scenes that have a file, `dotnet build` the solution, launch the game with `--editor-port` (its main scene) |
| Play Scene | F6 | the same with `--scene <uid>` of the open tab (an untitled scene asks for a file first) |
| Run Another Instance | Shift+F5 | one more instance (server + client tests); each gets a label. It repeats the last launch without `--record`: it never records |
| Play Instances | Ctrl/Cmd+F5 | every `project.mfproj` `playInstances` entry (`label`, `args` = the game's own arguments after `++`, `delay` in s from the first): one build, then each instance after its delay (Godot's Customize Run Instances; e.g. a host and two tiled joiners); the main scene once when there are none |
| Play and Record | F10 | idle: launch the main scene with `--record <recordings path>` (the project's `Assets/Video/Recordings`); while a game runs: start recording on its first running instance, then stop it (menu label Play and Record / Start Recording / Stop Recording / Saving recording…). The file is named after the main scene (Play and Record) or the running scene. A game built against an engine older than editor-link protocol 4 cannot record from the editor, and the editor says so. When the file is saved a dialog offers Open in Video Editor (a timeline with the recording on V1 and A1) and Show in Folder. See [Gameplay recording](recording.md#recording-from-the-editor) |
| Pause / Resume | F7 | over the link |
| Stop | F8 | a stop command; the process is killed after 3 s (at once if it never connected). A game that is recording or saving finalises its file first, so it gets 2 min 15 s and its recording shows "Saving recording…", then 3 s from its report that the file is saved; quitting the editor waits for it the same way |
| Reload Scene in Game | Run menu, instance menu | the game re-reads its current scene from disk |
| Build & Reload | Ctrl/Cmd+Shift+B | build, then reload the editor's game code |

While an [export](#export) runs, Play, Play Scene and Build & Reload are disabled (their tooltips say why); an export
started during a Play or Build & Reload build waits for it.

- **Arguments:** host flags from a request come before `--editor-port`/`--scene`; anything from `++` on (the game's own) after them. Every launch passes `--frame-capture` just before `--editor-port`, so recording can start mid-session.
- Before a code reload `ReleaseEditorReferences` also clears the canvas server's last frame and its per-node targets (`CanvasServer.ReleaseSceneReferences`), which would otherwise keep the 2D tabs' game nodes alive.
- **Build errors** (`GameBuilder`: `-v:minimal -p:GenerateFullPaths=true`) are parsed into Output lines of category
  `build`; clicking one opens the file at its line in the code editor. A failed build does not launch.
- **Game logs** stream into Output as category `game` (`game·Category` for the game's own categories), with the
  instance label when several run; their caller file and line open in the code editor. Process stdout/stderr is shown
  only until the game connects, or when it crashes before connecting.
- **Instances** (`PlayService`): each is a chip in the toolbar (status icon — launching, running, paused, exited,
  crashed — and label); clicking it opens its menu (pause/resume, reload scene, stop, clear). A hello is matched to its
  instance by process id. Exit code 0 or a requested stop is *exited*, anything else *crashed*; the chip's tooltip names
  the exit in words (`ExitCodes.Describe`: `SIGSEGV, a native crash (exit code 139)`, Windows NTSTATUS names).
- **Game crashes** (G15, [Crash reporting](crash-reporting.md#editor-game-crashes-and-its-own)): every launched game
  writes native dumps into its `{user data}/crashes` (the runtime's `DOTNET_DbgEnableMiniDump` variables). A crash
  becomes **one expandable Output error row** (`PlayService.Crashed` → `OutputLog.AddCrash`): "Game #2 crashed:
  NullReferenceException in PlayerController.OnPhysicsProcess", the node path and scene, from the report the game sent
  on the link (protocol 5); without one, the decoded exit code and the dump. Icon buttons: Frames (expands the stack;
  game frames with a file here are click-to-source, engine frames muted), Open Report (the bundle), Copy Report, Show
  Dump. The game's earlier log rows stay above it.
- **Remote scene tree** ([0133](../../memory/decisions/0133-remote-scene-tree.md), Godot's Local/Remote switch): while
  a launched game is connected, the Scene panel shows a Local | Remote toggle. Remote replaces the edited scene's rows
  with the game's live tree, read-only (names and type icons), asked for over the link once a second
  (`PlayService.RequestTree` → `PlayInstance.RemoteTree`). The root and its children start expanded; expand state is kept
  by node path across snapshots. With several instances a chip per instance picks whose tree is shown. When the last game
  stops the panel goes back to Local. QA: `remote on|off`, `remote pick <n>`, `remote toggle <name>`.
- **Profiler** (G10, editor-link protocol 5): Record in the Profiler tab sends `ProfilerStart` (argument
  `gpu=1;spike=33.3;freeze=0`) to the chosen instance (`PlayService.StartProfiler`) and `ProfilerStop` to end it; the game
  streams `ProfileMarkers`, `ProfileFrame` and `ProfileDropped` messages, which `PlayService` hands to the panel. A game
  built against an engine older than protocol 5 (`PlayInstance.CanProfile`) cannot stream, and Record says so. See
  [Profiler → Editor link messages](profiler.md#editor-link-messages).

## Export

(G5, [Game export](game-export.md), [ADR 0229](../../memory/decisions/0229-export-runner-in-csharp.md)) **File ›
Export…** (`file.export`, Ctrl/Cmd+Shift+E, icon `package-export`; enabled when the project has a desktop project)
opens the Export dialog on the project's `export` presets. The export itself is the shared `ExportRunner`
(`Tools/MainframeEngine.Export`), the same as `mf-export`'s.

![Export dialog](../images/editor-export.png)

- **Dialog** (`ExportDialog`, `Assets/Editor/export.rml`, an `EditorDocument` like Project Settings):
  - the presets on the left with a platform glyph (`brand-windows`, `brand-apple`, `brand-ubuntu`), the target RID and a
    validation badge (errors, warnings, ready); icon buttons with tooltips: **Add Preset** (a popup of platforms, this
    machine's first with its RID; Android and iOS listed, disabled until M12.7), **Duplicate**, **Delete** (confirmed);
  - the selected preset's options in the schema's order, grouped General, Build, Steam (the effective app id read-only
    and an icon button to Project Settings › Steamworks), Icon (browse, preview), macOS (macOS presets), Content
    (include/exclude globs as chips with an add field, and the loose globs while General's Pack Content is on; Encrypt Pack beside it);
  - the validation under the options: each issue's code, message and fix, some with a fix button (Steamworks, pick an
    icon);
  - progress: a bar, `Exporting 2/5 · <preset> · <phase>`, the last log lines, then the run's results with Show in
    Finder/Explorer;
  - undo/redo of its own (Cmd/Ctrl+Z inside the dialog), Save, Close (asks about unsaved edits; so does quitting);
    **Export** and **Export All** keep text labels with icons; **Cancel Export** is an icon button (`player-stop`).
    Export saves the presets and every scene first and does not start if a save fails. The dialog may be closed while
    an export runs.
  - Edits go through an `ExportPresetsModel` over a `ProjectSettingsModel` (snapshots of the whole project file).
- **`ExportService`** (`Src/Export/ExportService.cs`) follows `PlayService`'s threading: the runner works on the thread
  pool, its progress and lines are only queued, and `Update()` (main thread, once per frame) raises `Changed`, `Line`
  and `Finished`; an idle `Update` allocates nothing. One pipeline at a time. The .NET SDK check runs once, on first use.
  Tests pass an `IExportRunner` through `EditorWorkspaceOptions.ExportRunner`.
- **Toolbar**: a chip with the status while an export runs (click: the dialog).
- **Output**: lines as `[export] …` (category `export`, icon `package-export`); compiler and MSBuild diagnostics are
  added once, parsed, when a preset finishes, with file and line (click opens the code editor); one result line per
  preset and the Export All tally.
- **Headless**: `MainframeEngine.Editor --project <dir> --export-release "<preset>" [<out>]`, `--export-debug
  "<preset>" [<out>]` and `--export-all` run `ExportCli` from `Program.cs` before an `EditorApp` exists (no window, SDL
  or engine; exit 0/1/2).
- **QA**: `export open|close|select N|add <platform|host>|set <key> <value>|exclude <glob>|run|run-all|cancel` and
  `wait-for exported`; `Tests/QA/export.qa` (`just qa-export`).

## UI preview

Double-clicking an `.rml` in the FileSystem panel (or its menu's **Preview UI**) opens a **UI preview tab** beside the
scene tabs (`UiPreview`, [UiPreview.cs](../../MainframeEngine.Editor/Src/Session/UiPreview.cs)): the document rendered
live as the game draws it, with its style sheets. Tabs are `IEditorTab`s (`EditedScene` or `UiPreview`):
`EditorSession.Tabs`/`ActiveTab`; `Session.Active` stays the active *scene* and is null while a preview is active, so
the scene tree, inspector and scene commands rest. Ctrl+W closes either kind; previews are never dirty.

- **Rendering.** The document sits in its own `UiLayer` (layer 1: above the panels, below the project, dialog and
  tooltip layers) under the edited-scenes host — the editor's root viewport, so it is live, not inert. The workspace
  keeps its `UiLayer.Region` ([Game UI](game-ui.md#uiserver-uilayer-uidocument)) on the view area below the preview
  bar (`EditorLayout.PreviewImage`); the layer is visible only while its tab is active. Hover and clicks work. The
  layer's `UiLayer.Scaling` is the open project's UI scale (`ProjectSettings.Ui`, refreshed when the settings are
  saved), so the document is laid out as the game would lay it out in a window the preview's size (ADR 0181).
- **Preview bar.** One chip per file the document pulls in (`RmlLinks`: `<link type="text/rcss">` and
  `type="text/template"` resolved like the UI server — `RmlPaths.Join`, then `ContentPaths.Resolve` — plus the style
  sheets of linked templates, "via" the template; missing files in red; an "inline <style>" chip). Clicking a chip
  opens the file in the code editor. Then the view size (dp), the backdrop toggle and scene picker, Reload, and Open in
  Code Editor.
- **Live reload.** Each preview watches the project's `Assets/`, the document's folder and its links' folders
  (`UiHotReload`, 150 ms debounce) and applies changes with `UiServer.Reload(document, kind)`: `.rml` reloads the
  document and re-reads the links, `.rcss` re-reads the style sheets (the DOM stays), images and fonts release
  textures. The editor's own UI hot reload (Debug only) does not watch projects.
- **Scene behind the UI** (off by default, per preview). The globe toggle renders a scene tab behind the document —
  by default the last active scene, or one chosen from the picker. `ViewportController` then drives that scene's
  `SubViewport` at the preview's size through the scene's own camera (`CameraOverride` cleared; a scene without a
  camera keeps its tab's editor view), publishes it as `editor-viewport` under the preview layer, and draws no grid,
  gizmos or icons and takes no input. Closing the scene turns it off; a code reload puts it back
  (`UiPreview.PendingBackdrop` follows the suspended scene's snapshot).
- **Stand-in data.** A document's data models are created by game code, so the preview binds stand-ins
  (`UiPreviewData`, shaped by `RmlBindings`, a scan of the document's `data-model` scopes, data views and controllers,
  `{{ }}` text, `data-for` iterators and event calls): text shows the variable's name, conditions are true, numbers 0,
  `data-style-*` values a neutral value their property accepts, `src`/`href` empty, lists have 3 rows and events do
  nothing. They are `RmlDataModel.BindVariable` sources ([Game UI](game-ui.md#data-binding)) that take any member a
  view asks for, and keep values written by inputs and assignments, so the document stays interactive. Rebuilt when
  the document changes; a "stand-in data" chip in the preview bar says which models are stood in for. A model the
  layer already has (none today) is left alone.
- **World-space panels** (G11.7): a `UiPanel3D` of a scene tab binds the same stand-ins in its own context
  (`PanelStandIns`, run by the viewport for the active tab), so a terminal shows its layout in the scene view
  ([World-space UI → Editor](world-space-ui.md#editor)).
- **Limits.** The layout size is the view's size (no resolution picker yet). Scene `UiLayer`s stay inert in scene
  tabs.

## FileSystem panel

([0099](../../memory/decisions/0099-filesystem-panel-and-reference-fixups.md)) The project folder (C# and project
files included; build output, `.mainframe` and `.mfmeta` sidecars hidden — header toggles) in three views: a **tree**,
the current folder as a **list**, or a **grid** of tiles with thumbnails (images decoded and downscaled in the
background into `<project>/.mainframe/cache/thumbnails`). Every entry has its file-kind icon (`EditorIcons.ForFile`;
scenes tinted by their root type's family, resources by type) and badges: unsaved (an open scene with changes),
missing dependency, import error (invalid JSON, undecodable image).

- **Simplified view** (the default; the `folders` toggle in the header, saved as `FileSystemVerbose` in
  `editor_layout.json`): two roots instead of the project folder. **Assets** is `Assets/`. **Scripts** is the game
  library's `Src/` (`GameProjectLayout.GameLibraryProjectOf`, else the library's folder), showing only C# files and the
  folders that hold one; it is missing when the project has no game library. The roots cannot be renamed, moved,
  trashed or dragged. A C# file cannot be dropped into Assets, and only C# files and folders can be dropped into
  Scripts. New scenes, resources and songs go to Assets when something in Scripts is selected. In list and grid views
  Up from a root shows the two roots. Off (verbose), and for a folder with neither root, the panel shows the whole
  project folder.

- **Double click** opens scenes in a tab, UI documents (`.rml`) in a [UI preview](#ui-preview) tab, resource files in
  the inspector, C# files and style sheets in the code editor; folders open.
- **Right-click menu**: Open (Preview UI and Open in Code Editor for `.rml`), New Folder, New Scene, New Resource (the create dialog), New SpriteFrames
  from Sheet… (images: Select Frames, then `<image>.mfres`; [Animated sprites](animated-sprites.md#editor)), Rename (F2), Move To, Move to
  Trash (Del), Copy Path, Copy UID, Reveal in Finder / Show in File Manager.
- **Rename and move** keep references working: the `.mfmeta` moves with the file, and every scene, resource and
  `project.mfproj` that refers to a moved file is rewritten (`ReferenceFixer`: `path` hints of `ref`/`instance` objects
  by UID, and plain path strings; folders map every file inside). Open scenes follow the move.
- **Delete** moves to the OS trash (macOS `NSFileManager`, Windows recycle bin, the freedesktop trash on Linux); only
  when there is no trash does it ask before deleting permanently. Open scenes inside are closed first.
- **Drag** a file onto a folder (move), a scene tree row (a scene is instanced under it; a resource is assigned to a
  matching slot), the viewport (instanced under the root) or an inspector resource slot.
- A debounced watcher picks up outside changes; the panel applies them on the main thread.

### Files changed on disk

(G1.18) A resource or a model changed outside the editor (`mfe anim bake`, a person, a script) shows up in the open
scenes without reopening them. The watcher also queues every changed `.mfres` and `.mfmeta` path, shown or hidden
(`ProjectFileSystem.TakeChangedFiles`), and the FileSystem panel's tick hands them to the `ResourceReloader`
(`Src/FileSystem/ResourceReloader.cs`, `EditorWorkspace.Reloader`):

- **A loaded `.mfres`** reloads in place (`ResourceLoader.ReloadInPlace`): the same instance takes the file's values,
  inline resources are updated in place and named ones (a library's animations) matched by name, so open scenes, players
  and the inspector keep their references; changed animations re-bind (`Animation.NotifyChanged`). A file whose size and
  time match its load or the editor's last save is left alone, so the editor's own saves are not reloads. A file that no
  longer parses is logged and the resource keeps what it had.
- **Unsaved edits** to that file (the inspected resource is dirty, or a dirty scene edited it in place) ask first, in the
  message dialog: **Keep mine** (saving overwrites the file) or **Load from disk** (the edits and their undo steps go).
- **A loaded model whose `.mfmeta` changed** (a newly linked animation library, an import setting) is evicted
  (`ResourceLoader.Evict`), and the clean scenes that instance it reopen in place (`Suspend`/`Resume`, as code reload
  does: same tab, selection and view); a scene with unsaved changes gets a message to save and reopen it.
- The Animation panel restarts a running preview at its time when something reloads
  ([Animation and skinning → Animation panel](animation.md#animation-panel)).

## Signals

The inspector's **Signals** tab ([0101](../../memory/decisions/0101-editor-polish-e5.md)) lists the selected node's
`[Signal]`s, each with the connections the edited scene owns (connections inside instanced sub-scene files belong to
those files and are not listed). **Connect** opens `connect_signal.rml`: the scene's nodes, the target's methods that
match the signal (`Node.Connect`'s rule), Deferred and One Shot flags. Connect and disconnect are undoable actions
(`SignalActions`) and are saved with the scene.

## Multi-select editing

With several nodes selected, the inspector shows the properties **every** selected node has (the same exported member,
such as `Node3D.Position` on a light and a mesh). A value that differs shows "—"; editing one vector component keeps
each node's other components. An edit is one undo entry for all nodes (`EditedScene.SetProperties`), and slider drags
merge as usual. Arrays, nested resource sub-inspectors (and the resource More menu), custom inspectors and the Signals
tab stay single-node. In the view the gizmo moves every selected node ([Multi-node gizmo](#multi-node-gizmo)).

## Resource files and custom inspectors

A `.mfres` file opened from the FileSystem panel is edited in the inspector (`EditedResource`) with its own undo
history and Save. `ICustomInspector` gets an `IInspectorContext` (a scene or a resource; the `EditedScene` overload
still works), so a custom inspector can act on either. The shipped examples are `AudioBusLayoutInspector` (a mixer strip
for `AudioBusLayout` buses, every change undoable) and the [sound designer](#sound-designer). Nodes have them too:
`LightProbeVolumeInspector` (Bake Lighting), the joints' `Joint3DInspector`/`Joint2DInspector` (Rebuild, and Swap A/B as
one undo step) and `Skeleton3DInspector` (Create physical skeleton: `PhysicalBoneSimulator3D.Build` added as one undo
step; ADR 0212, [Physics joints → Ragdolls](physics-joints.md#ragdolls)). The SpriteFrames editor is one too, on
`SpriteFrames` and `AnimatedSprite2D` (`SpriteFramesHeader`, ADR 0224, [Animated sprites](animated-sprites.md#editor)).
`NavigationGridInspector` (G3a) puts Bake (`wand`) and Clear (`trash`) icon buttons and a status line (size, solid and
weighted cells, source, bake time, "out of date") above a `NavigationGrid2D`'s rows; both replace `Data` as one undo
step, and only the current source's bake rows show ([Navigation → Editor](navigation.md#editor)).
`Tree3DInspector` (G8b.3, ADR 0271) puts a Preset dropdown with an Ez Tree JSON import, a Seed field with a dice, the
Style toggle, a wind preview, a LOD table (an eye per level forces it, `Tree3D.ForceLod`), Bake with the bake's
status, and a Variants count with Create Collider and Bake Variants (G8b.7, ADR 0274: `TreeVariants` writes tree scenes
and a `ScatterObjectType` for the Terrain dock's Objects mode; [Procedural trees → Variants and scatter
scenes](procedural-trees.md#variants-and-scatter-scenes)) above a `Tree3D`'s rows; `TreeOptionsInspector` names the `Level` elements through **`ElementLabel`** and
**`ElementSummary`** (default methods: an array element's title and the key values beside it), and
`TreeLevelInspector` hides the fields a level does not use ([Procedural trees → Inspector](procedural-trees.md#inspector)).
A header may hold text fields: `data-header-input="name"` sends `name=text` to `OnAction` on Enter or focus loss, and
dropdowns: a `<select data-header-input="name">` sends `name=value` on every change.
Game assemblies' `[CustomInspector]`s are found when they load.

**`OnPropertyChanged(target, property, context)`** (default method: nothing) tells a custom inspector about every
committed change to its target, including edits made by the generated rows, which bypass it. It is called once per
history entry: after a text commit, a checkbox or dropdown change, or when a merged slider drag ends (mouse released;
not per tick), with the row's `property`; `property` is null for undo, redo and changes made by actions. While a drag
merges, a custom header is not rebuilt per tick (only the values refresh); it is rebuilt when the drag ends.

## Audio previews

`AudioPreview` (`Src/Audio/AudioPreview.cs`, owned by `EditorWorkspace`) plays **one voice at a time**: `Play(stream)`
stops the current preview and starts a non-positional `PlayOneShot` on Master with `ProcessMode.Always` (the edit
camera and listener do not matter); `Toggle`, `Stop`, `IsPlaying(stream)`, and `PlayFile`/`ToggleFile`/`IsPlayingFile`
for files, which load through `ResourceLoader.Load<AudioStream>` (import settings, shared cache: a long `.ogg` streams).
The workspace polls it once per frame (`AudioServer.IsPlaying`, no events, no allocation) and refreshes the Play/Stop
icons when a voice ends. Running the game (**Play**) stops the preview. A stream that cannot load reports its
`LoadError` in the Output panel and the button stays "Play". Previews play at 0 dB on Master.

- **FileSystem panel:** audio files (`.wav .ogg .mp3 .flac`) and `.mfres` files whose root type is an `AudioStream` get
  **Play / Stop** in the context menu; double-clicking an audio file toggles its preview; the playing file shows the
  `player-stop` badge (teal) in all three views.
- **Inspector `AudioStream` rows:** a Play/Stop icon button before Edit/Load/New/Clear ("Play — preview this sound in
  the editor"): `AudioPlayer*.Stream`, exported `AudioStream` fields and inline `ZzfxStream`s.

## Sound designer

`ZzfxStreamInspector` (`[CustomInspector(typeof(ZzfxStream))]`) is the designer for ZzFX sounds (the engine side is in
[Audio → Synthesis](audio.md)); it shows when a `ZzfxStream` `.mfres` is the inspected target (double-click it, or Edit
on a slot holding one). Inline sounds folded inside another inspector keep the generic rows. The header sits above the
generated parameter sliders (`File` and `LoadMode` rows are hidden):

![Sound designer: the ZzfxStream inspector and FileSystem previews](../images/sound-designer.svg)

- **Play / Stop** toggles the preview; **Auto-play** (on by default; stored inverted as `SoundDesignerManualPlay` in `editor_layout.json`, so
  a file without the key auto-plays) replays the sound after every committed change — a slider release, a field commit, a preset, Randomize, Mutate,
  Paste, undo or redo — through `OnPropertyChanged`.
- **Info and waveform:** the length ("0.94 s · 44.1 kHz mono") or the `LoadError`/length error in the notice style;
  96 min/max columns over the generated samples (normalised to the loudest peak) as `div` bars sized in `dp`, rebuilt
  with the header and cached per parameter set.
- **Presets** (icon buttons: pickup/coin, laser, explosion, hit, jump, blip, power-up; `ZzfxPresets`, a fresh
  `Random` per click), **Randomize**, **Mutate** (±10 % on non-default continuous parameters), **Copy ZzFX** (`ToLine()`
  to the clipboard) and **Paste ZzFX** (`ZzfxParameters.TryParse`; invalid text shows the parse error in a
  `MessageDialog` and changes nothing). Each sets every parameter that differs as **one** undo entry
  (`CompositeAction` of `SetPropertyAction`s); undo restores the sound exactly.
- **Export .wav** opens the file picker in save mode at `<sound folder>/<name>.wav` and writes 16-bit PCM, 44.1 kHz
  mono through `WavWriter`; an I/O error is reported (`Commands.ReportError`) and the partial file deleted. The new file
  is indexed like any dropped-in file (no `.mfmeta` until something needs one, #222).

## Song tab (music editor)

Double-clicking a `.mfsong`, File › New Song… (a file picker in `Assets/Music`) or the FileSystem panel's New Song…
opens a **song tab** (`Music/SongTab`, an `IEditorTab` of **music mode**: [Editor modes](#editor-modes); design:
[Music editor](future/music-editor.md)). A new song has one instrument track with the built-in ZzFX instrument. The tab
owns the `SongDocument` (its own undo history: Cmd+Z, Cmd+S, Save As — a copy gets a new UID — and the close/quit prompts
cover it like scenes) and one `SongPlayer`, stopped when the tab is deactivated or closed. Music mode gives it the whole
window: no Scene tree, Inspector or FileSystem.

![Music mode: the Demo's song, its arrangement and the Lead clip in the piano roll, the transport in the toolbar](../images/editor-song.png)

- **Transport** (the toolbar's music group, `ToolbarPanel.UpdateMusic`, commands `song.*`): to start, play/stop, stop,
  record, loop, tempo field, time signature menu, position (bars.beats.ticks), snap menu (off, 1/4 … 1/32, triplets),
  input quantize, underrun counter, a read-only badge and **Render** (Ctrl+E; on an adaptive song it is **Bake**, Ctrl+B,
  with Bake and Render Timeline in its split menu), then on the right the view toggles:
  Piano Roll (P) and Mixer (X), lit while shown and disabled without a song tab, and the Browser (F). The Song menu repeats it with Add
  Instrument/Audio Track and Mute/Solo Track (M, S: the selected track); View lists Piano Roll and Mixer (the shown one
  marked), Hide Editor and Browser; Edit › Music Settings… opens Editor Settings at the VST3 folders and MIDI inputs.
- **Bottom pane**, Logic style: one editor at a time below the tracks — the piano roll or the mixer — or none, when the
  tracks fill the view. P / X (`song.piano_roll`, `song.mixer`) show one and the open pane's key hides it; so does the ×
  in its header (`song.hide_pane`); double-clicking a MIDI clip opens the piano roll. A splitter above the header resizes
  it (120 dp up to the view less 96 dp of tracks, the header and the splitter; `EditorLayout.SetMusicPaneHeight`). The
  pane and its height are global, in the layout file (`MusicPane` by name, `MusicPaneHeight`, default the piano roll at
  300 dp; saved on change and when the drag ends), and `SongView` applies them to whichever song tab becomes active.
- **Chrome** (`SongPanel`, `Assets/Editor/song.rml`, under the tab strip): track headers (colour bar, name — double-click renames —, instrument, mute, solo, colour, remove; + adds
  an instrument or audio track); the bottom pane's header (**Piano roll | Mixer**, the selected clip's summary, Hide); mixer strips
  (instrument slot "Built-in ZzFX" with its menu, Edit Sound — the ZzFX line in a text field, checked by
  `ZzfxParameters.TryParse`, auditioned on Apply — and audition; the slot's menu also lists scanned VST3 instruments and
  opens the plugin's editor window; **Audio FX** slots, Logic style — one per insert with a bypass button (a click opens
  the built-in effect's window or the VST3 plugin's editor; right-click: bypass, move up/down, replace with another
  effect, remove; an unknown effect or a plugin missing on this computer shows in amber) and an empty slot whose menu
  adds a built-in effect by category or a scanned VST3 effect — all undoable `SongDocument` edits; pan; vertical volume
  fader in dB; peak meter from `TakeTrackPeak`/`TakeMasterPeak` once per frame; mute/solo) and the master strip (with
  its own slots). The strips' slots are a nested `data-for` (`RmlStructType.List`). Faders and the tempo field merge into one undo entry per drag or edit. No metronome
  yet (`SongEngine` has no click).
- **Canvases:** the arrangement (`ArrangementCanvas`) and the piano roll (`PianoRollCanvas`) are `[Tool]` `Node2D`s
  drawing with `DrawRect`/`DrawLine`/`DrawString` in two `Disable3D` `SubViewport`s per tab, sized in framebuffer pixels
  (drawing in dp × scale keeps text sharp). The `SongView` node publishes the active tab's viewports as
  `engine://song-arrange` / `engine://song-roll` (the `ViewportPanel` pattern), routes mouse input over the canvas
  areas (pointer-events none in the RML) to the tab's `SongCanvasController`, keeps the playhead in view while playing
  and runs renders. Drawing allocates nothing in steady state (cached bar and note labels, colour cache, no LINQ).
- **Arrangement:** ruler with bar numbers, the loop region in its top band (drag inside to move, edges to resize, outside
  to draw a new one, which enables looping), click/drag below to seek; one 44 dp lane per track. Clips drag with snap
  (also to another lane of the same kind), resize from either edge (an audio clip's left trim moves its offset), Alt-drag
  copies, Cmd+D duplicates after, Del deletes; double-click an empty instrument lane for a one-bar MIDI clip, an audio
  lane for "Add Audio Clip" (file picker; music mode hides the FileSystem panel, so this is how sounds come in);
  dropping a sound from the FileSystem panel adds an audio clip (on an audio lane, else on a new audio track) of the
  file's length. Clip gestures are previewed and committed on release; MIDI clips
  show their notes, audio clips min/max peaks (`SongWaveforms`, decoded in the background and cached).
- **Piano roll** of the selected MIDI clip: keyboard (click auditions through `PreviewNote`), click adds a note of the
  last length, drag moves (snapped in song time; the moved note auditions), right edge resizes, empty-area drag is a
  rubber band (Shift adds), velocity lane (drag a bar; selected notes together), Del, Cmd+C/V (at the playhead inside the
  clip, else after the copy)/D, arrows nudge by the snap (Shift: an octave), Q quantizes (`SongDocument.QuantizeNotes`,
  one entry). Notes and velocity drag live with a merge key, ended on release: **one undo entry per gesture**.
- **Zoom and scroll:** Cmd/Ctrl+wheel zooms time around the mouse, Shift+wheel (or a horizontal wheel) scrolls time,
  the wheel scrolls lanes / pitches.
- **Render** (transport button, FileSystem › Render on a `.mfsong`): `SongRenderJob` renders a copy of the song with
  `SongRenderer.Render` on a worker thread; the button shows "Cancel 63 %" and cancels on click (the splash has no cancel
  and would block the editor, so progress is shown there instead). The result goes to the Output panel. The FileSystem
  badges a song whose output is older than the song (refresh icon, "Render out of date"). The output defaults to
  `Assets/Music/<Song>.ogg`: the song is rendered to a temporary 32-bit float WAV and encoded by the plugin helper
  (`mfplughost --serve`, `PluginHostClient`; Vorbis VBR at the song's `quality`, default 6; ADR 0146), started on the
  first render and stopped with the editor. Without a helper binary for the platform an `.ogg` output is written as
  `.wav` (with a warning). A `.wav` output's samples are `sampleFormat`: `float` (the default) or `pcm16`.
- **Headless render:** `MainframeEngine.Editor --render-song <path.mfsong>` (`just render-song <path>`; `SongRenderCommand`)
  renders a song into the project above it (the nearest folder with `project.mfproj`) exactly like Render — the output
  and its `.mfmeta` — without a window, SDL or engine, and exits 0, or 1 on an error (CI, batch renders; the Demo's
  `Assets/Music/demo_loop.ogg` is rendered this way).
- **Bake** (File › Bake Adaptive Music, Cmd/Ctrl+B; songs with an `adaptive` block): `SongBakeJob` bakes a copy of the
  song with `SongBaker.Bake` on a worker. It writes stems to `<Song>.stems/` and the `.mfmusic` manifest, and renders
  only stems whose inputs changed. Choosing it again cancels, and the previous bake stays intact. `--bake-song
  <path.mfsong>` (`just bake-song <path>`; `SongBakeCommand`) does the same headless. The FileSystem badges an adaptive
  song whose manifest is older than it ("Bake out of date") and marks `*.stems` folders as generated. See
  [Adaptive music, As built: A3](adaptive-music.md#as-built-a3).
- **Adaptive music** (A4, [design](adaptive-music.md#as-built-a4)): Song › Make Adaptive (or the Adaptive tab's
  button) gives a song sections, parameters, layers and transitions.
  - **Sections lane** under the ruler (a 22 dp lane of the arrangement canvas; the track headers get a "Sections" row so
    they stay level): drag an empty spot to make a section, drag a block to move it or its edges to resize it (whole bars,
    never over a neighbour; one undo step each); a click loops it (the loop region), a double-click renames it, a
    right-click lists Loop, Then (another section or the end), Kind (section, transition segment, stinger), Set as Start,
    Add Marker and Delete. Blocks show their kind and continuation (loop, then → name, end) and the start section's green
    edge; markers are flags (drag to move, Alt-click: exit point; their menu also has Tail Point).
  - **Layer chips** on the track headers and mixer strips: click to put the track in a layer (Main, a layer, New Layer…).
  - **Adaptive tab** of the right panel (A; `AdaptivePanel`, `#song-adaptive`): Now (section and bar.beat while it plays,
    the pending transition's countdown, Play/Stop, Make Timeline Song, the last bake and Bake), Parameters (a slider,
    stepper or label chips to audition each, the seeking value as a ghost, Set as Default, an inline editor), Layers
    (colour, filter, a gain meter, their curves), Transitions (from → to, when, timing and fade as menus; the rule that
    would fire now outlined; priority with the arrows), Stingers (Fire, where it lands, pickup) and the problems
    (`SongAdaptiveValidator`; a click selects the section). Audition values are the tab's, not the song's.
  - **Playing adaptively** (Shift+Space): `SongEngine`'s adaptive mode runs the song's `MusicDirector` on the render
    thread: the playhead follows the music, the current section is outlined in the lane and a scheduled transition shows
    as a dashed arrow with "Combat · bar 9 · 1.2 s". Tracks sum per layer (its filter and curve-driven gain); master
    inserts are bypassed, as in the bake. Space or Seek returns to the timeline.
  - **Curves pane** (A5, [design](adaptive-music.md#as-built-a5); View › Curves, a curve chip or a layer's + Curve):
    the third bottom pane of adaptive songs. It shows a layer's volume (dB) or filter cutoff (log Hz) over a parameter,
    with the other layers' curves on that parameter as ghosts and a line at the parameter's current value. Drag a point
    (Shift: one axis) or double-click to add or remove one, each one undo step; right-click for Linear, Smooth or Remove
    Curve.
  - **Transition popover** (A5): a rule row's gear opens its editor under the row. It edits from (any or several
    sections), to, all-of/any-of conditions, quantize and every, entry, fade-out and fade-in, segment and stinger, each
    one undo step.
  - **Live | Baked** (A5) in the Now row: Baked plays the last bake through the runtime's `AdaptiveMusicInstance` on the
    editor's audio server, which is exactly what a game plays. Audition values, Fire and Stop go to it, and the panel,
    lane and playhead follow it. It is greyed out until the song is baked.
  - **Target** (A6, [design](adaptive-music.md#as-built-a6)) in the Now row: *Editor*, or the player of this song in a
    game that Play started ("Game #1 · Music"; games with editor link protocol 6, matched by the song's UID in their
    bake). While a game is targeted the parameter controls and Fire drive the game's `AdaptiveMusicPlayer` over the
    editor link; the Now row shows its section, bar.beat and countdown ("· in the game"), the meters, ghosts and firing
    rule follow its values, and the Sections lane outlines its section with the playhead at its position. **Copy to
    Defaults** makes the game's values the parameters' defaults (one undo step). While an adaptive song is open the
    editor watches every running game's music, and after a bake every running game reloads the new bake at its next
    pass.
- **Browser** (F, View › Browser, the toolbar's sidebar button; `SongBrowser`, Logic's Browsers): a column on the right
  of the song view, with or without a song open. **Songs** lists every `.mfsong` in the project (the open one marked; a
  click opens it); **Plugins** lists the built-in effects by category, then the scanned VST3 effects and instruments. A
  search field filters both; sections and groups collapse. A double-click adds a plugin to the selected track (a
  built-in opens its window); dragging it (4 dp to start; a ghost follows the mouse) drops it on a track header, a mixer
  strip or the add slot (appended), an insert slot (replaced), the master strip, or an arrangement lane (that track).
  A VST3 instrument goes only to an instrument track. Its splitter resizes it (200 dp up to the view less 400 dp); open
  state, width and collapsed groups are in the layout file (`MusicShowBrowser`, `MusicBrowserWidth`,
  `MusicBrowserCollapsed`; hidden at first, as in Logic). The list is one flat data-model list rebuilt only when the
  project, its files, the open song, the plugin catalog, the search or the collapsed set changed.
- **Mainframe Wavetable** (`builtin: "wavetable"`, ADR 0195, [design](future/wavetable-synth.md)): the built-in
  synth — two band-limited wavetable oscillators with warps and 1–16-voice unison, sub and noise, two filters, four
  envelopes and LFOs, a mod matrix and an FX rack of built-in effects. Pick it in an instrument slot's menu or drop it
  from the Browser's Instruments group; its pencil button (Open Synth…) opens the **synth window** (`SynthWindow`,
  `synth_window.rml`; one floating window, its title bar drags it, Esc closes it). Its header has the preset menu (39
  factory presets, the project's `WavetablePreset` resources, Save Preset…), previous/next arrows, Init, the voice count
  and the synth's share of the render thread; then three tabs. **Osc**: oscillators A and B with their wavetables drawn
  stacked (click: one flat frame; the frame follows the newest voice's modulated position) and each one's table menu
  (factory tables, `Assets/Wavetables/`, Import Wavetable… of any `.wav`, the frame size), sub, noise, the two filters
  with their response curves, voicing, and the editor of the selected envelope (drag the attack, decay/sustain and
  release handles), LFO (Draw turns it into a drawn shape: click adds a point, drag moves it, Alt-drag bends it,
  double-click removes it) or the macros. **Matrix**: every route (source and target menus, an amount slider, bipolar,
  remove, Add Route). **FX**: the synth's own chain of built-in effects on the left (drag a row's grip to reorder; bypass,
  select, remove, Add Effect) and the selected effect's controls on the right, the same `EffectPanel` as the plugin
  window's (the EQ curve, meters, presets, reset; open it in its own window). Master volume and pan sit in the tab bar. Below the tabs, the **modulation strip** (Env 1–4,
  LFO 1–4, velocity, note, random, macros, mod wheel, aftertouch, pitch bend, each with its route count): click one to
  edit it, hover it to mark the knobs it drives, drag its handle onto a knob to modulate that knob (+25 %); a modulated knob shows a tick per route in its
  source's colour and, while notes sound, a dot at its live value; Alt-drag sets the route's amount, right-click lists
  its routes (invert, bipolar, remove). A two-octave keyboard at the bottom plays the track. A MIDI keyboard's pitch
  bend, mod wheel and aftertouch reach the synth live.
- **Built-in effects** ([Built-in music effects](music-effects.md), ADR 0193): fifteen in-process effects (Channel EQ,
  Filter, Compressor, Limiter, Noise Gate, Beat Delay, Reverb, Chorus, Flanger, Phaser, Tremolo, Saturation, Distortion,
  Bitcrusher, Utility) that every track and the master can insert next to VST3 plugins; the inserts menu lists them by
  category in the add slot's menu and the Browser. Adding one, or clicking its slot, shows the **plugin window** (`PluginWindow`): knobs built from the effect's
  parameters, the EQ's draggable curve, a gain-reduction meter, the delay's time at the song's tempo, presets and reset;
  a knob or handle drag is one undo step.
- **VST3 plugins** (ADR 0147): `PluginScanner` runs `mfplughost --scan` once per bundle (30 s timeout) over the OS's
  default VST3 folders plus Editor Settings › VST3 folders, caching results in `~/.mainframe/plugins.json` by path and
  modification time (Editor Settings › Rescan Plugins forces a full scan; the first plugin menu without a cache scans in
  the background). Each song tab's `SongPlayer` owns a `PluginRack` with its own helper (started on the first plugin):
  `PluginInstrument`/`PluginEffect` instances in a file-backed shared memory; the render thread sends every track's
  chain in one `process` round trip per block (master inserts in a second), with a deadline of 4 blocks — a miss plays
  silence and counts an xrun (shown with the underruns) — and plugin delay compensation delays every track to the
  slowest chain. A helper crash marks the plugins unloaded; the next frame restarts the helper and reloads each plugin
  from its last captured state; a plugin that crashed it twice within a minute is disabled for the session and its
  track shows why ("insert disabled: …", "missing plugin: Name (Vendor)" when a class is not installed). States
  (base64 of the component + controller streams) are captured into the song as undoable "Plugin State" edits on save,
  when the user closes a plugin's window and before a render; undo pushes the previous state back to the plugin. Renders
  load their own copies in a separate helper in offline mode (10 s watchdog per block).
- **MIDI keyboards and recording** (ADR 0148): `MidiInputService` (owned by the workspace) runs its own `mfplughost`
  for RtMidi, started on first need (a device enabled in Editor Settings › MIDI inputs, or the dialog listing them).
  Enabled devices (remembered by port name) stay open; the helper polls its port list every second, an unplugged
  device shows offline and is opened again when it returns. Each UI frame the service hands messages to the active song
  tab's `SongMidiInput`: notes play the **record-armed** track (the dot button on an instrument track's header; one at a
  time), else the selected instrument track, through the engine's preview path (its command ring: lock-free for the
  render thread, no allocation per event); the sustain pedal (CC64) holds note-offs while down; other controllers are
  ignored (the instrument API has none). The helper stamps each message with its steady clock; the client maps that to
  `Stopwatch` (offset measured at connect and on each ping), and recording places a note at the transport position
  being *heard* when it was played: the player's position minus the time since, minus the device buffer (a 10 ms
  estimate). **Record** (transport dot, R) starts playback if needed and writes the take into a new clip on the armed
  track (arming the selected one if none is): the recorded range rounded to bars, or the loop region with Loop on, each
  pass adding to the same clip (committed at every wrap so earlier passes play back); the pedal extends recorded
  lengths; **input quantize** (transport, off / 1/16 / 1/8) snaps note starts. A take is one "Record" undo entry
  (merged commits); Stop, R or leaving the tab ends it. Tests: `MidiInputTests.cs` (fake host; plus a real helper with a
  virtual keyboard, `mfplughost --midi-test-source`, on macOS/Linux).
- Tests: `Tests/MainframeEngine.Editor.Tests/Music/SongTabTests.cs` (tab, gestures → one entry each, grid math, keys) and
  `SongWorkspaceTests.cs` (panel, keys before shortcuts, save, close prompt), `MusicModeTests.cs` (the mode: layout,
  toolbar, menus, empty state, output, project switches, start-up, shortcuts); the `editor-music-empty` and
  `editor-music-song` goldens (the latter with the allocation gate over steady music-mode frames), and the synth window's
  `editor-synth-osc` (also with the allocation gate), `editor-synth-matrix` and `editor-synth-fx` (1440 × 900); QA steps 13d–13g in the walkthrough
  (`song` QA step: `new`, `demo`, `select`, `panel`, `play`, `stop`, `save`, `render`; `wait-for render`).

## Editor settings

Project › Editor Settings (`editor_settings.rml`, saved to `~/.mainframe/editor_settings.json`):

- **Accent colour**, applied live: recoloured copies of `theme.rcss` and `dialogs.rcss` go to an overlay content folder
  checked before the editor's own, and the style sheets reload.
- **Autosave** every N minutes (0 = off) for scenes that have a file.
- **External code editor**: a command with `{file}`, `{line}`, `{column}` and `{project}` placeholders (with presets);
  empty means `MAINFRAME_CODE_EDITOR`, else VS Code when found, else the OS default. Used by Output links, build errors
  and C# files.
- **Video** (also Edit › Video Settings… in video mode): ffmpeg (blank finds it), the undo limit, and the Whisper
  model, filler words, silence and idle-gameplay detection for the clip tools. The text fields commit on Enter or blur. See
  [Video editing mode](video-editor.md#settings-editor-settings--video).
- **Reload code automatically** after builds.
- **Check for updates at startup** (default on) — see [Editor updates](editor-updates.md).
- **3D view** resolution: Auto (one pixel per point, the default), Full, 75 % or 50 % of the display's pixels
  (`viewResolution`: absent or null is Auto) — see [Viewport](#viewport).
- **VST3 folders** (extra folders, `;`-separated, besides the OS defaults) and **Rescan Plugins** (the music editor's
  plugin scan; the hint shows the instrument/effect counts and failed bundles).
- **MIDI inputs**: every device the helper reports (and enabled ones it does not, as offline), each with a toggle and
  its connected state; the refresh button lists them again. Applied devices are opened by `MidiInputService`.

## Updates

Released builds check GitHub Releases at start-up (Editor Settings › Updates; Help › Check for Updates… always works). A
newer release shows a green badge in the toolbar and the Project Manager; it opens the update dialog (notes, View
release, **Update & restart**). Runs with `--hidden`, `--smoke`, `--qa-script` and tests have no update service; QA
captures the dialog with `update-preview X.Y.Z`. See [Editor updates](editor-updates.md).

## Files and safety

- Open/Save/Save As go through the RmlUi file picker; scenes are written by `SceneSaver` (temp file + rename) and keep
  their UID across saves. A failed save keeps the old file and the scene dirty and shows the error.
- Every command runs guarded: an exception becomes an Output error and a message box, never a crash.
- An unhandled exception writes recovery copies of unsaved scenes to `~/.mainframe/recovery/`.
- **The editor's own crashes** (G15): `Program.cs` installs `CrashReporter` in `~/.mainframe/crashes` with a rotating
  `~/.mainframe/logs/editor.log` (`EditorCrashReporting`); the report lists the recovery copies. On the next start
  `CrashDialog` (after the update check starts) shows the summary, the recovery copies with **Open** each, Copy Report,
  Open Folder and Report Issue (copies the report and opens the repository's new-issue page with only the version in the
  title). A native crash or a kill leaves the session sentinel: the next start reports it as an unclean exit with the
  tail of `editor.1.log`. Scripted and test runs keep neither.

## Brand

The window icon, macOS bundle icon, Windows `ApplicationIcon` and the splash use the "C3 Circuit" logo
([docs/images/brand](../images/brand/README.md)): `logo-macos-512.png` on macOS (Apple's icon grid; it is the Dock
icon), `logo-48.png` elsewhere. Window icon pixels are reordered for Silk's SDL surface masks (`WindowIcon`).

## Engine changes made for the editor

| Change | Where |
|---|---|
| `SceneTree.EditMode`, `Node.IsTool` | [Scene graph & nodes](scene-graph-and-nodes.md) |
| `SceneViewport.CameraOverride`, `SceneViewport.OverlayLines`, `SceneViewport.Gizmos`/`OverlayGizmos` ([Gizmos](gizmos.md)), `SubViewport.ColorTarget` | [Scene graph & nodes](scene-graph-and-nodes.md), [Materials & meshes](materials-and-meshes.md#offscreen-views-subviewport) |
| `SubViewport.Shadows` (a view of another world may own the shadow maps when the main world has nothing to shadow) | `Scene/SubViewport.cs`, `Servers/RenderServer.cs` |
| `SubViewport.PostProcessing`, `AntiAliasing`, `TaaSharpness` (ADR 0169: the view's own post stack; debug visuals after it) | [Post-processing → Sub-viewports](post-processing.md#sub-viewports) |
| `SceneSaver` save hooks skip unowned (runtime) nodes, so a `[Tool]` node's generated terrain is never written | [Scene serialization](scene-serialization.md#saving) |
| `ContentPaths.ProjectDirectory` | `Core/ContentPaths.cs` |
| List bindings tolerate rows past the end of a list that just shrank | [Game UI](game-ui.md#data-binding) |
| `WindowIcon` byte order for window icons | `Core/WindowIcon.cs` |
| `[EditorIcon]`, `EditorIconFamily`, `Export(Icon)`; `NodeTypeInfo.Icon/IconFamily/Description`, `ExportHints.Icon/Description` | [Scene serialization](scene-serialization.md#source-generator) |
| `UiServer.ClipboardText` (the Output panel's Copy) | `UI/UiServer.cs` |
| `SceneTree.ReleaseCodeOf` also clears the process lists' snapshots (they held freed game nodes and kept an unloaded game assembly alive) | `Scene/SceneTree.cs` |
| Unregistering a UI texture releases RmlUi's texture cache entry, so a name registered again is reloaded (the viewport after switching tabs) | `UI/Rendering/VulkanUiRenderer.Tables.cs` |
| `UiLayer.Region` (a layer confined to a window rectangle) and `UiServer.Reload(document, kind)` (the UI preview) | [Game UI](game-ui.md#uiserver-uilayer-uidocument) |
| `SubViewport.Simulation` (`ViewportSimulation`), `Node.IsSimulated`/`ResolvedSimulation`, `SceneTree.IsSimulating`/`SimulationFault`; the physics servers step only a running simulation's spaces in edit mode (G7.5, Simulate) | [Scene graph & nodes](scene-graph-and-nodes.md#simulation-in-edit-mode), [Physics](physics.md) |
| `SubViewport.RequestPickRegion`/`TryGetPickRegionResult` (object-ID region readback, G7.4 box selection) | [Materials & meshes](materials-and-meshes.md#offscreen-views-subviewport) |
| `ExportAttribute.Handle` (`HandleHint`, recorded in `ExportHints.Handle`), `ExportPropertyInfo.TryGetFloat`/`TrySetFloat` (G7.3 handles) | [Scene serialization](scene-serialization.md#source-generator) |

## Testing and QA

- **Unit tests** ([Tests/MainframeEngine.Editor.Tests](../../Tests/MainframeEngine.Editor.Tests/), `just test`, CI on all
  three OSes): undo/redo (do/undo/redo/merge/limits/dirty), the inspector model for every type and hint, scene
  operations (delete/undo restores subtree + owners + connections, reparent keeps the global transform, duplicate with
  unique names, instances and connections, atomic save + reload), layout and its persistence, the file picker, camera
  and gizmo math, the output log, and the **whole UI headless** (RmlUi with the null renderer): panels load without
  RmlUi warnings, tree clicks and drags, inspector edits for every kind, Add Node, menus, shortcuts, rename, Save As,
  the quit prompt, recovery copies, and **0 B per idle frame with 1 000 nodes** (and with a tooltip shown).
- **Post-processing (ADR 0169)** ([PostProcessEditorTests](../../Tests/MainframeEngine.Editor.Tests/PostProcessEditorTests.cs)):
  the profile opens inline with its six groups closed, a group opens, an edit applies live and undoes; New creates a
  profile and Save as .mfres moves it (and its second user) to a file, undoable; a `.mfres` edited in place is written with
  the scene under its UID; an imported LUT does not open; a slot's name spans the editor column (the buttons wrap below
  it; an empty slot's stay beside it) with the file's path in its tooltip; the Preview Post-Processing toggle switches the view (and 2D
  tabs have none). The walkthrough (`just qa-editor`) ends with a new profile edited inline (`16-post-profile`) and the
  preview off (`17-post-preview-off`); [Tests/QA/demo-post.qa](../../Tests/QA/demo-post.qa) opens the Demo's Particles
  scene, its inline profile (Glow off and on) and the preview.
- **Icon gates** ([IconTests](../../Tests/MainframeEngine.Editor.Tests/IconTests.cs)): the generated atlas matches
  `icons.txt` (every sheet, sizes, vendored SVGs); every icon the editor's RML, RCSS and C# reference (class lists,
  sprite references, `[EditorIcon]`, `Export(Icon)`, `Icon:` arguments, the resolvers) exists — a missing name fails the
  build; every engine node/resource type resolves to its own icon and a family; a headless **lint** walks every panel,
  dialog and menu: each icon element names one atlas icon and **every icon-only control has a `data-tooltip`**.
  Tooltip timing, placement, keyboard focus and dismissal, the create dialog's tree and search, Output features, scene
  tree badges and inspector icons have their own tests ([IconPanelTests](../../Tests/MainframeEngine.Editor.Tests/IconPanelTests.cs)).
- **Render tests** ([EditorRenderTests](../../Tests/MainframeEngine.RenderTests/EditorRenderTests.cs)): the editor's
  `--smoke` run in a hidden window — open the showcase fixture (`Tests/Assets/Scenes/Showcase.mfscene`), select the Column by GPU picking at its projected pixel, change
  its position through the inspector model, undo/redo, save to a temp file, reload and re-save byte-identically — plus
  the editor window golden, frame times on the scene, the allocation gate (0 B over 300 idle frames with 1 000 nodes,
  validation on), the splash golden, the **Project Manager** and **FileSystem panel** goldens
  (`--smoke-golden project-manager|filesystem`, a fixed sample project), and the **video mode** goldens
  (`--smoke-golden video-empty|video-timeline`: the empty state, and a tab over a document built in code, whose steady
  frames also get the allocation gate), and the **viewport tools** golden (`--smoke-golden viewport-tools`: three crates
  and a lamp selected, the gizmo at their median and the lamp's range handle; then a box selection through the region
  readback, a handle drag, Simulate for 60 frames and Stop with the scene byte-identical, and the allocation gate over idle
  frames with the gizmo and handles shown). `SceneTests.ObjectIdPickingAndSubViewportsWork` adds a region pick (a box in
  it, one occluded, one outside).
- **Viewport tools tests**: `MultiGizmoMathTests`/`MultiNodeGizmoTests` (pivots, local translate, rotate and scale about
  the pivot, nested selection, one undo entry, Esc and right-click cancel, 2D), `ResourceActionTests` (Save as .mfres
  swaps every slot and undo restores the scene's bytes, refusal, shallow and deep Make Unique, Open, the inline ×N label,
  disabled states), `HandleTests` (the built-in providers, clamping, snapping, the hint provider, one entry per drag,
  cancel, priority over the gizmo, the label), `BoxSelectionTests` (2D bounds, origins, hidden, locked, modifiers, the
  3D icons, the lock as a persistent group), `SimulateTests` (a copy falls, Stop restores the bytes, edits wait, the live
  inspector, Keep Transforms, pause, a game exception, a tab switch, Alt+F6); engine `ViewportSimulationTests`.
- **Projects, Play and FileSystem tests**: the New Project validation, recent projects, SDK detection, the
  `ProjectSettingsModel` (every setting, input map, autoloads, undo, save), build-diagnostic parsing, `PlayService`
  with fake builder/launcher and a real `EditorLinkServer`, the file tree, file operations and reference fix-ups,
  thumbnails and the trash (the real OS trash only with `MAINFRAME_TEST_SYSTEM_TRASH=1`). **Code reload** is tested
  with game assemblies compiled by Roslyn in the test (`CodeReloadTests`: a type added, changed and removed; state kept;
  the old context collected). `ProjectWorkflowTests` drive the headless editor through the panels (create, open,
  rename with fix-ups, drag onto the scene tree, Play with a fake launcher, the Saves page and Open User Data Folder with a
  recording opener). A slow integration test (`Category=Slow`) runs the real `dotnet new mfgame` and build.
- **Scripted QA** (`just qa-editor`, [Tests/QA/editor-walkthrough.qa](../../Tests/QA/editor-walkthrough.qa)): the real
  editor driven through the UI input path (`--qa-script`: clicks by point or `#element-id`, in layout points that the
  script turns into mouse points with `IEditorHost.PointerScale`, so `--scale 2` hits the same spots on 1× and 2× displays; drags, gizmo drags, keys,
  text, commands, dialog answers, `open-loading <scene>` (through the loading window), `window-close`, `inspector-header <action>`, `inspector-section <key>`, `inspector-set <property> <value>`, `fs-select`, `delete-file`, `view-resolution auto|full|threeQuarters|half`, and for the viewport tools `select-add`, `pivot median|active|individual`, `box-select x0 y0 x1 y1 [shift|cmd] [hold]`/`mouse-up`, `lock`, `handle-drag <index> dx dy`, `res-menu <property> [item]`, `simulate start|pause|stop|keep`) with captures in `artifacts/qa-editor`. **`just qa-projects`**
  ([project-workflow.qa](../../Tests/QA/project-workflow.qa)) creates a game from the Project Manager, adds nodes and
  saves, plays it (game frame and logs), pauses and stops, edits its C# and builds & reloads, with `timing` lines for
  each step (`wait-for project|playing|stopped|idle`, `new-project`, `add-node`, `replace-in-file`, `play-args`). The
  walkthrough also captures the update dialog (`update-preview X.Y.Z`, no network) and the Editor Settings dialog.
  Profiler steps (G10): `profile tab|output|record|stop|pause|editor|slowest`, `profile save <file>` (into `--qa-out`)
  and `wait-for profiled N [seconds]`; the walkthrough profiles the editor itself (it builds no game), captures
  `27-profiler` and saves `27-profiler-trace.json`.
- **Video QA** ([video.qa](../../Tests/QA/video.qa), `just qa-editor Tests/QA/video.qa`): on the Demo, the fixture
  imported (`video import`), a 9:16 timeline (`video timeline Vertical <name>`), the Source viewer (`video source`),
  overwrite, Detect Silence, Detect Idle Gameplay and a tiny.en transcription on the clip (`video set whisper-model
  tiny.en`), captions, two add edits and a ripple delete (`video seek`, `video select V1 <s>`), a cross dissolve, a title,
  fit (`video fit`), unlink, playback and an export (`video export vertical-30`), each captured (`video-01-empty` …
  `video-16-exported`); `video reset`
  removes the Demo's `Assets/Video` and `Exports` at both ends. `wait N` counts frames, so the long steps wait on
  conditions: `wait-for video-jobs [seconds]` (no probe, import, export or clip tool left) and `wait-for video-position <s>
  [seconds]`. Needs a display and ffmpeg; not run in CI. See [Video editing mode](video-editor.md#testing).
- **Profiler tab** ([ProfilerPanelTests](../../Tests/MainframeEngine.Editor.Tests/ProfilerPanelTests.cs)): the bottom
  dock switches between Output and Profiler; frames from a fake link fill the graph, table and counters and a click
  selects one; Pause freezes the view and Clear empties it; a saved trace reopens with its frames; the editor profiles
  itself; Record without a game does nothing; counter values are formatted by unit.
- **Record QA** ([record.qa](../../Tests/QA/record.qa), `just qa-editor Tests/QA/record.qa`): F10 from idle and mid-session, and Stop (F8) while
  recording, with captures of the REC readout, the saving state and the saved dialogs. Needs a display and ffmpeg; not run in CI.
- **README screenshots** (`just readme-screenshots`, [readme-screenshots.qa](../../Tests/QA/readme-screenshots.qa)):
  the Project Manager (`recent-project` seeds the list), the showcase scene (`open-project`, `camera`, `collapse`), the
  create dialog (`favorite`, `search`, `pick`), the sound designer and a song tab, video mode (`mode video`; the recipe
  first runs [build/readme-video-clip.sh](../../build/readme-video-clip.sh): an offline `--record` of the Demo's Physics
  2D scene with its audio replaced by a narration from `say` or `espeak-ng`; the QA script imports it into the Demo,
  places it on a 9:16 timeline, runs Detect Silence and Remove Fillers (base.en) on it, then saves, closes and removes
  the Demo's `Assets/Video` again),
  the Profiler tab on the running MyGame (`editor-profiler`) and a new game after a code reload while it plays, captured at 2x
  (`--scale 2`, 3200×1920 px) and downscaled to 1600×960 into `docs/images/editor*.png` with ImageMagick. The scene is
  [Examples/Demo](../../Examples/Demo) — a `GameHost` game project (engine by project reference, `../..`) whose
  game code the editor loads, so every node type resolves. Projects are opened from the
  neutral `/tmp/MainframeProjects` (the recipe links the Demo there), so no user path is on screen; editor log
  lines show project files relative to the project (`Saved Assets/Scenes/basic_3d.mfscene`).

## Performance

Apple M5, MoltenVK, hidden 1280×720-point window at content scale 2 (2560×1440 px), the showcase fixture scene open (sky, five
lights with Shadows v2 cascades and atlas, Spine, physics crates, a glTF model), Debug build with validation: **8.3 ms
average, 9.0 ms p95** per frame (the 120 Hz display rate). Idle frames allocate nothing.

**The Forest** (Release, hidden 1800 × 1100-point window at scale 2 without vsync, the view ≈ 2400 × 1630 px at Full;
the trail camera, `camera 64 18 180 14 -170 -8` in a QA script; 300-frame runs; GPU timestamps per pass):

| 3D view | Post preview on | Post preview off |
|---|---|---|
| Full (before: every pixel) | 29–30 fps (31.6 ms GPU) | 21 fps (44 ms GPU) |
| 75 % | 42 fps | — |
| Auto / 50 % (one pixel per point) | 61–69 fps (14.3 ms GPU) | 52 fps (18 ms GPU) |

At Full the post-processed frame was: the view's shadows 3.9 ms, depth prepass 5.8, GTAO 3.2, contact shadows 1.4, the
scene pass 10.2, volumetric fog 2.9, TAA 1.6, glow 0.5, tonemap + RCAS 0.8, grade 0.3, the editor UI 0.9. Every pass
but the shadows scales with the view's pixels — 3.4 times the game's at 1920 × 1080 with TAAU 0.75, and per pixel no
more expensive than the game's frame — and nothing ran twice: one view renders (hidden tabs do not), no target is
re-created per frame, the prepass is the view's own. Without the preview the view has no depth prepass, so in dense
foliage the scene pass shades every hidden leaf (39 ms alone at Full): the preview *on* is the faster view there. From
above (fewer leaves, more sky) the preview costs about 6 ms at Full (9.3 → 15.3 ms GPU).

## Known issues

- Hidden tabs keep their post state (TAA history, pooled targets) while hidden: memory, not time.
- Without Preview Post-Processing a 3D view has no depth prepass: in dense foliage it is slower than with it.

- A code reload drops the undo history of the scenes it re-creates (selection, view and dirty state are kept), and
  re-creates them synchronously: in the Forest it stalls like opening the scene did before the
  [loading window](#loading-window).
- In the Forest the idle editor runs at ~7 fps in a Debug build: it draws every collision shape every frame
  (`DebugCollisionShapes`, ~120 ms).
- Simulate runs game code inside the editor's process: exceptions are caught and stop it, but an infinite loop, a stack
  overflow or a native crash takes the editor down (recovery copies of dirty scenes are written first). Shared external
  resources a script changes stay changed (listed on Stop; there is no reload in place). The copy shares the tree's groups
  with the edited scene, so `GetNodesInGroup` sees both.
- 3D box selection selects what is visible (Blender with X-ray off); there is no select-through option yet.
- Signal connections are real delegates in the editor: a `[Tool]` node emitting in edit mode calls its targets.
- The accent colour recolours the shared style sheets; a few inline document styles keep the default blue.
- A scene file rewritten by a reference fix-up loses hand-written formatting (other files are untouched).
- Lines are one framebuffer pixel wide; gizmo handles are drawn as several parallel lines.
- The Output panel has four levels (the engine's `Log` has no trace level). Icons are fixed-colour glyphs tinted per
  family; there are no per-icon multi-colour glyphs like Godot's.

## Related docs

[Future: editor](future/editor.md) · [Video editing mode](video-editor.md) · [Project & game host](project-and-gamehost.md) · [Game UI](game-ui.md) ·
[Scene graph & nodes](scene-graph-and-nodes.md) ·
[Scene serialization](scene-serialization.md) · [Materials & meshes](materials-and-meshes.md) · [Release](release.md) ·
[Editor updates](editor-updates.md) · [Profiler](profiler.md) · [Testing](testing.md)
