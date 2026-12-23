# ADR 0345 — Walkers step their feet on the workers

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/animation/animation.md#crowds-g1g2d

## Context

Issue #367 wants 1,000 procedural walkers in 1 ms on the M5. After ADR 0333 a third of the frame was left on the main thread, mostly the ground rays of
the feet: up to five a walker and frame. ADR 0333 kept them there because they raise signals and because Jitter2's queries share their filters. On Jolt a
single ray costs twice what it does on Jitter2, so the crowd was 21 % slower there.

## Decision

- **The feet are a job of their own** between the body's motion and the pose maths, for the whole crowd, 8 walkers a chunk.
- **`FootPlanted` and `Stopped` wait** until the job is done and are raised on the main thread, walker by walker. This is so for a walker on its own
  too, so `UseJobs` changes nothing. A handler that turns the body has an effect on the feet from the next frame on, not from the other foot on.
- **Only where queries may run on several threads:** `PhysicsBackend3D.ConcurrentQueries`, true for Jolt. The main thread reads the transforms and
  flushes the physics space first, after which both are only read. The property goes with Jitter2.

## Alternatives

- **Collect the rays of all walkers and cast them in one batch.** The rays of a foot depend on each other (the landing, then its heel and toe, then the
  search for the tread), so the step would become several passes over saved state.

## Consequences

- In the cloud (4 threads) 1,000 walkers on Jolt went from 3.59 to 3.08 ms, on Jitter2 they stay at 3.15 ms.
- The public query API stays for the main thread only.
