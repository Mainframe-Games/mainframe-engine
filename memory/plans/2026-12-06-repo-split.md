# Plan: Split the editor and the showcases into their own repositories

**Status:** in progress
**Docs:** [proposal](../../docs/design/future/repo-split.md), [ADR 0289](../decisions/0289-editor-and-showcase-repos.md),
[release](../../docs/design/release.md), [editor updates](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor-updates.md)
**Started:** 2026-12-06

## Goal

`mainframe-engine-showcase` (Forest, Neon) and `mainframe-editor` (editor, video library) exist as repositories with
their history, each building against the engine as a submodule at `engine/`; the engine repo no longer contains,
builds, releases or documents them. Nothing is pushed or created on GitHub until the owner does it (Human checklist of
the proposal); every repository is prepared and verified locally first.

## Not in scope

- Creating the GitHub repositories, branch protection, secrets, pushing, releasing: the owner.
- Rewriting the engine repo's history.
- The editor's own docs site beyond a copy of its docs (Phase 2b builds the minimum).

## Steps

Phase 0b, engine

- [x] `Directory.Build.props`: `Version` comes from `MainframeEngineVersion` when set (else `0.0.0-dev`); `publish.yml`
      and `build/pack-nuget.sh` pass `-p:MainframeEngineVersion=X.Y.Z`; `-p:Version` still works for local builds.
      Verified by: `dotnet build MainframeEngine -p:MainframeEngineVersion=9.8.7` stamps 9.8.7 on `MainframeEngine.dll`
      (`EngineInfoTests` or reading the assembly's informational version), and `just build` still yields `0.0.0-dev`.

Phase 1, showcase (local repo at `../mainframe-engine-showcase`, next to the engine checkout)

- [x] `git filter-repo` over a clone of this branch: `Examples/Forest`, `Examples/Neon`, `build/forest-*.sh`,
      `build/neon-screenshots.sh`, `docs/design/forest.md`, `docs/design/neon.md`, `docs/images/forest`,
      `docs/images/neon`, `docs/images/forest-showcase-map.svg`. LFS objects copied from the engine's store.
      Verified by: `git log --follow Examples/Forest/project.mfproj` shows the engine-era commits; `git lfs fsck` passes.
- [x] Root files: `engine/` submodule (this repo's `main` URL, pinned to a pushed commit), `Directory.Packages.props`
      importing `engine/Directory.Packages.props`, copies of `nuget.config`, `.editorconfig`, `global.json`,
      `.gitattributes`, `.gitignore`, `README.md`, `justfile` (the Forest and Neon recipes), workflow files from
      `mf-new-project`. `MainframeEnginePath` = `../../engine` in both games. Scripts use the new root.
      Verified by: `just forest-test` and `just neon-test` pass in the new repo.
- [x] Docs in the new repo: links into engine docs and ADRs become absolute GitHub links. Verified by: its
      `check.sh` passes (no broken links).
- [x] CI (`ci.yml`: tests, shaders check over Neon's surface shaders) and `publish.yml` (Forest and Neon zips with
      `engine/build/package-example.sh`, tagged with the engine version). Verified by: `just shaders-check` passes
      locally; `just publish-local` writes both zips.
- [x] Both games run from the new repo. Verified by: `just forest -- --max-frames 120` and `just neon -- --max-frames
      120` exit 0; `just forest-screenshots` and `just neon-screenshots` write their shots.

Phase 1, engine (this branch)

- [x] Delete the moved paths; drop the Forest and Neon recipes, the `surface_shader_folders` entry, the `publish-local`
      lines and the `publish.yml` forest/neon jobs. Verified by: `build/check-moved-paths.sh` (new, run by CI's `workflow`
      job) finds no project, recipe, script or workflow that names `Examples/Forest` or `Examples/Neon`.
- [x] Editor: Download Forest/Neon takes the zip from `mainframe-engine-showcase` (same tag). Verified by:
      `DemoReleaseTests`, `DemoDownloaderTests` updated and passing.
- [x] Docs: README showcase sections and the landing page link to the new repo (the README/landing images stay);
      links to `forest.md`/`neon.md` and `Examples/` become absolute; AGENTS.md, getting-started, architecture overview,
      THIRD_PARTY_NOTICES. Verified by: `check.sh` passes; `just docs-build` builds.
- [x] Gates (`.agents/workflow.md`). Verified by: each passes.

Phase 2a, engine (the bridge release)

- [x] `EditorInfo.Version` for the editor's own version (title, About, updater, crash reports, user agent); New Project
      and Demo downloads keep `EngineInfo.Version`; drop `CheckEngineVersionLockStep` and `EditorBrand.VersionsMatch`
      (the proposal missed both: they enforce one version). Verified by: editor tests; a build with
      `-p:MainframeEngineVersion=1.3.0` and an editor version of 1.4.0 shows each where it belongs. (The editor csproj
      takes `-p:MainframeEditorVersion`; that build stamped `MainframeEngine.dll` 1.3.0 and `MainframeEngine.Editor.dll`
      1.4.0. Example downloads keep `EngineInfo.Version`; `DemoDownloader`'s parameter is now `engineVersion`.)
- [x] `ReleaseFeed` reads `mainframe-editor` releases; `UnsupportedPlatform` links to them. Verified by:
      `ReleaseFeedTests`, `UpdateCheckerTests`. (A 404 from `releases/latest` is no release, so the bridge reports
      "up to date" until `mainframe-editor` has its first release.)
- [ ] ~~`--validate-demo-zip` replacement (open question in the proposal; owner). Verified by: CI `template` job without the
      editor.~~ Owner, 2026-12-06: the check moves to the editor repo's CI (it packages the Demo from `engine/`); part of
      Phase 2b, and the engine's `template` job drops it in Phase 2c.

Phase 2b, editor repo (local, `../mainframe-editor`)

- [x] `filter-repo` (editor, video library, their tests, editor render tests and goldens, editor QA, `Native/PluginHost`,
      editor build scripts, editor docs), `engine/` submodule, root files, `justfile`, CI, `publish.yml`, `natives.yml`.
      Verified by: `just build`, `just test`, editor render tests, `just qa-editor` in the new repo.
      Notes: the editor render tests and benchmarks are projects of their own there, with copies of the engine's render
      test helpers (`Gates`, `ImageComparison`, `HostRunner`, `RenderTestEnvironment`), so Phase 2c can drop
      `RunEditor` here. `TemplateLocator` also finds the checkout at `<dir>/engine`. `next-version.sh` starts at 1.2.0
      (above the combined v1.1.x releases). `Native/natives.lock` there: the mfplughost binaries match this repo's lock,
      but its inputs hash changed with the new top-level `CMakeLists.txt` (owner: restamp or rebuild).

Phase 2c, engine

- [x] Delete the editor and the video library with their tests, recipes, jobs and docs; landing page Editor section.
      Verified by: gates; `build/check-moved-paths.sh` covers `MainframeEngine.Editor` and `MainframeEngine.Video`.
      Notes: the landing page vendors the Tabler icons it uses (`docs-site/src/icons/`); `natives.yml`, `Native/` and
      `natives.lock` build and lock only the engine's natives.
- [x] The engine's `native-aot` CI job runs `NativeAotExportHasNoManagedAssemblies` from the editor tests
      (needs an engine-side replacement); `FileExtensionRuleTests` scans the editor and video library; the engine render
      tests and benchmarks reference the editor; the `template` job's `--validate-demo-zip` goes. Verified by: gates and
      CI's `native-aot` and `template` jobs with no editor project.
      Notes: the replacement is `build/template-smoke.sh` with `NATIVE_AOT=1 HEADLESS_ONLY=1` (symbols separate; no
      PDB, XML or managed file; native symbols in the symbols zip). The export library's tests that need no editor
      (`ExportCli`, `ExportLibrary`, `ExportPlanAndValidation`, `ExportRunner` and their fixture) moved back into
      `Tests/MainframeEngine.Tests/Export/`; the editor repo keeps its copies until it drops them.
- [x] `Native/natives.lock`: removing PluginHost from `Native/CMakeLists.txt` changed every engine component's inputs
      hash (binaries unchanged). Owner: restamp or rebuild through `natives.yml`. Verified by: `natives-lock.sh verify`.
      Owner restamped it, 2026-12-06.

## Done when

- `../mainframe-engine-showcase` and `../mainframe-editor` build, test and run with `engine/` checked out, and keep
  their history (`git log --follow`).
- The engine repo's gates pass with neither the showcases nor the editor in it, and `build/check-moved-paths.sh` passes.
- The owner has what they need to create the GitHub repos and push (a short list in the log).

## Open questions

- The editor repo tracking engine `main` automatically or by hand? Owner, after Phase 2b.
