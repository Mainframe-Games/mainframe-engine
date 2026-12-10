---
summary: >-
  Jobs (#242, ADR 0293): an allocation-free parallel-for with handles and one dependency on one shared worker set;
  allocation gates now read the workers; navigation's async queries run as lanes on it.
---

# 2026-12-10: Job system

Branch `feature/job-system`. Plan: [Job system](../plans/2026-12-10-job-system.md).

## What changed

- `Src/Jobs`: static `Jobs` (`Schedule`, `Run`, `CompleteAll`, `WorkerCount`, `ThreadSlots`), `JobHandle`,
  `IJobChunk`, the internal `JobScheduler` (dedicated background workers, `ProcessorCount − 1` by default, 0 to 32; one
  dependency per job; the completer runs its chain's unclaimed chunks as thread index 0; failures logged, rethrown,
  dependents skipped; per-worker allocation totals). Profiler: a zone per job run per thread, `Jobs: wait`,
  `Jobs: scheduled`, "Job worker *k*" lanes.
- `project.mfproj` `jobs` section (`workers`), format 7 → 8 (empty step); `GameHost` and `HeadlessHost` apply it.
  `Engine.OnClose`, `HeadlessHost.Dispose` and `GameAssemblyLoader` call `Jobs.CompleteAll` first.
- Navigation: `NavigationQueryWorkers` has no threads; requests run as one job of `QueryWorkerCount` lanes with
  per-lane scratch, grown (with each request's path) on the main thread at submission.
- Allocation gates: the render host's (every scene, and the `GameHost` run) and the new unit gates add the job
  workers' bytes. New render-host `jobs` scene and `JobsTests`; `HeadlessRunsJobs`; `JobBenchmarks`.
- Docs: `docs/design/jobs.md` (the proposal moved there, with "Changes from the proposal"), `navigation.md`,
  `profiler.md`, `testing.md`, AGENTS.md, README, the landing page (a Jobs card, `cpu` icon). ADR 0293.

## Decisions

- Owner, at review: the proposal as written, its open questions keeping the recommended answers (no `Combine`, no
  struct job path, no `--job-workers` flag, navigation in this PR).
- [ADR 0293](../decisions/0293-job-system.md): static API, dedicated workers, one dependency, gates read the workers.
- Navigation request paths are sized at submission to the longest any request needed (found by the new worker gate).

## Dead ends

- A first render-host gate read `Jobs.Shared` at the window start: it created the scheduler there (672 B in 46
  scenes), then the `Jobs` type's static initialiser did (24 B). The gate now reads the workers' total without creating
  the scheduler, before the main thread's counter.
- Test namespace `MainframeEngine.Tests.Jobs` hid the `Jobs` class from all tests; the folder is `JobSystem/`.
- `--job short` and `just bench` both stop in BenchmarkDotNet (`GetRuntimeVersion not implemented for NotRecognized`)
  for every benchmark on the .NET 11 SDK: pre-existing.

## Verified

- `just build`, the Release `-warnaserror` build, `just format-check`, `just shaders-check`, `just workflow-check`,
  `just docs-build`.
- `just test`: 3996 passed, 5 skipped.
- `just test-render`: 254 passed (the first run failed 46 allocation gates on the gate bug above).
- Job unit tests 20 runs in a row green; the render-host jobs gate fails (21120 B) with an allocation injected in a
  worker chunk, so it bites on workers.
- Navigation suite: one unidentified failure in 23 runs (not reproduced in the next 18).

## Not verified

- `JobBenchmarks` numbers (BenchmarkDotNet broken, above); the cost of an empty job and wake-up latency are unmeasured.
- Windows and Linux: CI runs them.
- The Crowd game on the API (after a release, in the game repo), and contention with Jitter2's workers.

## State changes

- `memory/context/current-state.md` Known gotchas, add: "Allocation gates read the job workers too
  (`JobScheduler.WorkerAllocatedBytes`, `Jobs.WorkerAllocatedBytes`): work moved onto `Jobs` must not allocate on the
  workers either; a namespace named `Jobs` hides the `Jobs` class."
- `docs/milestones.md`: none (no row; game-pulled, ADR 0290).

## Next

- Release the engine; the Crowd game bumps `MainframeEngineVersion` and replaces its `JobPool` with `Jobs`.
- Fix BenchmarkDotNet on .NET 11, then record `JobBenchmarks` in `baseline.json` on the quiet machine.
