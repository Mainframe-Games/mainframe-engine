---
name: compose
description: Use when asked to write, change or fix a song or the music of a Mainframe Engine game (.mfsong, adaptive music, loops, stingers), or to "work on this song" with someone who listens in Studio. Edits the song with mfe, checks it, looks at it, and ends with a person listening.
---

# Write a song with `mfe music`

You change a song with a **list of edits** (JSON), `mfe music check` measures it, `mfe music snapshot` draws it, and a person listens. **You cannot hear it**: numbers and pictures find mistakes, not whether the music
is good. Never report a song as good, only what you made, what was measured, and that somebody has to listen.
Design: `docs/audio/studio-cli.md` (every edit), `docs/audio/daw.md` (the window), `docs/audio/adaptive-music.md` in the engine repository.

## Running mfe

- **In the engine repository:** `just mfe music …`, with `--project <game folder>`.
- **In a game project:** `.mainframe/mfe music …` from the game's folder (`.mainframe\mfe` on Windows). A build writes it. The window and `.ogg` files need Studio in the game: `.mainframe/mfe add studio`, then build.

`<song>` is a name (`Theme`) or a path. `--json` prints one JSON document. Exit codes: 0 ok, 1 the check found errors, 2 a bad edit or input (it is named, and nothing was written).

## Workflow

1. **Read first.** `mfe music list`, then `describe <song>`: tempo, tracks, notes bar by bar, sections and rules. For a new song: `mfe music new <name>`. Ask what the music is for (place, mood, calm or fight, loop or
   sting) when you were not told; take tempo and key from the project's other songs when they should fit together.
2. **Let the person listen along** when they are there: start `mfe music open <song>` in the background. It loads what `edit` saves within a moment, also while it plays.
3. **Write the edits in your scratch space**, not in the project, and make them: `mfe music edit <song> <edits.json>`. All of them are made, or none.
4. **Check:** `mfe music check <song>`. Fix errors. `clipping`: lower tracks or `volumeDb` of the song. `loop-click`: a note or tail is cut at the loop's end. `silent-track`: too quiet, or no notes.
5. **Look:** `mfe music snapshot <song> --track <name> --out <scratch>/song.png` and open the picture: gaps, notes out of range, clips that do not line up with the sections. It needs a GPU; without one, `describe` has the same notes.
6. **Hand over:** what you changed by track and bar, peak and loudness, and the command to listen: `mfe music open <song>`. Ask for bars and tracks in return ("bar 9, the bass is muddy").
7. When the person is content, make what the game plays: `mfe music bake <song>` (adaptive) or `render <song>`. Commit those with the `.mfsong`; the song itself does not ship.

**When the person changes the song too**, `describe` it again before each edit. If the window says that it has unsaved changes, ask them to save first: they choose between their version and yours, and one is lost.

## Edits

```json
[
  { "op": "setSong", "tempo": 100, "render": { "tailSeconds": 3 } },
  { "op": "addTrack", "name": "Pad", "preset": "Pad/Warm Pad", "volumeDb": -14 },
  { "op": "addTrack", "name": "Bass", "preset": "Bass/Sub Bass", "volumeDb": -9 },
  { "op": "addTrack", "name": "Pluck", "preset": "Pluck/Marimba", "volumeDb": -12, "pan": 0.2 },
  { "op": "addInsert", "track": "Pluck", "effect": "delay" },
  { "op": "addClip", "track": "Pad", "start": "1:1", "length": "2 bars",
    "notes": [["D3", "1:1", "1 bar", 70], ["F3", "1:1", "1 bar", 70], ["A3", "1:1", "1 bar", 70],
              ["A#2", "2:1", "1 bar", 70], ["D3", "2:1", "1 bar", 70], ["F3", "2:1", "1 bar", 70]] },
  { "op": "addClip", "track": "Bass", "start": "1:1", "length": "2 bars", "notes": [["D2", "1:1", "1/2"], ["A#1", "2:1", "1/2"]] },
  { "op": "addClip", "track": "Pluck", "start": "1:1", "length": "2 bars",
    "notes": [["A4", "1:1", "1/4"], ["F4", "1:2.5", "1/8"], ["D4", "1:3", "1/4"], ["F4", "2:1", "1/2"]] },
  { "op": "copyClip", "track": "Bass", "clip": 0, "start": "3:1", "times": 3 }
]
```

- A note is `[pitch, start, length, velocity]`. Its start counts **from its clip's start**; the clip's from the song's. Positions are `bar:beat` from `1:1` (`2:2.5` is the "and" of beat 2), lengths `1/8`, `1/8.`, `1/8t`,
  `1.5 beats`, `2 bars`. C4 is the middle C.
- Tracks and sections go by name, clips by their index in the track as `describe` prints it.
- To change notes: `setNotes` replaces a clip's, `addNotes`, `removeNotes`, `moveNotes` (`semitones`, `by`, `velocity`) and `quantizeNotes` take a range (`from`, `to`, `pitch`). Change what was asked for and leave the rest.
- `mfe music presets` and `mfe music effects [<id>]` list sounds and parameters (`effects wavetable`: those of the synth, for `params`). `docs/audio/studio-cli.md` has every op.
- `mfe music plugins` lists the computer's VST3 plugins; `"plugin": "<name>"` in `addTrack`, `setTrack` or `addInsert` uses one. Ask before you do: whoever works on the song needs it too. Its knobs are only in its own window.
- There is no drum kit: use short notes of a synth (`Bass/Pluck Bass` low for a kick, `FX` presets), or an audio track with a sound of the project.

## Adaptive music

Sections that loop, rules that go from one to another, and layers that fade with a value of the game:

```json
[
  { "op": "addSection", "name": "Calm", "start": "1:1", "end": "5:1", "loop": true },
  { "op": "addSection", "name": "Danger", "start": "5:1", "end": "9:1", "loop": true },
  { "op": "addSection", "name": "Hit", "kind": "stinger", "start": "9:1", "end": "10:1" },
  { "op": "addLayer", "name": "Melody" },
  { "op": "setTrack", "track": "Pluck", "layer": "Melody" },
  { "op": "addParameter", "name": "threat", "labels": ["None", "Near"], "default": "None" },
  { "op": "addParameter", "name": "health", "min": 0, "max": 1, "default": 1 },
  { "op": "addCurve", "layer": "Melody", "parameter": "health", "points": [[0, -60], [1, 0]] },
  { "op": "addTransition", "from": "Calm", "to": "Danger", "quantize": "beat",
    "when": { "all": [{ "parameter": "threat", "op": "==", "value": "Near" }] } },
  { "op": "addTransition", "from": "Danger", "to": "Calm", "quantize": "bar",
    "when": { "all": [{ "parameter": "threat", "op": "==", "value": "None" }] } }
]
```

- Sections do not overlap, and `end` is the first bar after them. Each loops by itself: its last bar has to lead back to its first.
- Sections in one key and tempo go into each other anywhere. Into danger on a `beat`, back on a `bar`.
- The game sets the parameters with `MusicPlayers.Of(entity)?.SetParameter("threat", …)`: agree on their names with its code.
- Try the rules in a game that runs with `--debug-port 0` (`mfe music open <song> --debug-port 0`), while the person listens: `mfe debug music.playAdaptive Calm`, `mfe debug music.setParameter threat Near`, and
  `mfe debug music.state` for the section it is in. `music.fireStinger`, `music.goToSection`, `music.seek 5:1` and `music.stop` are there too. A rule acts as soon as its condition holds: set the parameters first.

## Numbers to start from

| | |
|---|---|
| Loudness | −16 to −20 LUFS for music under a game, sections within 2 to 3 LU of each other. Peaks under −1 dB |
| Levels | bass −9 to −6 dB, drums around −6, lead −12, pads −14 and lower; one thing in front at a time |
| Range | bass C1–C3, chords C3–C5, lead C4–C6. Nothing but the bass below C3: chords down there are mud |
| Loops | 4, 8 or 16 bars. A loop of 4 bars tires within a minute: vary a track every 4 bars |
| Velocities | 60 to 110, with accents on the beats; all at 100 sounds like a machine |
| Space | reverb on pads and leads, not on the bass; pan what repeats, keep bass and kick in the middle |
