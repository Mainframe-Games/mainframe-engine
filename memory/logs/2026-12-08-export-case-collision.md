---
summary: >-
  Fixes #232: ExportValidator refuses a game content folder that differs from an engine folder only by case
  (content-case-collision), whose build merges on macOS and Windows and whose pack then loses the engine's content.
---

# 2026-12-08: export case collisions

Branch `fix/export-case-collision`. No plan (small: one validation code and a test).

## What changed

- `Tools/MainframeEngine.Export/MainframeEngine.Export.csproj`: bakes the folders of `MainframeEngine/Assets/**` into
  `EngineContent.g.cs` at build time, as `EngineNatives.g.cs` already does for the natives, so the packaged `mf-export`
  and the editor know the engine's folder casing without a checkout.
- `Tools/MainframeEngine.Export/EngineContent.cs`: `CaseCollisions(assets)` lists each game folder whose name differs
  from an engine folder's only by case (the outermost one of a clash).
- `ExportValidator`: error `content-case-collision`, naming both folders, with "rename it" as the fix.
- `ExportPlanAndValidationTests.AGameFolderThatDiffersFromAnEngineFolderOnlyByCaseIsAnError`: `Assets/UI/Loading` and
  `Assets/ui` are errors; `Assets/UI` and a new name are not.
- `docs/design/game-export.md`: the code in the validation table.

## Decisions

- An error on every OS, not only macOS and Windows: the owner chose it, so a project cannot pass a Linux export and
  then fail a Mac one. Rewriting the pack's casing (the issue's option 2) was left out: the game's own files in the
  merged folder would need the game's casing too.

## Verified

- `just build`, the Release `-warnaserror` build, `just format-check`, `just shaders-check`: ok.
- `just test`: 3948 passed, 4 skipped.
- `just test-render`: 242 passed.

## Not verified

- A real export of Crash Site Defense's old `Assets/ui` layout; the test covers the validator on a fixture.

## State changes

None.

## Next

- None.
