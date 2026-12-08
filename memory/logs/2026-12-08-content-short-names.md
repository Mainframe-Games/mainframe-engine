---
summary: >-
  Fixes #231: on Windows, ContentFiles normalises any path containing '~' with Path.GetFullPath, so a pack mounted
  from a folder spelled with an 8.3 short name (RUNNER~1) is found through either spelling.
---

# 2026-12-08: content paths with Windows short names

Branch `fix/content-short-names`. No plan (small: a one-line fix and a test).

## What changed

- `MainframeEngine/Src/Core/Content/ContentFiles.cs`: `NeedsNormalising` returns true on Windows for a path containing
  `~`, so `Full` runs `Path.GetFullPath` on it, which expands 8.3 short names as the mount root's own `GetFullPath`
  already did. Before, `C:\Users\RUNNER~1\…\project.mfproj` missed a pack mounted at `C:\Users\runneradmin\…`, and a
  packed export launched from a short-name path could not find `project.mfproj`.
- `Tests/MainframeEngine.Tests/Core/Content/ContentFilesTests.cs`: a Windows-only test mounts a pack beside a folder by
  its short and long names and reads `project.mfproj` through the other spelling (skipped elsewhere, and on volumes
  without 8.3 names).
- `docs/design/asset-pipeline.md`: the mounts bullet says how roots and paths are compared.

## Decisions

- Normalise both sides rather than keep the mount root as given: the owner chose this, as it also covers a long-form
  read under a short-form mount. Cost: one `GetFullPath` per read of a `~` path on Windows only; paths without `~`
  stay 0 B.

## Verified

- `just build`, the Release `-warnaserror` build, `just format-check`, `just shaders-check`: ok.
- `just test-render`: 242 passed.
- `just test` on macOS: ok (the new test skips; `NavigationMeshQueryTests.QueriesAreDeterministicAndAllocationFree`
  failed once under full-suite load and passed on two reruns).

## Not verified

- The new test runs only on Windows: Windows CI is the first run of it.

## State changes

None.

## Next

- #232: a case collision between a game folder and an engine folder in a packed export.
