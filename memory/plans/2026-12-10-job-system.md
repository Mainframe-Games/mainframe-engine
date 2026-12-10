# Plan: Job system

**Status:** done, see [log](../logs/2026-12-10-job-system.md)
**Docs:** [Jobs](../../docs/design/jobs.md) (the proposal, accepted 2026-12-10, moved there), ADR 0262,
`docs/design/navigation.md#async-queries-g310`, `docs/design/profiler.md`, `docs/design/testing.md`
**Started:** 2026-12-10

## Goal

Games schedule allocation-free parallel-for jobs on one shared engine worker set, with handles and dependencies, and
complete them later in the frame (#242). Navigation's async queries run on the same workers.

## Not in scope

- The proposal's non-goals: work stealing, priorities, long background work, Jitter2's pool, nested jobs, a struct job
  path, `JobHandle.Combine`, a `--job-workers` flag.
- Moving the Crowd game onto the API (the game repo does that after a release).

## Steps

- [x] 1. `Src/Jobs`: `JobScheduler` (table, workers, dependencies, faults, thread index, per-worker allocation totals),
  `Jobs`, `JobHandle`, `IJobChunk`, `JobMarkers`. Verified by: the proposal's scheduler scenarios in
  `Tests/MainframeEngine.Tests/Jobs/JobSchedulerTests.cs`, including `ScheduleAndCompleteAllocateNothing`.
- [x] 2. Profiler zones per (job, thread) run and the wait zone. Verified by: `JobsRecordZonesPerThread`.
- [x] 3. `jobs` section in `project.mfproj` (format 8), `JobsProjectSettings.ApplyTo`, applied by `GameHost` and
  `HeadlessHost`; `CompleteAll` before the tree is freed (`Engine.OnClose`, `HeadlessHost.Dispose`). Verified by:
  `ProjectSettingsTests.JobsSection*`, the format upgrade test, `HeadlessRunsJobs`.
- [x] 4. Render host: every scene's allocation gate adds the job workers' bytes; a `jobs` scene (chain scheduled in
  `OnPhysicsProcess`, completed in `OnProcess`, self-checked). Verified by: `JobsTests` in the render tests (gate 0 B).
- [x] 5. Navigation lanes on the shared workers; its threads removed; lane scratch grown at `Submit`. Verified by: the
  existing `NavigationAsyncQueryTests` (results and allocation gates) plus `QueriesRunOnSharedJobWorkers`.
- [x] 6. `docs/design/jobs.md` (from the proposal, with "Changes from the proposal"), `navigation.md`, `profiler.md`,
  `testing.md` links, AGENTS.md project structure, README and landing page lines, `JobsBenchmark`, an ADR through
  `mf-decide`. Verified by: `just workflow-check`, `just docs-build` if the site changed.
- [x] 7. Gates from `.agents/workflow.md`. Verified by: their output.

## Done when

- `Jobs.Schedule`/`Run`/`Complete` exist, and a warmed-up schedule-and-complete chain allocates 0 B on the caller and
  the workers (unit and render-host gates pass).
- A dependency edge is tested (`DependentStartsAfterItsDependency`).
- `jobs.workers` and `Jobs.WorkerCount` set the worker count; the default is `ProcessorCount − 1`, from 0 to 32.
- Job zones appear on worker lanes in the profiler (`JobsRecordZonesPerThread`).
- `docs/design/jobs.md` has the API, threading rules and an example; the ADR exists.
- Every gate passes, and a PR closes #242.

## Open questions

- None open: the owner accepted the proposal's recommended answers.
