# ADR 0435 — A new game knows how to check itself

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/export/distribution-nuget.md#the-command-line-tool, docs/tools/debug-link.md, docs/proposals/agent-tooling.md

## Context

Step A4 (#424). `mfe` could run, test, replay and debug a game, but only from an engine checkout, and a game made from the template said nothing about it to the agent that works on it.

## Decision

- **The engine package carries `mfe`,** as it carries `mf-export`. A .NET tool of its own would be one more package to publish and one more version to keep in step.
- **A build writes `.mainframe/mfe`.** It is one short command on every OS, it always is the version the game is built with, and it costs no lookup when it runs. A script in the template would lose its execute
  permission in the package, and would have to find the package cache each time.
- **The template has an `AGENTS.md`, a `verify-game` skill and two scenarios.** The guide says which command proves which kind of change; the engine's own documentation says the rest. `template-smoke` runs the first
  commands of the guide on a new game.
- **`ecs.systems` lists what a system touches.** With entities and systems, "who writes this?" is the question that finding a bug comes down to, and the plan of the schedules has the answer.
- **The renderer's places are not in the state hash.** They made a run without a window differ from one with, so a recording from a player could not be checked on a machine without a GPU.

## Consequences

- The package is 5 MB larger (56 MB), of which most is a fourth copy of the engine's assemblies beside those of the other tools.
- `mfe anim render` still needs an engine checkout.
- Recordings with hashes made before this do not match in scenes with meshes. No release had them.
