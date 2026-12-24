# ADR 0431 — A replay says where it differs

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/input/input-replay.md, docs/tools/run-reports.md, docs/proposals/agent-tooling.md

## Context

Step A1 of the agent tooling (#421): recordings hold a hash of the simulation state, a replay that does something else ends with exit code 5, and a command names the first entity and
component that differ. The nodes are gone, so the hash is over the world's chunks from the start.

## Decision

- **Every component counts, unless it says otherwise** (`[NoStateHash]`). A list of "simulation components" would be out of date with the next one somebody adds. In a run with a fixed update rate
  everything repeats, also what only shows: all 23 scenes of the Demo gave the same hashes in two processes without a single exception.
- **The hash is taken before a step, once a tick,** where `--watch-out` writes its values: the main thread has the world to itself and the events of the tick are not in yet.
- **Only runs with `--fixed-fps` record hashes.** A replay has a fixed update rate; a recording in real time would never match.
- **A divergence is a warning; `--fail-on divergence` makes it exit code 5.** The proposal ended every such run. But the first use of a recording is a bug: once it is fixed, the replay must differ, and it has to
  run on to show the fix.
- **`--record-input` and `--replay-input` go together now:** the new file has the old events and this run's hashes. Scripts written by hand get hashes that way, and a change made on purpose gets new ones.
- **`mfe replay bisect` compares two runs, not a run with the file.** The file has hashes and no state. Two runs of one build find what does not repeat; `--against` another checkout finds what a change did.
- **Our own xxHash64.** `System.IO.Hashing` would be a new package for sixty lines.
- **Which bytes count comes from reflection over the fields,** once per type, rather than from the generator: components of a game that are not saved in scenes have no generated schema.

## Consequences

- State outside of components (resources, `Local`s, the physics engine's caches) is seen only when it reaches a component, a tick or more later.
- A hash is for one build on one machine. Files in a repository that must stay green across changes compare screenshots and checks (#422), not hashes.
