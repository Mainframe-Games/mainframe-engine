# ADR 0425 — Studio's core moves into the engine repository

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/audio/studio.md, docs/proposals/studio-package.md

## Context

The music editor was part of `mainframe-editor`, which is being phased out. The owner decided on 2026-12-21 that it becomes the package `MainframeEngine.Studio`, moved and not rewritten, without VST3 in 2.0. Its code still used ZzFX, which the engine removed (ADR 0304), and a chain of effects built around plugins in another process.

## Decision

- **`MainframeEngine.Studio` has no window:** the song model, engine, synth, effects, render, bake, MIDI and the client of the helper program. The view comes in an assembly of its own.
- **The files are copied** from the editor repo at `ff679a88`. Squash merges keep no history, so the commit is named here instead.
- **The plugin rack and its shared memory stay behind,** also in the interface to the helper. A chain is an array of effects, run in place. VST3 comes back with issue 391.
- **Songs keep what is not played.** Plugins, their state and ZzFX lines are written back unchanged; the track is silent and says why. A bake with such a stem fails, since it would replace a good stem with silence.
- **A new track has the wavetable synth.**

## Ruled out

- **Playing old ZzFX lines** through a small copy of it: the owner does not want ZzFX, and two songs of the Demo are all that use it.
- **`git filter-repo`** to bring the history: it is lost at the squash merge.

## Consequences

- The Demo's two songs need a new sound for each track before they can be baked again. Their baked files still play.
- The helper `mfplughost` is a CMake build of its own. In `Native/CMakeLists.txt` it would make every library's lock entry stale.
- The editor keeps its own copy until it is archived.
