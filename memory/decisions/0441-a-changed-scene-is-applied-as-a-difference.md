# ADR 0441 — A changed scene is applied as a difference

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/assets/hot-reload.md, docs/proposals/upgrade-path.md

## Context

Step U2 (#431). Only UI files reloaded in a running game. For a scene, a model or a shader you started again, and lost the moment you wanted to look at. The parts existed (`ReloadInPlace`, `Texture2D.Reload`,
`Tr.Reload`), but nothing watched the files, and scenes, models and shaders had no such part.

## Decision

- **A scene file is compared with its own earlier version, not with the world.** The world differs from the file because the game ran. Only what the author changed is written, so a door that was opened stays open when a lamp
  is moved.
- **The two versions are spawned into a scratch world and compared there.** Components are then compared by the codecs that read and save them, and references between entities need no format of their own.
- **Names are the identity, then the place among the same kind.** Writing ids into files nobody asked us to touch is worse than a wrong match among nameless crates.
- **Objects keep their identity and get new content**, for models as for `.mfres`. The alternative, finding everyone who holds a mesh, cannot see what a game keeps in its own fields.
- **It is in `MainframeEngine.DevTools`**, found by name. A Release build has neither the watcher nor the code.
- **It is on in every Debug build**, without a flag, as UI reload was. A run that crossed a reload says so in its report.
- **A failure is a warning.** Editors save files half-way. The run goes on with the old version, and `reload.assets` gives the reason to who asks.
- **The source is copied to the output.** Reading from the source folder instead would let a Debug game see files that a build leaves out.

## Consequences

- `EntityScene` can change after it was loaded. Only DevTools does that.
- Shaders and their GPU entries have a version, which is compared where a pipeline is looked up.
- The tests reference DevTools under an extern alias, since it compiles the `.po` reader of `MainframeEngine.L10n` as well.
- Code reload (#435) is separate and can use the same place in the frame.
