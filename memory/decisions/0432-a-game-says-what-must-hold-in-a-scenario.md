# ADR 0432 — A game says what must hold in a scenario

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/tools/scenario-tests.md, docs/tools/run-reports.md, docs/proposals/agent-tooling.md

## Context

Step A2 of the agent tooling (#422): what the engine's render tests do for the engine, for games. CI ran every Demo scene for ten frames and only looked for errors: a scene that drew nothing passed.

## Decision

- **A scenario is a JSON file, one per run,** `Tests/Scenarios/<name>.mfscenario.json`. It becomes a command line of `mfe run`; what it adds is the judgement afterwards. No second way to run a game.
- **An unknown field is an error.** A misspelt `counters` would otherwise pass for good.
- **Counters are upper limits.** What disappears is seen in the picture; what grows is not.
- **Limits live in the scenario.** The proposal had `perf.budgets` in `project.mfproj`: a limit means something only for one scene, frame count and seed.
- **Goldens are per driver, and a driver without them is a note.** Otherwise `mfe test` fails for everybody whose GPU is not the one of the goldens. CI uses `--require-goldens`.
- **`MainframeEngine.Testing` is a library beside the tools,** with the comparer that the render tests had and `mfe upgrade baseline` had again. No package yet: neither is `mfe`.
- **Scenarios run one after another.** Three at a time on four cores saved a fifth: starting a scene on lavapipe already uses all of them.

## Consequences

- Every Demo scene has a picture that gates: 22 of 23 repeat to the last bit on lavapipe, in two runs and under load. The Music scene shows the audio device's levels and has none.
- A change to what a Demo scene shows needs new goldens, recorded on lavapipe (`just goldens-from-ci`).
- `docs/images/demo` stays apart from the goldens: those are taken later in the scene and at the README's size.
