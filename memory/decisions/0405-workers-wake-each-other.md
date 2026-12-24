# ADR 0405 — Job workers wake each other

- **Date:** 2026-12-24
- **Status:** accepted
- **Milestone:** ECS migration (issue #439), the open lead that small systems gain little from threads
- **Docs:** docs/engine/jobs.md#scheduler

## Context

Every `Schedule` and every finished job called `Monitor.PulseAll`, which wakes all workers one after the other, on the thread that calls. On the M5 with
nine workers that took the caller 12 µs per job, whatever its size, and the woken workers then queued for the lock. A job of 50 µs gained nothing from nine workers.

## Decision

- **Whoever schedules wakes one worker at most**, and none when one is already looking for a job. A worker that takes a job while more is left wakes
  two others first. So the wake-ups spread as a tree over the workers, and stop when the work runs out.
- **Each worker sleeps on its own event.** The scheduler knows who sleeps and wakes the one that lay down last, whose caches are the warmest.
- **A thread looks for work for 50 µs before it sleeps**, completers too: about what a sleep and a wake-up cost. Nothing spins when there are as many
  workers as processors, because it would keep a working thread off its core.
- **Events are set after the lock is released**, so that the woken worker does not run into it.

## Consequences

RESULTS

- Workers use a little more CPU time: up to 50 µs each after the last job.
- Spinning for 10 µs loses most of the gain when jobs come 30 µs apart (a 50 µs job: 1.6 times faster instead of 3.3); 200 µs is hardly better than 50 µs.
