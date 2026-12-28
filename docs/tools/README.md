# Tools and debugging

The engine ships its own tools for looking inside a running game: edit mode on F9, the F12 developer overlay with its
profiler, the `mfe` command line that runs, tests and questions a game, gameplay recording to video, and crash reports that can be symbolicated. The engine itself is checked by unit tests,
render tests against golden images and allocation gates, and the Demo project has one scene for each feature.

## Pages

| Page | What it covers |
|---|---|
| [Developer overlay](dev-overlay.md) | The F12 overlay, its panels and screen gizmos |
| [Run reports](run-reports.md) | `mfe run`, exit codes, the JSON report and log: did a run work, without looking at it |
| [Scenario tests](scenario-tests.md) | `mfe test`: a game's scenes run and held against checks, counters and golden pictures |
| [Perf runs](perf-runs.md) | `mfe perf`: frame times against a recorded baseline, and the city of half a million pieces it times |
| [Debug link](debug-link.md) | `mfe debug`: hold a running game, step it, look at and change its entities, press its inputs |
| [Code reload](code-reload.md) | Changed C# in the running game: `reload.code`, `--watch-code` and `dotnet watch` |
| [Edit mode](edit-mode.md) | F9: fly around a running game, hold and step it, select what is in it, change it and keep it |
| [Shell of the developer tools](tool-shell.md) | What edit mode and Studio's DAW are built on: documents, menus, tooltips, messages, icons |
| [Frame profiler](profiler.md) | CPU and GPU markers, counters, spikes and trace export |
| [Gameplay recording](recording.md) | `--record`, recording through ffmpeg and the capture sidecar file |
| [Crash reporting](crash-reporting.md) | Crash reports for games and how to symbolicate them |
| [Testing](testing.md) | Unit tests, render tests and goldens, allocation gates and benchmarks |
| [Demo](demo.md) | The Demo game: one scene per engine feature |
| [Forest](forest.md) | The Forest showcase, now in the showcase repository |
| [Neon](neon.md) | The Neon showcase, now in the showcase repository |
| [Docs site](docs-site.md) | How this website is built from the repository's Markdown |

## `mfe`

The command-line tool behind `run`, `test`, `perf`, `debug` and `replay`; `mfe help` lists its commands. In this repository it is `just mfe …`, in a game `.mainframe/mfe …`, which the game's build
writes ([distribution](../export/distribution-nuget.md#the-command-line-tool)). A new game's `AGENTS.md` says when to use which.

## Planned

Proposals for work that is not built yet, or that records how a shipped feature was designed.

- [Demo project](../proposals/demo-project.md): the proposal the Demo was built from
- [Remove ImGui](../proposals/remove-imgui.md): how the overlay and gizmos moved to RmlUi and Vulkan
- [Agent-first tooling](../proposals/agent-tooling.md): how the run reports, scenarios, replays and debug link of 2.0 were designed
- [In-game edit mode](../proposals/in-game-editor.md): the proposal [edit mode](edit-mode.md) was built from
