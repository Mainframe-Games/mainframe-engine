# Debug link

**Status:** ✅ shipped on `2.0` (steps A3 and A4 of [Agent-first tooling](../proposals/agent-tooling.md),
[ADR 0434](../../memory/decisions/0434-a-running-game-answers-questions.md))

## Purpose

A program outside the game asks it questions and tells it what to do while it runs: hold it, step it tick by tick, read and change its entities, press its inputs, take a picture.
[`mfe run`](run-reports.md) says whether a run worked; this finds out why it did not.

```bash
mfe run --scene Assets/Scenes/Level.mfscene --debug-port 0 --frames 0 &
mfe debug --wait 60 run.pause
mfe debug inspect.get Player
mfe debug inspect.set Player BodyVelocity3D.Linear [0,5,0]
mfe debug run.step 30
mfe debug capture.screenshot after-jump.png
mfe debug run.quit
```

`--frames 0` runs until the game is told to quit (`--timeout` is then an hour, unless given).

## `mfe debug`

`mfe debug <method> [values]` makes one request and prints the answer as JSON. Without a method it lists them.

- Values are in the method's order, or `name=value`: `inspect.find component=CameraView limit=5`. One that is not JSON is a text. A negative number needs its name: `value=-3`.
- It finds the game through `debug.json`, which a run with `--report` writes beside its report (`artifacts/run/` for `mfe run`) and removes when it ends. `--out <dir>` names another folder;
  `--port` and `--token` a game that `mfe run` did not start, whose log has them.
- `--wait <seconds>` waits for the game to start and its scene to load.
- `watch.start` prints a line for each change, for `--seconds` (10).
- Exit codes: 0 done, 1 the game answered with an error or there is none, 2 a wrong command line.

## Methods

| Method | Parameters | Effect |
|---|---|---|
| `run.status` | | tick, scene, held or not, time scale, number of entities |
| `run.pause`, `run.resume` | | [hold](#holding) the game, and let it go on |
| `run.step` | `ticks` (1) | hold the game after this many more fixed steps; answers when they ran |
| `run.timeScale` | `scale` | the speed of the game's time |
| `run.quit` | `code` (0) | end the run after this frame |
| `inspect.find` | `name`, `component`, `limit` (100) | entities by a part of their name, by a component, or both. `found` counts those beyond the limit too |
| `inspect.get` | `target`, `component` | the place of an entity and the fields of its components |
| `inspect.set` | `target`, `field`, `value` | give `Component.Field` a value, written as in a scene file |
| `ecs.archetypes` | `limit` (100) | the kinds of entities: each set of components, how many have it, and its memory |
| `ecs.query` | `with`, `without`, `limit` (20) | entities that have all of `with` and none of `without`, with the values of these components |
| `ecs.systems` | `name`, `schedule`, `component` | systems in the order they run in: what each reads, writes and waits for, how many entities it visits, and its time per frame over the last 60 (of all threads) |
| `input.send` | `events` | press inputs, as the events of an [`.mfinput` file](../input/input-replay.md). Their `tick` counts from the next step |
| `capture.screenshot` | `path` | save a frame as a PNG; answers when the file is there. Not in a `--headless` run |
| `log.tail` | `since`, `level`, `limit` (50) | log entries after a number. `last` is the one to ask from next time |
| `profiler.summary` | `frames` (300) | frame times and the slowest scopes, as in the [report](run-reports.md) |
| `state.hash` | | the [state hash](../input/input-replay.md#state-hashes) of this moment |
| `reload.assets` | | applies files saved in the game's `Assets/` now, and lists each since the last call with its `effect` or `error` ([hot reload](../assets/hot-reload.md)) |
| `reload.code` | | builds the game's C# as it is on disk and lets it take over with the world as it is; answers with the `effect` and `notes`, or the `error` of the build ([code reload](code-reload.md)) |
| `report.snapshot` | | the run report as it is now |
| `watch.start`, `watch.stop` | `target`, `fields`; `watch` | send fields when they change, at most ten times a second |
| `music.*` | | songs in Studio: [below](#music) |
| `rpc.methods` | | this list, from the game itself |

A `target` is an entity's id in the scene (`Player`), or what `inspect.find` calls it (`12v1`) for one that a system spawned. `position` and `rotation` are those in the world.

Only [saved fields](../assets/scene-serialization.md) can be set or watched. `inspect.get` shows the fields of other components as text.

### Music

In a game with [Studio](../audio/daw.md). All of them answer with the state that `music.state` tells: the song, whether it plays (`no`, `timeline`, `adaptive`) and where, its tracks, sections and stingers, and the values of its
parameters. `gaps` counts the times that the audio thread was late.

| Method | Parameters | Effect |
|---|---|---|
| `music.open` | `song`, `view` | opens Studio over the game, with a song by its file or name; `view` is what `--music-view` takes, as `pane=mixer&track=Bass&bar=5&fit` |
| `music.close` | | closes Studio; the game goes on |
| `music.state` | | the state |
| `music.play`, `music.stop` | `from` | plays the song as it is written, from a `bar:beat` |
| `music.playAdaptive` | `section` | plays it as the game would. Rules act at once: with a parameter that leads elsewhere, it soon does |
| `music.seek` | `to` | goes to a `bar:beat` |
| `music.setParameter` | `name`, `value` | a number, or one of the parameter's labels |
| `music.goToSection`, `music.fireStinger` | `section` | at the next bar, and at the stinger's own time, while it plays adaptively |
| `music.reload` | | reads the song's file now; Studio does so by itself a moment after it was written |

A song is changed in its file, with [`mfe music edit`](../audio/studio-cli.md#edits). No method throws away what a person has not saved: `music.open` refuses another song then, and `music.reload` answers with a `notice`.

### What a system touches

`ecs.systems component=Health` answers "who changes this?". `after` has the systems it waits for, and `commandsAppliedBefore` how many times the [commands](../engine/ecs.md#commands) of earlier systems were
applied before it in its schedule. A list that is empty is left out. `entities` is 0 for a system that finds nothing to do, often because a component it asks for is missing.

## Holding

A held game stands still: no fixed step, no system of `Update`, no time passes. Frames are still drawn, so `inspect.set` shows in the next picture. A screenshot of a held game waits 16 frames, because
temporal effects show the past for a moment after something was moved.

Holding leaves no trace. A replay that is held and stepped has the same state hashes as one that ran through. It is not `SceneTree.Paused`, which is the game's own and lets some systems run.

- Input reaches the game in its steps, so send it first and step then: `input.send` with a `hold` of 6, then `run.step 10`.
- `run.step` before the scene is loaded is an error; `--wait` avoids it.
- Closing the connection does not let the game go on.
- Held frames count for `--max-frames`, and real time for `--timeout`.

What is sent is recorded by `--record-input`, so a session can be [replayed](../input/input-replay.md). What `inspect.set` changed is not: such a replay diverges there.

## Who can connect

- The server listens on 127.0.0.1, only with `--debug-port <n>` (0 picks a free port).
- The first request must carry the token of the run, or the connection is closed. That keeps out other users of the machine and web pages, which can reach local ports. On macOS and Linux only its owner can read
  `debug.json`.
- It is in the assembly `MainframeEngine.DevTools`, which Debug builds of a game's executable reference and exports never do. Without it `--debug-port` ends the game with exit code 64.
  `-p:MainframeDevTools=true` puts it in a Release build, `=false` leaves it out of a Debug one.

## Protocol

[JSON-RPC 2.0](https://www.jsonrpc.org/specification), one message a line, both ways, in UTF-8. Parameters are named.

```
> {"jsonrpc":"2.0","id":1,"method":"rpc.hello","params":{"token":"…"}}
< {"jsonrpc":"2.0","id":1,"result":{"protocol":1,"engine":"2.0.0","project":"MyGame"}}
> {"jsonrpc":"2.0","id":2,"method":"watch.start","params":{"target":"Player","fields":["position"]}}
< {"jsonrpc":"2.0","id":2,"result":{"watch":1,"tick":214,"values":{"position":[0,1,0]}}}
< {"jsonrpc":"2.0","method":"watch.changed","params":{"watch":1,"tick":220,"values":{"position":[0,1.2,0]}}}
```

Requests are answered in order, before a frame. One that takes frames (`run.step`, `capture.screenshot`) holds up those after it, also of other connections. Error codes are those of JSON-RPC, and
-32000 for what cannot be done now, -32001 for a wrong token.

A frame allocates nothing for a connected client or a watch. Frames that answered a request are left out of `--fail-on alloc`.

## How it works

| Type | Source | Role |
|---|---|---|
| `DebugLink`, `IDebugServer` | [DebugLink.cs](../../MainframeEngine/Src/Debugging/Link/DebugLink.cs) | What the engine knows of the server: it finds it by name, and calls it before a frame and before a step |
| `DebugServer` | [DebugServer.cs](../../MainframeEngine.DevTools/DebugServer.cs) | Listens; threads read, the main thread answers |
| `DebugConnection` | [DebugConnection.cs](../../MainframeEngine.DevTools/DebugConnection.cs) | One client: the token, lines in, lines out |
| `DebugMethods` | [DebugMethods.cs](../../MainframeEngine.DevTools/DebugMethods.cs) | The methods |
| `EcsMethods` | [EcsMethods.cs](../../MainframeEngine.DevTools/EcsMethods.cs) | `ecs.*`, from [`WorldInspector`](../../MainframeEngine/Src/Ecs/WorldInspector.cs) and the plans of [`Schedules`](../engine/ecs.md#schedules) |
| `StudioMethods` | [StudioMethods.cs](../../MainframeEngine.Studio.Daw/Src/StudioMethods.cs) | `music.*`. Studio's tool is an `IDebugMethods`, whose methods join the list |
| `EntityJson` | [EntityJson.cs](../../MainframeEngine.DevTools/EntityJson.cs) | Entities as JSON, and fields from it |
| `DebugWatches` | [DebugWatches.cs](../../MainframeEngine.DevTools/DebugWatches.cs) | Fields sent when they change |
| `SceneTree.Hold` | [SceneTree.Hold.cs](../../MainframeEngine/Src/Scene/SceneTree.Hold.cs) | Holding and stepping |
| `DebugClient`, `DebugCommand` | [DebugCommand.cs](../../Tools/MainframeEngine.Cli/DebugCommand.cs) | `mfe debug` |

Tests: `DebugLinkTests` in `Tests/MainframeEngine.Tests/Debugging`, `StudioMethodsTests` in `Studio/Daw`; `build/template-smoke.sh` checks that a Debug build has the server and an export does not.
