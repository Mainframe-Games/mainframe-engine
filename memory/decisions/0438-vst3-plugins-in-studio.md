# ADR 0438 — VST3 plugins come to Studio in 2.0, in the helper program

- **Date:** 2026-12-26
- **Status:** accepted
- **Docs:** docs/audio/studio-plugins.md

## Context

ADR 0425 left VST3 out of 2.0, to come with issue #391 after the release. On 2026-12-25 the owner asked to have it now: nothing it needs is missing, and the code exists in the editor repo at `ff679a88`.

## Decision

- **The code of the editor is moved, not rewritten:** `PluginRack`, the shared memory, the scanner and the C++ side. A chain is again a list of runs, built-in or VST3 (this replaces "a chain is an array of effects, run in place" of ADR 0425).
- **The VST 3 SDK stays a dependency,** at 3.8.1 (MIT since 3.8), of which only the hosting sources are built. The interfaces are a binary contract with every plugin: own headers for them would be a copy.
- **Plugins run in `mfplughost`,** in a process of its own for each song, render and scan. What a plugin does wrong does not reach the game.
- **What a computer has is the computer's,** not the project's: `~/.mainframe/plugins.json` has the scan and the added folders, for the window and `mfe music`.
- **Studio shows VST3 only when there is some,** so that who has none sees the same window as before.
- **Closing asks about knobs that were turned** in a plugin's own window. Only plugins whose window was opened are looked at, as some write another state each time.
- **Knobs reach the sound:** the host now passes a plugin's edits from its window on to its processor (`IComponentHandler`). The editor did not, which only worked with plugins that do that on their own.

## Ruled out

- **Plugins in the process of the game:** simpler and faster, but one bad plugin ends the game and an unsaved song.
- **Audio Units, VST2, CLAP:** nobody asked, and VST2 has no licence to be had.

## Consequences

- `mfplughost` is about 1 MB larger for each platform. It is still only in Debug builds of games with Studio.
- Plugin windows need code for each system, and exist for macOS.
