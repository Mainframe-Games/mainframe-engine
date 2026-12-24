# Scenario tests

**Status:** ✅ shipped on `2.0` (step A2 of [Agent-first tooling](../proposals/agent-tooling.md),
[ADR 0432](../../memory/decisions/0432-a-game-says-what-must-hold-in-a-scenario.md))

## Purpose

A scenario says how to run a game and what must hold: no errors, checks the game makes, the most draw calls, pictures that look like the ones somebody looked at.
`mfe test` runs all of a game's scenarios, so a change that breaks a scene is found by a command and not by a person who opens it.

```bash
mfe test                        # every scenario of the project
mfe test "physics_*" menu       # only these
mfe test menu --update          # its pictures become the goldens
```

```
ok      basic_3d                       13.7 s
FAILED  ui                              9.4 s
        frame-000060.png: 5211 pixels (0.565% > 0.5%) differ from the golden by more than ±4, at most by 97. See …/ui/screenshots/frame-000060.diff.png
        UI draws: 61, over the limit of 53.
2 scenarios, 1 failed, 23 s on Apple M5 (moltenvk): /game/artifacts/test/results.json
```

In this repository: `just mfe test --project Examples/Demo`. `mfe test help` lists the options.

## The file

`Tests/Scenarios/<name>.mfscenario.json` in the project:

```json
{
  "format": 1,
  "scene": "Assets/Scenes/level.mfscene",
  "frames": 600,
  "replayInput": "walk-to-exit.mfinput",
  "screenshots": [60, 600],
  "checks": ["reached the exit"],
  "counters": { "Draw calls": 400, "Entities": 2500 }
}
```

| Field | Meaning | Default |
|---|---|---|
| `description` | what it is there to catch, for people | |
| `scene` | the start scene | the project's main scene, or the replay's |
| `frames` | updates to run | 60 |
| `seed` | the [`GameRandom`](../input/input-replay.md) seed | 1, or the replay's |
| `replayInput` | an [`.mfinput`](../input/input-replay.md) file, relative to the scenario's | none, at 60 updates a second |
| `screenshots` | frames whose picture must be the golden's | none |
| `tolerance` | `channel`: how far a channel may be off; `percent`: how many of the pixels may be further off | 4 and 0.5, as the render tests |
| `failOn` | the [conditions](run-reports.md#flags-of-the-game) that end the run | `error`, `check` |
| `checks` | names of [`RunReport.Check`](run-reports.md#checks-and-values) that must have run and held | none |
| `counters` | the most a [counter](run-reports.md#the-report) may reach in any frame | none |
| `budget` | p95 frame times in ms, `cpu` and `gpu` | none |
| `headless` | no window, GPU or pictures | false |
| `arguments` | the game's own arguments | none |

A field that is not in this list is an error, so a typo does not switch a check off.

- **Counters** repeat exactly for a fixed scene, seed and frame count, so they can be tight and gate in CI: draw calls, triangles, entities, bodies. Triangles depend
  on the size of the window through the levels of detail, and `GPU memory used` on the driver: leave those room, or out.
- **Frame times** do not repeat on a shared CI machine. A `budget` there only catches gross mistakes: give it twice what you expect. [`mfe perf`](perf-runs.md) compares them on a machine of your own.

## Goldens

A picture is compared with `Tests/Scenarios/Goldens/<driver>/<scenario>/frame-000060.png`. Drivers round differently, so each has its own folder: `moltenvk`
on a Mac, `lavapipe` on CI. A driver without goldens is a note in the output, not a failure, so a scenario is useful on any machine; CI passes
`--require-goldens`, which makes it one.

`--update` records the pictures of this machine's driver and says which are new or changed. **Look at each before committing it**: from then on it is what is right.
A run that failed records nothing, and a picture that still fits its golden is left alone.

For a driver you do not have, take them from a CI run that uploads `new-goldens/`: it has the pictures that differ or have no golden, laid out as the goldens' folder. For the Demo,
`just goldens-from-ci <run-id>` copies them.

A picture repeats only when nothing in it follows real time. The Demo's Music scene shows the levels of the audio device, so its scenario has no picture.

## Results

`artifacts/test/` (or `--out <dir>`):

| File | What it has |
|---|---|
| `results.json` | `passed`, `device`, and for each scenario `failures` and `notes` (sentences), `pictures` (status, paths, share of differing pixels) and `counters` (maximum and limit). `--json` prints it |
| `junit.xml` | the same for CI services |
| `<scenario>/` | what [`mfe run`](run-reports.md#mfe-run) writes: `report.json`, `log.jsonl`, `console.txt`, `screenshots/`. Beside a picture that differs: `.expected.png`, and `.diff.png` with the differing pixels in red |
| `new-goldens/<driver>/` | see [Goldens](#goldens) |

Exit codes: 0 all passed, 1 one did not, 2 a wrong command line or scenario file, 65 the game does not build.

## How it works

| Type | Source | Role |
|---|---|---|
| `Scenario` | [Scenario.cs](../../Tools/MainframeEngine.Testing/Scenario.cs) | The file |
| `ScenarioJudge` | [ScenarioJudge.cs](../../Tools/MainframeEngine.Testing/ScenarioJudge.cs) | Holds a [run report](run-reports.md) and its pictures against the scenario |
| `GoldenImage`, `ImageComparison` | [GoldenImage.cs](../../Tools/MainframeEngine.Testing/GoldenImage.cs), [ImageComparison.cs](../../Tools/MainframeEngine.Testing/ImageComparison.cs) | The comparison, also of the engine's [render tests](testing.md) and `mfe upgrade baseline` |
| `ScenarioResults` | [ScenarioResults.cs](../../Tools/MainframeEngine.Testing/ScenarioResults.cs) | `results.json` and `junit.xml` |
| `TestCommand` | [TestCommand.cs](../../Tools/MainframeEngine.Cli/TestCommand.cs) | `mfe test`: one process for each scenario, one after another |

Tests: `ScenarioTests` in `Tests/MainframeEngine.Tests/Runs`. The Demo's scenarios run on every pull request ([Demo](demo.md#tests-and-ci)).
