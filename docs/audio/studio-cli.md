# Songs from the command line

`mfe music` reads, edits, checks, renders and bakes the songs of [Studio](studio.md) without a window, for agents and for
CI. Every command takes `--json` and `--project <dir>` like the rest of `mfe`; warnings go to the error output. Decision:
ADR 0426.

| Command | Does |
|---|---|
| `mfe music list` | the project's songs, and whether the bake of an adaptive one is `none`, `stale` or `current` |
| `mfe music new <name>` | an empty song, `Assets/Music/<name>.mfsong`; a path puts it elsewhere |
| `mfe music describe <song> [--no-notes]` | the [song in words or JSON](#describe) |
| `mfe music edit <song> <edits.json\|-> [--check]` | makes a list of [edits](#edits) and saves |
| `mfe music check <song>` | finds [what an ear would](#check); exit code 1 on errors |
| `mfe music render <song>` | the song's sound file, as its render settings say |
| `mfe music render <song> --out part.wav [--from 5] [--to 8] [--section Combat]` | bars 5 up to and including 8, or a section, to a file of your own |
| `mfe music bake <song>` | the stems and `.mfmusic` of an [adaptive song](adaptive-music.md#the-bake); only what changed is rendered |
| `mfe music open [<song>]` | the [window](daw.md) with the song; it loads what `edit` saves meanwhile. Also takes the `.mfres` of an [impact or granular sound](daw.md#sounds), as `snapshot` does |
| `mfe music snapshot <song> --out song.png [--track Bass] [--bar 5] [--pane mixer]` | a picture of the window: the tracks, and under them a track's notes, the mixer or the curves |
| `mfe music presets`, `mfe music effects [<id>]` | the synth's presets; the effects, or the parameters of one (`wavetable`: the synth's) |
| `mfe music plugins [--rescan] [--add-folder <dir>] [--remove-folder <dir>]` | this computer's [VST3 plugins](studio-plugins.md), and those that could not be loaded |

`<song>` is a path in the project or a song's name. In this repository: `just mfe music list --project Examples/Demo`.

The `compose` skill (`.claude/skills/compose/SKILL.md`, also in new games) has the round for agents, with examples. It is describe, edit, check, and then somebody listens, in the window or to a render: `check` knows how loud a song is and whether
it clicks, not whether it is good.

## Describe

As text, the notes stand bar by bar as `pitch@beat+beats`, and bars that repeat are written once:

```text
t2 Kick: Mainframe Wavetable, -4 dB
  clip 0, bars 1-11: 41 notes
    bars 1-2, each: E2@1+0.219 E2@3+0.219
```

As JSON (`--json`) the description uses the names that the edits use. A note is `["E2", start, length, velocity]` in ticks from
its clip's start, and a clip's `notes` can be given to `setNotes` as they are.

## Edits

A JSON list of objects with an `op`, made in order through `SongDocument` like edits in the view:

```json
[
  { "op": "setSong", "tempo": 140 },
  { "op": "addTrack", "name": "Bass", "preset": "Bass/Reese", "volumeDb": -6 },
  { "op": "addClip", "track": "Bass", "start": "1:1", "length": "2 bars",
    "notes": [["A2", "1:1", "1/8"], ["C3", "1:2.5", "1/8.", 90]] },
  { "op": "copyClip", "track": "Bass", "clip": 0, "start": "3:1", "times": 3 }
]
```

- **All or nothing.** When an edit cannot be made, the message names it and the song's file stays as it was. A property that
  an edit does not know is an error. `--check` makes the edits and saves nothing.
- **Things are named** by id or by name (tracks, sections, markers, layers, parameters), or by their index at that point
  (clips, inserts, curves, transitions). The result lists what the edits made. `"master"` is the track of the master's inserts.
- **A plugin** is named by its ID in `mfe music plugins`, its name, or its name and maker as in `"Vital (Vital Audio)"`.
- **A position** is ticks (960 to a quarter note) or `"bar:beat"` from `"1:1"`, also `"3:2.5"` and `"3:2:480"`. In a
  note it counts from the clip's start.
- **A length** is ticks, `"2 bars"`, `"1.5 beats"`, or a note value: `"1/8"`, dotted `"1/8."`, triplet `"1/8t"`.

| Op | Properties |
|---|---|
| `setSong` | `tempo`, `timeSignature` `[4, 4]`, `volumeDb`, `loop` {`enabled`, `start`, `end`}, `render` {`output`, `sampleRate`, `quality`, `tailSeconds`, `seamlessLoop`, `sampleFormat`} |
| `addTrack`, `setTrack`, `removeTrack` | `track`; `kind` (`instrument`, `audio`; new tracks), `name`, `volumeDb`, `pan`, `mute`, `solo`, `color`, `layer`, `index`; the synth: `preset`, or a whole `patch`, and `params` {name: value}; or a VST3 instrument: `plugin` |
| `addInsert`, `setInsert`, `removeInsert` | `track`; `effect` or, for VST3, `plugin` (new ones), or `insert`; `params` (built-in effects), `bypass`, `index` |
| `addClip` | `track`, `start`, `length`; `notes`, or on an audio track `file`, `offset`, `gainDb` |
| `setClip`, `copyClip`, `removeClip` | `track`, `clip`; `start`, `length`, `toTrack`, `file`, `offset`, `gainDb`; a copy: `start`, `times`, `toTrack` |
| `setNotes`, `addNotes` | `track`, `clip`, `notes` |
| `removeNotes`, `moveNotes`, `quantizeNotes` | `track`, `clip`, and which notes: `from`, `to`, `pitch` (all without them); move: `by`, `semitones`, `velocity`; quantize: `step` |
| `setAdaptive`, `removeAdaptive` | `start`, `tailSeconds`, `output` |
| `addSection`, `setSection`, `removeSection` | `section`; `name`, `kind` (`section`, `transition`, `stinger`), `start`, `end`, `loop`, `then`, `quantize`, `pickupBeats`, `color` |
| `addMarker`, `setMarker`, `removeMarker` | `marker`; `name`, `at`, `exit`, `tail` |
| `addLayer`, `setLayer`, `removeLayer` | `layer`; `name`, `filter`, `color` |
| `addParameter`, `setParameter`, `removeParameter` | `parameter`; `name`, `kind`, `min`, `max`, `default`, `seekSpeed`, `labels` |
| `addCurve`, `setCurve`, `removeCurve` | `curve`; `layer`, `parameter`, `target` (`volume`, `cutoff`), `shape`, `points` `[[x, dB or Hz], …]` |
| `addTransition`, `setTransition`, `removeTransition` | `transition`; `from`, `to`, `when` {`all`, `any`}, `quantize`, `every`, `entry`, `fadeOutBeats`, `fadeInBeats`, `segment`, `stinger`, `index` |

## Check

| Code | What it found |
|---|---|
| `adaptive` | the validator's findings: overlapping sections, rules that never fire, notes across a section's end |
| `missing-sound`, `missing-stem` | a clip's sound, or a baked stem, that is not in the project (errors) |
| `stale-bake` | the song changed since it was baked |
| `not-played`, `sound` | an instrument or insert that is not here, such as a VST3 plugin this computer does not have, or a wavetable that cannot be read |
| `silent-track` | a track without clips, or whose clips never get above −60 dB |
| `clipping` | samples over full scale, in the song or in a section |
| `loop-click` | the sound jumps where the loop, or a looping section, starts again |

It also gives the length, the highest sample in dB and the integrated loudness in LUFS (ITU-R BS.1770, `LoudnessMeter`) of
the song and of each section.

## Code

`MainframeEngine.Studio/Src/Authoring/` has the parts, so that the view and the debug link can use them too: `SongEdits`,
`SongDescription`, `SongCheck`, `SongTime` and `LoudnessMeter`. `SongBaker.StateOf` says whether a bake is current by
planning it and comparing the hashes. `Tools/MainframeEngine.Cli/MusicCommands.cs` is the command line. Tests:
`MusicCliTests`, `SongAuthoringTests`.

`.ogg` files need the [helper program](studio.md#the-helper-program), which a build of `mfe` in this repository has beside
it. In a game made against the package it comes with [Studio](daw.md#adding-studio-to-a-game), and without that `mfe` writes `.wav`.
