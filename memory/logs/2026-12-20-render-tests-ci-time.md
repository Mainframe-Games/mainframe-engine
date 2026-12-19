---
summary: >-
  CI's lavapipe render tests set every PR's wall time (~18 min a shard). Frames rasterised on the CPU are the cost, and
  allocation gates were 58% of them: on a CPU device a gate now measures at most 60 frames, and the suite runs in eight
  shards instead of three.
---

# 2026-12-20: CI render tests in less time

Branch `fix/render-tests-time`. Small change, no plan.

## Measured

CI run 50479304249 (PR #315, 2026-12-19), from the `render-tests-N` artifacts (each test's `.trx` duration, each host's
`result.json` and `host.log`):

- Test steps of 631, 771 and 909 s (2311 s in all, 316 tests, 393 host runs, 29,462 frames); each job ~2.5 min more to
  set up and build. Wall time of the slowest shard: 17.8 min.
- Start-up is not the cost: a host reaches its UI ~0.6 s after launch (~1.1 s for `--alloc` runs, no tiered JIT);
  tests rendering ≤ 12 frames take a median 1.65 s a host.
- Frames are: engine CPU 0.5 ms a frame, lavapipe 17 ms (one multimesh) to 490 ms (50k instances) at 320×240 with
  validation off (the `--perf-on-cpu` results). Resolution is already 320×240 there; the heavy scenes are bound by
  vertices and shadow passes, which a smaller window does not shrink, and a new size changes every lavapipe golden.
- The 58 allocation gates rendered 17,168 of the 29,462 frames (995 s of tests), most of them 240-450 measured frames
  after a 60-240 frame warm-up.

## What changed

- `HostOptions.CpuAllocationMeasuredFrames` (60): on a CPU device `RenderTestGame` and `GameHostRun` measure at most
  that many frames of an `--alloc` window and quit after it; the warm-up is untouched. A GPU device (moltenvk, the local
  `just test-render`) measures every test's whole window. No golden changes: no allocation run captures frames.
- `Gates.AssertAllocationWindow(result, measured)` replaces the 58 `Assert.Equal(measured, x.MeasuredFrames)`;
  failure messages quote the measured window.
- `ci.yml`: eight render-test shards, balanced by class on the run's timings less the shorter windows (~240 s each);
  `TreeTests` (~330 s alone) is split by method across shards 2 and 3 (a new method lands in 3); the eighth is still the
  catch-all. The owner asked for faster than the ~10.5 min four shards would give; each job's ~2.5 min of set-up and
  build is now the floor.
- `ci.yml`, asked for next by the owner: the benchmark allocation check left `build-test (ubuntu)` for its own
  `bench-allocations` job (it ran ~283 s after the unit tests' ~274 s), and `template` runs its three independent smoke
  runs (`project`, `package`, `demo`, ~3-4 min each) as a matrix instead of in series (~10 min).
- `docs/design/testing.md` (allocation gate, benchmarks), `docs/design/build-and-platforms.md` (jobs).

## Learned

- Lavapipe's frame cost is almost all rasterisation: the engine's own CPU work is under 1 ms a frame there, so engine
  CPU optimisations do not speed up CI; fewer frames or more runners do.
- The repository is public, so standard runners cost no minutes; more shards cost only each job's ~2.5 min set-up.
- Before this change `build-test (ubuntu)` (~12 min: unit tests, then benchmark allocations) and `template` (~10 min:
  three smoke runs in series) were the next-slowest jobs; their parts were independent and are now parallel jobs.

## Still open

- Measured after: (filled from the PR's CI run).
- An allocation that recurs with a period longer than 60 frames (a camera lap, streaming turns) is now caught on the
  local moltenvk run only.

## State changes

None.
