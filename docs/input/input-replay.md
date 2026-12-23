# Seeded runs & input replay

## Purpose

A bug that depends on what the player pressed, or on a random number, is hard to fix until the run can be repeated.
`GameHost` can seed the game's random numbers, record the input devices to an `.mfinput` file, and replay that file
in place of the devices. A replay of the same file with the same seed and the same build repeats the run: the same
values at every fixed tick and the same pixels in a screenshot. Agents and CI use the same files to drive a game
without a person at the keyboard.

## Seeded runs

`GameRandom` is the game's random number source: `Next()`, `Next(max)`, `Next(min, max)`, `NextSingle()`,
`NextDouble()` and `Range(min, max)`. It is seeded once per run:

- `--seed <n>` sets the seed (any 32-bit integer).
- A replay takes the seed from its file unless `--seed` is given.
- Otherwise the seed comes from the clock.

The seed is logged at start (`Random seed 1234 (--seed 1234 repeats it).`) and `GameRandom.Seed` reads it. Setting
`GameRandom.Seed` restarts the sequence.

Use `GameRandom` in gameplay code instead of `Random.Shared` or `new Random()`, which give other numbers on every run.
The analyzer that ships with the engine reports both as warning **MF2001**. `new Random(seed)` is not reported. Where
unseeded numbers are intended (a network nonce, a file name), suppress the warning at that line with
`#pragma warning disable MF2001`. A project built with warnings as errors must replace or suppress its uses when it
moves to this engine version.

Draw from `GameRandom` on the main thread. Draws from several threads are safe, but their order changes from run to
run, and so do the numbers each one gets. The engine's own draws (an unseeded particle emitter's seed) come from
`GameRandom` too.

## Recording and replaying

```bash
# Record: play as usual, the devices are written to the file.
dotnet run --project MyGame.Desktop -- --fixed-fps 60 --seed 7 --record-input runs/bug.mfinput

# Replay: the devices are ignored, the file is the input.
dotnet run --project MyGame.Desktop -- --replay-input runs/bug.mfinput

# Replay with screenshots of updates 60 and 240, then quit.
dotnet run --project MyGame.Desktop -- --replay-input runs/bug.mfinput \
    --screenshot-at 60,240 --screenshot-dir artifacts/bug --max-frames 240
```

| Flag | Meaning |
|---|---|
| `--seed <n>` | seed `GameRandom` |
| `--record-input <file.mfinput>` | write every device event (keys, text, mouse, gamepad) to the file; flushed every 120 updates and at exit |
| `--replay-input <file.mfinput>` | replay the file in place of the devices |
| `--screenshot-at <frames>` | save a PNG at each of these updates (comma-separated, from 1, counted like `--max-frames`); needs a window |
| `--screenshot-dir <dir>` | where those PNGs go (default `screenshots`), named `frame-000060.png` |
| `--watch-out <file.jsonl>` | write watched values once per update, and the run's events (scene changes, sounds started, saves written), as JSON Lines |
| `--watch <file.json>` | the values `--watch-out` writes (default: every moving physics body's position and rotation) |

A replay sets up the run it repeats:

- `--fixed-fps`, `--seed` and `--scene` come from the file's header unless the command line gives them.
- The start scene loads synchronously (`--sync-load`), so the scene enters on the same update every time.
- 3D physics run deterministic (`physics.physics3D.deterministic`).
- Real devices are ignored, and the window counts as focused whatever the desktop does.
- The window opens windowed at the project's size, as for every automated run.

`--headless` replays too (a dedicated server's logic, a test). It cannot record or take screenshots.

Events are keyed by **tick**: the number of fixed steps since the start scene entered. Tick 0 is the first step. An
event recorded at tick 30 is pushed before step 30 runs. The engine does not stop when the file ends; end the run with
`--max-frames`.

## The file

`.mfinput` is JSON Lines: one JSON object per line. The first line is the header, every other line an event.

```jsonl
{"format":1,"project":"My Game","scene":"Assets/Scenes/level1.mfscene","fixedFps":60,"seed":7,"engine":"1.3.0","commit":"82522b0"}
{"tick":12,"key":"Space","scancode":44,"pressed":true}
{"tick":12,"text":" "}
{"tick":14,"mouseMotion":[640.5,360],"relative":[1.5,0]}
{"tick":15,"mouseButton":"Left","pressed":true,"position":[640.5,360]}
{"tick":16,"mouseWheel":[0,-1]}
{"tick":20,"gamepadButton":"A","device":0,"pressed":true}
{"tick":21,"gamepadAxis":"LeftStick","device":0,"value":[0.25,-1]}
{"tick":18,"key":"Space","scancode":44,"pressed":false}
```

| Header field | Meaning |
|---|---|
| `format` | 1. A file with a newer format is rejected |
| `project`, `engine`, `commit` | what recorded it (for people; not checked) |
| `scene` | the start scene of the run |
| `fixedFps` | the update rate of the run (`--fixed-fps`, else the physics rate) |
| `seed` | the run's `GameRandom` seed |

A recording holds the raw device events, so the replay goes through the input map like the real devices and a rebound
action still replays. Enum values are written by name (`Key`, `MouseButton`, `ButtonName`, `GamepadAxis`); numbers are
accepted. Floats are written in the shortest form that reads back as the same value.

Files can also be written by hand, or by an agent, with **action lines**, which need no knowledge of the bindings:

```jsonl
{"format":1,"scene":"Assets/Scenes/level1.mfscene","fixedFps":60,"seed":7}
{"tick":30,"action":"jump","pressed":true}
{"tick":34,"action":"jump","pressed":false}
{"tick":40,"action":"move_right","strength":0.5}
{"tick":90,"action":"move_right","strength":0}
{"tick":100,"action":"fire","hold":10}
```

`strength` sets an analog action (0 releases it). `hold` presses at `tick` and releases that many ticks later. Lines
may be in any order; events on one tick play in file order. A line that is neither a device event nor an action is
skipped, so files from a later engine (with state hashes) still load. A bad line fails the load with its line number,
and the game exits with code 1.

## What repeats, and what does not

Two replays of one file with one seed on one build of the game give the same run. That is the tested guarantee
(`InputReplayTests` in the engine and in the Demo; the Demo's Physics 3D scene replays to bit-identical crates at
every tick and identical screenshots).

Limits to know:

- **A recording and its replay** match when the recording ran with `--fixed-fps` and nothing in the game reads the
  clock. Without `--fixed-fps` the recording's frame times are real time, and the replay's are fixed.
- **Other machines.** Floating point differs between CPU architectures and GPU drivers; a file recorded on one
  machine may drift on another. Screenshots compare exactly only on the same machine and driver.
- **Unseeded randomness and wall-clock time** in game code (`Random.Shared`, `DateTime.Now`, `Stopwatch`) break the
  repeat. MF2001 finds the first.
- **Jobs and threads.** Results that depend on which worker finished first, or on the frame an asynchronous result
  arrives (an asynchronous navigation query, a scene loaded in the background), are not repeatable.
- **Input the file does not hold.** The window losing focus releases the held keys without an event, so keep the
  window focused while recording.
- **Polled devices.** Code that reads Silk's `InputContext` directly, instead of `Input` or input events, sees the
  real devices during a replay.

## How it works

- `InputRouter` turns Silk callbacks into reused `InputEvent`s. With a recording on it hands each one to
  `InputRecorder` first (a `Utf8JsonWriter` over a reused buffer); during a replay it drops them.
- `InputReplay` parses the file once at start. Each update, before the tree ticks, `InputRun` pushes the events due
  through `SceneTree.PushInput` from reused event instances: the path the devices use and the one
  `Input.ParseInputEvent` ends in.
- Recording and replaying allocate nothing per event (allocation gates in `InputReplayTests`).
- `GameHost` and `HeadlessHost` own one `InputRun` per run; it seeds `GameRandom`, opens the file and closes it.

## Key types

| Type | Role |
|---|---|
| `GameRandom` | the seeded random source (`Src/Core`) |
| `InputRecorder`, `InputReplay`, `InputReplayHeader` | the file's writer, reader and header (`Src/Scene/Input/Replay`, internal) |
| `InputRun` | the host's seed, recording or replay for one run (`Src/Project`, internal) |
| `WatchRun` | `--watch-out`: the watched values and events of one run (`Src/Project`, internal) |
| `UnseededRandomAnalyzer` | MF2001 (`MainframeEngine.Generators`) |

## Not built yet

`mfe upgrade baseline` finds the first tick two runs differ from `--watch-out` files
([Keeping the game the same](../upgrade/2.0/sameness.md#recording-a-baseline)). A state hash per tick in the replay
file itself, a machine-readable run report, a record
hotkey in the editor, and driving a running game over the editor link are planned for a later release.
