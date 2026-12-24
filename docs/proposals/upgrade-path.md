# Proposal: The 2.0 upgrade path (file upgrades, migration guide, hot reload)

**Status:** proposed (2026-12-21). The owner approved the direction and decided that 1.3 is the last 1.x release and
carries the upgrade pieces ([ADR 0316](../../memory/decisions/0316-upgrade-path-to-2-0.md)); the other items in
[Decisions for the owner](#decisions-for-the-owner) are still open.
**Milestone:** [2.0 upgrade path](https://github.com/Mainframe-Games/mainframe-engine/milestone/15); steps U0 and U1
ship in 1.3, the rest with the ECS phases.
**Pulled by:** the owner's games moving to 2.0 (MOTH,
[#347](https://github.com/Mainframe-Games/mainframe-engine/issues/347), is the first).
**Related:** [ECS migration](ecs-migration.md), [Editor phase-out](editor-phase-out.md),
[Scene serialization](../assets/scene-serialization.md), [Project & GameHost](../engine/project-and-gamehost.md),
[Frame profiler](../tools/profiler.md), [Developer overlay](../tools/dev-overlay.md); the [agent tooling](agent-tooling.md),
[in-game editor](in-game-editor.md) and [scaling](engine-scaling.md) proposals.

## Problem

2.0 replaces the node tree with an ECS, changes the scene format and removes most of the 1.x gameplay API. The owner's
games are written by agents on 1.x, and each has to move to 2.0 and stay the same game. Today nothing supports that
move:

- upgrade steps for files run only in memory when a file loads; no tool rewrites a project's files, and the editor that
  used to re-save them is frozen;
- no API says it is going away, and nothing catches an accidental breaking change;
- there is no guide from node patterns to ECS patterns, and no way to show that a ported game behaves as it did;
- only UI files hot-reload, so every other asset or code change means a restart.

## Summary and recommendation

An agent should be able to take a 1.x game such as MOTH to 2.0 with one command for the files, one guide for the code, and one check that proves the game still behaves exactly the same. The engine already has most of the hard parts. What is missing is the glue: a tool that rewrites files on disk, a guide written as 2.0 is built, and a before/after comparison.

- **Files:** every engine file type is already versioned with upgrade steps, but those steps run only in memory when a file loads. Add `mfe upgrade`, which rewrites a project's files to the current format on disk. It ships in 1.3 for 1.x formats, and gains the node-scene to ECS-prefab converter at ECS phase 6.
- **Code:** the converter turns data into components. It cannot rewrite game behaviour. `mfe upgrade` scaffolds a component per game node type and writes a worklist; the agent ports each behaviour by following the migration guide's node-to-ECS pattern table.
- **Sameness:** record a baseline on the last 1.x release (input replays, screenshots, per-tick values of named objects), then replay it on 2.0 and compare. `mfe upgrade verify` names the first tick and value that differ. This reuses the agent tooling doc's replays and goldens.
- **Migration guide:** `docs/upgrade/2.0/`, written as each ECS phase lands, one entry per change with before code, after code, the reason and how to verify it. A PR that changes public API or a file format without an entry fails CI.
- **Deprecations and API checks:** 1.3 marks with `[Obsolete]` only the APIs whose replacement already exists in 1.3. Everything else gets an info-level `MF2xxx` readiness diagnostic, so game builds with warnings-as-errors keep building. After 2.0, the SDK's built-in package validation fails CI on any unplanned breaking change.
- **Reference sample:** `Examples/UpgradeSample`, a small complete game kept in a 1.x version and a 2.0 version. It is the guide's worked example and the CI test for the whole upgrade path. The Demo is still ported first, as the large reference.
- **Hot reload:** the engine reloads UI files only. Add one Debug-only asset watcher (`.mfres`, textures, models, shaders, translations, and scenes applied as a diff to live objects). For code, use .NET Hot Reload for system bodies, plus a reload that keeps the world for edits .NET refuses. Both come after ECS phase 6, because ECS state is plain data and survives a reload.
- **Profiler:** no new profiler. The G10 profiler on the F12 overlay stays a separate overlay that works in play mode and in the in-game editor's edit mode. 2.0 adds an automatic marker per ECS system and ECS counters. It does not merge the profiler into the editor.

## Audit: what the engine already has

The audit read `main` at `fe3f357` (v1.2.3, 2026-12-21), the [ECS proposal](ecs-migration.md), and the agent tooling, in-game editor and scaling proposals. Versioning is strong and hot reload is partial. The profiler is complete.

| Area | Exists today | Gap |
| --- | --- | --- |
| Scene and resource files | `.mfscene`/`.mfres` `format` 2 (ADR 0102); per-type `[SerializedVersion]` + `[SerializedMigration]` (`PropertyBag`); newer formats are rejected with a message; unknown types load as `MissingNode` with their data | Migrations run only on load, in memory. Files stay old until something saves them, and the frozen editor was that something |
| Other JSON files | One loop, `JsonMigrations.Upgrade`: `project.mfproj` (`ProjectMigration`, stamps `engineVersion`), `.mfmeta` (`AssetMeta.CurrentFormat` 2), `settings.json` (`ConfigFile` format 1), `.mfsave` (engine `format` 1 + the game's `SaveSchema` version), crash `report.json` (format 1) | No list of every versioned kind, and no test that each old version still upgrades |
| Binary and cache files | `TileMapDataCodec.Format` 1, `TreeBakeCache.Version`, `TextureCompression.EncoderVersion`, `.mfpak` format 6 | Caches rebuild themselves; nothing to do |
| Legacy file names | `FileExtensions.Legacy` reads `.mscene`, `.mres`, `.meta`; the editor's `FileExtensionMigration` renames them | The renamer lives in the editor repo, which is being archived |
| Bulk upgrade tool | None. `mfe` has `anim` and `sfx` only | No `mfe upgrade`. ECS doc plans `mfe scene upgrade` at phase 6 |
| Deprecations and API checks | 0 `[Obsolete]` in `MainframeEngine/Src`; no package validation or API baseline | Nothing tells a game what 2.0 removes, or catches an accidental break |
| Reference projects | `Examples/Demo` (one scene per feature); Forest and Neon in the showcase repo | No small game kept in both 1.x and 2.0 form |
| UI hot reload | Debug builds watch the game's `.rml`, `.rcss`, images and fonts (`UiHotReload`) | Done |
| Asset hot reload | `ResourceLoader.ReloadInPlace` (`.mfres`, G1c), `Texture2D.Reload`, `ResourceLoader.Evict`, `Tr.Reload`; scene and music reload as editor-link commands | Nothing in a running game watches the files, so none of these fire on save. No shader or model reload |
| Code hot reload | `GameAssemblyLoader` (collectible, GC-verified unload), used only by the frozen editor; phase-out plans to delete it | No reload in a running game; no .NET Hot Reload handler (`MetadataUpdateHandler`) |
| Profiler | G10: 0 B CPU scopes on named threads, GPU zones, counters, spikes, Chrome traces (`--profile-trace`); the F12 Profiler section (60-frame graph, top 5 scopes and zones, counters, Save trace); the editor's Profiler tab over link protocol 5 | Node callbacks are not marked one by one. ECS systems will need markers. The full timeline view goes when the editor is archived |

## Release plan: 1.3 to 2.0

The upgrade starts on the last 1.x release, not on 2.0: that is where a game records the baseline 2.0 must match. The games are prototypes (MOTH, the solarpunk colony sim, Buy My Snake Oil), so there is no separate bridge release: 1.3 is the last 1.x and carries a lightweight baseline step.

1. **1.3, the last 1.x: G1g procedural animation, plus the upgrade pieces that change no game behaviour.** `mfe upgrade` for 1.x formats (files on disk brought current, legacy names renamed), the `FileFormats` table and its fixtures, the `MF2xxx` readiness analyzer with its first rules, `[Obsolete]` where a 1.3 replacement exists, package validation against v1.2.3, the empty migration guide with the PR template's "Upgrade impact" section, and the lightweight baseline: `--seed`, `.mfinput` input record and replay, and `mfe upgrade baseline` (screenshots plus a short list of watched values). Fixes ship as 1.3.x.
2. **2.0 previews (`2.0.0-preview.N`) from `main`** once ECS phase 1 merges. Each preview's guide entries are complete for what it changes, so MOTH can try early phases.
3. **2.0:** ECS phase 6 (gameplay API, prefabs, converter) and agent tooling A4 done; the scene converter and `mfe upgrade verify` shipped; `UpgradeSample` passes in CI; package validation baseline set to 2.0.0 from then on.

The agent's path for one game is: update to 1.3 and fix its readiness diagnostics → record the baseline → `mfe upgrade --to 2.0` → port behaviours with the guide → `mfe upgrade verify` until it passes → PR with the report.

## Versioned files and `mfe upgrade`

`mfe upgrade` rewrites every engine file in a game project to the current format, using the same upgrade steps the runtime loader uses, so a file on disk and a file in memory never disagree.

```bash
mfe upgrade --check --json        # what is old, what would change; exit 1 if anything is
mfe upgrade                       # 1.x: bring every file current, rename legacy extensions
mfe upgrade baseline              # 1.3: record the light sameness baseline (next sections)
mfe upgrade --to 2.0              # 2.0: files, then scene converter, then code scaffold
mfe upgrade verify                # 2.0: replay the baseline and compare
```

### One table of file kinds

A new `FileFormats` table lists every versioned kind: its extension, its current version, where the version is read, and its upgrade steps. Each step is an `IFileUpgrader` (`Kind`, `From`, `To`, `Upgrade(JsonObject)`), a static step like today's `JsonMigration`: no reflection, NativeAOT-clean. The loader and `mfe` both call `FileFormats.Upgrade`, so there is one code path.

| Kind | Version today | Upgrade done by |
| --- | --- | --- |
| `project.mfproj` | `format` (`ProjectMigration`) | runtime steps, rewritten on disk |
| `.mfscene`, `.mfres` | `format` 2, per-type `v` | `[SerializedMigration]` steps, rewritten with `SceneFormat.FormatJson`; format 3 converter at 2.0 |
| `.mfmeta` | `format` 2 | `AssetDatabase` steps |
| `settings.json`, `.mfsave` | engine `format` 1, game `version` | left alone: player files upgrade at run time on the player's machine |
| `.mscene`, `.mres`, `.meta` | legacy names | renamed (the editor's `FileExtensionMigration`, moved into `mfe`) |
| caches (`TextureCache`, tree bakes) | encoder versions | deleted, rebuilt |

**Rules for the tool.** It refuses a dirty git tree unless `--force`. It is idempotent: a second run changes nothing. It never writes a newer format than the engine reads. It writes `upgrade-report.json` (files changed, steps run, warnings, worklist) for the PR. It writes JSON in the scene layout, so diffs show only real changes.

**Rules for the repo.** `FileFormatFixtureTests` keeps a fixture of every past version of every kind under `Tests/Content/Formats/<kind>/v<n>`, and fails when a version constant goes up without a new fixture and a step. That is what keeps old projects loadable for years.

### The 2.0 step: node scenes to ECS prefabs

At ECS phase 6 `mfe upgrade --to 2.0` adds the ECS doc's converter (format 2 node scenes → format 3 entity prefabs, through the node-to-components bundle table) and two outputs it needs for sameness:

- **`upgrade-map.json`:** node path in the old scene → local entity id in the prefab, for every node. `verify` uses it to compare old and new objects one to one. It also turns `NodePath` exports into entity references.
- **Creation order kept.** Entities are written in the node tree's depth-first order, so physics bodies are added to Jitter2 and Box2D in the same order. A different order changes solver results.
- **Coordinates:** if the scaling doc's `WorldCell` + offset lands (before ECS phase 2), the converter splits positions into cell and offset; verify compares world positions in doubles.

### The code step: scaffold, then a worklist

The converter cannot know what a game's own node types do. For each game node type, `mfe upgrade` (Roslyn, which the generator already uses):

1. Generates a component struct with the type's `[Export]` fields, same names and defaults, so the converted scenes load the game's data.
2. Generates an empty system stub per callback the type overrides (`OnReady`, `OnProcess`, `OnPhysicsProcess`, `OnInput`, signal handlers), with the old body pasted in a comment and a link to the guide entry for that pattern.
3. Applies code fixes for every `MF2xxx` diagnostic that has a mechanical replacement.
4. Writes the worklist into the report: each type, its callbacks, its signals and groups, its `ProcessPriority`, every `GetNode` path, and which guide entries apply.

The agent then ports the bodies, one type per commit, running `verify` as it goes.

## The running migration guide

The guide is written by the PRs that make the changes, not after: every 2.0 PR that changes public API, a file format or behaviour adds its entry in the same PR. It is written for an agent that never saw the ECS discussions, so each entry says how and why.

**Where.** `docs/upgrade/2.0/` in the engine repo: `README.md` (the path above, in order), `patterns.md` (node-to-ECS table), `files.md`, `sameness.md` (pitfalls), and one page per subsystem as its ECS phase lands. `scripts/sync-docs.mjs` publishes it on the docs site. The game template's `AGENTS.md` (agent tooling A4) points to it.

**Enforced.** The PR template gains a "## Upgrade impact" section, like the existing "## State changes". `check.sh` fails a PR whose public API changed (from package validation's diff) or whose `FileFormats` versions changed when that section is empty and `docs/upgrade/` is untouched. "None" is a valid answer, written by hand.

### Entry format

Each entry has an id that matches its diagnostic, so an agent can go from a build message straight to the entry:

```markdown
### MF2014: OnPhysicsProcess becomes a FixedUpdate system
Why: node callbacks are a virtual call and a cache miss per node; systems run over
     packed components and can run on job workers (ADR 0xxx, ECS phase 6).
Before: (1.x code)   After: (2.0 code)
Automated: mfe upgrade scaffolds the system and component; the body is ported by hand.
Sameness: runs once per fixed tick in schedule order, not tree order. If two
     types depended on tree order, add .After(...). verify: compare Transform, Velocity.
```

### Node patterns to ECS (first draft, names follow the ECS proposal)

This table is the core of `patterns.md`. ECS API names are the proposal's and will change as the phases land; the table is updated in those PRs.

| 1.x pattern | 2.0 replacement | Sameness pitfall |
| --- | --- | --- |
| `Node` subclass with `[Export]` fields | Component struct(s) with the same fields + systems | Defaults must match: files omit default values |
| `OnReady` | System over `Added<T>`, or a `Startup` system | Runs when the command buffer applies, not mid-frame |
| `OnProcess(delta)` | `Update` system, `Res<Time>` | Order was tree order and `ProcessPriority`; now schedule order |
| `OnPhysicsProcess(delta)` | `FixedUpdate` system | Same 60 Hz tick, same step cap |
| `OnInput(event)` | System reading the input events resource | UI still consumes events first |
| `[Signal]` events | `Events<T>` queues, or change detection | Signals fired at once; events are read later in the frame |
| Groups | Tag components | Query order differs from group order |
| `GetNode<T>(path)`, `NodePath` exports | `Entity` fields set by the converter from `upgrade-map.json` | A path resolved at run time to a node added later needs a lookup system |
| `Node3D` parent and child | `Parent`/`Children`, `LocalTransform`/`GlobalTransform` | Propagation happens once per frame at a fixed point |
| `PackedScene.Instantiate()` | Prefab spawn through `Commands` | Spawned entities appear at the next sync point |
| `QueueFree`, `CallDeferred` | `Commands.Despawn`, commands at the stage end | Same end-of-frame timing as today's deferred pass |
| Autoloads | Resources (singletons) | Created before the first scene, as today |
| `Timer` node | Timer component + system | Ticks in the same schedule the node used |
| `CharacterBody3D.MoveAndSlide` | Character controller component + system (ECS phase 5) | Same Jitter2 queries in the same order |
| `AnimationPlayer`, `ProceduralLocomotion3D` | Animation components (ECS phase 4) | Clip time and phase must carry over |
| `UiLayer`, `UiDocument`, data models | Unchanged until ECS phase 7 | none |
| `Tr`, `SaveServer`, `AudioServer`, `ContentFiles`, `Jobs` | Unchanged | Save payloads that store node paths need a step in the game's `SaveSchema` |

The last row matters for shipped games: 2.0 must read saves a 1.x build wrote. Players' `.mfsave` files are upgraded by the game's own `SaveSchema` migrations on their machine, so the guide has an entry on mapping stored node paths to entity references.

## Proving the game is the same

"The same game" is checked, not claimed: the same inputs on 1.3 and on 2.0 must give the same pictures and the same values at every tick, within stated tolerances. The node tree and the ECS store state differently, so the agent tooling's raw state hash cannot be compared across them. The comparison uses named, semantic values instead.

**1. Baseline, on 1.3, kept light** (`mfe upgrade baseline`). The games are prototypes, so the baseline is a few minutes of work per game, not a test suite. Per scene, it runs with `--seed`, `--fixed-fps 60` and `--sync-load`, plays one recorded `.mfinput` replay (about 30 seconds of play), and saves to `upgrade/baseline/`:

- screenshots at a few frames (compared on the same driver only);
- a watch list per tick: the transforms and fields the game names in `upgrade/watch.json` (the player, key NPCs, score, health), keyed by node path. Default when the file is missing: every physics body's transform;
- events: scene changes, sounds started, saves written.

A fuller baseline (every node's exported values, A2 scenarios, timing) is optional and can be added to a game once it is past prototype.

The owner plays each scene once with `--record-input`, or an agent records it through the debug link. A scene with no recording still gets screenshots of its first frames.

**2. Verify, on 2.0** (`mfe upgrade verify`). It replays the same inputs, maps each old node path to its entity through `upgrade-map.json`, and compares per tick. The output names the first difference:

```text
FAIL tick 1843  Robot_03 (Robots/Robot_03 -> entity 211)
     GlobalTransform.Position.y  1.2500 -> 1.2731  (tolerance 0.0001 m)
     first divergent value; 1,842 ticks matched
     hint: MF2014 order pitfall (Robot depends on Terrain update order)
```

**Tolerances.** Positions 0.1 mm, angles 0.01°, other floats 1e-5 relative, integers and strings exact, pictures by the render goldens' threshold. Parallel systems may sum floats in another order, so exact float equality is not required; tolerances are set in one file and every loosening is a reviewed change.

**3. Timing.** `mfe perf` on the M5 checks 2.0 is not slower than the baseline on any scenario (frame p95 within 5%). It should be faster; the ECS doc's targets are the goal, not this gate.

**What breaks determinism, and what the guide says to do:**

- `Random.Shared` or `System.Random` without a seed → `GameRandom` (agent tooling A1), done on 1.3 before the baseline.
- Order: tree order and `ProcessPriority` become schedule order. The worklist lists every type with a priority, and verify's hint points at the pitfall.
- Physics insertion order: kept by the converter's creation order.
- Async loads: baseline and verify both force `--sync-load`.
- Wall clock and frame-time reads in gameplay → `Res<Time>` with the fixed step.

**In CI:** `UpgradeSample` (next section) runs baseline-then-verify on every engine PR once 2.0 previews start, so a change that breaks the upgrade path fails the PR that caused it, not a game months later.

## Deprecations, reference sample and API compatibility

### Deprecations in 1.3

`[Obsolete]` is for APIs with a replacement a game can switch to today. Most 2.0 replacements (systems, prefabs, `Commands`) do not exist in 1.3, so an obsolete warning there would point at nothing, and games built with warnings-as-errors would stop building. So 1.x uses two tools with one id scheme:

- **`[Obsolete(..., DiagnosticId = "MF2xxx", UrlFormat = ".../upgrade/2.0#{0}")]`** where the replacement exists now. Candidates in 1.3: the legacy `Engine` hooks (`OnUpdate`, `OnShadowPass`, `OnRenderMainPass`) in favour of nodes, the legacy file names, `Random.Shared` in game code (warning, from 1.3 with `GameRandom`).
- **An info-level "2.0 readiness" analyzer** in `MainframeEngine.Generators` for the rest: it flags `Node` subclasses, `OnProcess` overrides, `GetNode` string paths, `[Signal]`, groups and `PackedScene.Instantiate` with the guide entry that will replace them. Info level shows in the IDE and in `mfe upgrade --check`, never fails a build.
- In each 2.0 preview, a rule becomes `[Obsolete]` (warning) in the PR that ships its replacement, and the API is removed at 2.0 or at ECS phase 7.

### Reference sample

`Examples/UpgradeSample` is a small complete game (about 1,500 lines) built to touch every common pattern once: a character controller with input, a spawner using `PackedScene`, a timer, signals between a pickup and a HUD, a group-driven enemy loop, an `AnimationPlayer`, a data-bound RmlUi HUD, audio, and a save game. It has two folders:

- `v1/`: written now on the node API, with scenarios and replays. It records the baseline.
- `v2/`: the result of running `mfe upgrade` on `v1/` and porting it by the guide, committed at ECS phase 6 and kept current.

It is the guide's worked example (every entry links to its line in both versions), the input to the CI job above, and the first thing a new agent reads. The Demo still ports first as the full reference, and MOTH is the first real game (#347).

### API compatibility in CI

The .NET SDK's built-in package validation (`EnablePackageValidation`, `PackageValidationBaselineVersion`) compares the packed `MainframeEngine` against the last release, with no new NuGet dependency. `just pack` and the CI pack step run it.

- **1.3.x:** baseline v1.2.3. Catches accidental breaks in 1.3 and its fixes.
- **During 2.0 previews:** off for the ECS milestones (breaking is the point), but the guide check above still applies.
- **From 2.0.0:** baseline 2.0.0. A breaking change in 2.x fails CI unless it is listed in `CompatibilitySuppressions.xml`, and the PR then needs a guide entry. Breaks become deliberate, documented decisions.

## Hot reload

Assets can hot-reload in a running Debug game soon, on the node tree, because the reload functions already exist and only need a watcher. Code reload should wait for ECS phase 6: with all game state in plain components, a reload can keep the world, which the node tree cannot do.

### Assets: one watcher, per-kind reloaders

An `AssetHotReload` frame server, in the Debug-only DevTools assembly (in-game editor and agent tooling docs), watches the game's source `Assets/` with `DebouncedFileWatcher`, the same way `UiHotReload` finds its folders. It applies changes on the main thread at the frame start and logs each reload.

| File changed | Reload | Exists today |
| --- | --- | --- |
| `.rml`, `.rcss`, UI images, fonts | `UiHotReload` (unchanged) | yes, wired |
| `.mfres` (materials, animation libraries, curves) | `ResourceLoader.ReloadInPlace`: same instance, new values | yes, unwired |
| `.png`, `.jpg`, `.ktx2`, `.hdr` | `Texture2D.Reload`, through the upload queue | yes, unwired |
| `.glb`, `.fbx`, `.mfmeta` | re-import, swap the `Mesh` and `Skin` data in the cached resource, re-register LODs | `Evict` only; new |
| `.slang` surface shaders | run `slangc` if found (as the build does), rebuild through `PipelineStateCache`; keep the old pipeline on a compile error and show it in the log and on F12 | new |
| `.po`, `.mo` | `Tr.Reload` | yes, unwired |
| `.mfmusic` | the existing `ReloadMusic` path | yes, link-only |
| `.mfscene` | diff the old and new file, apply only changed properties to live instances matched by path; add and remove nodes; untouched live state is kept | new |

Scene reload as a diff is the useful kind: move a crate in the JSON and it moves in the running game, while the NPCs keep walking. On ECS the same diff applies to prefab entities through the local-id map. Writes from the in-game editor's Keep step are recognised by `ReloadInPlace`'s size-and-time stamps, so they do not reload twice.

Cost and safety: nothing in Release (the assembly is not referenced, `mf-export` publishes Release). In Debug the watcher costs one queue check per frame, held to 0 B by the allocation gate.

### Code: .NET Hot Reload first, world-preserving reload second

1. **.NET Hot Reload** (`dotnet watch`, or Rider and VS Code's apply changes): the runtime patches method bodies in place, with no state loss. ECS systems are methods over components, so most gameplay edits are body edits. The engine adds a `[assembly: MetadataUpdateHandler]` that rebuilds the schedule, query caches and generated tables after an update. The runtime refuses some edits ("rude edits"), such as changing a struct's fields. Check support on the M5 (macOS arm64) and with source generators in a spike before committing to it.
2. **World-preserving reload** for rude edits: serialize the world with the generated component codecs → `GameAssemblyLoader.Unload` → load the rebuilt assembly → deserialize, running component migrations when a layout changed. This keeps `GameAssemblyLoader`, which reverses one row of the editor phase-out table, as the in-game editor doc already does for picking.

Neither works under NativeAOT, and neither needs to: both are Debug-only. Agents rarely need hot reload, since they restart and replay; the debug link still gets `reload.assets` and `reload.code` methods, and the run report lists every reload so a replay that crossed one is marked.

## Profiler: keep the F12 overlay, fill the ECS gaps

The engine needs no new profiler. G10 is complete and allocation-free, and it stays where it is: the Profiler section of the separate F12 overlay, available in play mode and in the in-game editor's edit mode. It is not built into the editor's panels. The overlay's layer (`int.MaxValue`) already sits above the editor's (`int.MaxValue - 1`), so it works over edit mode as is.

What 2.0 adds:

- **A marker per ECS system**, emitted by the generator (one `ProfilerMarker` per system, category `Script`, and one per job a system schedules), so every system shows in the top-5 list and in traces with no code from the game. Node callbacks were never marked one by one (ADR 0219); systems are few, so marking all of them costs little.
- **ECS counters** beside the built-ins: entities, archetypes, chunks, structural changes and commands applied per frame. They replace `Nodes` once the tree is gone.
- **An upgrade check:** `mfe upgrade verify`'s timing step reads the same profiler through the run report.
- **Edit-mode check:** a test that the F12 overlay opens, records and saves a trace while the in-game editor is in edit mode, with the game paused and running.

One gap stays open: the full timeline (240-frame graph, per-thread lanes, range select) exists only in the frozen editor's Profiler tab. Once the editor is archived, a deep look means `Save trace` and Perfetto. That is probably enough; a timeline on F12 can be a later request (open question below).

## How it fits the other 2.0 plans, and tracking

Each step lands with the ECS phase or agent tooling step it depends on. Nothing here asks the ECS phases to change, only to write guide entries as they go.

| Step | What | Lands with | Needs |
| --- | --- | --- | --- |
| U0 | `FileFormats` + fixtures, `mfe upgrade` for 1.x files, legacy rename moved from the editor, readiness analyzer, first `[Obsolete]`, package validation vs v1.2.3, `docs/upgrade/2.0/` + PR template check | 1.3 | nothing |
| U1 | `UpgradeSample/v1` with scenarios; `mfe upgrade baseline` | 1.3 | seed and input record and replay (the light part of agent tooling A1) |
| U2 | Asset hot reload, scene diff (built: [Hot reload](../assets/hot-reload.md), ADR 0441) | any time; with in-game editor phase 1 (DevTools assembly) | nothing |
| U3 | ECS system markers and counters on F12 (built: [Profiler](../tools/profiler.md#counters)) | ECS phase 0 (generator) | nothing |
| U4 | Scene converter, `upgrade-map.json`, code scaffold and worklist (built: [Converting a game](../upgrade/2.0/converting.md), ADR 0440) | ECS phase 6 | ECS doc's bundle table |
| U5 | `mfe upgrade verify`; `UpgradeSample/v2`; CI job | ECS phase 6 | U1, U4, A2 |
| U6 | Code hot reload: `MetadataUpdateHandler`, then world-preserving reload (built: [Code reload](../tools/code-reload.md), ADR 0442) | after ECS phase 6 | generated codecs |
| U7 | Package validation baseline 2.0.0 | 2.0 release | U0 |

- **[ECS doc](ecs-migration.md):** its `mfe scene upgrade` becomes one step of `mfe upgrade --to 2.0`; its "two models side by side" risk is helped by the readiness analyzer, which names what is still node-based. Its scenario `SceneUpgradeKeepsDemoScenesIdentical` stays and gains the behaviour check of U5.
- **Agent tooling doc:** baselines are A1's replays and A2's scenarios; `verify` is A2's comparison with an old-to-new path map added. U2 and U6 live in its DevTools assembly and add `reload.*` methods to the debug link.
- **Scaling doc:** `WorldCell` + offset changes how positions are stored; the converter and `verify` handle the split.
- **In-game editor doc:** shares the DevTools assembly and the file write-back; the profiler stays out of it.
- **Editor phase-out (ADR 0291):** `FileExtensionMigration` moves to `mfe` (U0) and `GameAssemblyLoader` stays (U6). Both rows of its table change.

**Tracking**, per the repo convention: this doc is the source of truth, with [ADR 0316](../../memory/decisions/0316-upgrade-path-to-2-0.md); the GitHub milestone "2.0 upgrade path" holds one issue per chunk, each linking the doc. The 1.3 chunks (U0, U1) are separate issues so they can land in 1.3 before this proposal's later steps.

## Scenarios

- Given a 1.x project with a format 1 `project.mfproj`, a `.mscene` and a v1 node type, when `mfe upgrade` runs twice, then the first run renames and rewrites them to current formats, the second changes nothing, and the game loads both versions identically. Test: `UpgradeIsIdempotent`.
- Given a file with a format newer than the engine reads, when `mfe upgrade` runs, then it stops, names the file and changes nothing. Test: `UpgradeRefusesNewerFormats`.
- Given a version constant raised without a fixture and a step, when the tests run, then `FileFormatFixtureTests` fails naming the kind.
- Given `UpgradeSample/v1`'s baseline, when `v2` is replayed with `mfe upgrade verify`, then every tick matches within tolerance and screenshots match the goldens. Test: `UpgradeSampleMatchesBaseline` (CI).
- Given a ported type that depends on tree order, when verify runs, then it fails at the first divergent tick and names the entity, the value and the order pitfall.
- Given a running Debug game, when a `.mfres` material or a scene property is saved, then the next frame shows it and other live state is unchanged. Tests: `AssetHotReloadAppliesMfresInPlace`, `SceneHotReloadAppliesDiff`.
- Given a Release export, when its assemblies are listed, then no DevTools assembly or file watcher is in it.
- Given the in-game editor in edit mode, when F12's Profiler section is opened, then it records and saves a trace with the game paused and running.
- Given a PR that changes public API with an empty "Upgrade impact" section, when CI runs, then the workflow check fails.

## Decisions for the owner

- [x] Decided (owner, 2026-12-21, ADR 0316): no separate bridge release. 1.3 is the last 1.x and carries U0 and U1 beside G1g, with a lightweight baseline (`--seed`, input record and replay, `mfe upgrade baseline`).
- [ ] `[Obsolete]` only where a 1.x replacement exists, and info-level `MF2xxx` readiness diagnostics for the rest.
- [ ] 2.0 previews (`2.0.0-preview.N`) from `main` once ECS phase 1 merges.
- [ ] 2.0's runtime refuses node-format scenes with "run mfe upgrade", instead of reading them through facades forever.
- [ ] A new `Examples/UpgradeSample` (v1 and v2) beside the Demo.
- [ ] Code hot reload after ECS phase 6, keeping `GameAssemblyLoader`.

## Open questions

- Does MOTH build scenes in code? The converter only sees files; code-built scenes are ported by the agent and checked by verify alone.
- Do MOTH or other games have players' saves that must load in 2.0 (shipped builds, Steam Cloud)? That decides how much of the save guide entry is required.
- Is `Save trace` + Perfetto enough once the editor's Profiler tab is gone, or does F12 need a timeline?
- Should verify also compare audio (a hash of the mixed output per second), or are "sounds started" events enough?

## Sources

- Engine `main` at `fe3f357`: `docs/assets/scene-serialization.md` (Versioning), `docs/engine/project-and-gamehost.md` (code reload, UI hot reload), `docs/tools/profiler.md`, `docs/tools/dev-overlay.md`, `docs/proposals/editor-phase-out.md`, `Src/Resources/ResourceLoader.Reload.cs`, `Src/Resources/FileExtensions.cs`, `Src/Serialization/SceneDocument.cs`, `Src/Project/GameAssemblyLoader.cs`.
- [ECS migration proposal](ecs-migration.md), and the [agent tooling](agent-tooling.md), [scaling](engine-scaling.md) and [in-game editor](in-game-editor.md) proposals.
