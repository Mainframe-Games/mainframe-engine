# ADR 0317 — An in-game edit mode in the engine package, on RmlUi, in Debug builds only

- **Date:** 2026-12-21
- **Status:** accepted (direction approved by the owner; each phase lands with its gates)
- **Docs:** docs/design/future/in-game-editor.md

## Context

Game mode of the separate editor is frozen and will be deleted (ADR 0291), and its proposal ruled out a replacement
scene editor. The owner now builds with agents and wants to look at a running game, fly away from the player, select an
object and change it: environments and level design, not whole-scene authoring. The engine already has the parts: the
F12 dev overlay on RmlUi, object-ID picking, `SceneViewport.CameraOverride`, `SceneTree.Paused`, the gizmo draw list
and `ExportPropertyInfo`. ImGui was removed in ADR 0115.

## Decision

- The engine package ships an **edit mode**: `MainframeEngine.InGameEditor`, its own assembly, referenced by game
  projects only in Debug (or with `MainframeInGameEditor=true`) through `build/MainframeGame.props`. Release and
  exported builds hold none of it. The engine core keeps seams only.
- Its UI is **RmlUi**. The dense widgets (number scrub, vector rows, colour picker, tree) are RML templates written
  once, copied from the old editor where they exist. No second UI stack.
- Edit mode and play/pause are separate switches: game input is always blocked in edit mode; the game pauses on
  entering and can be played, paused and stepped inside it.
- Edits are a sandbox: they apply live and survive going back to play, and a review step keeps or reverts each one.
  Kept edits are written to the `.mfscene` / `.mfres` they came from, or to a patch file for code-built objects.
- Scope: select, inspect, move/rotate/scale, copy, paste, delete. Importing new assets, and gameplay tuning and
  diagnostics (the F12 debug mode), are out.
- The inspector reads an `IInspectorSource`: node `[Export]` properties now, an entity's components after the ECS
  migration. It replaces the Entities panel that proposal planned.
- Object-ID picking and `SceneViewport.CameraOverride` stay in the engine (answers the open question in
  docs/design/future/editor-phase-out.md). The old editor's transform gizmo, inspector widgets, theme and icons are
  copied into the engine before its repository is archived.

## Ruled out

- **Dear ImGui:** fastest for dense debug panels, but it brings back a second renderer, a native library and a second
  look that ADR 0115 removed, and the old editor already proved the inspector on RmlUi.
- **Reviving the separate editor:** a second install and release to keep green; ADR 0291 stands.
- **Shipping it in release builds behind a flag:** exported games must not carry tools.
- **A full scene editor:** scenes stay code-built or `.mfscene`; edit mode changes what is already there.

## Consequences

- ADR 0291's non-goal "no replacement scene editor" is narrowed: there is an in-game edit mode, not an authoring tool.
- A new assembly in the package and a Debug-only reference in the game props; `just template-smoke` checks Release
  holds no editor.
- Closed, edit mode costs one key check per frame; the allocation gate is unaffected.

## Revisit when

- The RmlUi field widgets prove too slow to build or use in phase 2 (IE2).
- A game needs edit mode in a shipped build (a playtest preset).
