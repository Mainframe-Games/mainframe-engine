# Studio's window

**Status:** ✅ in `2.0` ([proposal](../proposals/studio-package.md), [ADR 0428](../../memory/decisions/0428-studio-opens-over-the-game.md))

## Purpose

The window in which a [song](studio.md) is made: tracks, piano roll, mixer, wavetable synth, effects and [adaptive music](adaptive-music.md). It runs in the Debug build of the game that the song is for, on the game's audio
device. Exports have none of it. Without a window, [`mfe music`](studio-cli.md) reads and edits the same files.

## Opening it

| How | What happens |
|---|---|
| `--music Assets/Music/Theme.mfsong` | The game starts with this song and nothing else: no scene, and no setup of the game. Closing Studio ends it |
| The **Studio** button in the [developer overlay](../tools/dev-overlay.md) (F12) or in [edit mode](../tools/edit-mode.md) (F9) | Studio opens over the game, which stands still until it closes. Its sounds are paused |

A game has Studio when its projects set `<MainframeStudio>true</MainframeStudio>` in `Directory.Build.props`, for games built against a checkout of the engine. Only Debug builds then carry it, like the rest of the developer
tools. Without a song, the window offers a new one and the project's songs, newest first.

One song is open at a time. It stays open, with what is not saved, while Studio is closed. Opening another song or ending the game asks about unsaved changes.

## Keys

Rest the mouse on a control to read what it does. Ctrl is Cmd on a Mac.

| Key | Does |
|---|---|
| Space, Home, L | play or stop, to the start, loop |
| Shift+Space, Alt+Shift+Space, T | play adaptively, from the section under the playhead, fire the stinger |
| R | record the MIDI keyboard into the armed track |
| P, X | piano roll, mixer; again to hide it |
| F, A | the browser, the adaptive music |
| M, S | mute, solo the selected track |
| Ctrl+Z, Ctrl+Shift+Z or Ctrl+Y | undo, redo |
| Ctrl+C, Ctrl+V, Ctrl+D, Delete | copy and paste notes, duplicate, delete |
| Q, arrow keys | quantize the notes, move the selected ones (Shift: by an octave) |
| Ctrl+N, Ctrl+O, Ctrl+S, Ctrl+Shift+S | new song, open, save, save as |
| Ctrl+E, Ctrl+B | render to a file, bake the adaptive music |
| Esc | let go of the notes, close the synth or the effect, then close Studio |

## The mouse

| Where | What it does |
|---|---|
| Ruler | Click to move the playhead. Drag in the band at the top to set the loop |
| Tracks | Double-click for a clip, drag to move it (Alt: a copy), drag an edge to trim it |
| Piano roll | Click for a note, drag to move notes, drag the right edge for their length, drag over nothing to select. The lane below has the velocities. The keys at the left play |
| Anywhere | The wheel scrolls, with Shift in time. With Ctrl it zooms in time |

Notes and clips go to the grid of **Snap**. The bar shows a count of gaps when the song could not be computed in time.

## How it is built

`MainframeEngine.Studio.Daw/`, on the [shell of the developer tools](../tools/tool-shell.md). All of it is internal.

| Type | What it is |
|---|---|
| `StudioTool` | What the engine finds by name (`StudioLink`). Opens and closes the window, holds the game (`SceneTree.Hold`), asks before the game ends |
| `DawWindow` | The shell: the open song, the commands behind menus and keys, saving |
| `DawBar`, `SongPanel` | The bar, and what is under it. `song.rml` has the panels |
| `SongTab` | An open song: its `SongDocument`, its `SongPlayer`, what is selected, zoom and scroll |
| `SongView`, `SongCanvasController` | Draw the pictures of the tracks and the piano roll, and turn the mouse into edits |
| `SynthWindow`, `PluginWindow`, `EffectPanel` | The synth and the effects, in windows of their own over the song |
| `AdaptivePanel`, `SongCurves`, `SongSections` | The sections, layers, parameters, transitions and stingers |
| `DawSettings` | Where the panels are and which MIDI keyboards are listened to: `MainframeEngine/studio.json` in the folder for user data |

- **Every edit is a step of the `SongDocument`**, as with `mfe music edit`. A drag is one step.
- **Only one developer tool is open at a time.** Opening Studio closes edit mode, and the other way round.
- **A frame allocates nothing** while nothing changes.
- **Files are read and written on the disk**, in the folder the game was built from and not in the build's copy of it.

## Tests

`Tests/MainframeEngine.Tests/Studio/Daw/` drives the window without a GPU. `StudioRenderTests` compares it with the goldens `studio-*`.
