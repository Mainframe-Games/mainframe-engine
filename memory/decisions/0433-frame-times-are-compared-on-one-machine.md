# ADR 0433 — Frame times are compared on one machine

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/tools/perf-runs.md, docs/proposals/agent-tooling.md, docs/proposals/engine-scaling.md

## Context

The second half of step A2 (#422). Counters gate in CI (ADR 0432); times cannot, because runners differ and are shared. The scaling targets speak of a city of 454,000 static pieces and
100,000 moving entities, which no scene had.

## Decision

- **`mfe perf` compares a scenario with a baseline of the same device.** The file has a part for each, so the M5 and the desktop GPU both have theirs, and a machine without one gets times and no verdict.
- **The median of five runs, each a process of its own.** Within one process the JIT, the caches and the heap are the same for all frames, and the differences between runs are what a second look at a change shows.
- **p50 and p95, each on its own.** A change that makes the usual frame faster and the worst ones slower is slower.
- **10% and 0.05 ms.** The share is `just bench`'s; without the floor, a frame of 0.2 ms fails on the clock.
- **The scale scene is a game, `Examples/Scale`,** built by code from a few numbers in its scene. A scene file of half a million entities would time the reader, and the Demo's nav bar is for people.
- **No characters in it.** 1,000 walking characters are a target of their own, and `LocomotionCrowdBenchmarks` times them.

## Consequences

- The M5's baseline has to be recorded on a quiet Mac, and again when a change is meant to move it.
- The game keeps nothing that a player needs: no audio, UI or physics. What those cost beside the city is not measured.
