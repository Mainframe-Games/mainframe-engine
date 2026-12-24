# Seeded runs & input replay

## Purpose

A bug that depends on what the player pressed, or on a random number, is hard to fix until the run can be repeated.
`GameHost` can seed the game's random numbers, record the input devices to an `.mfinput` file, and replay that file
in place of the devices. A recording also holds a hash of the game's state at every tick, so a replay notices when the game does something else, and
`mfe replay bisect` names the entity and component where it began. A replay of the same file with the same seed and the same build repeats the run: the same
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
| `--state-at <tick>` with `--state-out <file.jsonl>` | write every component of every entity as it is before this tick, then quit |
| `--watch-out <file.jsonl>` | write watched values once per update, and the run's events (scene changes, sounds started, saves written), as JSON Lines |
| `--watch <file.json>` | the values `--watch-out` writes (default: every moving physics body's position and rotation) |

A replay sets up the run it repeats:

- `--fixed-fps`, `--seed` and `--scene` come from the file's header unless the command line gives them.
- The start scene loads synchronously (`--sync-load`), so the scene enters on the same update every time.
- Real devices are ignored, and the window counts as focused whatever the desktop does.
- The window opens windowed at the project's size, as for every automated run.

`--headless` replays too (a dedicated server's logic, a test). It has no devices to record and takes no screenshots. The [state hashes](#state-hashes) are those of a run with a window,
except in a scene with particle emitters or UI panels in the world: both only run where there is a renderer. An emitter without a `Seed` takes one from `GameRandom` then.

`--replay-input a.mfinput --record-input b.mfinput` records a replay: `b` has the events of `a` and the state hashes of this run. That is how a file
written by hand gets its hashes, and how a recording gets new ones after the game was changed on purpose.

Events are keyed by **tick**: the number of fixed steps since the start scene entered. Tick 0 is the first step. An
event recorded at tick 30 is pushed before step 30 runs. The engine does not stop when the file ends; end the run with
`--max-frames`.

## State hashes

With `--fixed-fps`, a recording has one more line for every tick: a hash of the world's components as they are before that step. A replay
compares, and says once where it first differs:

```
[Input] The replay is not the recorded run from tick 214 on: the state before that step has the hash …
```

That is a warning, because a replay of a bug is supposed to do something else once the bug is fixed. `--fail-on divergence`
([run reports](../tools/run-reports.md)) makes it exit code 5, for a refactoring that must not change anything or a check that the game repeats. The
report's `replay` has the tick either way.

- **In the hash:** every component of every entity, which entities there are and in which order they are stored, and how many numbers were drawn from `GameRandom`.
- **Not in it:** `ResourceHandle`s and pointers, which are numbers of the process; the bytes between fields; entities the engine makes to show
  others (the chunks of a terrain); the renderer's places for them; and what systems keep outside components, such as world resources and `Local`s. A difference there shows as soon as it reaches a component.
- **`[NoStateHash]`** on a component or a field leaves it out, for a time from the clock or a network statistic.

The hash costs under 1 ms for 100,000 entities the first time, then only for the columns that were written (measured on a 2.3 GHz Xeon; `StateHashBenchmarks`).
Without a recording or replay there is none.

### Finding what does not repeat

```bash
mfe replay bisect runs/bug.mfinput                        # the same game twice
mfe replay bisect runs/bug.mfinput --against ../before    # this game and another checkout of it
```

```
The runs differ from tick 214 on: step 213 was the first to do something else.
  entity 31:1 'guard', Patrol
    Wait: first 0.75, second 0.76666665
  states  /game/MyGame/artifacts/replay/first.state.jsonl
          /game/MyGame/artifacts/replay/second.state.jsonl
```

It builds the game, replays the file twice, compares the hashes of the two runs, and has both write their state at the first tick that differs. The file needs no hashes. When both
runs agree but the recording does not, the game changed since: `--against` a checkout of the recorded `commit` shows what the change did. `mfe replay help` lists the
options; exit code 0 means everything is the same, 5 that something is not.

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
{"tick":18,"hash":"9f2c41a07be3d118"}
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
skipped, so files from a later engine still load (1.3 skips the hashes). A bad line fails the load with its line number,
and the game exits with code 1.

## What repeats, and what does not

Two replays of one file with one seed on one build of the game give the same run. That is the tested guarantee
(`InputReplayTests` in the engine and in the Demo; the Demo's Physics 3D scene replays to bit-identical crates at
every tick and identical screenshots, and every scene of the Demo to the same state hashes).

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
- `StateHash` keeps the hash of every column of every chunk, and hashes a column again when its [change tick](../engine/ecs.md#change-ticks) moved.
  Parts are summed, so the order in which archetypes and component types came to be, which may differ between processes, does not matter.
- `StateLayout` finds the bytes that count once per component type, by reflection. A component without gaps is hashed as one block of memory.
- Recording and replaying allocate nothing per event (allocation gates in `InputReplayTests`).
- `GameHost` and `HeadlessHost` own one `InputRun` per run; it seeds `GameRandom`, opens the file and closes it.

## Key types

| Type | Role |
|---|---|
| `GameRandom` | the seeded random source (`Src/Core`) |
| `InputRecorder`, `InputReplay`, `InputReplayHeader` | the file's writer, reader and header (`Src/Scene/Input/Replay`, internal) |
| `InputRun` | the host's seed, recording, replay and hashes for one run (`Src/Project`, internal) |
| `StateHash`, `StateLayout`, `StateDump` | the hash of a world, which bytes of a component it counts, and `--state-out` (`Src/Ecs/StateHash`, internal) |
| `ReplayCommands` | `mfe replay bisect` (`Tools/MainframeEngine.Cli`) |
| `WatchRun` | `--watch-out`: the watched values and events of one run (`Src/Project`, internal) |
| `UnseededRandomAnalyzer` | MF2001 (`MainframeEngine.Generators`) |

## Not built yet

A record hotkey, and driving a running game from outside ([#423](https://github.com/Mainframe-Games/mainframe-engine/issues/423)).
