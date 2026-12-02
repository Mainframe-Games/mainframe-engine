---
summary: >-
  Opening a project whose MainframeEngine package differs from the editor asks first, showing both versions: an older one
  offers Update and Open, Open Without Updating or Cancel; a newer one Open Anyway or Cancel. No silent upgrade.
---

# 2026-12-02: The editor asks before updating a project's engine package

Branch `fix/engine-version-ask`. Small: no plan. Follows #223 (opening a project writes nothing).

## What changed

- **`EditorCommands.AfterEngineVersionCheck`**: a new step after the `Content/` and file-extension checks. When
  `ProjectEngineVersion.StatusAgainst` is `Older` or `Newer` it shows a dialog with both versions ("Project:
  MainframeEngine X", "Editor: MainframeEngine Y"). Older: Update and Open (`ProjectEngineVersion.Upgrade`), Open
  Without Updating, Cancel. Newer: Open Anyway, Cancel. Cancel returns to the Project Manager when nothing is open.
- **`OpenProjectNow`** no longer calls the upgrade: it was the last thing that wrote to a project just by opening it.
- `EditorCommands.EngineVersion` (internal, defaults to `EngineInfo.Version`) so tests can act as a release editor.
- The Project Manager's amber badge tooltip says opening asks, not that it updates.
- **Docs:** `editor.md` (the engine package version check replaces "Engine package upgrade").

## Decisions

- With the owner: an older project gets three choices (update, open as is, cancel), asked on every open (no "remember").
- With the owner: a newer project asks too (Open Anyway / Cancel) instead of only a warning in Output.

## Dead ends

- None.

## Verified

- `EngineVersionPromptTests`: each button of both dialogs (the project's version after the answer, whether it opened),
  and a current project opens without a dialog. `ProjectEngineVersionTests` badge text updated.
- `just build` and Release `-warnaserror` (0 warnings), `just test` (engine 3790 passed / 3 skipped, editor 1800 / 2,
  video 464 / 7), `just format-check`, `just shaders-check`, `check.sh`.

## Not verified

- The dialog seen by hand in a release editor (a development editor, `0.0.0-dev`, never asks).
- `just test-render`: no rendering code changed.

## State changes

None.

## Next

- None.
