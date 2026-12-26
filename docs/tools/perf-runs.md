# Perf runs

**Status:** ✅ shipped on `2.0` (step A2 of [Agent-first tooling](../proposals/agent-tooling.md),
[ADR 0433](../../memory/decisions/0433-frame-times-are-compared-on-one-machine.md))

## Purpose

`mfe perf` answers "did this change make the game slower?": it runs a [scenario](scenario-tests.md) several times and compares the frame times with the ones recorded on the same machine.

```bash
mfe perf city --update     # before the change: record
mfe perf city              # after it: compare
```

```
city: slower, on Apple M5
  cpu p50 ms    3.10  was    2.71   +14.4%  slower  (runs 3.05 to 3.18)
  cpu p95 ms    3.52  was    3.31    +6.3%  same  (runs 3.41 to 3.90)
  gpu p50 ms    5.02  was    5.00    +0.4%  same  (runs 4.98 to 5.07)
  gpu p95 ms    5.40  was    5.38    +0.4%  same  (runs 5.33 to 5.61)
```

[Benchmarks](testing.md#benchmarks) time one piece of the engine; this times whole frames of a game. [`mfe run`](run-reports.md) says what a frame spent its time in.

## The verdict

- Each scenario runs five times (`--runs`) in Release, without VSync, pictures or budgets. The median of the runs counts, so one that was disturbed does not.
- `slower` and `faster` are differences of more than 10% (`--tolerance`) and 0.05 ms, in the p50 or p95 of the CPU or the GPU. One metric that is slower makes the scenario slower, whatever the others say.
- `noBaseline`: nothing was recorded on this device, or it was of another configuration or number of frames.
- `failed`: a run ended with an error.

The exit code is 1 for `slower` and `failed`, 0 otherwise. `--json` prints the verdict with every run's times; `artifacts/perf/` has it as `perf.json`, and the report of each run.

Close other programs, plug the machine in and keep its display awake. CI does not run it: a shared machine's times vary by more than what is looked for.

## The baseline

`Tests/Scenarios/perf-baseline.json` has a part for each device, by the GPU's name, or the processor's for a headless scenario. `--update` replaces the named scenarios on this machine's
device and leaves the rest. Without a name, `mfe perf` runs the scenarios that have a baseline.

For this repository the baseline is the M5 MacBook's. A pull request that should make something faster, or could make it slower, has the output of `mfe perf` in its description.

On that Mac `city` and `city_headless` repeat within 10%. `city_gpu_culling` does not: of three passes in a row, one had a p50 10.9% higher and one a p95 10.6% lower. Run it again before believing a
verdict on it.

## The scale scene

`Examples/Scale` is a game that is only there to be timed: a city of 4 × 4 km with 454,400 walls, roofs, trees and lamps, and 100,000 pedestrians who walk round its blocks, each an
entity of its own. The camera flies along a street and sees 1.5 km of it. The numbers are those of the [scaling targets](../proposals/engine-scaling.md); `CityPlan` in
`Assets/Scenes/city.mfscene` has them.

| Scenario | What it times |
|---|---|
| `city` | everything, with the culling on the CPU |
| `city_gpu_culling` | the same with [`RenderServer.GpuCulling`](../rendering/gpu-scene.md) |
| `city_occlusion` | with [`RenderServer.OcclusionCulling`](../rendering/gpu-scene.md#occlusion) besides |
| `city_headless` | systems and transforms, without a renderer |

```bash
just mfe perf --project Examples/Scale
```

`Assets/Scenes/streamed_city.mfscene` flies through a longer city in cells. It is not a scenario, because a fixed frame time loads the cells on the main thread:
[World streaming](../engine/world-streaming.md#measured) says how to run it. `Assets/Scenes/land.mfscene` flies over 8 km of generated alps in the same way ([Worlds of tiles](../worlds/terrain-worlds.md#measured)).

CI runs `city_headless` as a test, so the city keeps building.

`Examples/Beach` has scenarios to time as well: [simulated water](../proposals/beach-simulation-demo.md) in 256 and 512 cells a side, on a plain slope (`slope_256`, `slope_512`) and on a beach with waves (`beach_256`, `beach_512`). The passes named
"Water ..." under `gpuPasses` of a report are its cost.

## How it works

| Type | Source | Role |
|---|---|---|
| `PerfCommand` | [PerfCommand.cs](../../Tools/MainframeEngine.Cli/PerfCommand.cs) | `mfe perf`: each run is a process of its own |
| `PerfJudge`, `PerfResults` | [PerfJudge.cs](../../Tools/MainframeEngine.Testing/PerfJudge.cs) | The medians, the comparison and the JSON |
| `PerfBaseline` | [PerfBaseline.cs](../../Tools/MainframeEngine.Testing/PerfBaseline.cs) | The file |
| `City` | [City.cs](../../Examples/Scale/Scale/Src/City.cs) | The scale scene |

Tests: `PerfTests` in `Tests/MainframeEngine.Tests/Runs`.
