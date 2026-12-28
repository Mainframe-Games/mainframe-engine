# Studio's window

**Status:** ✅ since 2.0 ([proposal](../proposals/studio-package.md), [ADR 0428](../../memory/decisions/0428-studio-opens-over-the-game.md))

## Purpose

The window in which a [song](studio.md) is made: tracks, piano roll, mixer, wavetable synth, effects and [adaptive music](adaptive-music.md). It runs in the Debug build of the game that the song is for, on the game's audio
device. Exports have none of it. Without a window, [`mfe music`](studio-cli.md) reads and edits the same files.

## Opening it

| How | What happens |
|---|---|
| `mfe music open Theme` | Builds the game and starts it with this song and nothing else: no scene, and no setup of the game. Without a song, the project's songs are listed. Closing Studio ends it |
| `--music Assets/Music/Theme.mfsong` | The same, for a game that is built already. `--music-view` says what to show |
| The **Studio** button in the [developer overlay](../tools/dev-overlay.md) (F12) or in [edit mode](../tools/edit-mode.md) (F9) | Studio opens over the game, which stands still until it closes. Its sounds are paused |

Without a song, the window offers a new one and the project's songs, newest first.

One song is open at a time. It stays open, with what is not saved, while Studio is closed. Opening another song or ending the game asks about unsaved changes.

`mfe music open` takes `--track`, `--bar` and `--pane` (`roll`, `mixer`, `curves`, `none`) for what is shown first. With `--debug-port 0`, [`mfe debug`](../tools/debug-link.md#music) can play it, change its parameters, take pictures of the window and end it.
`mfe music snapshot Theme --out theme.png` makes a picture without opening a window.

## Adding Studio to a game

| Game | How |
|---|---|
| A new one | `dotnet new mfgame -n MyGame --studio` |
| One that exists | `.mainframe/mfe add studio` (`--project`, `--desktop`). A second time it changes nothing |

Both write the same. A game made against a package gets a reference to the package `MainframeEngine.Studio` in its `*.Desktop.csproj`, at the engine's version. One made against a checkout of the engine gets
`<MainframeStudio>true</MainframeStudio>` in its `Directory.Build.props`.

Only Debug builds of the game's executable then carry Studio, like the rest of the developer tools ([ADR 0429](../../memory/decisions/0429-studio-package.md)). Release builds, publishes and exports have neither its assemblies nor its
helper `mfplughost`, and need no change for it. Songs (`.mfsong`) are never copied to a build or shipped, whatever the export preset says: games play the file that Studio renders, or the `.mfmusic` and stems that it bakes.
Studio and `mfe music` read songs from the project's `Assets/`.

## Sounds

Studio also makes the two kinds of sound that the engine computes while it plays: [impacts](impacts.md) and [granular sounds](granular.md). **File › New Impact Sound** or **New Granular Sound** makes a `.mfres`; the browser lists those of the project,
and `mfe music open Assets/Audio/Pan.mfres` starts with one. A sound takes the place of the song, which stays open behind it. Esc goes back.

| Impact | |
|---|---|
| Top | Its tones: pitch to the right, loudness upwards, the tail as long as it rings. A **material** has its own; **Edit Them** makes them the sound's, to be dragged, added and removed (double-click) |
| **From a Recording…** | Finds the tones of an object in the recording of one hit ([how to record it](impacts.md#from-a-recording)). Set the size of the object first |
| The pad | Click to hit it: an object of another size to the right or left, harder upwards. The line is the sound's own size. Space hits it again |

| Granular | |
|---|---|
| Top | The recording that grains are cut from. Drag the edges of the part to use. The buttons above choose the layer and its recordings |
| Below, right | What the game can set (**Parameters**), and the **curves** by which that moves the layer's volume, density, length, pitch or cutoff. Drag a point; double-click adds or removes one |
| **Try It** | Knobs for the parameters, as the game would set them. They are not saved. Space starts and stops it, and a change is heard at once |

Every edit can be undone, and Ctrl+S writes the file. A game that runs takes it over by [hot reload](../assets/hot-reload.md). Changes that others write to the file are loaded, as with songs. Sounds play on the `Master` bus, without the effects of the game's buses.

## VST3 plugins

The browser and the menus of instruments and effects also have the [VST3 plugins](studio-plugins.md) of the computer, when there are some. **Song › VST3 Plugins…** looks for them again.

## Changes from outside

A person can listen while an agent writes: Studio watches the file of the open song, and loads what [`mfe music edit`](studio-cli.md#edits), a text editor or git writes to it.

- **Without changes of your own**, the song becomes that of the file at once, also while it plays. The bar says what changed. Zoom, scroll and selection stay, and Undo goes back.
- **With changes that are not saved**, a bar over the tracks asks: **Compare** lists the differences, **Load the File** takes it (Undo brings yours back), **Keep Mine** stays with yours, and saving then writes over the file.
- **Saving** never writes over a change that you have not seen: it asks first.
- A file that cannot be read, such as one that is half written, leaves the song as it is.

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
| `DawWindow.File`, `SongDocument.File`, `SongChanges` | Changes from outside: when they are looked at, what is taken or kept, and the differences in words |
| `SongViewRequest` | `--music-view`: `pane=mixer&track=Bass&bar=5&fit` |
| `SoundPanel`, `SoundDocument`, `SoundKnobs`, the canvases in `SoundCanvases.cs` | A sound in place of the song ([ADR 0436](../../memory/decisions/0436-sounds-in-studio.md)). Its document edits a copy of the resource, never the one that the game plays |
| `DawWindow.Plugins` | The computer's [VST3 plugins](studio-plugins.md): scans, their menu, their own windows |
| `DawSettings` | Where the panels are and which MIDI keyboards are listened to: `MainframeEngine/studio.json` in the folder for user data |

- **Every edit is a step of the `SongDocument`**, as with `mfe music edit`. A drag is one step.
- **Only one developer tool is open at a time.** Opening Studio closes edit mode, and the other way round.
- **A frame allocates nothing** while nothing changes.
- **Files are read and written on the disk**, in the folder the game was built from and not in the build's copy of it.

## Tests

`Tests/MainframeEngine.Tests/Studio/Daw/` drives the window without a GPU. `StudioRenderTests` compares it with the goldens `studio-*`.
