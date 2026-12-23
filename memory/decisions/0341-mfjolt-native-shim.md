# ADR 0341 — `mfjolt`, the in-house native shim over Jolt Physics

- **Date:** 2026-12-23
- **Status:** accepted
- **Milestone:** Jolt J0 (issue #392)
- **Docs:** docs/proposals/jolt-physics.md, docs/physics/physics.md#jolt, docs/export/natives.md

## Context

ADR 0313 decided that 3D physics moves from Jitter2 to Jolt through a shim of our own. J0 builds the first piece of it: bodies, steps, poses and
rays, on the engine's job workers, and the benchmarks that put both libraries side by side.

## Decision

- **Library:** `Native/Jolt` builds `mfjolt` like the other shims: Jolt 5.7.0 as a submodule, static and hidden, behind the C ABI in
  `include/mfjolt.h`. Bodies, poses and rays cross it in arrays; ids are `uint`s; vectors go by pointer, never by value (a `Vector3` argument
  has a different calling convention per platform). While the ABI's major version is 0, the engine asks for exactly its own.
- **Build:** cross-platform deterministic, on x64 SSE4.2 and nothing newer. AVX2 and link-time optimisation made no difference that could be
  measured on a heap of 10,000 bodies. Jolt's sources are listed by our CMake file, because its own sets flags for the whole tree.
- **Threads:** the proposal handed each of Jolt's jobs to managed code and back. Instead the shim has a job system of its own (`shim/job_system`,
  a lock-free queue), and the engine schedules one job per worker for a step: each calls `mfjolt_work` and stays in the library until the step
  is over. There is one pool, no crossing per job, and no callback into managed code. The step waits for no worker: with none free the caller
  does it all through Jolt's barrier.
- **Layers:** the proposal put layer and mask into a 64-bit object layer. Jolt also derives the search tree of a body (still, moving, sensor)
  from the object layer, and that needs two more bits. So the object layer is the number of a (layer, mask) pair in a table of the world, with
  the kind in its low bits.
- **Managed side:** `Src/Physics/3D/Jolt/`: `MfJolt` (the ABI), `JoltShape`, `JoltWorld`; internal. `PhysicsSpace3D` stays on Jitter2 until J5.
- **Determinism is a constant in the tests:** `mfjolt_smoke` and `JoltWorldTests` compare the state after a heap has fallen with one number, on
  every platform and for 0, 1 and more workers. A new version of Jolt may change the number; a compiler or a worker count may not.

## Ruled out

- **Jolt's own thread pool** beside the engine's: two pools on one machine's cores.
- **An unmanaged callback per job:** two crossings for each of a step's jobs, and a managed frame under native code on the workers.

## Consequences

- Workers that help with a step spin for some microseconds between its jobs and then sleep; they take no other job until the step is over.
- Adding the component changes `Native/CMakeLists.txt`, an input of every component, so every native binary is refreshed with it.
- Jitter2 and Jolt are compared by `JoltComparisonBenchmarks`, below the nodes, so what is measured is the libraries.
