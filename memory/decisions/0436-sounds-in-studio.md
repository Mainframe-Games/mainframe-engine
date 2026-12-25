# ADR 0436 — Studio edits a copy of a sound, and finds the tones of a hit one after the other

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/audio/daw.md#sounds, docs/audio/impacts.md#from-a-recording

## Context

Impacts and granular sounds are plain resources (`.mfres`) that the game plays (ADR 0315). Issue #407 asks for views in Studio to make them, and for the tones of an object from a recording.

## Decision

- **A sound opens in place of the song**, which stays open behind it. It is not a pane of the song: neither needs the other.
- **Studio edits a copy.** It reads the file past the resource cache and writes only the file. What the game holds takes over a saved file by hot reload, as it does with any other writer. Each step to undo is the text of the file before and
  after, so all fields of the resources are covered without code for each.
- **The tones are found one after the other** (`ModeFit`): the strongest peak of the spectrum, the damped sine near it that takes the most energy, and again with the rest. After each, those close to it are matched anew, because two tones
  a few Hz apart are first taken for one. It is some hundred lines of plain C# in the library, so `mfe sfx fit` does it without a window.

## Ruled out

- **Editing the cached resource:** a change that is not saved would be heard in the game, and stay after "Don't Save".
- **Linear prediction or ESPRIT** for the tones: they need a linear algebra package or our own eigenvalue solver, and the number of tones beforehand.
