# Proposal: Agent-first engine tooling (2.0)

**Status:** proposed (2026-12-21). The owner asked for the design and decided 2.0 ships after ECS phase 7; the other
decisions in [Risks, decisions and open questions](#risks-decisions-and-open-questions) are still open.
**Shipped:** step A0 ([Run reports](../tools/run-reports.md), [ADR 0430](../../memory/decisions/0430-a-run-says-whether-it-worked.md) says where it differs from
this text) and step A1 ([Seeded runs & input replay](../input/input-replay.md#state-hashes),
[ADR 0431](../../memory/decisions/0431-a-replay-says-where-it-differs.md)).
**Milestone:** [Agent tooling](https://github.com/Mainframe-Games/mainframe-engine/milestone/14), one issue per step A0 to A4.
**Pulled by:** the owner builds with agents; every ECS phase gate is a claim an agent has to prove.
**Related:** [ECS migration](ecs-migration.md),
[Making games without the editor](../engine/making-games-without-the-editor.md), [Testing](../tools/testing.md),
[Profiler](../tools/profiler.md), [Projects & GameHost](../engine/project-and-gamehost.md), [Editor phase-out](editor-phase-out.md).

## Problem

The owner builds the engine and its games with agents, but the engine's checks assume a person at the screen. An agent
can run a scene, yet the run ends with exit code 0 whatever was logged, the console is coloured text, one screenshot
per run is all it can take, input cannot be scripted from outside the game, and the only live connection to a running
game is the frozen editor's binary link. Games made from the template get no goldens, no perf gates and no agent guide.
Each ECS phase gate ("goldens identical", "same state across worker counts") is a claim an agent has to prove, and
today it has to prove it by scraping text.

## Summary and goals

Mainframe Engine 2.0 should let an agent change the engine or a game, run it, see what happened and prove the change is right without a person at the screen. About half of that exists today; 2.0 adds six pieces that close the loop and ships them alongside the ECS migration.

The loop an agent runs on every change is: **edit → build → run → observe → verify → open a PR**. The owner keeps the PR workflow: agents never merge, and every proof they gather (logs, screenshots, timings, replays) lands on the PR for review.

**What 2.0 adds**

1. **One run contract.** `GameHost` already has the flags; 2.0 adds a JSON run report, exit codes with meaning, `--fail-on` conditions and screenshots at chosen frames, so one command answers "did it work?".
2. **Structured output.** A JSON Lines log sink and frame-timing summaries in the report, so agents parse results instead of scraping coloured console text.
3. **Input record and replay.** `.mfinput` files recorded from play or written by an agent, replayed on the fixed tick, with a per-tick state hash that names the first frame two runs diverge.
4. **Game-level goldens and CI-safe perf gates.** The engine's golden and benchmark machinery, opened to games through `mfe test`, with deterministic counters gated in CI and timings gated on the M5.
5. **A local debug API.** The editor link grows into a loopback JSON protocol that serves the same `IInspectorSource` data as the in-game editor, plus pause, step, inject input and screenshot; `mfe debug` is its command-line client.
6. **A short agent guide**, in the engine and in every game the `mfgame` template creates.

**Goals**

- Every check a person does by looking can be done by an agent from a shell, on the Mac or in Linux Docker.
- A failing run says why in machine-readable form: which frame, which system, which log line.
- Nothing here costs a shipped game anything: the debug API and replay hooks compile out of Release exports, like the in-game editor.
- One tool surface: `GameHost` flags for running a game, `mfe` for everything else, both with `--json`.

**Non-goals**

- Cross-machine bit-exact determinism. Replays are exact on one machine and build, as Jitter2's deterministic mode already is.
- An MCP server in the engine. `mfe debug` is a plain CLI any agent can call; an MCP wrapper can sit on top later if it earns its keep.
- Replacing the PR review. Agents gather evidence; the owner approves.

## Audit: what the engine already has

The audit read `main` at `fe3f357` (2026-12-21), plus the [ECS proposal](ecs-migration.md). Most of the raw capability is already there; what is missing is the glue that turns it into answers an agent can read.

| Area | Exists today | Gap for agents |
| --- | --- | --- |
| Headless runs | `GameHost` flags: `--scene`, `--max-frames`, `--fixed-fps`, `--time-scale`, `--hidden` (window, GPU), `--headless` (no window, Vulkan or audio: `HeadlessHost`), `--sync-load`, `++` for game args | No summary of the run; exit code is 0 or 1 (failed load); errors in the log do not fail the run |
| Screenshots | `--screenshot <png>` on the last frame, `--loading-screenshot`, `SceneTree.CaptureFrame` with `--frame-capture`; `just demo-screenshots` | One frame per run; `--headless` cannot capture (no renderer), so captures need `--hidden` plus a GPU or lavapipe |
| Logs | `Log` + `ILogSink`: `ConsoleLogSink` (ANSI colour, plain when redirected), `FileLogSink`, `MemoryLogSink`; `LogEntry` has level, time, category, text, member, file, line | No machine-readable sink: agents grep text |
| Frame timings | G10 profiler: `--profile`, `--profile-trace` (Chrome trace), `--profile-frames`, spikes, counters, GPU zones | A trace is for Perfetto, not a verdict; no p50/p95/p99 summary or budget check |
| Determinism | `--fixed-fps`; physics `Deterministic` (one machine and build); deterministic navigation, curve bakes, probe bakes; ECS doc plans `SchedulerIsDeterministicAcrossWorkerCounts` | No state hash, no seed flag, nothing that says where two runs diverged |
| Input | `Input.ParseInputEvent`, `Input.ActionPress` inject input from code; `qa-demo-settings.sh` drives the Demo through game args (`++ --qa`) | No recording, no replay file, no way to script input from outside the game |
| Render goldens | `just test-render`: goldens per driver (`moltenvk`, `lavapipe`), validation gate, 0 B allocation gate; lavapipe in CI; `just goldens-from-ci` | Engine-only: games and the Demo produce screenshots nobody compares |
| Benchmarks | `just bench` vs `baseline.json` (10% rule, quiet machine); `just bench-allocations` (0 B) in CI, 3 shards | Timings never gate in CI (runners are noisy); no scale scene (the scaling doc's step 1) |
| Live connection | Editor link v6: binary TCP on loopback, the game connects to the editor's `--editor-port`; logs, status, pause, resume, reload, profiler stream, recording, a tree snapshot of name + type only | Built for the frozen editor: no property values, no set, no step, no client an agent can call |
| CLI | `mfe anim …`, `mfe sfx …` (both `--json`), `mf-export`, `mf-l10n`, `mf-symbolicate`; crash reports are JSON (`report.json`, format 1) | No `mfe run`, `mfe test` or `mfe debug` |
| Agent docs | `AGENTS.md` (508 lines, mostly a structure map), `.agents/workflow.md`, the `mf-*` workflow plugin, the `animate` skill | No "how to verify a change" page; the `mfgame` template gives games no `AGENTS.md` at all |

Two findings shape the design. First, `--headless` and screenshots are mutually exclusive today, and that is fine: "headless" for an agent means no window on screen, which `--hidden` already gives on a GPU and lavapipe gives in Docker. Second, the editor link already has the hard parts of a debug API (framing, loopback, versioning, a 0 B profiler stream); it is the right base, not a new socket.

## Design

### 1. One run contract: a report and exit codes that mean something

A run ends with a JSON report and an exit code an agent can branch on, so "run the scene and check it" is one command. The flags stay on `GameHost`; `mfe run` is a thin wrapper that builds the game, fills in sensible defaults and prints the report.

```bash
mfe run --scene Assets/Scenes/Level.mfscene --frames 600 --screenshot-at 60,300,600 --fail-on error,validation
# = dotnet run --project MyGame.Desktop -- --scene … --hidden --fixed-fps 60 --max-frames 600 \
#     --report artifacts/run/report.json --log-json artifacts/run/log.jsonl \
#     --screenshot-at 60,300,600 --fail-on error,validation --seed 1
```

New `GameHost` flags:

- `--report <file.json>`: write the run report on exit, also after a crash (the crash supervisor already writes `report.json`; the run report links it).
- `--fail-on <list>`: end the run with exit code 2 at the first `error` log, `warning`, `validation` message, `alloc` (bytes after warm-up) or `budget` breach.
- `--screenshot-at <frames>` and `--screenshot-dir`: several captures in one run; `--screenshot` stays as the single-frame form.
- `--timeout <seconds>`: wall-clock guard, exit code 4, so a hung run never blocks an agent.
- `--seed <n>` (section 3) and `--budget cpu=8.3,gpu=8.3` (section 2).

Game code can add to the report with `RunReport.Check("reached-exit", player.Position.Z > 40)` and `RunReport.Value("score", score)`. A failed check ends the run with exit code 3 when `--fail-on check` is set. That turns any scene into a scenario test without a test framework.

| Exit code | Meaning |
| --- | --- |
| 0 | Ran to `--max-frames` or the game quit with 0 |
| 1 | Start scene failed to load (today's behaviour) |
| 2 | A `--fail-on` condition fired |
| 3 | A `RunReport.Check` failed |
| 4 | `--timeout` hit |
| 5 | Replay diverged from its recorded state hash |
| 70 | Crash (unhandled exception, native fault) |
| other | The game's own `Quit(code)` |

The report (`format: 1`, source-generated JSON, AOT-clean) holds: engine version and commit, the arguments, exit reason and code, rendered frames and fixed ticks, frame timing summary, log counts with the first 20 errors and warnings, validation counts, allocation bytes after warm-up, screenshots with their frames, checks and values, counters (draw calls, triangles, entities, archetypes, GPU memory) and the final state hash.

### 2. Structured output: JSON logs and timing summaries

Agents read JSON Lines, never ANSI text. A `JsonLinesLogSink` writes one object per `LogEntry`, and the report carries the timing verdict so nobody has to open a trace.

- `--log-json <file>` (or `-` for stdout, which moves the console sink to stderr). Each line: `{"t":"…","frame":312,"tick":310,"level":"Error","source":"Game","category":"AI","text":"…","file":"…","line":88}`. It writes from the existing log worker, so the 0 B main-thread rule holds.
- The profiler's history already holds per-frame CPU and GPU times and spikes. With `--report`, it records from the first loaded frame and the report gets p50, p95, p99 and max for CPU frame, GPU frame and each top-level marker, plus the five worst spikes with their slowest scope.
- `--budget` compares p95 against limits and counts as a `--fail-on budget` breach. Budgets for a game live in `project.mfproj` `perf.budgets`, so agents do not guess them.
- Every new `mfe` command takes `--json`, as `mfe anim` and `mfe sfx` already do. That becomes a rule in the agent guide.

### 3. Determinism and input record and replay

A bug becomes a file: record the input once, and any agent can replay it, watch it fail, fix it and watch it pass. Replays are exact on one machine and build; that is enough for repros and regression tests.

**What makes a run deterministic.** Replay mode sets all of these at once: `--fixed-fps` (60 unless the file says otherwise), `--sync-load`, physics `Deterministic = true`, and `--seed`. The seed feeds a `GameRandom` resource that engine code and game code draw from; an analyzer warns on `Random.Shared` and `new Random()` without a seed in game and engine assemblies (two engine files use them today). The ECS scheduler's fixed system order and its `SchedulerIsDeterministicAcrossWorkerCounts` test cover multithreading; jobs that reduce results must combine them in a fixed order, which phase 0 makes a rule.

**The `.mfinput` file.** JSON Lines: a header, then one event per line, keyed by fixed tick.

```json
{"format":1,"project":"MyGame","scene":"Assets/Scenes/Level.mfscene","fixedFps":60,"seed":1,"engine":"2.0.3","commit":"fe3f357"}
{"tick":30,"action":"move_right","strength":1}
{"tick":30,"action":"jump","pressed":true}
{"tick":34,"action":"jump","pressed":false}
{"tick":90,"hash":"9f2c41a07be3d118"}
```

- Recording (`--record-input <file>`, or F11 in a Debug build) taps the `InputRouter` after device mapping, so rebinding, UI clicks and gamepads replay too. Raw key, mouse and gamepad events are recorded alongside actions; actions are what agents write by hand.
- Replay (`--replay-input <file>`) injects each event through `Input.ParseInputEvent` at the start of its tick and ignores real devices. An agent can write a file from scratch to script a scenario, with `hold` sugar (`{"tick":30,"action":"jump","hold":4}`).

**State hash.** Each fixed tick, the engine hashes the simulation state (xxHash64) and the recorder writes it every N ticks (default 1, 16 bytes a tick). On ECS, the hash runs over the chunk columns of simulation components, which are contiguous and change-ticked, so unchanged chunks reuse their last hash. Before the ECS lands, it hashes `Node3D` and `Node2D` global transforms and physics body states. On replay, the first mismatch ends the run with exit code 5 and the report names the tick. `mfe replay bisect <file>` then dumps both states at that tick and names the first entity and component that differ.

**Uses.** Bug repros attached to issues; regression tests (a folder of `.mfinput` files with expected checks, run by `mfe test`); the ECS phases' "same behaviour as the node path" proof; later, networking rollback, which the ECS doc's open question flags.

### 4. Goldens and perf gates for games, and CI that does not flake

The engine's own render goldens and benchmarks stay as they are. 2.0 opens the same machinery to games and the Demo, and splits perf checks into what CI can gate and what only the M5 can.

**Scenario tests: `mfe test`.** A scenario is a small JSON file in a game's `Tests/Scenarios/`: scene, frames, optional `.mfinput`, screenshot frames, `--fail-on` set, expected checks and budgets. `mfe test` runs each through the run contract, compares screenshots with the render tests' comparer (moved from `Tests/MainframeEngine.RenderTests` into a shipped `MainframeEngine.Testing` assembly), writes diff PNGs, and emits JSON plus JUnit XML. `mfe test --update` re-records goldens per driver, as `just golden-update` does; the human check on changed PNGs stays.

- The Demo's `just demo-screenshots` becomes Demo scenarios with `lavapipe` goldens checked in CI, so a Demo regression fails a PR instead of waiting for someone to look.
- The showcase repo (Forest, Neon) and each game run their scenarios in their own CI against the engine submodule, which is the ECS doc's "any pixel change is a bug in the phase" made automatic.

**Perf gates split by what is stable where.**

| Signal | Stable on CI runners? | Where it gates |
| --- | --- | --- |
| Allocations (0 B per frame) | Yes | CI, every PR (as today) |
| Counters: draw calls, triangles, pipeline binds, entities, archetypes, chunks, GPU memory | Yes, exactly, on a fixed scene and replay | CI, every PR (`mfe test` scenario budgets) |
| Frame time, gross regressions (over 2×) | Roughly | CI, as a coarse guard only |
| Frame time and benchmark means within 10% | No | M5 only: `just bench` and `mfe perf` |

- `mfe perf <scenario>` runs a scenario N times on the local machine and compares p50 and p95 with a `perf-baseline.json` recorded on the M5, as `just bench` does for micro-benchmarks. The scaling doc's scale scene (the 454k-instance city plus 100k moving entities) and the ECS doc's phase gates (100k draw list in 600 µs, 1,000 walking characters in 1 ms) become `mfe perf` scenarios.
- Because CI cannot gate timings, the agent that opens a perf-sensitive PR runs `mfe perf` on the Mac and pastes the JSON summary into the PR, the same way goldens are inspected by hand today. A self-hosted M5 runner would remove that step (decision below).
- BenchmarkDotNet on .NET 11 works with `DisableParallelBuild` (testing.md); the scaling doc's "verify first" item is a one-line check, not a blocker.

### 5. A local debug API on the running game

The editor link becomes the debug link: the running game listens on loopback, speaks JSON-RPC beside the existing binary profiler stream, and serves the same `IInspectorSource` data as the in-game editor. `mfe debug` is its client, so any agent with a shell can use it.

**Transport.** Keep `FramedConnection` and the version handshake. Add `--debug-port <n>` (0 picks a free port; the port and a random token go in the run report and in `artifacts/run/debug.json`) so the game listens instead of dialling an editor. Add one message type, `Rpc`, carrying JSON-RPC 2.0 text; the binary messages (logs, profiler frames, music) stay for the editor until it is deleted.

**Methods** (names are proposals):

| Group | Methods |
| --- | --- |
| Run | `run.status`, `run.pause`, `run.resume`, `run.step {ticks}`, `run.timeScale`, `run.quit` |
| Inspect | `inspect.tree` (nodes now; the entity hierarchy after ECS phase 6), `inspect.find {name, type, component}`, `inspect.get {target}`, `inspect.set {target, field, value}` |
| ECS | `ecs.archetypes`, `ecs.query {with, without, limit}`, `ecs.systems` (schedule, order, last run time) |
| Input | `input.send {events}` (same schema as `.mfinput` lines) |
| Observe | `capture.screenshot {path}`, `log.tail {since}`, `profiler.summary {frames}`, `state.hash`, `report.snapshot` |
| Watch | `watch {target, fields}`: the game pushes changed values once per frame, at most 10 Hz, like the music watch today |

```bash
mfe run --scene Assets/Scenes/Level.mfscene --debug-port 0 --frames 0 &   # 0 = run until quit
mfe debug run.pause
mfe debug inspect.get Player --json
mfe debug inspect.set Player/CharacterBody3D.Velocity "[0,5,0]"
mfe debug run.step 30 && mfe debug capture.screenshot artifacts/run/after-jump.png
```

**One data source, three consumers.** The in-game editor doc defines `IInspectorSource` (nodes now, `EntityInspectorSource` from ECS phase 6) and already says the ECS doc's F12 Entities panel is that inspector. The debug API is the third consumer of the same source: values are read and written through `ExportPropertyInfo` for nodes and the ECS generator's per-field tables for components, so there is no reflection and it stays NativeAOT-clean. `inspect.set` on a component bumps its change tick, as the inspector does.

**Safety and cost.** The debug server ships in the same Debug-only assembly as the in-game editor, so Release exports carry no listener and no types. It binds to `127.0.0.1` only and needs the token. Its per-frame work is a poll of the socket and the watch list, held to 0 B by the allocation gate with a client attached, as the editor link's profiler stream is today.

### 6. A short agent guide, for the engine and for games

`AGENTS.md` is 508 lines and mostly a map of the source tree; every session pays for it and the "how do I check my change" answer is spread across it. 2.0 splits it.

- **Engine `AGENTS.md` (about 150 lines):** rules, then a "Verify a change" table (change type → the commands and what passing looks like), then pointers. The structure map moves to `docs/engine/architecture-overview.md`, which already exists. During the migration it carries the ECS doc's table of which subsystems are ECS and which are still nodes.
- **Game `AGENTS.md` in the `mfgame` template** (it has none today), plus `CLAUDE.md` importing it: how to run, test, replay and debug a game with `mfe`; the rules that break builds (`ContentFiles`, no `Random.Shared`, 0 B per frame, `.mf` extensions); where scenarios, goldens and budgets live.
- **One skill, `verify-game`**, beside `animate`: reproduce with a replay, fix, prove with `mfe test`, attach the report to the PR. The `mf-*` workflow plugin keeps owning start, plan and ship.

## How it fits the ECS, scaling and in-game editor plans

The tooling lands in front of the ECS phases that need it, because every ECS gate is a claim an agent has to prove: "goldens identical", "same state with 0, 1 and 9 workers", "100k draw list in 600 µs". Building the proof tools first makes each ECS phase cheaper to review.

| Step | What | Lands with | Why then |
| --- | --- | --- | --- |
| A0 | Run report, exit codes, `--fail-on`, `--screenshot-at`, `--timeout`, JSON log sink, timing summary, `mfe run`; `AGENTS.md` split | Before ECS phase 0, beside the scaling doc's "measure first" week | The phase 0 spike, the scale scene and the AOT smoke all report through it |
| A1 | `--seed`, `GameRandom` and its analyzer, state hash, `.mfinput` record and replay on the node path | ECS phase 0 | The scheduler determinism test and the facade phases compare state hashes instead of hand-written asserts |
| A2 | `mfe test` scenarios, `MainframeEngine.Testing`, Demo goldens in CI, counter budgets, `mfe perf` with the scale scene | ECS phase 1 | Phases 1 to 5 must keep Demo and showcase pixels and behaviour identical; this checks both on every PR |
| A3 | Debug link: `--debug-port`, JSON-RPC, `mfe debug`, run, input and observe methods, `inspect.*` over nodes | In-game editor phase 2 (`IInspectorSource`) | Same data source, built once; both ship in the Debug-only assembly |
| A4 | `ecs.*` methods, `EntityInspectorSource` in the debug API, entity-level `mfe replay bisect`, game `AGENTS.md` and the `verify-game` skill for systems | ECS phase 6 (gameplay API) | That is when games start writing systems, so the guide and template change then |

- **[ECS doc](ecs-migration.md).** Its risk "two models side by side confuse agents" is handled in `AGENTS.md`'s ECS status table (A0). Its F12 Entities panel, the in-game editor's inspector and this debug API share one `IInspectorSource`. The state hash reads chunk columns and change ticks, which phase 0 already builds.
- **Scaling doc.** Its step 1 (a scale scene measured headless and on the M5) is A2's first `mfe perf` scenario. Its cell coordinates (`WorldCell` plus offset) go into the state hash and the debug API's transform fields as two parts, so values round-trip exactly.
- **In-game editor doc.** Its Debug-only `MainframeEngine.InGameEditor` assembly becomes `MainframeEngine.DevTools` and holds both the editor UI and the debug server. Its "copy changes as a JSON patch for an agent" output uses the same field paths as `inspect.set`, so a patch made by hand can be replayed by an agent.

**Tracking:** one GitHub milestone, "Agent tooling", with one issue per step A0 to A4 (split further as each is planned), each linking this doc. An ADR (the next free number when the work starts) records the decision once approved. The 2.0 release ships when ECS phase 7 (node tree deleted) and A4 are both done (decided by the owner, 2026-12-21).

## Scenarios

- Given a scene whose script logs an error on frame 312, when it runs with `--fail-on error --report r.json`, then the
  process exits with code 2 and the report names frame 312 and the log line's file and line. Test:
  `RunReportFailsOnFirstError`.
- Given a recorded `.mfinput` and a seed, when the Demo replays it twice with `--fixed-fps 60` on one machine and
  build, then both runs produce the same state hash at every recorded tick and identical screenshots. Test:
  `ReplayIsRepeatable`.
- Given a replay whose simulation was changed, when it runs, then it exits with code 5 and the report names the first
  diverging tick. Test: `ReplayReportsFirstDivergence`.
- Given a Demo scenario with a lavapipe golden, when a change alters a pixel or raises the draw-call count over its
  budget, then `mfe test` fails in CI and writes a diff PNG. CI: the render-test job.
- Given a Debug game started with `--debug-port 0`, when an agent runs `mfe debug run.pause`, `inspect.set` and
  `capture.screenshot`, then the property changes, the frame is saved, and the frame allocates 0 B with the client
  attached. Test: `DebugLinkAllocatesNothing`.
- Given a Release export, when its files are listed, then no `MainframeEngine.DevTools` assembly or listener is
  present. CI: the export smoke.
- Given a game created with `dotnet new mfgame`, when an agent follows its `AGENTS.md`, then every command in it runs.
  CI: the template smoke.

## What 1.3 ships first

The 2.0 upgrade needs a recording of each 1.x game's behaviour made on 1.x, so a small slice of this design ships in 1.3,
on the node path, ahead of the rest:

- `--seed` and `GameRandom` (from A1), so a 1.x run can be repeated.
- `.mfinput` record and replay through `Input.ParseInputEvent` (from A1), one replay per scene.
- `--screenshot-at` (from A0), so the baseline has frames to compare.

The state hash, the run report, `mfe test` and the debug link are not needed for that baseline and wait for 2.0. The
file format written in 1.3 is `format: 1` as specified above, and 2.0 must keep reading it.

## Risks, decisions and open questions

The main risk is building tooling nobody's agents use; tying each step to the ECS gate it proves keeps it honest.

| Risk | Mitigation |
| --- | --- |
| Replays drift from hidden nondeterminism (wall-clock reads, unordered dictionaries, async loads) | Replay forces `--sync-load` and deterministic physics; the seed analyzer; `mfe replay bisect` names the first differing component, so drift is found, not guessed |
| The state hash costs frame time | Hash only changed chunks (change ticks); off unless recording or replaying; benchmark it in A1 |
| CI minutes are scarce | Scenarios run on lavapipe in the existing render-test job; timings stay local on the M5 |
| A debug listener ships in a game | Debug-only assembly, loopback bind, token; `mf-export` publishes Release, and a CI check fails an export that contains `MainframeEngine.DevTools` |
| Two inspectors drift apart | One `IInspectorSource`; the debug API's tests run the in-game editor's source tests |

**Decisions for the owner**

- [ ] Approve the six pieces and the A0 to A4 order tied to the ECS phases.
- [x] Slim the engine `AGENTS.md` to about 150 lines and move the structure map to `architecture-overview.md`.
- [ ] Merge the in-game editor and debug server into one Debug-only `MainframeEngine.DevTools` assembly.
- [ ] Self-hosted M5 runner for timing gates, or keep timings as a local step whose JSON is pasted into the PR.
- [x] Decided: 2.0 ships after ECS phase 7 (node tree deleted) and A4.

**Open questions**

- Should replays also capture audio-driven gameplay (beat-synced music events), or is that out of scope like real devices?
- Does any game need cross-machine replays (shared bug repros between the Mac and the 3070 Ti desktop)? That would need deterministic float paths in physics and is a much bigger job.
- Is an MCP wrapper over `mfe debug` worth having for agents that prefer tools to shell commands, once A3 ships?

### Sources

- ECS migration proposal: [`docs/proposals/ecs-migration.md`](ecs-migration.md)
- The [scaling](engine-scaling.md), [in-game editor](in-game-editor.md) and [upgrade-path](upgrade-path.md) proposals
- Repo at `fe3f357`: `GameHostOptions.cs`, `EditorLinkProtocol.cs`, `LogSinks.cs`, `docs/tools/testing.md`, `engine-lifecycle.md`, `making-games-without-the-editor.md`, `physics.md`, `justfile`
