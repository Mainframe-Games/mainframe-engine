---
summary: >-
  Editor QA walkthrough: `edit-file` waits out the file watcher's debounce, so a late "File changed on disk" prompt no
  longer takes the update dialog's `cancel` and blocks the box select (two failing `gizmo-drag` steps).
---

# 2026-12-05: QA edit-file waits for the watcher

Branch `fix/qa-update-dialog`. No plan (a QA harness fix found while verifying `feature/reversed-z`).

## What changed

- The QA step `edit-file` waits 1 s after writing, past the file watcher's 200 ms debounce, so the editor handles the
  write before the next steps open the file.

## Decisions

- Fixed in the harness, not the script: any later `edit-file` of a file a step then opens and edits would hit the same
  race.

## Dead ends

- Saving the sound before closing its inspector: the prompt is raised earlier, while the preset is applied, so the save
  changed nothing.

## Verified

- Cause, with temporary logging (removed): `edit-file Assets/Audio/QaSound.mfres` was reported by the watcher after
  `zzfx-preset:pickup` made the resource dirty, raising "File changed on disk … the inspector has unsaved changes". The
  prompt stayed pending until step 187's `cancel`, which answers a message before the update dialog, so the dialog
  covered the viewport at the box select and `gizmo-drag` (steps 202, 208) found nothing selected. Same on `main`.
- `just qa-editor`: no errors; the box select selects 10 nodes and captures 19 and 20 rotate them. Remaining warnings
  (unsaved `QaSound.mfres` on close, the deleted terrain file) are also on `main`.
- Release `-warnaserror`, `format-check`, the editor's QA tests (12).

## Not verified

- `just qa-projects` and other QA scripts (none use `edit-file`).

## State changes

None.

## Next

- None.
