---
summary: >-
  CI's Linux build-test runs the benchmarks on a short job and fails when one that is 0 B in baseline.json allocates
  (`--allocations-only`, `just bench-allocations`); also fixes `just bench`, which crashed on .NET 11 since #220.
---

# 2026-12-10: Benchmark allocations in CI

Branch `fix/bench-allocations-ci`. Small fix, no plan.

## What changed

- `BenchmarkHost`: `--allocations-only` runs a short job (1 launch, 3 warm-ups, 3 iterations of 100 ms) and fails only
  when a benchmark that is 0 B in `baseline.json` allocates; timings are printed, not checked.
- `BenchmarkHost`: `ConfigOptions.DisableParallelBuild`. BenchmarkDotNet 0.15.8 (the newest stable) has no version
  entry for .NET 11 and threw `GetRuntimeVersion not implemented for NotRecognized` while deciding on parallel builds,
  so every `just bench` run crashed since the move to .NET 11 (#220).
- `just bench-allocations`; a `Benchmark allocations` step in `ci.yml` (`build-test`, ubuntu only).
- Docs: `docs/design/testing.md#benchmarks`, the `build-test` row in `docs/design/build-and-platforms.md`, `AGENTS.md`.

## Decisions

- Only 0 B → more fails in CI. The byte counts of benchmarks that allocate by design drift with the runtime
  (`SwitchLocale` +213 B of 1.4 MB, `SceneSaveLoadRoundTrip1k` +215 B of 4 MB against the .NET 10 baseline), and the
  rule that matters across machines is that per-frame code allocates nothing. `just bench` still checks exact bytes.
- The short job is set on the host's own job: BenchmarkDotNet's `--job short` replaces the toolchain that builds from
  the recorded project file.
- A step in the existing Linux `build-test` job, not a new job: no extra checkout, restore and build.

## Dead ends

- `--job short` on the command line: same crash, and it drops the known-project toolchain.
- `CoreRuntime.CreateForNewVersion` for the job's runtime: its moniker is still `NotRecognized`, same crash.

## Verified

- Full `just bench-allocations` on macOS: passes, 212 s (68 checked, 33 `NEW`); with the default 500 ms iterations it
  took 777 s.
- An injected `new byte[16]` in `CameraBenchmarks.Node3DModelMatrix` fails the check (`0 → 40 B`, exit 1); reverted.
- `dotnet format --verify-no-changes` on the benchmarks, `actionlint`, `just workflow-check`.

## Not verified

- The run time on the ubuntu runner: this PR's CI run shows it.
- `just bench` timing comparisons on a quiet machine (the fix only touches the build partitioning).

## State changes

- None.

## Next

- Re-record `baseline.json` on the baseline machine (quiet): it dates from .NET 10 (2026-10-27) and lacks 33
  benchmarks, which the allocation check skips until then.
