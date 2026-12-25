# Proposal: Studio, the DAW as an optional engine package (`MainframeEngine.Studio`)

**Status:** accepted (2026-12-21). The owner asked for it on a voice call and made every decision in
[Decisions for the owner](#decisions-for-the-owner).
Built so far: M1 ([Studio](../audio/studio.md), ADR 0425) and M2 ([command line](../audio/studio-cli.md), ADR 0426).
**Milestone:** [Studio](https://github.com/Mainframe-Games/mainframe-engine/milestone/9) (2.0), issues #384–#390;
[Studio VST3](https://github.com/Mainframe-Games/mainframe-engine/milestone/10) (in 2.0 after all: [VST3 plugins](../audio/studio-plugins.md)), issue #391.
**Related:** [In-game editor](in-game-editor.md), [Agent-first tooling](agent-tooling.md),
[ECS migration](ecs-migration.md), [Upgrade path](upgrade-path.md), [Editor phase-out](editor-phase-out.md) (ADR 0291),
[Adaptive music](../audio/adaptive-music.md) (ADR 0196), the editor repo's `music-editor.md`, `music-effects.md`,
`wavetable-synth.md` and ADRs 0145–0148, 0192, 0193, 0195.

## Summary and recommendation

Move the music editor (the DAW that is today Music mode in `mainframe-editor`) into a separate, opt-in NuGet package,
`MainframeEngine.Studio`, that a game project references when it wants it. An agent told "let me work on this song"
runs one command and the song opens in the DAW on its own, ready to edit: the game's Debug build starts with no scene,
only the DAW, playing on the game's own audio server. No separate app, no editor install. Editing over a running game
is not the main flow (owner, 2026-12-21).

- **Moved, not rewritten.** The ~22.5k lines in `MainframeEngine.Editor/Src/Music` (song model, `SongEngine`,
  wavetable synth, built-in effects, MIDI, render, adaptive baker, the song tab UI), its RML
  (`song.rml`, `synth_window.rml`, `plugin_window.rml`), its ~6.9k lines of tests and its render goldens move with
  history. What changes is the thin layer that ties it to the editor shell (about 30 call sites on `EditorWorkspace`),
  which becomes a small host interface.
- **Built-ins first (owner, 2026-12-21).** 2.0 ships the in-house wavetable synth and built-in effects, with full
  piano roll and arrangement editing. VST3 hosting was to come in a later release (it came
  with M8, still in 2.0).
- **Two assemblies in one package.** `MainframeEngine.Studio` (headless core: model, engine, synth, effects, render,
  bake, the plugin-host client) and `MainframeEngine.Studio.Daw` (the view). The core is what `mfe music` uses, so
  agents can describe, render, bake and check songs with no window or GPU.
- **Debug-only, like the in-game editor.** Games play baked stems, never songs (ADR 0196), so nothing in the package
  ships in an export. `MainframeGame.props` references it only in Debug when the project opts in.
- **It replaces "Mainframe Music"**, the separate app planned in Phase 2 of the editor phase-out. That phase becomes
  "move Music into the package"; Video keeps its own plan.

## Problem

Music for the games is written in Music mode of `mainframe-editor`, a separate app whose Game mode is frozen (ADR 0291)
and which is being phased out. The phase-out planned a third repo and app, Mainframe Music, just to keep the DAW. The
owner works through agents now and wants to say "let me work on this song" and have the song open for editing straight
from the game project, with no separate app or install, and only in projects that want it.

## What the DAW is today (audit)

Read from `mainframe-editor` at `ff679a88` (engine v1.2.1).

| Part | Where | Lines | Depends on |
|---|---|---|---|
| Song model, `.mfsong` format (versioned JSON, migrations, source-generated JSON) | `Song.cs`, `SongFormat.cs`, `SongDocument*.cs` | ~1.3k | `UndoRedo` (editor), `FileExtensions.Song` (engine) |
| Sequencer and mixer, block-based, sample-accurate, 0 B steady state | `Engine/SongEngine*.cs`, `SongSnapshot.cs`, `Instruments.cs` | ~2.1k | engine `AudioMath`, `MusicDirector` |
| Live playback | `Engine/SongPlayer.cs` | 348 | engine `AudioServer` + `AudioStreamGenerator` (Master bus) |
| Offline render to WAV/OGG | `Engine/SongRenderer.cs`, `SongRender*` | ~380 | plugin helper for Vorbis encoding |
| Wavetable synth | `Synth/` | ~3.5k | engine `Svf` |
| Built-in effects (EQ, compressor, delay/reverb, modulation, filters) | `Effects/` | ~2.2k | none |
| VST3 rack, shared memory, scanner | `Plugins/`, `PluginHost/` | ~2.2k | `mfplughost` helper process (ADRs 0146, 0147) |
| MIDI keyboards (RtMidi in the helper) | `Midi/` | 530 | `EditorSettings.MidiInputs` |
| Adaptive: sections, layers, curves, validator, baker to `.mfmusic` + stems | `Adaptive/` | ~4.7k | engine `Audio/Music` (shared `MusicDirector`, manifest types) |
| Game targeting (drive a running game's player) | `Adaptive/GameMusicTarget.cs` | 96 | editor `PlayService` + editor link protocol 6 (`MusicLink`) |
| UI: song tab, arrangement and piano roll canvases, panel, browser, synth and plugin windows | `SongTab`, `SongView`, `SongPanel`, `SongCanvas*`, `SongBrowser`, `*Canvas.cs`, 3 RML files | ~5k + 680 RML | `EditorWorkspace`, `EditorCanvas : Node2D` in `SubViewport`s, `EditorDocument : UiDocument`, popups, tooltips, splitters, layout, theme |
| Native helper `mfplughost` (VST3 hosting subset, RtMidi, Ogg/Vorbis encode) | `Native/PluginHost` | ~2.9k C++ | committed binaries per RID, 1.5–3 MB each |
| Tests | `Tests/MainframeEngine.Editor.Tests/Music` + render goldens (`editor-music-*`, `editor-synth-*`) | ~6.9k | a `FakePluginHost` for CI |

Ties to the engine that already exist: `FileExtensions.Song`/`.Music`, `AssetUid`'s song prefix, the shared
adaptive types and `MusicDirector` in `MainframeEngine/Src/Audio/Music/`, `Dsp/Svf`, `AudioServer` and
`AudioStreamGenerator`, and `EditorLink/MusicLink.cs`.

How tied to the editor shell it is: the Music code uses `EditorWorkspace` members (Commands, Popup, Layout, Session,
Host, FileSystem, Settings, Message, FilePicker, Play, Modifiers, SaveLayout, SynthWindow, PluginWindow) in about 30
places, plus `UndoRedo` (244 lines), `EditorCanvas` (74), `EditorDocument` (172), `TimelineHost` (195), and direct
`File.*` calls (~45). That is the whole porting surface; the audio, synth, effects, plugin and adaptive code do not
touch the shell.

## Goals

- "Let me work on this song": one command (or one debug-link call) opens a song in the DAW inside the game, from an
  agent or a person.
- Opt-in per project: a game without music tooling carries no package, no assembly, no helper binary.
- In 2.0, every Music mode feature except VST3: arrangement, piano roll editing (draw, select, move, resize, velocity,
  quantize, copy and paste, undo), mixer, wavetable synth, built-in effects, MIDI keyboards and recording, render,
  adaptive sections/layers/curves, bake.
- Adaptive songs are auditioned in the DAW itself: its `SongEngine` already plays sections, layers, transitions and
  stingers live from the parameter sliders, with the timing the game will have. A game picks up a new bake the next
  time it runs.
- Agents can do most music work without a window: describe a song as text, edit its JSON, render, bake, check.
- Compiled out of release and exports: no assembly, no helper, no `.mfsong` in a pack.

## Non-goals

- Rewriting the DAW, or adding features during the move (same rule as the phase-out: features come after).
- VST3 instruments and effects in 2.0 (as decided on 2026-12-21; changed on 2026-12-25, see M8 below). A VST3 instrument or insert in an
  older song is kept in the file untouched, bypassed on playback and render, and named in a notice.
- Running instruments, sequencers or VST3 in shipped games. ADR 0196 stands: games play baked stems.
- A standalone Music app or installer. The package is the product.
- The Video editor. It keeps its own plan from the phase-out.
- Audio Units, CLAP, tempo changes between sections (unchanged from the music and adaptive docs).

## Design

### Packages and assemblies

| Assembly | Contents | References | Used by |
|---|---|---|---|
| `MainframeEngine.Studio` | Song model and format, `SongEngine`, synth, effects, renderer, baker, validator, `PluginHostClient` (MIDI and Ogg encoding), MIDI service | `MainframeEngine` | the DAW, `mfe music`, tests |
| `MainframeEngine.Studio.Daw` | Song view, canvases, panels, browser, synth and plugin windows, RML/RCSS under `Assets/UI/music/`, the in-game host | `MainframeEngine.Studio`, `MainframeEngine.DevTools` | games in Debug |
| `mfplughost` | the helper binary built without VST3: MIDI input and Ogg Vorbis encoding, per RID under `runtimes/<rid>/native` | — | the core, lazily |

Both ship in one NuGet package, `MainframeEngine.Studio`, versioned with the engine (same release workflow,
`build/pack-nuget.sh` gains a third package). The core is trim- and AOT-clean like the engine; the DAW is Debug-only
and needs not be.

Opting in:

```xml
<!-- MyGame.Desktop.csproj (or `mfe add studio`, or `dotnet new mfgame --studio`) -->
<PackageReference Include="MainframeEngine.Studio" />
```

`build/MainframeGame.props` turns that into a Debug-only reference the same way it treats the in-game editor: in
Release the reference is removed, `MAINFRAME_STUDIO` is undefined, and the generated `GameHost` registration line
(`StudioTools.Install(host)`) is compiled out. `mf-export` publishes Release, so exports never carry it.
`MainframeEngine.Studio` stays referenceable in Release by tools (`mfe`, a CI bake step) that are not games.

NuGet drops Unix file modes; `PluginHostClient` already restores the execute bit on the helper before starting it, so
that keeps working from a package cache.

### The host seam (what replaces `EditorWorkspace`)

> Built without the interface: `DawWindow` is the one host, and `IMusicTarget` waits for the live game ([ADR 0428](../../memory/decisions/0428-studio-opens-over-the-game.md)).

The DAW code asks its host for services through one interface instead of the editor workspace:

```csharp
public interface IMusicHost
{
    AudioServer? Audio { get; }               // the game's server (null: no device)
    string ProjectRoot { get; }               // for File I/O and the song browser
    ToolShell Shell { get; }                  // popups, tooltips, messages, file picker, modifiers, layout store
    MusicSettings Settings { get; }           // MIDI inputs, plugin paths, layout; per user, outside the project
    IMusicTarget? FindTarget(string? path);   // a live AdaptiveMusicPlayer to drive, or null
    void ReloadResource(string path);         // after a bake: the game reloads the .mfmusic and its stems
}
```

- `ToolShell` and the shared pieces it has (popup menu, tooltip, splitter, message dialog, file
  picker, the editor theme RCSS) live in `MainframeEngine.DevTools`, the Debug-only assembly the agent-tooling doc
  proposes for the in-game editor and debug server. The in-game editor needs the same popups and theme, so
  they are copied in from `mainframe-editor` once and shared by both tools.
- `EditorCanvas` and `EditorDocument` become `ToolCanvas` and `ToolDocument` in DevTools, unchanged in behaviour.
- `EditorSettings.MidiInputs` and the layout move into `MusicSettings`, saved per user next to the engine's
  `UserSettings` (not in `project.mfproj`, since MIDI devices are per machine).
- Direct `File.*` calls stay (the DAW authors files on disk; it never runs from a pack), each marked `// disk-io:` so
  `ContentIoAuditTests` passes. Reads of baked stems and clips go through `ContentFiles` as now.
- The editor's FileSystem reference fix-ups (move/rename keeps references) are not ported; files are moved by agents
  or in Finder, and `mfe music check` reports a broken clip or stem path.

### Opening a song

The DAW opens on its own: a song is edited with no game scene running (owner, 2026-12-21). It is a full-window view in
the game's Debug build, not a panel inside the in-game editor.

| How | What happens |
|---|---|
| `mfe music open Assets/Music/Combat.mfsong` | Builds the game in Debug and runs it with `--music Assets/Music/Combat.mfsong` and no `--scene`: an empty tree, the DAW full-screen. Fastest start, for writing music |
| `mfe debug music.open Assets/Music/Combat.mfsong` | A game already running with `--debug-port` opens the DAW over itself |
| A Music button on the F12 overlay and in the edit-mode toolbar | Opens the song browser (the project's songs), last song selected |
| Esc | Closes the view; the song stays loaded and unsaved edits are kept until quit |

While the DAW is open:

- The window shows only the DAW. No scene is loaded, so nothing else runs, draws or plays.
- `SongPlayer` plays on the game's `AudioServer` (Master bus), as Music mode does on the editor's today.
- Opened through the debug link over a game that is already running (a fallback for agents, not the main flow), the
  DAW takes all input and the game pauses until it closes; there is no setting for it.

### Adaptive music and the live game (later)

In 2.0 the DAW auditions adaptive songs with its own engine (the parameter sliders, Fire buttons and Next row, as in
Music mode) and bakes them; the game plays the new bake on its next run. Driving a running game's player from the DAW
is a later step. Today the editor does it over the editor link (`GameMusicTarget` over `PlayService`, protocol 6);
when it is wanted, in-process it would collapse to this:

- `IMusicTarget` has one implementation for now, `InProcessMusicTarget`, wrapping an `AdaptiveMusicPlayer` node found
  by path or by `FindTarget(null)` (the first playing one). The Adaptive panel's parameter sliders, Fire buttons and
  Next row call the player directly; the Sections lane reads its state each frame with no messages.
- After a bake, `ReloadResource` reloads the `.mfmusic` and restarts streams at the same section and beat, the
  in-process version of the link's reload command.
- `MusicLink` stays for the frozen editor until it is deleted, then the agent-tooling debug link carries `music.*`
  methods instead (below). No new binary protocol.
- After ECS phase 4 ("audio emitters"), the player is a component; `FindTarget` queries entities with
  `AdaptiveMusicPlayer` instead of walking nodes. The panel code does not change because it talks to `IMusicTarget`.

### Agent workflow

The song is JSON an agent can read and edit, so most work needs no window. The DAW is where a person listens and
says what to change.

**`mfe music` (headless, `--json` on every command, the `mfe anim` pattern):**

| Command | Does |
|---|---|
| `mfe music list` | The project's songs and baked `.mfmusic`, with tempo, length, tracks and whether the bake is stale |
| `mfe music describe <song>` | The song as text: tempo, signature, tracks (instrument, inserts, volume), clips per bar, notes as pitch/start/length per clip, sections, layers, parameters, transitions |
| `mfe music render <song> [--out x.wav] [--from bar --to bar]` | Offline render; a VST3 instrument or insert left in an older song is bypassed and named in the output |
| `mfe music bake <song>` | The adaptive bake (incremental, as the Bake command does) |
| `mfe music check <song>` | The adaptive validator, clipping, silent tracks, loop-seam clicks, broken clip and stem paths; peak and integrated loudness per section |
| `mfe music snapshot <song> --out x.png` | The arrangement and piano roll drawn to a PNG with a hidden window (the `mfe anim render` approach), so an agent can show its edit |
| `mfe music edit <song> <ops.json>` | Applies structured edits (add track, add clip, set notes, move section) through `SongDocument`, so they are validated and come out formatted like a save |

**Live, through the debug link (agent-tooling A3):** `music.open`, `music.state` (open song, position, playing,
dirty), `music.play` / `music.stop` / `music.seek`, `music.reload`, `music.setParameter`, `music.fireStinger`,
`music.goToSection`.

**External edits while the DAW is open.** The DAW watches the open song (`DebouncedFileWatcher`). A clean document
reloads and keeps the view (scroll, zoom, selection by track and clip id) and the edit becomes one undo entry, "Edited
outside". A dirty document shows a banner with Reload (drop mine), Keep mine and Compare. This is what makes "agent
writes, person listens, says change bar 9" a loop.

**A `compose` skill**, beside `animate`: describe, edit, render, check, snapshot, then ask the person to listen in the
DAW. Agents cannot hear, so the skill leans on `check`'s numbers and the snapshot and always ends with a human listen.

### Exports and content

- `.mfsong` files are authoring sources: `mf-export` leaves them out of `Assets.mfpak` and loose builds (a pack-list
  rule beside the other editor-only files), and so are VST3 state blobs inside them. Baked `.mfmusic` and stems ship
  as now.
- A Release game that references the package still builds, and gets nothing from it. (No warning about it: games build with
  warnings as errors, and every Release build would have it.)
- `just template-smoke` asserts no `MainframeEngine.Studio*.dll` and no `mfplughost` in a Release publish of a template
  game created with `--studio`.

### 2.0: ECS, versioned formats, hot reload

- **ECS.** The audio engine, synth, effects and plugin rack are plain classes over arrays and keep working; the ECS doc
  leaves SoundFlow and `AudioServer` as they are. The UI is the exposure: the arrangement, piano roll, curves, EQ and
  synth canvases are `Node2D`s in `SubViewport`s, and the node tree is deleted in ECS phase 7. During the move,
  `ToolCanvas` draws into a `CanvasDrawList` it owns, and its node is only the host; at phase 7 the host becomes the
  2D overlay the in-game editor uses then. Canvas drawing code is untouched.
- **Versioned formats.** `.mfsong` already has a format number and migrations; `mfe upgrade` (upgrade-path doc)
  includes songs and `.mfmusic` manifests in its sweep and its sameness check (a render before and after is
  sample-identical).
- **Hot reload.** The DAW is not reloaded with game code; it is package code. Song files reload as above.

### Cost

- Not referenced: nothing.
- Referenced, closed (Debug): the assemblies load, the registration adds one key check per frame; the helper is not
  started until a MIDI device or an Ogg encode is needed. Allocation gate unaffected.
- Open: not under the 0 B gate (it is a tool), but `SongEngine` keeps its own 0 B steady-state test, and playback
  runs on its own render thread, so the game's frame time is only the UI's.

## Scenarios

- Given a template game created with `--studio` and a song in `Assets/Music`, when an agent runs
  `mfe music open Assets/Music/Theme.mfsong`, then the game opens with the DAW showing that song and Space plays it.
  Test: `MusicOpenTests.OpensSongWithoutScene` (hidden window).
- Given a song open in the DAW with no unsaved edits, when an agent rewrites a clip's notes in the JSON, then the
  view reloads, the edit plays and one Undo restores the old notes. Test: `ExternalEditTests.CleanDocumentReloads`.
- Given unsaved edits in the DAW, when the file changes on disk, then nothing is lost and the banner offers Reload,
  Keep mine and Compare. Test: `ExternalEditTests.DirtyDocumentAsks`.
- Given an adaptive song open in the DAW, when the user moves `intensity`, then the layers follow within one beat with
  the transition timing the game has. Test: the moved adaptive audition tests.
- Later, given a running scene with that song's player, when the user bakes, then the player reloads the new stems at the same section. Test:
  `InProcessTargetTests.BakeReloadsInPlace`.
- Given a song saved by the editor's Music mode, when `mfe music render` renders it, then the WAV matches the
  editor's render. Test: the moved song render goldens.
- Given a Release publish of a game that references the package, then the output has no Studio assemblies, no
  `mfplughost`, and no `.mfsong`. Test: `just template-smoke --studio`, also under `template-smoke-aot`.
- Given a game without the package, when it builds and runs, then nothing about it changes. Test: the existing
  template smoke and allocation gate.
- Given `mfe music describe --json`, then every track, clip, note and section in the song is in the output and
  `mfe music edit` of that output's notes round-trips to the same file. Test: `MusicCliTests.DescribeEditRoundTrip`.

## Task list

- [x] **M0: decide.** The owner's decisions below; the phase-out doc's Phase 2 now points here (2026-12-21).
- [x] **M1: move the core.** (The files were copied from the editor repo at `ff679a88`, since a squash
  merge keeps no history.) `MainframeEngine.Studio` project in this repo with the model, engine, synth, effects,
  render, bake, validator, the plugin-host client (MIDI, Ogg encoding) and the MIDI service moved with history
  (`git filter-repo` of the editor's `Src/Music` minus the UI files and `Plugins/`); `mfplughost` sources into
  `Native/PluginHost`, built without VST3, its binaries and lock into the
  natives workflow; the non-UI tests with `FakePluginHost`. The editor references the package instead of its own copy
  until it is archived.
- [x] **M2: `mfe music`.** `list`, `describe`, `render`, `bake`, `check`, `edit`, all `--json`.
- [x] **M3: DevTools shell.** Popups, tooltips, splitters, file picker, message dialog, theme and icons, `ToolCanvas` and `ToolDocument` in
  `MainframeEngine.DevTools`, shared with edit mode ([the shell](../tools/tool-shell.md), ADR 0427). `UndoRedo` stays in Studio's core.
- [x] **M4: the DAW view.** `MainframeEngine.Studio.Daw`: arrangement, piano roll, mixer, browser, synth and effects in one
  window ([Studio's window](../audio/daw.md), ADR 0428); `--music`, the overlay and edit-mode buttons; UI tests moved, goldens `studio-*`.
  There is no `IMusicHost`, and no bus and dimming: the game's voices are paused.
- [x] **M5: open and external edits.** `mfe music open`, external-edit reload and banner, `snapshot`
  ([Changes from outside](../audio/daw.md#changes-from-outside)).
- [x] **M6: packaging.** The NuGet package, Debug-only props, `dotnet new mfgame --studio`, `mfe add studio`, export
  exclusions, template smoke checks ([Adding Studio to a game](../audio/daw.md#adding-studio-to-a-game), ADR 0429). Left: remove Music mode from `mainframe-editor` (its VST3 code kept on a branch for M8).
- [x] **M7: agents.** Debug-link `music.*` methods ([Music](../tools/debug-link.md#music)), the `compose` skill, `mfe music new`.
- [x] **M8: VST3.** Done in 2.0 at the owner's request of 2026-12-25 ([VST3 plugins](../audio/studio-plugins.md), ADR 0438): `PluginRack`, scanner, plugin window, the VST3 build of `mfplughost` and
  `PluginIntegrationTests`; the pinned VST3 SDK is 3.8.1 (MIT).
- [ ] **Later, with ECS phases 4 and 7:** entity targets; canvases onto the post-node 2D overlay.

## Testing

- Unit: the moved music tests (model, engine, synth, effects, MIDI, adaptive, bake, piano roll and arrangement editing);
  new ones for `IMusicHost`, external edits, the in-process target, the bypassed-VST3 notice and the CLI.
- Render: the moved `music-*` and `synth-*` goldens, recorded for `moltenvk` and `lavapipe`.
- Integration: the helper's MIDI and encode paths on the Mac, as today; `PluginIntegrationTests` return with M8.
- Template smoke: Debug has the package's files, Release has none.
- Human: QA script on the Mac, run by the owner.

## Human checklist

- [ ] On the Mac, `mfe music open` a song in MOTH, play it, edit notes in the piano roll, build a sound on the wavetable synth, play the MIDI keyboard,
  and say whether it feels the same as Music mode.
- [ ] Open an adaptive song, move its parameters, fire a stinger and bake, then run the game and hear the new bake.
- [ ] Have an agent change a melody while the DAW is open, and check the reload flow is clear.

## Decisions for the owner

- [x] Package name: `MainframeEngine.Studio` (owner, 2026-12-21).
- [x] One package with core + view assemblies (owner, 2026-12-21).
- [x] VST3 after 2.0; 2.0 ships the wavetable synth, built-in effects, MIDI keyboard input and full piano roll
  editing (owner, 2026-12-21).
- [x] No keyboard shortcut to open the DAW for now; it opens from `mfe music open`, the debug link and the overlay and
  edit-mode buttons (owner, 2026-12-21).
- [x] The DAW opens on its own to edit a song, not over a running game, so there is no pause setting (owner,
  2026-12-21).
- [x] Drop the Mainframe Music app from the phase-out plan in favour of this package, so it is never built (owner,
  2026-12-21).

## Open questions

- Should a bake run in CI (stems from songs) so stems need not be committed, given VST3 tracks need plugins only on
  the composer's machine? Recommend no: stems stay committed.
- Is a song library shared between games wanted (a songs folder outside one project), or do songs always live in a
  game's `Assets/`?
- Does anyone still need the sound designer (ZzFX) piece, or is `mfe sfx` enough? Out of scope here unless asked.
