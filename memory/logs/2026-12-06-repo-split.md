---
summary: >-
  The editor and its video library moved to mainframe-editor, Forest and Neon to mainframe-engine-showcase, each with
  this repo as an engine/ submodule (ADR 0289). The editor has its own version line and update feed.
---

# 2026-12-06: Repository split

Branch `feature/repo-split`. Plan: [Repository split](../plans/2026-12-06-repo-split.md).

## What changed

- `MainframeEngineVersion` sets the engine's version alone (`EngineInfo.Version`); a global `-p:Version` still works.
- The editor has its own version, `EditorInfo.Version` (title, About, updater, crash reports). New Project and the
  example downloads keep `EngineInfo.Version`. The updater reads `mainframe-editor/releases/latest`; a 404 there is "up
  to date", and `UnsupportedPlatform` links to the editor's releases. This is the bridge release.
- Forest and Neon live in [mainframe-engine-showcase](https://github.com/Mainframe-Games/mainframe-engine-showcase)
  (pushed, with history and LFS). The editor downloads them from that repo's release of the same engine tag.
- The editor, the video library, their tests, the editor render tests and goldens, the editor QA scripts,
  `Native/PluginHost` (`mfplughost`) and the editor build scripts live in
  [mainframe-editor](https://github.com/Mainframe-Games/mainframe-editor) (pushed, with history and LFS; first release
  `v1.2.0` or higher).
- This repo: the solution, `justfile`, CI and `publish.yml` cover the engine only. A release is the NuGet packages and
  the Demo zip. `Native/`, `natives.yml` and `natives.lock` cover only the engine's natives.
- CI's `native-aot` job runs `build/template-smoke.sh` with `NATIVE_AOT=1 HEADLESS_ONLY=1` (symbols separate; no
  managed file, PDB or XML doc; native symbols in the symbols zip) in place of the editor's export test.
- The export library's tests that need no editor (111) are in `Tests/MainframeEngine.Tests/Export/`.
- `build/check-moved-paths.sh` fails on Forest, Neon, editor, video library and PluginHost paths.
- Docs, README, `AGENTS.md` and the landing page drop the editor and the showcases and link to their repos. The
  landing page vendors the Tabler icons it uses. The proposal moved to
  [docs/design/repo-split.md](../../docs/design/repo-split.md) with "Changes from the proposal".

## Decisions

- [ADR 0289](../decisions/0289-editor-and-showcase-repos.md): the split, submodules at `engine/`, the editor's own
  version line.
- Submodule, not the NuGet package, for the editor (owner, 2026-12-05): it needs `MainframeEngine.Export` and the render
  test host, which no package ships, and must not get the generator.
- The Demo zip check (`--validate-demo-zip`) runs in the editor repo's CI (owner, 2026-12-06).
- Both natives locks were restamped, not rebuilt: the binaries are byte-identical; only the umbrella
  `Native/CMakeLists.txt` changed (owner, 2026-12-06).

## Dead ends

- Linking the engine's render-test helpers into the editor repo: an engine change (here, removing `RunEditor`) would
  break the editor. It has copies instead.
- `git lfs push --all` from the new repos failed on objects never fetched locally (old goldens);
  `git lfs fetch --all engine` from the engine remote first fixed it.

## Verified

- Engine: `just build`, the Release `-warnaserror` build, `just test` (3902), `just test-render` (238, moltenvk),
  `just format-check`, `just shaders-check`, `just docs-build`, `check.sh`, `build/check-moved-paths.sh`,
  `actionlint` on every workflow, `natives-lock.sh verify`, and `build/template-smoke.sh` with `NATIVE_AOT=1
  HEADLESS_ONLY=1` on macOS.
- Editor repo: Debug and Release builds, editor (1798), video (464) and editor render tests (15), `format-check`,
  `docs-build`, `check.sh`, `just qa-editor` (opens `engine/Examples/Demo`), `just demo-zip-check`,
  `natives-lock.sh verify`, `git lfs fsck`.
- Showcase repo: `just forest-test`, `just neon-test`, both games run from `engine/` (Phase 1).
- An editor built with `-p:MainframeEngineVersion=1.3.0 -p:MainframeEditorVersion=1.4.0` reports engine 1.3.0 and
  editor 1.4.0.

## Not verified

- The new repos' GitHub workflows have not run yet (`actionlint` only).
- The NativeAOT smoke on Windows and Linux, and the Linux Docker image with `unzip` added.
- The landing page in a browser (build output only).
- An installed `v1.1.x` editor updating through the bridge to a `mainframe-editor` release (proposal's human checklist).
- The editor repo's log tagging: the engine tags call sites under its own checkout root as "engine", so editor code
  under the editor repo's root may now be tagged "game".

## State changes

- `memory/context/current-state.md` "Editor" line: the editor (`MainframeEngine.Editor`, Game, Music and Video modes)
  and its video library live in `Mainframe-Games/mainframe-editor`, with this repo as its `engine/` submodule
  (ADR 0289).
- "Showcases" line: the Demo is here; the Forest (ADR 0209) and Neon (ADR 0218) live in
  `Mainframe-Games/mainframe-engine-showcase`, with this repo as its `engine/` submodule.
- "Version" line: git tags only; `MainframeEngineVersion` stamps the engine, and the editor has its own version line
  in its repo (`EditorInfo.Version`). `publish.yml` releases the `MainframeEngine` + `MainframeEngine.Templates` NuGet
  packages and the Demo zip.
- "Tests" line: engine and Demo unit tests (editor and video tests are in the editor repo); QA scripts `just qa`,
  `qa-settings` (`qa-editor`, `qa-projects` are in the editor repo).
- "CI" line: the NativeAOT export per OS is `build/template-smoke.sh` with `NATIVE_AOT=1 HEADLESS_ONLY=1`.
- Priority 1 (the Forest frame budget) is work in `mainframe-engine-showcase`; priority 7 (macOS code signing for the
  editor build) is work in `mainframe-editor`.

## Next

- After this merges: move the editor repo's `engine/` to the new `main` (it is on `bb1db2e3`), then the bridge
  engine release, then the first editor release (`v1.2.0`).
- Owner: protect `main` in both new repos (`ci-success`, squash only) and add the editor's macOS signing secrets.
- Editor repo: drop its copies of the export library tests now in the engine; check the log-source tagging above.
- Open question: bump `engine/` in the new repos by hand or with a bot PR.
