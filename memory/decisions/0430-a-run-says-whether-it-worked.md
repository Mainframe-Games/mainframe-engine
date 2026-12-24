# ADR 0430 — A run says whether it worked

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/tools/run-reports.md, docs/proposals/agent-tooling.md

## Context

Agents build the engine and its games, and a run told them little: exit code 0 whatever was logged, coloured text to search, no frame times. The proposal's step A0 (#420) asks for a
report, exit codes and one command. It left some cases open.

## Decision

- **`RunSession` watches a run from outside the tree.** `GameHost` and `HeadlessHost` call it at five places, so it survives the removal of the nodes. Without its flags it does not exist.
- **A condition that cannot be measured is met.** No validation layers, no GPU times or a run shorter than the warm-up would otherwise pass without having checked anything.
- **A wrong command line is 64 and an unhandled exception 70** (BSD's `EX_USAGE` and `EX_SOFTWARE`). They were 2 and 1, which now mean a `--fail-on` condition and a failed start. `mfe run` uses the
  same codes, not `mfe`'s usual 2 for usage.
- **The game's own non-zero code wins over a condition;** a crash and the timeout win over both.
- **The timeout ends a hung process from a timer thread,** five seconds after it asked the main thread to quit. The report then has no timings, since the profiler's history belongs to the main thread.
- **Timings come from the profiler's history,** made long enough for the run, instead of a second recorder.
- **The JSON log is a lock-free ring** and drops entries when full. A lock allocates at its first contention, and waiting would change the timings.

## Consequences

- Scripts that tested for 1 after a crash or 2 after a wrong flag need the new codes.
- `perf.budgets` in `project.mfproj` waits for the scenarios of A2 (#422), where budgets belong to a scene; it would bump the project format for a single default now. The state hash and code 5 wait for A1 (#421).
- `--fail-on alloc` in a Debug build also finds what only Debug allocates.
