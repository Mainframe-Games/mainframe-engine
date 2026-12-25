# Run reports

**Status:** ✅ shipped on `2.0` (step A0 of [Agent-first tooling](../proposals/agent-tooling.md),
[ADR 0430](../../memory/decisions/0430-a-run-says-whether-it-worked.md))

## Purpose

One command runs a game and answers "did it work?" without a person at the screen: an exit code with a meaning, and a JSON report
with what was logged, how long the frames took, the screenshots and what the game itself checked.

```bash
mfe run --scene Assets/Scenes/Level.mfscene --frames 600 --screenshot-at 60,600 --fail-on error,check,validation
```

```
FAILED: failOn error (exit code 2), 313 frames in 6.1 s
  frame 312: No path to the exit. (/game/MyGame/Enemy.cs:88)
  cpu ms  p50 3.10  p95 3.37  p99 4.08  max 4.81
  gpu ms  p50 5.90  p95 6.36  p99 6.96  max 7.50
  log     1 errors, 0 warnings
  shot    /game/artifacts/run/screenshots/frame-000060.png
  report  /game/artifacts/run/report.json
```

## `mfe run`

It builds the game's `*.Desktop.csproj`, runs it with the flags below and prints the report. In this repository:
`just mfe run --project Examples/Demo`. `mfe run help` lists its options. What it chooses for you:

- a hidden window, `--fixed-fps 60`, 600 frames, `--seed 1`, `--timeout 120` and `--fail-on error,check` (`--fail-on none` turns that off);
- an empty user-data folder, so the run starts without saves or settings and leaves yours alone. It is kept after a crash, because
  the crash report is in it;
- a Debug build. **Time frames with `--configuration Release`.**

`--headless` runs without a window, GPU or audio device: faster, and without screenshots or GPU times. `--json` prints the report instead
of the text. Everything after `++` is the game's own.

`--record-input <file.mfinput>` writes a [recording](../input/input-replay.md) with the state after each tick; `--replay-input <file> --fail-on divergence` then says whether a change left the game the same.

`--frames 0` runs until the game quits by itself or [`mfe debug run.quit`](debug-link.md) tells it to.

`artifacts/run/` (or `--out <dir>`) then has `report.json`, `log.jsonl`, `console.txt` (what the process printed) and `screenshots/`. The next run
replaces them.

`mfe run` writes a report for a process that could not write its own (a native fault, a kill), with the last lines of its console.

## Flags of the game

`mfe run` only passes these to [`GameHost`](../engine/project-and-gamehost.md#gamehost), so an exported game takes them too.

| Flag | Effect |
|---|---|
| `--report <file.json>` | write the report on exit, also after a crash or a hang. A report from an earlier run is removed at the start |
| `--fail-on <list>` | end the run at the first of `error`, `warning`, `validation`, `alloc`, `check`, `divergence`, or judge `budget` at its end |
| `--budget cpu=<ms>,gpu=<ms>` | limits for the p95 frame times. They are in the report; only `--fail-on budget` makes them count |
| `--timeout <seconds>` | end the run after this much real time, start-up included. A main thread that hangs gets five more seconds |
| `--log-json <file.jsonl>` | the log as [JSON Lines](#the-json-log); `-` is stdout, and the console log moves to stderr |
| `--debug-port <n>` | answer [`mfe debug`](debug-link.md) on this port of 127.0.0.1 (0: a free one). Debug builds only |
| `--music <song>` | open [Studio](../audio/daw.md) with this song instead of a scene. The frames counted are Studio's |
| `--watch-code` | [reload the game's code](code-reload.md) when a source file is saved. Debug builds only |

A condition that could not be measured counts as met, so a run never passes by accident:

- `validation` turns the Vulkan validation layers on, and fails when they are not installed;
- `alloc` looks at every frame after the first 120, except the four after a screenshot. A shorter run fails;
- `divergence` fails when the replayed file has no [state hash](../input/input-replay.md#state-hashes) for a tick that ran;
- `budget` fails without a time to compare, as for a GPU without timestamps.

`alloc` counts managed bytes of the main thread. Debug builds allocate where Release does not (`Enum.HasFlag` boxes, for one).

## Exit codes

| Code | Meaning | `exit.reason` |
|---|---|---|
| 0 | reached `--max-frames`, or the game quit with 0 | `maxFrames`, `quit` |
| 1 | the run could not start: no project, or the start scene does not load | `startFailed` |
| 2 | a `--fail-on` condition | `failOn` (`exit.condition` says which) |
| 3 | a failed check, with `--fail-on check` | `check` |
| 4 | `--timeout` | `timeout` |
| 5 | a replay whose state is not the recorded one, with `--fail-on divergence` | `failOn` |
| 64 | a wrong command line | `commandLine` (`mfe run` only) |
| 65 | the game does not build (`mfe run` only, no report) | |
| 70 | an unhandled exception | `crash` |
| other | the game's own `Quit(code)` | `quit` |

- A run that ends with a non-zero code of its own keeps it, whatever else was met; a crash and the timeout win over everything.
- The runtime itself ends a process on a native fault or an exception on another thread, with the signal's code (134, 139).
  `mfe run` returns 70 for both.
- Before 2.0, a wrong command line returned 2 and an unhandled exception 1.

## The report

`format` is 1. Fields are only added within a format. Tools in C# read it with `RunReportFile.Load`.

| Field | What it has |
|---|---|
| `exit` | `code`, `reason`, `condition`, `detail` (one sentence), `frame`, and `file` and `line` of the log call |
| `frames`, `ticks`, `seconds`, `seed` | updates with the game on screen, fixed steps, real time, the [`GameRandom`](../input/input-replay.md) seed |
| `timings` | `cpu` and `gpu` (`p50`, `p95`, `p99`, `max` in ms), `markers` and `gpuPasses` (the same per scope), `slowest` (five frames and the scope each spent its time in) |
| `budgets` | each limit, the p95 and whether it held |
| `log` | `errorCount`, `warningCount`, and the first 20 of each with frame, tick, file and line |
| `validation` | whether the layers were on, and their messages counted. Null without a renderer |
| `allocations` | frames measured, bytes, the worst frame and, with `--fail-on alloc`, the scopes that allocated in it |
| `screenshots` | `frame` and `path` |
| `device` | the GPU: `name`, `type` and `driver`, the short name of a [golden folder](scenario-tests.md#goldens). Null without a renderer |
| `replay` | the `--replay-input` file, how many state hashes were compared, and the first tick that differs. Null without hashes |
| `reloads` | files that [hot reload](../assets/hot-reload.md) applied while the game ran, and the assemblies and types of a [code reload](code-reload.md): `path`, `frame`, `tick` |
| `checks`, `values` | [what the game added](#checks-and-values) |
| `counters` | last value and maximum of the profiler's counters (`Draw calls`, `GPU memory used`, a game's own), `Entities`, `Archetypes` |
| `crashReport`, `logFile` | the [crash report](crash-reporting.md)'s folder, the `--log-json` file |
| `engine`, `commit`, `project`, `scene`, `arguments`, `started` | which run this was |

Frames count as `--screenshot-at` counts them: 1 is the first with the start scene on screen, and loading frames have no number (0). `cpu` leaves out
waiting for the GPU and the display. On macOS it also leaves out `Submit`, where MoltenVK waits for the display's next image, and with it about 0.3 ms of work. The timings cover the whole run up to 18,000 frames, and the last 3,600 of a longer one or one without `--max-frames`.
A hung run has no timings.

With `--report`, `--budget` or `--fail-on alloc` the [profiler](profiler.md) records the whole run, which costs a little CPU time.

## Checks and values

```csharp
RunReport.Value("score", score);
RunReport.Check("reached the exit", player.Z > 40);
```

[Scenarios](scenario-tests.md) name the checks that must have run. A check says that something should be true now, so call it when it should hold and not every frame until it does: one failed call fails it. That turns any scene into a test
without a test framework. The calls do nothing in a run that nobody watches and can stay in the game.

## The JSON log

```json
{"t":"2026-12-24T09:37:27.66Z","frame":312,"tick":310,"level":"Error","source":"Game","category":"AI","text":"No path to the exit.","file":"/game/MyGame/Enemy.cs","line":88}
```

`tick` is the fixed step that runs next, as in [`.mfinput` files](../input/input-replay.md), and -1 before the start scene is on screen. `JsonLinesLogSink` puts an entry
in a ring without allocating or waiting, and a thread of its own writes it. When 8,192 entries wait, further ones are dropped and a `{"dropped":n}` line says how many.

## How it works

| Type | Source | Role |
|---|---|---|
| `RunSession` | [Runs/RunSession.cs](../../MainframeEngine/Src/Debugging/Runs/RunSession.cs) | Internal: watches one run of `GameHost` or `HeadlessHost`, decides its exit code and writes the report |
| `RunFrames` | [Runs/RunFrames.cs](../../MainframeEngine/Src/Debugging/Runs/RunFrames.cs) | Internal: the profiler's history as percentiles |
| `RunReport` | [Runs/RunReport.cs](../../MainframeEngine/Src/Debugging/Runs/RunReport.cs) | `Check` and `Value`, for games |
| `RunReportFile` | [Runs/RunReportFile.cs](../../MainframeEngine/Src/Debugging/Runs/RunReportFile.cs) | The report, source-generated JSON |
| `JsonLinesLogSink` | [JsonLinesLogSink.cs](../../MainframeEngine/Src/Debugging/JsonLinesLogSink.cs) | The JSON log |
| `RunCommand` | [RunCommand.cs](../../Tools/MainframeEngine.Cli/RunCommand.cs) | `mfe run` |

Without any of the flags there is no `RunSession`. A frame that logs nothing allocates nothing in it.

## Tests

`Tests/MainframeEngine.Tests/Runs`: `RunReportProcessTests` runs the crash tests' fixture game in its own process for each way a run can end;
`RunReportTests` covers the flags, percentiles, the ring under many threads and the 0 bytes. The template smoke reads a report of the exported game,
NativeAOT included.
