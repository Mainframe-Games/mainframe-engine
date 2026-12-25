# ADR 0429 — Studio is one package that only Debug builds take anything from

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/audio/daw.md, docs/export/distribution-nuget.md

## Context

Studio is opt-in per game, as one NuGet package `MainframeEngine.Studio` (the owner's decision in the proposal, issue #389). A release must have none of it. NuGet has no reference that depends on the configuration of the project: what is in `lib/`
and `runtimes/` goes into every build and publish.

## Decision

- **The package has no `lib/` and no `runtimes/`.** Its assemblies and the helper are in `mainframe/studio/`, and `buildTransitive/MainframeEngine.Studio.targets` adds them under the conditions that `MainframeEngine.DevTools` has: the
  executable, in Debug, not an export, not NativeAOT.
- **Studio's window packs it**, with the library in it. The library's project has another package id (`MainframeEngine.Studio.Core`, never packed), because NuGet tells projects apart by it.
- **`.mainframe/mfe` names the helper** in `MAINFRAME_PLUGIN_HOST`, unless it is set. The engine's package, which has `mfe`, does not carry the helper: only games with Studio write `.ogg` files with it.
- **Songs are editor-only content**, like `Assets/Video`: `ContentPaths.IsEditorOnly` and the build leave `.mfsong` out.
- **`mfe add studio` edits the project files as text**, so comments and layout stay.

## Ruled out

- **A `Condition` on the `PackageReference`:** every game would have to write it, and restore results would differ between configurations.
- **Two packages**, for songs and for the window: the owner decided on one.
- **A warning in Release that the package does nothing:** games build with warnings as errors.
