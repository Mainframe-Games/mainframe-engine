# Studio

`MainframeEngine.Studio` is the engine's music workstation as a library: songs, the engine that plays them, a wavetable
synth, effects, rendering and baking. It has no window; the view that opens songs in a game is the next part of the
[plan](../proposals/studio-package.md). A game never loads it: games play what it renders or bakes
([adaptive music](adaptive-music.md)). Decision: ADR 0425.

It was Music mode of the frozen `mainframe-editor` and moved here as it was (from commit `ff679a88`). Not in it: ZzFX
instruments, which are gone (ADR 0304).

| Page | What it covers |
|---|---|
| This page | songs, playback, rendering, baking, MIDI and the helper program |
| [The command line](studio-cli.md) | `mfe music`: songs described, edited, checked, rendered and baked, for agents and CI |
| [The synth](studio-synth.md) | the wavetable synth: patch, oscillators, filters, modulation, presets |
| [The effects](studio-effects.md) | the fifteen built-in effects and how to add one |
| [VST3 plugins](studio-plugins.md) | the computer's instruments and effects: finding, playing and baking them |

| Type | Where | What it is |
|---|---|---|
| `Song`, `SongFormat`, `SongDocument` | `Src/` | the model, its file, and every edit with undo |
| `SongEngine`, `SongSnapshot`, `SongPlayer`, `SongRenderer` | `Src/Engine/` | sequencer and mixer, what it plays, live playback, offline render |
| `WavetableSynth`, `SynthPatch`, `SynthPresets` | `Src/Synth/` | the instrument |
| `BuiltinEffects`, `BuiltinEffect` | `Src/Effects/` | the effects |
| `SongAdaptive`, `SongBaker`, `SongAdaptiveValidator` | `Src/Adaptive/` | sections, layers and curves, and their bake |
| `SongEdits`, `SongDescription`, `SongCheck` | `Src/Authoring/` | edits as data, the song in words, and what is wrong with it |
| `SongMidiInput`, `MidiInputService` | `Src/Midi/` | playing and recording from a keyboard |
| `PluginHostClient` | `Src/PluginHost/` | the helper program `mfplughost` |
| `PluginRack`, `PluginScanner` | `Src/Plugins/` | the VST3 plugins of a song, and of the computer |

## The song file

A `.mfsong` is one JSON file with a format number and migrations, like the engine's other formats:

```json
{
  "format": 1,
  "uid": "sng_0123456789ab",
  "tempo": 120, "timeSignature": [4, 4], "ppq": 960,
  "loop": { "enabled": true, "start": 0, "end": 61440 },
  "render": { "output": "Assets/Music/Theme.ogg", "sampleRate": 48000, "quality": 6, "tailSeconds": 2, "seamlessLoop": true },
  "master": { "volumeDb": 0, "inserts": [] },
  "tracks": [
    {
      "id": "t1", "name": "Lead", "kind": "instrument", "color": "#f59e0b",
      "volumeDb": -3, "pan": 0, "mute": false, "solo": false,
      "instrument": { "builtin": "wavetable", "patch": { "version": 1, "params": { "f1.cutoff": 1800 } } },
      "inserts": [ { "builtin": "chorus", "params": { "mix": 0.3 } } ],
      "clips": [ { "start": 0, "length": 15360, "notes": [ { "pitch": 60, "start": 0, "length": 240, "velocity": 110 } ] } ]
    },
    { "id": "t2", "name": "Rain", "kind": "audio", "clips": [ { "start": 0, "length": 30720, "file": "aud_0123456789ab", "offset": 0, "gainDb": -6 } ] }
  ]
}
```

- **Time is in ticks**, 960 to a quarter note. A song has one tempo and one signature.
- **Audio clips name their file by UID**, so a moved file is still found.
- **What this version does not know is kept.** Unknown fields, effects and instruments are written back unchanged. A
  [VST3 plugin](studio-plugins.md) that is not on this computer stays in the file with its state, is silent or skipped, and the track says so.
  So does a ZzFX instrument: give its track a wavetable sound (`setTrack` with a `preset`).
- **A song of a newer format opens read-only.**
- **Edits go through `SongDocument`**, each one an entry in its `UndoRedo`. Edits with the same merge key, such as a drag,
  become one entry.

## Playing

A render thread runs `SongEngine` in blocks of 256 frames, and `SongPlayer` pushes them into an `AudioStreamGenerator` on
the `AudioServer`'s Master bus.

- **The engine reads snapshots.** `SongSnapshotBuilder` turns the song into an immutable `SongSnapshot`, swapped in at a
  block's start. Instruments and effects live as long as their track and insert, so an edit never cuts a tail.
- **Notes are sample-accurate**, also across the loop's end. Stop and seek release every voice.
- **A track is** its instrument or its clips, then the inserts, volume and pan (equal power), mute and solo; then come the
  master's inserts and volume. Tracks are delayed so that they line up with the one of the longest latency.
- **Nothing is allocated** on the render thread once a snapshot is in (`SongEngineTests`).
- **Adaptive songs** play their sections, layers and stingers live through the engine's own `MusicDirector`, so the timing
  is the game's.

## Rendering and baking

`SongRenderer` runs the same engine offline, faster than real time. Two renders of a song are the same, sample for sample.

- It renders to the end of the last clip plus `tailSeconds`, or the loop.
- `seamlessLoop` renders the loop twice and keeps the second pass, so the tails of its end sound at its start.
- The output is Ogg Vorbis through the helper, or a `.wav` where there is none. The file's `.mfmeta` gets the loop.
- A render that fails leaves the previous file as it was.

`SongBaker` bakes an adaptive song: one stem for each layer of each section and the `.mfmusic` that names them. Only what
changed is rendered again. A stem whose plugin is missing fails the bake, instead of replacing a good stem with silence. See
[adaptive music](adaptive-music.md#bake-job).

## The helper program

`mfplughost` runs [VST3 plugins](studio-plugins.md), encodes Ogg Vorbis and reads MIDI ports, in a process of its own that `PluginHostClient` starts at the first
request and talks to over a Unix domain socket. A crash or a missed deadline stops it, and the next request starts another,
at most three times a minute. `MAINFRAME_PLUGIN_HOST` names one to use. It is built from
`Native/PluginHost` ([natives](../export/natives.md)) and copied beside the program that references Studio. Without it, renders and
bakes write `.wav`, and there are no plugins and no MIDI input.

MIDI events carry the time the helper got them. `SongMidiInput` maps it to the position that was heard then, so that a
recording lands where it was played. The sustain pedal is recorded as longer notes.

## Tests

`Tests/MainframeEngine.Tests/Studio/`, with `FakePluginHost` in the helper's place.
