---
summary: >-
  #222: opening a project in the editor writes nothing to it: no .mfmeta sidecars on open or when the watcher sees a new
  file, and an older project.mfproj stays migrated in memory; the first encrypted editor export saves the pack key.
---

# 2026-12-02: The editor writes nothing just by opening a project

Branch `fix/editor-open-writes-nothing`. Issue #222. Small: no plan.

## What changed

- **`EditorSession.OpenProject`** scans `Assets/` with `AssetDatabase.Scan()` (no sidecars; `Scan`, not `Refresh`,
  so an `assets.index.json` in the project is never read instead) and no longer saves an older `project.mfproj` for its
  migrated pack key (`SavePackKey` is gone): the migrated settings and key stay in memory, `PackKeyUnsaved` true.
- **`FileSystemPanel.Tick`**: the watcher's rescan indexes new files without creating `.mfmeta` sidecars.
- **Export dialog** (`StartExport`): when the session's key is unsaved and an exported preset packs and encrypts, it
  saves `project.mfproj` (the dialog's model, which holds the key) before the export starts. `ExportValidator`'s
  `pack-key-missing` fix now says "export from the editor" instead of "open the project in the editor".
- **Docs:** `scene-serialization.md` (when sidecars are written; an asset without one is referenced by `path` alone),
  `editor.md` (Projects, the sound designer's Export .wav), `protected-exports.md` (when the editor saves the key).

## Decisions

- With the owner: an asset without a sidecar has no UID, and scenes saved in the editor refer to it by `path` only (no
  sidecar created on save). Moves inside the editor still fix the paths (`ReferenceFixer`); a move outside it breaks
  them, as for any path reference.
- With the owner: the editor's first encrypted export saves the pack key. `mf-export` is unchanged (it still fails with
  `pack-key-missing` and points at `--init-pack-key`).
- The legacy `Content/` folder and file-extension renames on open already ask first, so they stay.

## Dead ends

- None.

## Verified

- `OpenWritesNothingTests`: a format-5 project with an `.rml` and a `.png` opened through `HeadlessEditor` keeps every
  file byte-identical (SHA-256 of every file outside `.mainframe/`), and a PNG written while it is open gets no sidecar.
  `ExportEditorTests.AnEncryptedExportSavesAPackKeyTheMigrationGenerated`: the key stays unsaved until the export, which
  saves the same key. Both fail against the old code.
- `just build` and Release `-warnaserror` (0 warnings), `just test` (engine 3785 passed / 3 skipped, editor 1794 / 2,
  video 464 / 7), `just format-check`, `just shaders-check`, `just test-render`, `check.sh`.

## Not verified

- The editor opened by hand on a real code-first game.
- Sidecars already created in existing projects are not removed.

## State changes

None.

## Next

- None.
