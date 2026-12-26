# Mainframe Engine

Instructions for any coding agent, or person, working here: the rules, how to verify a change, and where to read more.
`CLAUDE.md` only imports this file. Before starting work, read:

- `.agents/workflow.md`: this project's paths, gates and git rules for the [Mainframe workflow](#workflow);
- `memory/README.md`, then `memory/context/current-state.md`;
- `just state-pending`: status changes merged since the last state sync, not yet in `current-state.md` or
  `docs/milestones.md` (feature PRs never edit those two; `.agents/workflow.md#state-sync`).

They are not loaded automatically. `memory/context/progress-log.md` is the older history, for the background of a past change.

## What this is

A C# (.NET 11) game engine on Vulkan 1.2. The solution is `MainframeEngine.slnx` (XML; there is no `.sln`). Local commands
are `just` recipes: run `just` for the list with what each does; CI calls `dotnet` directly.

| To find | Read |
|---|---|
| Where code lives, and the decision and page behind it | [Structure map](docs/engine/architecture-overview.md#structure-map) (long: search it for the type or folder) |
| How games use the engine, the frame order, per-frame GPU resources, UI, Spine, text | [Key patterns](docs/engine/key-patterns.md) |
| How one subsystem works | `docs/<area>/README.md`, which lists its pages |
| Why it is so | `memory/decisions/` (ADRs, by number) |
| Building, packages, macOS and Linux | [Build and platforms](docs/export/build-and-platforms.md) |
| Tests, goldens, gates, benchmarks | [Testing](docs/tools/testing.md) |

**Entities, not nodes.** Since 2.0 the engine is an ECS ([ECS](docs/engine/ecs.md), [plan](docs/proposals/ecs-migration.md)):
what a game has is entities with components, and what it does is `[System]`s. The node tree of 1.x is gone; its node types live
on as data in `Tools/MainframeEngine.Upgrade`, which converts old scenes and describes the render tests.

The editor and the showcase games live in their own repositories, with this one as a submodule (ADR 0289).

## Verify a change

Run the row that fits while you work. Before the push, run the [gates](#gates) once.

| You changed | Run | It passes when |
|---|---|---|
| Any C# | `just build`, then `dotnet test Tests/MainframeEngine.Tests --filter <Name>` | 0 warnings (they are errors), and your tests pass |
| What a game does when it runs | `just mfe run --project Examples/Demo --scene Assets/Scenes/<x>.mfscene` | exit code 0. It prints errors with frame, file and line, frame times and screenshots: look at those ([run reports](docs/tools/run-reports.md)) |
| Something that only shows while the game runs | `just mfe run … --debug-port 0 --frames 0 &`, then `just mfe debug --wait 60 run.pause`, `inspect.get`, `inspect.set`, `input.send`, `run.step`, `capture.screenshot`, `run.quit` | you saw what you looked for ([debug link](docs/tools/debug-link.md)) |
| Something the Demo shows | `just mfe test <scene> --project Examples/Demo` (`--update` when it should change) | exit code 0 ([scenario tests](docs/tools/scenario-tests.md)) |
| Rendering | `just test-render-filter <Name>` (needs a GPU and a display) | goldens match, no validation message, 0 B per frame |
| Rendering, and the picture should change | `just golden-update`, and `just goldens-from-ci <run-id>` for lavapipe | you looked at every changed PNG before committing it |
| A shader or `include/*.slang` | `just shaders`, then the rendering row | `just shaders-check` passes; commit the `.spv` files and `shaders.lock` |
| Something that must behave as before | `just mfe run --record-input a.mfinput`, change, then `just mfe run --replay-input a.mfinput --fail-on divergence` | exit code 0; `mfe replay bisect` names what differs ([state hashes](docs/input/input-replay.md#state-hashes)) |
| Code that runs each frame | `just mfe run … --fail-on alloc`, `just bench-allocations <filter>` | 0 B after warm-up |
| Speed | `just mfe run … --configuration Release`; `just mfe perf city --project Examples/Scale` and `just bench` on the quiet benchmark Mac only | p95 within budget, no regression against `baseline.json` |
| `GameHost`, the template, packaging, reflection | `just template-smoke`; `just template-smoke-aot` for NativeAOT | the new game builds, exports and runs |
| Public API | `just pack` | no API break that is not in `CompatibilitySuppressions.xml` (then fill in the PR's upgrade impact) |
| A file format | `dotnet test Tests/MainframeEngine.Tests --filter FileFormat` | a new version has its upgrade step and a fixture in `Tests/Assets/Formats/<kind>/v<n>` |
| What a 1.x game must change | `just upgrade-sample` | `Examples/UpgradeSample/v2` does what the 1.x baseline of `v1` recorded |
| Player-facing text | `just l10n-extract`, translate the `.po`, `just l10n-compile` | `just l10n-check` passes; commit the `.po` and `.mo` |
| Saves or settings | `just qa-settings` | the Demo rebinds, restarts and recovers a damaged save |
| A song (`.mfsong`) | `just mfe music check <song>`, then `just mfe music bake <song>` or `render` ([songs](docs/audio/studio-cli.md); the `compose` skill) | no errors, no warning you did not expect; somebody listens |
| A landscape (`TerrainRecipe`) | `just mfe terrain render <recipe> -o <png>`, then `generate` ([terrain generation](docs/worlds/terrain-generation.md)) | you looked at the picture; no point was cut off |
| Animation clips | the `animate` skill (`.claude/skills/animate/`) | its checks pass and the contact sheet looks right |
| Docs | `just docs-build` | the site builds |

`mfe run` exit codes: 1 the start failed, 2 a `--fail-on` condition, 3 a failed `RunReport.Check`, 4 timeout, 5 a diverged replay, 64 wrong command
line, 65 the build failed, 70 crash.

### Gates

`just build`, `dotnet build MainframeEngine.slnx -c Release -warnaserror -p:CompileShaders=false`, `just test`,
`just test-render`, `just format-check`, `just shaders-check`, `just workflow-check`.

- Without a GPU, CI's lavapipe jobs run the render tests; `just render-tests-linux` does it in Docker. `just test-linux` runs the
  unit tests as CI does on Linux.
- The render recipes hold one lock per machine, so worktrees queue for the GPU. On macOS keep the display awake
  (`caffeinate -u -t 600 &`).

## Rules

Breaking one of these fails a build, a test or a game.

**Code**

- **Content is read through `ContentFiles`**, after `ContentPaths.Resolve`, never `File`, `Directory` or a path relative to the working
  directory: exports serve it from a pack. A read that must see the disk says why with `// disk-io:` (`ContentIoAuditTests`).
- **Per-frame code allocates nothing** and causes no validation message. Use static lambdas with explicit state.
- **Random numbers in gameplay come from `GameRandom`**, not `Random.Shared` (MF2001).
- **Trim and NativeAOT diagnostics are errors.** Reflection over a runtime type states its needs with
  `[DynamicallyAccessedMembers]`; a suppression says why the warning cannot happen. JSON is source-generated.
- **File extensions start with `.mf`** and are added to `FileExtensions` (`FileExtensionRuleTests`).
- **Projects that declare components, systems or resources reference `MainframeEngine.Generators`** as an analyzer.
- `AllowUnsafeBlocks` stays on: Vulkan code needs it.

**Rendering**

- **Shaders are Slang** ([writing shaders](docs/shaders/shaders.md#writing-shaders)). A vertex shader writes only what its fragment
  shader reads. Light and shadow limits live only in `MainframeEngine/Assets/Shaders/limits.json`.
- **Per-frame GPU resources are keyed by `IVulkanContext.FrameSlot`** and sized `MaxFramesInFlight`, never by swapchain image.
- **Memory, uploads, pipelines and disposal go through `IVulkanContext`** (`Allocator`, `Uploads`, `Pipelines`, `Shaders`,
  `Deletions`): never `vkQueueWaitIdle` or `vkDeviceWaitIdle`. Guard the cast: `if (Renderer is IVulkanContext vk)`.
- **What is written for a shader is relative to `World3D.RenderOrigin`**; CPU code stays in world coordinates.
- Sizes in pixels come from `Engine.FramebufferSize`, not `Window.FramebufferSize` (points under SDL).

**Boundaries**

- Library calls stay in their folder: Jolt and Box2D in `Src/Physics`, SoundFlow behind `AudioServer`, DotRecast in
  `Src/Navigation/Meshes3D`, Facepunch.Steamworks in `MainframeEngine.Steamworks`, Steam Audio in `MainframeEngine.SteamAudio`.
- `Plugins/` is vendored: do not modify it. Natives come from `natives.yml` ([natives](docs/export/natives.md)).
- **New NuGet packages are discussed first.** Versions live in `Directory.Packages.props`, never on a `PackageReference`; the
  SDK is pinned in `global.json`.
- **Scope (ADR 0290):** a feature starts from a game's issue that names what it is blocked on. Genre systems live in the game;
  the engine adds the hook they need, and takes a system over when a second game needs it.
- **A person is the mannequin (ADR 0454):** demos, examples and pictures that need a humanoid use
  `mannequin.glb` or `mannequin_female.glb` in `Examples/Demo/Assets/Models/Mannequin/`, which `build/models/mannequin.py` writes ([mannequin](docs/tools/demo.md#the-mannequin)).

**Upgrades to 2.0**

- Every change a game must make has an `MF2xxx` id with an entry in `docs/upgrade/2.0/patterns.md`. A PR that edits
  `CompatibilitySuppressions.xml` or `Tests/Assets/Formats/` fills in `## Upgrade impact` (`build/upgrade-impact.sh`).
- `[Obsolete]` goes through `Core/UpgradeGuide.cs`, and only once the replacement exists.

**Docs**

- Update the `docs/<area>/` page of a subsystem you change, and the structure map when code is added or moves. This file only
  changes when a rule or a way to verify does.
- Never edit `docs-site/src/content/docs`: it is generated from `docs/`.

## Branches and releases

- `main` is PR-only: `ci-success` must pass, squash merges only, no force pushes. Work on a branch and open a PR. Work for
  2.0 targets the `2.0` branch.
- `publish.yml` makes releases ([release](docs/export/release.md)). Never bump versions in files.

## Workflow

Work follows the [Mainframe workflow](https://github.com/Mainframe-Games/workflow), shared with the games: skills
`mf-start`, `mf-propose`, `mf-plan`, `mf-decide`, `mf-ship`, `mf-engine-bug`, `mf-state-sync`, `mf-remember`, `mf-setup`
(`mf-new-project` sets up a new repo). This project's paths and gates are in `.agents/workflow.md`.

Since workflow 2.0 nothing of it is copied here: the `mainframe-workflow` Claude Code plugin holds the skills and pages,
installed once per machine (`claude plugin marketplace add Mainframe-Games/workflow`, then `claude plugin install
mainframe-workflow@mainframe`). `.claude/settings.json` names the marketplace and enables the plugin, so Claude Code
offers the install to anyone who opens the repo without it. `just state-pending` and `just workflow-check` run its
`check.sh` from the marketplace's clone (`MAINFRAME_WORKFLOW` overrides it); CI clones the workflow at a tag. An agent
that does not discover skills reads the pages in a clone of the workflow repo. The companion plugins the workflow names
are Claude Code plugins and optional: the workflow works without them.
