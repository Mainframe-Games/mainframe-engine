# VST3 plugins in Studio

**Status:** ✅ since 2.0; plugin windows only on macOS so far ([ADR 0438](../../memory/decisions/0438-vst3-plugins-in-studio.md))

A song of [Studio](studio.md) can use the VST3 instruments and effects that are installed on the computer, beside the built-in ones. They play, render and bake. A game never runs them: it plays the files that
Studio makes. So a plugin is needed where a song is worked on, and nowhere else.

## Using them

| To | Do |
|---|---|
| Find them | Studio looks through the computer when it is opened for the first time. **Song › VST3 Plugins…** looks again, takes a folder besides the usual ones, and names those that could not be loaded |
| Play one | Click a track's instrument, or drag one from the browser (F) to a track |
| Put an effect in | Click the empty slot of a mixer strip, or drag one to a track, a strip, a slot or the master |
| Turn its knobs | Click the slot, or **Open** in the instrument's menu: the plugin's own window. What was changed is in the song when that window is closed, and when the song is saved, rendered or baked. It can be undone |
| Do it without a window | [`mfe music plugins`](studio-cli.md) lists them; the [edits](studio-cli.md#edits) take `plugin` with a name or an ID |

The browser and the menus show VST3 only when there are some. A plugin that is not on this computer is marked. Its track says so, an instrument is silent, an effect lets the sound through, and the song keeps both with their
settings. A bake fails rather than replacing a good stem with one that lacks its plugin.

Usual folders: `/Library/Audio/Plug-Ins/VST3` and `~/Library/Audio/Plug-Ins/VST3` on macOS; `%CommonProgramFiles%\VST3` and `%LocalAppData%\Programs\Common\VST3` on Windows; `~/.vst3`, `/usr/lib/vst3` and
`/usr/local/lib/vst3` on Linux.

## Limits

- **Plugin windows open on macOS only.** On Windows and Linux a plugin plays with the settings it has in the song.
- **Notes only.** Pitch bend, the modulation wheel and other controllers do not reach plugins, and their parameters cannot be automated.
- **Plugins are told 4/4**, whatever the song's time signature is. The tempo is the song's.
- **Stereo in and out**, without side chains.
- **A plugin's latency is read** when it is loaded and when its state is set, not when it changes in between.
- **The master's effects are not in a bake**, as with built-in ones ([adaptive music](adaptive-music.md#the-bake)).
- `mfe music edit` cannot set a plugin's knobs: its settings are the plugin's own data.

## How it works

Plugins run in the helper program [`mfplughost`](studio.md#the-helper-program), never in the game: one that crashes takes the helper along, and not the song.

| Type | Where | What it does |
|---|---|---|
| `PluginScanner`, `PluginCatalog` | `MainframeEngine.Studio/Src/Plugins/` | Finds `.vst3` bundles and asks a process of its own about each (`mfplughost --scan`, 30 s at most). The result is in `~/.mainframe/plugins.json` with the added folders; `MAINFRAME_PLUGIN_CACHE` names another file |
| `PluginRack`, `PluginInstance` | `Src/Plugins/` | The plugins of one player or render: loads them, keeps their states, gets them back after a crash |
| `PluginSharedMemory` | `Src/Plugins/` | The file mapped by both processes, with a slot for each plugin: stereo in and out, and the notes of the block |
| `EffectStage` | `Src/Engine/SongSnapshot.cs` | A track's chain in runs of built-in and VST3 effects |
| `DawWindow.Plugins` | `MainframeEngine.Studio.Daw/Src/` | The window's side: scans, the menu, plugin windows |
| `plugins.cpp`, `shm.cpp`, `mainthread_mac.mm` | `Native/PluginHost/src/` | The helper's side, over the hosting part of the VST 3 SDK 3.8.1 (MIT) |

- **One round trip for each block and depth.** The render thread writes the input of all chains into the shared memory and sends one message. A built-in effect between two plugins makes it two.
- **A block that comes too late is silence**, and counts as a gap in the bar. The limit is four blocks' time (21 ms at 48 kHz), and 10 s in a render, which then fails.
- **After a crash** the plugins are loaded again with the states that the song has. One that crashes twice within a minute stays off until the song is opened again.
- **The song has the truth** about a plugin's state. Undo sets it in the plugin. States are only compared and stored, never read.
- **Some plugins put a random ID into their state** each time they are asked. A state that differs is therefore asked for again, and bytes that differ between the plugin's own answers are no change. If that is most of the
  state, as in a compressed one, it counts as changed.
- **Opening its window can change a plugin's state** before anybody turns a knob. Studio reads the state again once the window is there, and only what differs from that is a change.
- **A plugin's window opens beside the song.** The helper answers at once, builds the window on its main thread and says when it is there, or why not. If it crashes meanwhile, that plugin is blamed.
- **Renders and bakes** have a helper of their own in the plugins' offline mode, while the song goes on playing. Stems with plugins are rendered one after the other.
- **Latency** is evened out between tracks, like that of built-in effects.

## Tests

| Test | What it covers |
|---|---|
| `PluginRackTests` | The rack against a helper in the test's process: latency, late blocks, crashes, states, no allocation |
| `PluginIntegrationTests` | The real helper with the plugins of `Native/PluginHost/tests/plugins`: scan, play, state through a saved song, and `mfe music` from the scan to the bake. Skipped until `Native/build.sh` has built those |
| `mfplughost_tests` | The helper alone ([natives](../export/natives.md)) |
