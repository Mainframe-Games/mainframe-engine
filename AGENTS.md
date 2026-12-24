# Mainframe Engine

Instructions for any coding agent, or person, working here. Read `.agents/workflow.md` before starting work. This project follows the
[Mainframe workflow](https://github.com/Mainframe-Games/workflow): its `mf-*` skills are installed once per machine,
and `mf-start` begins every piece of work. `CLAUDE.md` only imports this file.

## Build & Run

Local commands are `just` recipes (run `just` to list them); CI calls `dotnet` directly. The solution is
`MainframeEngine.slnx` (XML format; there is no `.sln`).

```bash
just build            # dotnet build MainframeEngine.slnx — 0 warnings, warnings are errors
just test             # engine unit tests (Tests/MainframeEngine.Tests)
just test-render      # render tests: goldens + validation gate + allocation gate (needs a GPU/display; the editor's live in its repo)
just test-render-filter Water  # only the render tests a filter matches (a bare word = FullyQualifiedName~word)
just test-linux       # CI's Linux unit tests in Docker (x86_64 ubuntu:24.04)
just render-tests-linux  # render tests on lavapipe in Docker: checks/records the `lavapipe` goldens locally
just goldens-from-ci <run-id>  # a CI run's lavapipe frames without a golden → Goldens/lavapipe (review them)
just demo             # the Demo game: dotnet run --project Examples/Demo/Demo.Desktop (extra args: --scene Assets/Scenes/x.mfscene, ...)
just demo-screenshots # one PNG per Demo scene in docs/images/demo (README Showcase); `just qa` is an alias
just golden-update    # re-record render-test goldens for this driver; inspect the PNGs before committing
just format           # dotnet format (format-check is what CI runs)
just bench            # benchmarks vs Tests/MainframeEngine.Benchmarks/baseline.json (quiet machine only)
just bench-allocations  # 0 B benchmarks in baseline.json still allocate nothing; short run in-process, any machine (CI's bench-allocations)
just qa-settings      # saves + settings QA on the real Demo (rebind, restart, recover a damaged save) → artifacts/qa-settings
just template-smoke   # dotnet new mfgame against this checkout, build it, run it headless (CI job "template")
just template-smoke-package  # the same against this checkout packed as the MainframeEngine package; also publishes
just pack [version]   # NuGet: MainframeEngine + MainframeEngine.Templates → artifacts/nuget (build/pack-nuget.sh; fails on an API break against v1.2.3 not in MainframeEngine/CompatibilitySuppressions.xml; nuget.org on release)
just publish-local    # the Demo zip and the NuGet packages like the release workflow (artifacts/release, artifacts/nuget)
just export [args]    # mf-export: a game's export presets from project.mfproj (--preset, --all, --list, --pack-list; G5, docs/export/game-export.md)
just export-smoke     # the Demo exported packed (Assets.mfpak) vs its loose Release build, screenshots compared (needs a display, magick)
just l10n-check       # committed .mo files match their .po (CI runs it)
just mfe <group> …    # mfe, the engine CLI, in the current directory (G1c: `mfe anim rig|poses|bake|describe|check|list|render|gait`; `mfe sfx list|render`; `mfe upgrade [--check]`: old files and legacy names brought current, the MF2xxx list; `mfe scene upgrade [--check]`: scenes of nodes to scenes of entities)
just upgrade-sample   # Examples/UpgradeSample/v1: its `mfe upgrade baseline` recorded and reproduced (CI job "template (demo)"; docs/upgrade/2.0/sameness.md)
just l10n-engine      # the engine's own strings (settings menu, input names) → Assets/UI/settings/settings.pot
just tidy [branch]    # remove local worktrees and branches whose PR has merged (build/tidy.sh; --dry-run lists; test: build/tidy-test.sh)
just docs             # the docs site (Astro Starlight, docs-site/) with live reload; just docs-build = the Pages build
```

The editor, the video library and their tests, QA scripts and render tests live in
[mainframe-editor](https://github.com/Mainframe-Games/mainframe-editor) (ADR 0289), with this repo as its `engine/`
submodule.

Gates before committing anything substantial: `just build`, Release `dotnet build MainframeEngine.slnx -c Release
-warnaserror -p:CompileShaders=false`, `just test`, `just test-render`, `just format-check`, `just shaders-check`.

Build settings live in `Directory.Build.props` / `Directory.Packages.props` (central package
versions — never put `Version` on a `PackageReference`); the SDK is pinned in `global.json`.

Shaders are **Slang** (ADR 0144; rules in `docs/shaders/shaders.md#writing-shaders`: `mul(v, M)` with the C#
matrices, `SV_VulkanVertexID`, `glsl_mod`). They compile during `dotnet build` (`build/Shaders.targets`: `slangc
-target spirv -profile spirv_1_3 -matrix-layout-row-major -I Assets/Shaders/include`, incremental; without slangc
the build warns and ships the committed `.spv`). The committed `.spv` files are that fallback, so after any shader or
`include/*.slang` change also refresh them and commit them with `MainframeEngine/Assets/Shaders/shaders.lock` (CI
fails on stale `.spv`). A vertex shader writes only what its fragment shader reads (Slang drops unread fragment inputs,
and the leftover output is a validation warning):

```bash
just shaders          # slangc (the build's flags) + spirv-val on every shader, rewrites shaders.lock
just shaders-check
```

Light/shadow limits live only in `MainframeEngine/Assets/Shaders/limits.json` (the build generates
`ShaderLimits.g.cs` and `include/limits.slang`). Read content through `ContentFiles` (resolve the path with
`ContentPaths.Resolve` first), never `File`/`Directory` or a working-directory-relative path: exports serve it from a pack, and
`ContentIoAuditTests` fails on a direct read (a read that must see the disk says why with `// disk-io:`).

The engine is trim- and NativeAOT-clean (G19 phase 4, ADR 0259): `IsAotCompatible`, and `MainframeEngine/.editorconfig`
makes every trim, single-file and AOT diagnostic an error. Reflection over a runtime type says what it needs with
`[DynamicallyAccessedMembers]` (`Node` keeps the methods and public properties of every node type, `Resource` its public
properties); a suppression says why the warning cannot happen. Games export with `"nativeAot": true` through
`-p:MainframeNativeAot=true` (`build/MainframeGame.props`: `PublishAot` for game projects, the Steamworks shim compiled in
with `build/steamworks/*.rd.xml`); `just template-smoke-aot`, `just template-smoke-aot-linux`.

Every file extension the engine, editor, video library or tools define starts with `.mf` (`.mfscene`, `.mfres`,
`.mfmeta`, …; ADR 0249, `docs/assets/asset-pipeline.md#file-extensions`). Add new ones to `FileExtensions`;
`FileExtensionRuleTests` fails on an extension constant without the prefix. The legacy names (`.mscene`, `.mres`,
`.meta`, …) are read only through `FileExtensions` and renamed by the editor's `FileExtensionMigration`.

Render tests are tiered: run your subsystem's with `just test-render-filter <expr>` while developing, and the full
`just test-render` once before pushing. The render recipes (and `render-tests-linux`) hold one machine-wide lock
(`build/render-lock.sh`), so worktrees queue for the GPU instead of slowing and flaking each other. Record `lavapipe`
goldens from the branch's CI run with `just goldens-from-ci <run-id>` rather than a local Docker run.

Rendering changes must keep the render tests green; if output changes intentionally, run
`just golden-update`, inspect the PNGs and commit them (see `docs/tools/testing.md`). Per-frame code
must not allocate (allocation gate) and must produce no validation warnings.

### macOS

Vulkan runs through MoltenVK, bundled via the `Silk.NET.MoltenVK.Native` package — no install
needed to run. The Vulkan SDK (lunarg.com) is recommended for development (validation layers,
`slangc`). Windowing and input are SDL2 (Silk.NET SDL backend; GLFW is not referenced).
`VulkanLoaderBootstrap` (called in the `Engine` constructor after SDL is selected, before the
window exists) probes for a Vulkan library and hands the same one to SDL (`SDL_Vulkan_LoadLibrary`)
and to Silk.NET's `Vk` — required because modern macOS dyld no longer searches `/usr/local/lib` for
leaf-name dlopen, and the two would otherwise bind different libraries whose instances are not
interchangeable. HiDPI: use `Engine.FramebufferSize` (pixels), not `Window.FramebufferSize` (points
under SDL). The renderer enables `VK_KHR_portability_enumeration`/`VK_KHR_portability_subset`
capability-conditionally; Windows/Linux are unaffected. Render tests and `just qa` need the display
awake (`caffeinate -u -t 600 &`).

On macOS only a bundle's Info.plist sets an app's name (Dock tooltip, menu bar): `build/macos/DevAppBundle.targets`
(ADR 0096) assembles a dev `.app` (a symlink to the apphost) for the editor repo and for games. Games get theirs, named
and iconed from `project.mfproj` `name`/`window.icon`, through `build/MainframeGame.props` (ADR 0182: the showcase
repo's `just forest` runs `Forest Demo.app`).

## Project Structure

- `MainframeEngine/Src/Core/` — `Engine` base class, `GameTime`, `FPSCounter`, `Time` (ticks, Unix time), `GameRandom` (the run's seeded
  random numbers; gameplay code uses it instead of `Random.Shared`, analyzer MF2001); `Content/` — `ContentFiles`,
  the read-only content file system with `IContentSource` mounts (G19, `docs/assets/asset-pipeline.md#content-file-system`),
  and `.mfpak` packs (`PackWriter`, `PackReader`, `PackContentSource`, AES-256-CTR `PackCipher`; exports ship an encrypted
  `Assets.mfpak`, which `GameHost` mounts with the key the generator compiled into the game from `-p:MainframePackKey`,
  `PackKeys`; the project's `packKey`, format 6; `docs/assets/asset-pipeline.md#packs`, ADRs 0240, 0247)
- `MainframeEngine/Src/Math/` — 2D value types from GodotSharp (MIT): `Mathf`, `Vector2I`, `Rect2I`, `Color`/`Colors`, Godot's
  `Vector2` members as extensions on `System.Numerics.Vector2` (the one 2D vector). See `docs/math/math.md`
- `MainframeEngine/Src/Scene/` — Godot-style node tree: `Node`, `SceneTree`, `Node3D`/`Node2D`, transforms, `NodePath`,
  camera/light/sky/grid nodes (`Nodes3D/`, `Nodes2D/`), input events
- `MainframeEngine/Src/Nodes/` — drawable/network nodes: `SpineNode`, `NetworkNode` (meshes: `Scene/Nodes3D/GeometryInstance3D.cs`)
- Render world (#361, ADR 0325, `docs/rendering/render-world.md`): `Rendering/Meshes/RenderWorld.cs`, one ECS entity per
  `GeometryInstance3D` of a `World3D` with its model matrix, bounds and ranges in columns; `MeshRenderer.Extract` reads only
  nodes that called `MarkRenderDirty`, so a new property the renderer reads must call it (`ReportsRenderChanges`); `RenderWorld.Areas.cs`/`.Chunks.cs`
  (#441, ADR 0331) keep neighbours in the same chunks (blocks of 512 m, cells of 64 m) and what a chunk shares, so culling skips whole chunks; `RenderCulling.cs` (#362, ADR 0326) culls the
  rows on the workers for a view or a shadow pass into batches of a `RenderSet` (mesh + materials,
  `MeshRenderer.Batches.cs`): one `MeshDrawItem` per batch, its instances in `MeshViewDraws.Instances`;
  `InstanceWriter.cs` (#363, ADR 0327) writes them from the columns into the instance buffer on the workers
- GPU scene (#442, ADR 0410, `docs/rendering/gpu-scene.md`; `RenderServer.GpuCulling`, off by default): `Rendering/Meshes/GpuScene.cs` (the render world's rows in tables on the GPU, changed chunks copied), `GpuCull.cs` (one view's
  buckets and three compute passes, `Assets/Shaders/Mesh/Scene*.vk.comp.slang` with `include/gpu_scene.slang`), `MeshRenderer.GpuScene.cs`; a new row field or rule in `RenderCulling` needs the same in the kernels; `RENDER_GPU_CULLING=1` runs any render test with it
- Meshes of entities (#374, ADR 0350, `docs/rendering/render-world.md#entities`): `Rendering/Meshes/MeshComponents.cs` (`MeshInstance`, `VisibilityRange`), `EntityMeshes.cs` (changed chunks of the
  game's world into the render world, on the workers), `MeshRenderer.Entities.cs` (`EntityLook`: mesh and materials that entities share), `EntityMultiMeshes.cs` (`MultiMeshInstance`, ADR 0368), `FacesCamera` (billboards, posed per view in `MeshRenderer.Entities.cs`)
- A game of systems (#374, ADR 0351, `docs/rendering/camera-and-environment-of-entities.md`): `Rendering/Camera/` (`CameraView`; `IViewCamera`: engine code asks `SceneViewport.ViewCamera`, never `ActiveCamera3D`),
  `Scene/SceneEnvironment.cs` (the settings and sky of a `WorldEnvironment` or a world resource; the renderer reads `World3D.ActiveEnvironment`), `Project/GameSetup.cs` (`GameHost.Run(args, setup, …)`, `GameExit`)
- Views into a texture (ADR 0399, `docs/rendering/camera-and-environment-of-entities.md#views-into-a-texture`): `Rendering/Camera/OffscreenView.cs` (`OffscreenView`, `RendersTo`), `OffscreenViews.cs` (a `SubViewport` outside of the
  tree for each; a world of its own is worked out there too, so what the tree does each frame to show its world must be done in `Studio` as well)
- Lights, decals and probes of entities (#371, ADR 0340, `docs/rendering/lights-of-entities.md`): `Lighting/Entities/` (`OmniLightSource`, `SpotLightSource`,
  `DirectionalLightSource`, `ReflectionProbe`, `LightProbes`; `EntityLighting` gathers all once a frame), `Rendering/Meshes/EntityDecals.cs`
  (`DecalProjector` + `DecalSettings`); `LightProbeBake` and the world resource `LightProbeBakes` (ADR 0397), on `Lighting/Probes/ProbeBaking.cs`, which `LightProbeVolume` runs on too; `DayCycle` (ADR 0390, what the `DayNightCycle` node runs on too; `DayCycles` moves its lights before `PostUpdate`)
- Render origin (#440, ADR 0323, `docs/rendering/render-origin.md`): `Rendering/RenderOrigin.cs`; whatever is written for a shader
  is relative to `World3D.RenderOrigin` (`FrameContext.Origin`), CPU code stays in node coordinates;
  shader patterns fixed to the world put it back (`originToWorld`, `renderOriginUv` in `include/frame.slang`); `RENDER_ORIGIN=1024,-2048` runs any render test
  with one. Game surface shaders and compute passes keep world coordinates: `SurfaceShaderCompiler` and
  `Mesh/InstancesRelative.vk.comp` convert
- Rendering features (G6, `docs/rendering/rendering-features.md`): mesh levels of detail (ADR 0245: `MeshLod` in
  `Rendering/Resources/Mesh.cs`, `Rendering/Meshes/LodSelection.cs`, authored `_LODn` import in
  `Resources/Import/ModelLods.cs`), forward decals (ADR 0246: `Scene/Nodes3D/Decal.cs`, `Rendering/Meshes/DecalSelection.cs`
  and `DecalAtlas.cs`, `Assets/Shaders/include/decals.slang`, set 0 bindings 8 and 9), `.hdr` sky panoramas
  (`Rendering/Sky/HdrImage.cs`); generated LODs through meshoptimizer (ADR 0256: `Rendering/Meshes/MeshSimplifier.cs`,
  `ModelLods.Generate`, the `mfmeshopt` shim in `Native/MeshOpt`); PBR is the default shading (ADR 0255:
  `StandardMaterial3D` v2, `.mfmeta` `format` 2; texture streaming (ADR 0302, `rendering.textureStreaming`/`textureBudgetMB`:
  `Rendering/Streaming/` `TextureMipRequest`, `TextureResidencyPlanner` (pure policy), `TextureStreamer` (job reads into
  mapped staging, one-level swaps) and `TextureReport`, `Core/Content/ContentFileHandle.cs` (positional reads, packs
  included), `Rendering/Meshes/MeshRenderer.TextureRequests.cs`, `TerrainLayerPacker.Streaming.cs` (terrain arrays from
  per-layer KTX2, up to 8192), `TerrainData.ChunkLayerMask`, the dev overlay's Textures panel; `docs/rendering/texture-streaming.md`); clouds and cloud shadows
  on the physical sky (ADR 0297: `Rendering/Sky/CloudField.cs`, `Assets/Shaders/include/clouds.slang`, the baked field at set 0 binding 12,
  `Rendering/Post/VolumetricClouds.cs`, `rendering.cloudQuality`; `docs/rendering/clouds.md`)
- Particles (ADRs 0206, 0303): `Scene/Particles/` (`ParticleProcessMaterial`, shared 2D/3D; `ParticleSimulation3D`, the CPU
  target of both nodes (planar for 2D), with per-particle `ParticleRandom` streams and `ParticleCurveTables`;
  `ParticleEmitterDriver`, the clock and target switch both nodes share; `ParticleSimulationTarget`, `ParticleState`; `ParticleEffect3D` + `ParticleEmitter3D`, run by `ParticleEmitters`:
  particles of entities, #370, ADR 0339; `ParticleEffect2D` + `ParticleEmitter2D` on the canvas, run by `ParticleEmitters2D`, ADR 0365; `ParticleQuads`, shared with `GpuParticles2D`),
  `Scene/Nodes3D/GpuParticles3D.cs`, `Scene/Nodes2D/GpuParticles2D.cs`, `Rendering/Particles/` (`ParticleRenderer`, its
  own pipelines, not `MeshRenderer`; `ParticleSimulator`: the GPU target's compute kernels
  `Assets/Shaders/Particles/ParticleSimulate`/`ParticleInstances`/`ParticleSort` (bitonic) with `include/particles.slang`,
  GPU `EmitParticle`, and indirect draws; 2D draws in the canvas, `Canvas/CanvasParticle.vk.vert`, one
  `vkCmdDrawIndirect` per emitter); see `docs/rendering/particles-3d.md`
- Paths (ADRs 0215, 0242, 0243): `Scene/Nodes3D/Paths/` (`Path3D`, `PathFollow3D`: progress, rotation modes, `Speed`;
  `PathMotion`, `CurveTerrainFit`) and `Scene/Nodes2D/Paths/` (`Path2D`, `PathFollow2D`) over `Resources/Curve3D.cs`
  (`Closed`, tangents, `UpVectorEnabled`) and `Resources/Curve2D.cs`, both baked (with a closest-point grid) by
  `Resources/CurveBaker.cs`; followers as entities in `Ecs/Paths/PathFollowers.cs` (ADR 0336, curves through `ResourceHandle<T>`); moving platforms are `AnimatableBody3D`/`2D` with `CharacterBody*` platform riding; see
  `docs/navigation/paths.md`
- Terrain (`docs/worlds/terrain.md`): `Scene/Nodes3D/Terrain/` (`TerrainGround`, the terrain without a node or an entity, with a host that shows it: `Terrain3D`, or `Entities/Terrains.cs` for the `Terrain` component, ADR 0394; `TerrainFoliage` likewise);
  materials and meshes are keyed by `TerrainData`; `Generated` marks entities that the engine made and scenes leave out
- Water of entities (ADR 0395, `docs/worlds/water.md#water-of-entities`): `Scene/Nodes3D/Water/Entities/` (`River`, `Ocean`, `SprayCards`; `Rivers`), on the cores shared with the nodes: `RiverWater`, `RiverChannel` (carving), `OceanSurface`, `SprayMesh`
- Trees of entities (ADR 0396, `docs/worlds/procedural-trees.md#trees-of-entities`): `Src/Trees/Entities/` (`TreeInstance` of a `TreeSpecies`, `Forest` of `TreePlacements`), on `Src/Trees/TreeStand.cs`, which `TreeScatter` shows too;
  `SurfaceMaterials` is a material per surface behind one handle, `MultiMesh.Range` who sees a batch, `Physics/3D/CompoundShape3D.cs` several shapes in one collider
- Water (G8c, `docs/worlds/water.md`): `Scene/Nodes3D/Water/` (`River3D` with its builder and carver,
  `WaterQueries`; `Ocean3D`, a camera-centred clipmap, and `OceanWaves`, the CPU replica of the 12 Gerstner waves, ADR 0298),
  `Rendering/Resources/WaterMaterial3D.cs`, `Rendering/Water/` (`WaterTextures`, the scene copy), `Assets/Shaders/Water/`
  with `include/water.slang`, `include/ocean_waves.slang` and `include/hex_tiling.slang` (shared with the terrain splat)
- `MainframeEngine/Src/Jobs/` — the job system (#242, ADR 0293): static `Jobs` (`Schedule`/`Run`/`CompleteAll`,
  `WorkerCount`, `project.mfproj` `jobs.workers`), `JobHandle` (`Combine` for fan-in, `Complete` helps), `JobLane` (frame before background), the internal
  `JobGraph` (a fixed graph replayed each frame, ADR 0321), `IJobChunk` (thread
  index for per-thread scratch), the internal `JobScheduler` (dedicated workers, per-worker allocation totals for the
  gates); navigation's async queries run on it; see `docs/engine/jobs.md`
- `MainframeEngine/Src/Ecs/` — the ECS core 2.0 moves the engine onto (ADR 0319, `docs/proposals/ecs-migration.md`; used by
  the render world and beside the scene tree so far): `World` (entities as generational `Entity` handles; `Spawn`/`Despawn`/`Add`/`Remove` are
  structural and refused while a query iterates), `Archetype`s of native struct-of-arrays `Chunk`s (16 KB, then 128 KB), `Query` /
  `QueryBuilder` handing out `ChunkView` columns as spans, `ComponentType<T>`, `ITag`; `Commands` (structural changes
  recorded in a loop, applied at `World.ApplyCommands`; spawns reserve their handle at once); `Prefab` (captured from a world, copied in
  blocks by `World.Spawn(prefab, …)`, ADR 0330; `IEntityReferences` names a component's `Entity` fields); per-column change ticks per
  chunk (`Column<T>`/`Get<T>` stamp, `ReadColumn<T>`/`Read<T>` do not; `ChunkView.HasChanged<T>`); `Systems/` (ADR 0320:
  `[System]` static methods in partial classes, turned into `EcsSystem`s by `MainframeEngine.Generators/SystemGenerator.cs`,
  MFG013/MFG014, mistakes caught by `EcsAnalyzer.cs`, MFG015/MFG016; `Events.cs`: `EventReader<T>`/`EventWriter<T>` parameters, a cursor per system, ADR 0352; `ref`/`in`/`Span` components, `Res<T>`/`ResMut<T>` world resources, `Commands`, `Lookup<T>`/`LookupMut<T>` for components of other entities (ADR 0391), `World` for a system that runs alone (ADR 0392); `Schedules` plans each
  `Schedule` into a fixed `JobGraph` with sync points for commands (ADR 0321), the same world on any worker count); `Transforms/` (#364, ADR 0328, `docs/engine/transforms.md`:
  `LocalTransform`, `GlobalTransform`, their `…2D` twins, `Parent`, `WorldCell`/`WorldPosition` (64 m cells, ADR 0323); `World.Hierarchy`, the breadth-first index derived from `Parent`;
  `TransformPropagation`, the end of `Schedule.PostUpdate`); beside a scene tree since #365 (ADR 0329): `SceneTree.World` and
  `SceneTree.Schedules` (`Scene/SceneTree.Ecs.cs`, run by `Tick`), `Node3D.Entity`/`Node2D.Entity` mirrored by `Scene/NodeEntities.cs`; `Timers/Countdown.cs` (the `Timer` node for an entity); `EntitySlots.cs` (what a server keeps on the heap for an entity); 0 B in steady state; see `docs/engine/ecs.md`
- `MainframeEngine/Src/Ecs/Scenes/` — scenes of entities (#375, ADR 0354, `docs/assets/entity-scenes.md`): `EntityScene` (`.mfscene` format 3, a `Prefab` with names; `SceneEntities`; the tag `WithScene`: spawned beside a scene and despawned with it), `EntitySceneReader`,
  `SceneWriter.Entities.cs`, `ComponentSchema` (generated for every `[Component]` struct by `MainframeEngine.Generators/ComponentGenerator.cs`, MFG017; new engine components need the attribute and a parameterless constructor with their defaults);
  models load as `EntityScene`s made from the importer's `ModelPart`s (`Resources/Import/ModelPart.cs`, ADR 0402; `PackedScene.Entities`, ADR 0357) and stay references in files (`SceneInstance`)
- `MainframeEngine/Src/Navigation/` — G3a ([ADRs 0227/0228](memory/decisions/0227-grid-navigation-core.md)): `AStarGrid2D` (Godot's grid
  A*, jump point search, span queries, 0 B, deterministic), `AStar2D`/`AStar3D`, `NavigationServer2D` (one map per
  `World2D`, synced after each fixed step), `Nodes2D/` (`NavigationGrid2D` + `NavigationGridData`, `NavigationAgent2D`),
  `Baking/` (`INavigationGridBaker` seam, the physics baker through queries only, `TileMapLayerBaker`: live grids from a
  `TileMapLayer`, G3.6), `Avoidance/` (G3.7, ADR 0250: `Orca2D`, an RVO2 port under Apache-2.0 with
  `LICENSE-RVO2.txt`, and the per-map `AvoidanceSimulation2D`, a job from 384 bodies on, ADR 0335, shared with entities that have an
  `AvoidanceAgent2D`) with `Nodes2D/NavigationObstacle2D`; `Polygons/` (G3.9, ADR 0261:
  `NavigationPolygon`, the Clipper2 bake and own convex `PolygonPartition`, the map's `NavMesh2D` + `NavMeshSearch`: polygon
  A* and the funnel) with `Nodes2D/NavigationRegion2D`, `NavigationLink2D` and `Baking/NavigationPolygonBaker2D`;
  `NavigationQueryWorkers` (G3.10, ADR 0262: `QueryPathAsync` in lanes on the shared job workers, delivered at the next
  sync);
  `NavigationServer3D`/`NavigationMap3D` with `Nodes3D/` (`NavigationGrid3D`, `NavigationAgent3D`) and
  `Baking/GridPhysicsBaker3D` (G3.11, ADR 0263: grids on the XZ plane, the 2D grid code shared); `Meshes3D/`
  (G3.12, ADR 0264: `NavigationMesh`, `RecastBaker`, `DetourMesh3D` — the only DotRecast callers) with
  `Nodes3D/NavigationRegion3D`; `Entities/` (#369, ADR 0337: `PathAgent2D`/`PathAgent3D`, moved on by the servers after the sync as a job,
  paths in slots; `PathOf(agent)`; ADR 0366: ground of entities, `WalkableArea2D`/`3D`, `WalkableGrid2D`/`3D`, `WalkableTiles2D`, `PathLink2D`, compared with the map's parts
  (`MapParts.cs`, which nodes fill too) before each sync by `WalkableEntities`; ADR 0367: `Baking/GroundBaker.cs` bakes it from components, without physics); see
  `docs/navigation/navigation.md`
- `MainframeEngine/Src/Animation/` — `Animation` (transform, value, bezier, method, audio and event tracks; cubic, transitions),
  `AnimationLibrary`, `AnimationPlayer` (ADRs 0207, 0244), `SkeletonPoser` + `SkeletonPoseQueue` (#366, ADR 0332: a player asks for a
  skeleton's pose, the first reader has all of the tree's worked out as one job; `Skeleton3D.FinishPose`), `SkeletonPose` (bones and pose, of nodes and entities),
  `Entities/` (ADR 0355, `docs/animation/entities.md`: `Skeleton` of a `Rig`, `Skinned`, `BoneAttachment`; `Skeletons` has the poses, finished at the start of the transform propagation; ADR 0356: `Animator`, `AnimationTarget`, `ClipEvent`, played by `Animators` before `PostUpdate`; `ClipClock`, `PoseMixer` and `RootMotionTracks` are shared with `AnimationPlayer`; ADR 0400: `EntityValues.cs`, value tracks into component fields through `ComponentSchema`; ADR 0358: `BoneIk`, an entity per limb, `BoneChain` shared with `TwoBoneIk3D`; ADR 0359: `Walker`, `WalkerJoint`, `WalkerSettings`, walked by `Walkers`), `PropertyBinding`/`AnimationValueOps` (typed property writes),
  `[AnimationMethod]` (generated invokers, MFG011); `Humanoid/` (G1c, ADR 0281: `HumanoidBone` (VRM set), `JointAngles`,
  `HumanoidMap.Detect` (names, structure, `.mfmeta` `humanoid` overrides), `HumanoidRig` (canonical angles ↔ rig rotations),
  `HumanoidLimits`, `HumanoidPoses`); `Authoring/` (on `HumanoidRig.Pose`, bones with or without a node: `Rig.CreatePose`, ADR 0401; G1.13, ADR 0282: `PoseScript` + `PoseScriptParser`, `TwoBoneIk`,
  `PoseBaker` (sparse cubic keys, refinement), `ClipSampler`, `AnimationHash` → `Animation.BakedHash`, `PoseLibrary`
  (library `.mfres` write and the `.mfmeta` `libraries` link the importer reads); G1.14: `ClipDescriber` (clips read back
  in canonical terms), `PoseEditScript` + `PoseScriptParser.ParseEdit`, `PoseEditor` (edits on top of the keys), `TrackKeys`; G1.15: `AnimationChecks` (ground, foot slide, range, flips,
  spikes, loop, start/end, root, physics; `AnimationCheckReport`, named tolerances)); `Procedural/` (G1g.1:
  `GaitStyle` (built-ins `walk`, `run`, `sneak`, `limp` in code), `GaitCore` (phase clock, foot timing, landing
  prediction; structs), `LocomotionRecorder` (node output → clip for the checks and `mfe anim gait`); G1g.2: `Inertializer` (switches); stairs through `GaitStyle.StepHeight` and
  `CharacterBody3D.MaxStepHeight`, `AnimationCheckOptions.Ground`; `WalkerCore` (the walker itself, of nodes and entities through a `WalkerHost`, ADR 0359); `LocomotionCrowd` (G1g.2d: a tree's walkers updated
  together: the feet (on Jolt, ADR 0345), then the pose maths and the skeletons' writes (ADR 0333), one job each; the camera for the levels of detail);
  G1g.3: `Balance` (capture point, support), `GetUpMotion` (canonical get-up from face up or down)); `Matching/` (G1g.4a:
  `MotionDatabase` + `.mfmotiondb` frames, `MotionFeatures`, `MotionDatabaseBuilder`; `mfe anim motiondb`; G1g.4b:
  `MotionSearch` (SIMD brute force) + `MotionSearchBounds` (block boxes), `MotionDatabase.Search`; G1g.4c:
  `ProceduralLocomotion3D.Database`, playback in `Procedural/WalkerCore.Matching.cs`); `Import/` (G1g.4d:
  `BvhFile`, `BvhImport`: retarget onto any rig, 100STYLE's XSens map; `mfe anim bvh`, BVH in `mfe anim motiondb build`) with
  `Scene/Nodes3D/ProceduralLocomotion3D.cs` (clip-free walking on skeletons and `Node3D` joint rigs: planted, rolling feet,
  `DriveBody`, `MoveTo`, `WriteMask` with clip layers handed over both ways, `LookAt`; `UseJobs` and `Detail`
  (`LocomotionDetail`: Full, Reduced, Far, Off by camera distance); `ApplyImpulse`: staggers, sway, the upper body active through `Simulator`, falls and get-up; `Injure`/`GetInjury`: per-leg injury, limps); `HumanoidRig` also over `Node3D` joints (`RigJoints`: `SkeletonJoints`, `NodeJoints`);
  `Scene/Nodes3D/{Skeleton3D,Skin,BoneAttachment3D,TwoBoneIk3D}.cs` (runtime two-bone IK on bones or node chains, ADR 0311; on bones solved with the waiting poses, `Skeleton3D.RunWaiting`, ADR 0334); compute pre-skinning in `Rendering/Meshes/MeshSkinning.cs`; skinned
  glTF/FBX import (ADR 0208). See `docs/animation/animation.md`
- `MainframeEngine/Src/Rendering/Resources/`, `Rendering/Meshes/` — `Mesh`/primitives, `StandardMaterial3D`, `Texture2D`;
  `MeshRenderer` batching, `PipelineStateCache`, picking, sub-viewports; `Src/Resources/Import/` — texture/model (Assimp) importers;
  block compression (ADR 0301, `docs/assets/texture-compression.md`): `Src/Imaging/` (`TextureCompression` over `mfbcn`,
  `Ktx2`, `CompressedImage`), `Rendering/Resources/CompressedTextures.cs`, `Resources/Import/TextureCache.cs` (per
  machine), the terrain's `TerrainLayerPacker.PackCompressed`, the export's `Tools/MainframeEngine.Export/TextureCook.cs`;
  `Rendering/Shaders/` + `Assets/Shaders/include/mainframe/` — game shaders are Slang surface shaders (ADR 0237: `.slang`
  files starting `import mainframe.spatial;` or `…canvas;`; `SurfaceShaderCompiler` generates every pass, `SlangReflection`
  reads `struct Material` into `x.slang.mflayout.json`, `SurfaceShaderBuild` builds them: `just canvas-shaders`, checked by
  `just shaders-check`); spatial ones draw as `ShaderMaterial`s on meshes (ADR 0205, `MeshRenderer.Spatial.cs`) and read
  global parameters from `struct Globals` (ADR 0308: `RenderServer.SetGlobalShaderParameter`, `GlobalShaderParameters`)
- `MainframeEngine/Src/Servers/` — `ServerRegistry`, `RenderServer`
- `MainframeEngine/Src/Audio/` — `AudioServer` (SoundFlow; null device when there is no audio device), buses,
  `AudioStream`, audio nodes (`AudioPlayer`/`2D`/`3D`, `AudioListener3D`), sounds of entities in `Emitters/` (#370, ADR 0338: `AudioEmitter3D`/`2D`, `AudioEmitter` without a place,
  `AudioBusName`, `AudioListener`, and `MusicPlayer` + `MusicPlayers` for adaptive music, ADR 0390; gathered by `AudioServer.Process`); adaptive music in `Music/` (`MusicDirector`,
  `.mfmusic`, ADR 0196, shared with the editor's songs; the runtime: `AdaptiveMusic` resource, `AdaptiveMusicInstance`,
  `AdaptiveMusicPlayer` node, `MusicVoice` in `Graph/` per `AudioBusInfo.MusicVoices`); DSP shared with the editor in
  `Dsp/` (`Svf`); audio-thread code in `Graph/`, lock-free
  rings + streaming in `Threading/`, decoders in `Decoding/`. Game code never calls SoundFlow: it goes through
  `AudioServer` (commands to the audio thread). See `docs/audio/audio.md`
- `MainframeEngine/Src/Recording/` — gameplay recording (ADR 0190): `GameRecorder` (`SceneTree.Recorder`: `Start`/`Stop`/`Mark`/`Keep`/`Skip`),
  an ffmpeg child process for the encode and mux (the engine never links an encoder), a float WAV, and the `.mfcap.json` sidecar
  Cutback reads; fed by the renderer's `IFrameStreamSource` and the audio server's capture tap. See `docs/tools/recording.md`
- `MainframeEngine/Src/Physics/` — M6 physics: `PhysicsServer3D` (Jolt) / `PhysicsServer2D` (Box2D.NET), spaces, body
  nodes (`StaticBody*`, `RigidBody*`, `CharacterBody*`, `Area*`), `CollisionShape*`, shape resources, queries; joints
  (`Joint3D`/`Joint2D` + their types, `PhysicsSpace*.Joints.cs`; the 3D ones
  on one constraint of the engine's in Jolt's solver, `Native/Jolt/shim/joints.cpp`, ADR 0344) and ragdolls (`Ragdoll/`: `Ragdoll3D`,
  `PhysicalBone3D`, `PhysicalBoneSimulator3D`; ADR 0211/0212; `Ragdoll3D` drives and partial simulation, ADR 0311, `docs/physics/physics-joints.md`)
- `MainframeEngine/Src/Physics/3D/Jolt/` — the only code that calls Jolt (ADRs 0313, 0341, 0343, 0344, 0347; large shapes made on the workers when their body enters, ADR 0346): `MfJolt` (the
  `mfjolt` C ABI), `JoltShape`, `JoltWorld` (bodies, poses and rays in arrays; steps on the job workers), `JoltBackend3D` + `JoltShapes` (what `PhysicsSpace3D` runs on); joints in `JoltWorld.Joints.cs`
- `MainframeEngine/Src/Physics/3D/Entities/` — bodies of entities (#372, ADR 0348): `Body3D`, `Collider3D`, `BodyVelocity3D`, `Character3D` (moved together by `EntityBodies3D.Characters.cs` with `CharacterMover3D`, shared with `CharacterBody3D`); `EntityBodies3D` syncs written chunks into Jolt and awake
  bodies out of it; `TransformPropagation` draws them between two steps; `docs/physics/physics.md#bodies-of-entities`
- `MainframeEngine/Src/Physics/2D/Entities/` — the same in 2D (#373, ADR 0349): `Body2D`, `Collider2D`, `BodyVelocity2D`, `Character2D`; `EntityBodies2D` writes back from Box2D's move events; `CharacterMover2D`
  is shared with `CharacterBody2D`; `PhysicsSpace2D.Queries.cs` (`SpaceQuery2D`: one per thread) has every query
- Joints of entities (ADR 0369, `docs/physics/physics-joints.md#joints-of-entities`): `Physics/JointComponents.cs` (`JointAxis`, `JointState`, `JointBroke`), `BodyJoint3D`/`BodyJoint2D` and what they hold with in
  `EntityJoints3D`/`EntityJoints2D`; nodes are described through the same components (`BodyJoint3D.Describe`, `JointMaker2D`)
- `MainframeEngine/Src/Physics/ContactEvents.cs` — contacts and triggers of entities as events (ADR 0353): `ContactBegan`/`ContactEnded` (`ReportsContacts` on a body), `TriggerEntered`/`TriggerExited`
  (`Trigger3D`, `Trigger2D`); `EntityPairs` compares steps; `EntityBodies*.Contacts.cs`
- `MainframeEngine/Src/Resources/`, `Src/Serialization/` — `Resource`, `PackedScene`, loader/savers, `AssetDatabase`;
  `[Export]`/`[Signal]` attributes, `TypeRegistry`, JSON scene format
- `MainframeEngine.Generators/` — Roslyn source generator registering node/resource types (referenced as an analyzer)
- `MainframeEngine.Steamworks/` — the only code that touches Facepunch.Steamworks: `Src/` built twice under one assembly
  name (`Win64/`, `Posix/`, against Facepunch's two builds), copied to `<output>/steamworks/{win64,posix}/`
- `MainframeEngine/Src/Rendering/` — Vulkan renderer, meshes/materials/textures, camera math, sky, shadows, scene grids,
  Spine renderer, `DebugLines`, `Gizmos/` (`GizmoDrawList`: the editor's pixel-wide anti-aliased lines, shaded solids and
  SVG icons, `docs/rendering/gizmos.md`; `ScreenGizmos`: light + axis gizmos), `Post/` (ADR 0163: `PostEffect` stages and
  stack, the depth prepass and motion vectors, auto exposure, glow, light shafts, FXAA; `docs/rendering/post-processing.md`),
  screen-space reflections (ADR 0299: `include/hiz.slang`'s Hi-Z trace for water and opaque PBR, `Post/ScreenSpaceReflections.cs`
  and `include/ssr.slang`, set 0 binding 10; `docs/rendering/screen-space-reflections.md`)
- World-space UI (G11, `docs/ui/world-space-ui.md`): `Scene/Nodes3D/Label3D.cs` (multi-line, fallbacks, `FixedSize` via
  `Rendering/Meshes/Billboard.cs`), `Text/TextLayout.cs` (line breaking shared with `Label2D`), `Text/LocaleFallbackFonts.cs`,
  `UI/World/` (`UiMarker3D`, `UiMarkerHost` + `Assets/UI/markers/`, ADR 0254; `UiPanel3D` + `UiPanelTarget`, ADRs
  0252/0253), `UI/IUiContextHost.cs` (layers and panels own contexts), `UI/UiServer.Panels.cs` (gating, ray input),
  `UI/Rendering/VulkanUiRenderer.Panels.cs` (segments replayed before the scene through `IPreSceneRenderer`, resolve +
  mips), `Texture2D.FromGpuSource`; `Rendering/Text/Text3DRenderer.cs` (unshaded labels batched with atlas page groups,
  ADR 0258; `Assets/Shaders/Text/`, `include/text3d.slang`), `IgnoreExposure` on labels and panels (ADR 0257: auto
  exposure read back in `Rendering/Post/AutoExposure.cs`, `PostExposure`)
- `MainframeEngine/Src/UI/` — game UI (M8): `Rml/` managed RmlUi binding over the `mfrmlui` C ABI, `Rendering/`
  `VulkanUiRenderer`, `UiServer`/`UiLayer`/`UiDocument`/`UiElement`; widget library and fonts in `Assets/UI/`
- Input, rays and the camera for systems (ADR 0373, `docs/engine/ecs.md#input`): `Scene/Input/ActionInput.cs` (events sent by `SceneTree.PushInput` when nobody took the input), `Rendering/Camera/SceneView.cs`, `PhysicsDirectSpaceState3D`/`2D` as world resources (`Scene/SceneTree.Ecs.cs`), `Scene/Input/InputRebinding.cs` ("press a key", on `InputCapture` as the `InputRebinder` node)
- Ragdolls of entities (ADR 0371, `docs/animation/entities.md#ragdolls`): `Animation/Entities/RagdollComponents.cs` (`Ragdoll`, `RagdollBone`), `Physics/3D/Entities/EntityRagdolls3D.cs` (bodies, joints and drives around a step), `Physics/Ragdoll/RagdollPose.cs`, `RagdollPart.cs` (shared with `PhysicalBoneSimulator3D`); walkers fall with them through `Animation/Procedural/WalkerRagdoll.cs` (ADR 0372)
- Spine of entities (ADR 0370, `docs/2d/spine-of-entities.md`): `Animation/Entities/SpineFigure.cs`, `SpineFigures.cs` (clips, vertices on the workers, drawing), `Rendering/Spine/SpineModel.cs`, `SpineAtlasTextures.cs` (shared with `SpineNode`), `SpineCanvas.cs` (triangles on the 2D canvas, shared with `SpineSprite`)
- 2D of entities (ADRs 0362 to 0365, `docs/2d/sprites-of-entities.md`): `Rendering/Canvas/Entities/` (`Sprite`, `DrawOrder`, `CanvasLook`; `EntityCanvas` culls, sorts and writes them on the workers into the nodes' `CanvasFrame`; `SpriteAnimator`,
  `SpriteClock` shared with `AnimatedSprite2D`; `Drawing` of a `CanvasDrawing` (`PolygonDrawing`), `TileLayer` of a `TileMap`, the resource that `TileMapLayer` nodes have inside (`Scene/Nodes2D/Tiles/TileMap.cs`), `CanvasLabel` for `TextLabel`s, `CanvasLight`, `CanvasProfile` in `SceneEnvironment.Canvas`; ADR 0398: `SpriteGroup` for groups and clips, `CanvasBone` + `CanvasSkin` in `CanvasBones.cs`, with `PolygonSkin` shared with `Polygon2D`), `Rendering/Camera/` (`CameraView2D`, the `CanvasView` resource; `CameraScroll2D` shared with `Camera2D`)
- Screens of the engine without nodes (ADR 0381, `docs/ui/game-ui.md#screens-of-the-engine`): `UI/UiOverlay.cs` (`SettingsMenu`, `LoadingScreen`, `CrashPrompt`), run by `Scene/SceneTree.Overlays.cs`
- UI of entities (ADR 0360, `docs/ui/ui-of-entities.md`): `UI/Entities/` (`UiPage`, `UiPages` + `UiValues`, `UiAction`), shown by `SceneTree.Tick` before the frame servers;
  `UiScreen` and `UiView` are a layer and a document without nodes, which `UiLayer` and `UiDocument` forward to; `GamePause` (`Project/GameSetup.cs`);
  in the world (ADR 0361): `UiMarker` + `MarkerBoard` (`MarkerRows`, shared with `UiMarkerHost`), `UiPanel` (`PanelHost`, shared with `UiPanel3D`); `Rendering/Text/` `TextLabel`, `LabelStyle`, `LabelTexts` (`LabelRun`, shared with `Label3D`; `docs/ui/labels-of-entities.md`)
- `MainframeEngine/Src/Text/` — canvas text (ADR 0118): `Font` (.ttf), managed `TrueTypeFont` reader and `GlyphRasterizer`
- `MainframeEngine/Src/Lighting/` — `LightEnvironment`, `DirectionalLight`, `PointLight`, `SpotLight`; `LightClusters` (ADR
  0306: unshadowed omni/spot lights binned on the CPU into froxels, set 0 binding 11, `include/light_clusters.slang`; the
  lights UBO keeps the shadow casters); `Probes/` (light probe
  volumes, ADR 0170; `ProbeRelighter`: the bounce follows a `DayNightCycle`, ADR 0300; `ReflectionProbe3D`, ADR 0307: captured
  by `Rendering/Sky/ReflectionProbeAtlas.cs` one face a frame from `Servers/RenderServer.ReflectionProbes.cs`, bound at set 0
  binding 2 as cubes 1..N after the sky's cube 0; `docs/rendering/reflection-probes.md`)
- `MainframeEngine/Src/Networking/` — messages, transports, `MultiplayerApi` replication (`[Replicated]`/`[Rpc]`, generated by `MainframeEngine.Generators`); entities with a `Networked` in `Replication/Entities/` (ADR 0393,
  `docs/networking/replication-of-entities.md`: slots shared by all peers, change ticks, `IReplicationCodec<T>` from `ReplicatedComponentGenerator.cs`)
- `MainframeEngine/Src/Steamworks/` — Steam API wrappers over Facepunch.Steamworks via the `MainframeEngine.Steamworks` shim
  (`SteamworksLoader` loads this OS's shim build; see `docs/networking/steamworks.md`)
- `MainframeEngine/Src/Debugging/` — `Log` + `ILogSink` sinks (console, rotating file, memory ring); `DevOverlay/` — the F12 developer
  overlay (RmlUi panels; games add panels with `DevOverlay.AddPanel`; see `docs/tools/dev-overlay.md`)
- `MainframeEngine/Src/Debugging/Profiling/` — the G10 frame profiler: static `Profiler` (consumers via `Acquire`/`Release`;
  `ProfilerMarker`/`ProfilerScope`/`ProfilerCounter`, 0 B recording; other threads record once `SetThreadName`d), history ring
  + spikes (`ProfilerSnapshot`), trace export (`ChromeTraceWriter`, `--profile`/`--profile-trace`/`--profile-frames`),
  `EngineMarkers`/`EngineCounters`; GPU zones in `Rendering/Vulkan/GpuProfiler.cs` (the one timestamp pool, debug-utils labels;
  pass-level timing always on); the overlay's Profiler section (`DevOverlay/DevOverlayProfiler.cs`); the editor's Profiler tab
  reads it over the editor link. See `docs/tools/profiler.md`
- `MainframeEngine/Src/Localization/` — `Tr` (gettext catalogs, locale switching), RML text contract, font fallback
- `MainframeEngine/Src/Saves/` — G4 save games: `SaveServer` (slots, `.mfsave` header + payload, worker, durable writes with
  backups, recovery, thumbnails), `SaveSchema<T>` (game `JsonTypeInfo` + `JsonMigration`s; trim/AOT analyzers are errors
  here), `ISaveStorage`/`ICloudSaveBackend` (M13 seam). `Src/Serialization/` also holds `JsonMigrations`, `DurableFile`,
  `ConfigFile` and `FileFormats` (#425: every file kind's current version and upgrade steps, shared with `mfe upgrade`; a
  version bump needs a step and a fixture in `Tests/Assets/Formats/<kind>/v<n>`, `FileFormatFixtureTests`); `Src/UI/Settings/` the drop-in `SettingsMenu`
- Seeded runs and input replay (#419, #429, `docs/input/input-replay.md`): `Scene/Input/Replay/` (`InputRecorder`, `InputReplay`,
  `InputReplayHeader`: `.mfinput` JSON Lines, format 1, events keyed by fixed tick, 0 B per event), `Project/InputRun.cs` (the
  host's seed, recording or replay), `InputState.DeviceRecorder`/`DevicesIgnored` (read by `InputRouter`),
  `MainframeEngine.Generators/UnseededRandomAnalyzer.cs` (MF2001)
- `MainframeEngine/Src/Project/` — `ProjectSettings` (`project.mfproj`), `UserSettings` (`settings.json`), `GameHost`/`GameSession`, `GameAssemblyLoader`
  (collectible code reload), `DebouncedFileWatcher`; `Src/EditorLink/` — game ↔ editor protocol (version 7: includes `StartRecording`/`StopRecording` and the `Recording` message, the profiler's `ProfilerStart`/`ProfilerStop` with `ProfileMarkers`/`ProfileFrame`/`ProfileDropped`; `ProfilerStreamer`; G15's `CrashReport` message; and adaptive music's watch/parameter/stinger/section/reload commands and `Music` message, `MusicLink`; entities through `Ecs/WorldInspector.cs`, which the overlay's Entities panel shows too), client and server
- `Templates/MainframeEngine.Templates/` — `dotnet new mfgame` template (a game of systems: `Game.Setup`, a level of entities in `Assets/Scenes`, no nodes), the `MainframeEngine.Templates` NuGet package
  (the editor ships a copy too; defaults to the `MainframeEngine` package of its own version, `--engine-source project`
  for a checkout; `build/template-smoke.sh`)
- `build/package/` — the engine package's `buildTransitive` props/targets (content copy, localization; ADR 0188,
  `docs/export/distribution-nuget.md`); `build/pack-nuget.sh` packs both packages
- `Examples/Demo/` — the Demo game (a `GameHost` project of its own: `Demo`, `Demo.Desktop`, `Demo.Tests`): one scene per feature, nav bar; README screenshots (`just demo-screenshots`). Standalone, not part of `MainframeEngine.slnx` (`Examples/Demo/Demo.slnx`); see `docs/tools/demo.md`
- `Examples/UpgradeSample/v1/` — the upgrade sample (issue #430): a small complete game on the 1.x node API (character
  controller, spawner, timer, signals, group loop, `AnimationPlayer`, RmlUi HUD, audio, save) with its replay
  (`upgrade/replays`), watch list and recorded baseline (`upgrade/baseline`); scenes written by `--write-scenes`;
  standalone like the Demo (`UpgradeSample.slnx`); `just upgrade-sample`
- The Forest and Neon showcases are not here: they live in `Mainframe-Games/mainframe-engine-showcase` with the engine as a
  submodule (ADR 0289); `build/check-moved-paths.sh` (CI) fails on a project, script, recipe or workflow that names them
- The editor and its video mode are not here: they live in `Mainframe-Games/mainframe-editor` with the engine as a
  submodule (ADR 0289). The engine keeps the parts the editor talks to: `EditorLink`, `GameSession`, `ProfilerStreamer`
- `Tools/MainframeEngine.Upgrade/` — scenes of 1.x (ADR 0403, `docs/assets/entity-scenes.md#from-nodes`): the node types as data without behaviour (`Nodes/`; `NodeTypes` reads them by reflection), `NodeScene` (formats 1 and 2, models),
  `NodeSceneConverter` (#376: node types to components, `mfe scene upgrade`; an engine component that replaces a node gets an entry) with `ComponentsOfNodes`; tests that compare live nodes with entities go through `NodeTwins` (`Tests/MainframeEngine.Tests/TestAssets`)
- `Tools/MainframeEngine.Cli/` — `mfe`, the engine CLI (`MfeCli`, `MfeProject`; `anim` commands for G1c animation
  authoring and `mfe anim gait` (G1g.1, `AnimCommands.Gait.cs`), docs/animation/animation.md#the-mfe-cli; `ContactSheet/`: `mfe anim render`, an `Engine` with a hidden window,
  G1.17; `sfx` commands: placeholder `.wav`s rendered with SoundFlow, `Sfx/`, docs/audio/audio.md#placeholder-sounds-mfe-sfx;
  `Upgrade/`: `mfe upgrade` (`ProjectUpgrade`, `LegacyFileNames`, `ReadinessScan`), docs/upgrade/2.0/files.md, and
  `mfe upgrade baseline [--check]` (`BaselineCommand`, `Baseline`: a game's watched values, events and screenshots per
  scene in `upgrade/baseline/`, issue #430, docs/upgrade/2.0/sameness.md#recording-a-baseline))
- The 2.0 upgrade path (#425, #426, #428, `docs/upgrade/2.0/`): every change a game must make has an `MF2xxx` id with an
  entry in `docs/upgrade/2.0/patterns.md` (anchor = the id). `[Obsolete(DiagnosticId, UrlFormat)]` through `Core/UpgradeGuide.cs`
  only where the replacement exists already (MF2008 legacy `Engine` hooks, MF2009 legacy file names; engine code uses
  `FileExtensions.LegacyNames`); otherwise an info rule in `MainframeEngine.Generators/UpgradeReadinessAnalyzer.cs`
  (MF2002–MF2007, never a warning before its replacement ships). A PR that edits `CompatibilitySuppressions.xml` or
  `Tests/Assets/Formats/` fills in its `## Upgrade impact` section or adds a guide entry (`build/upgrade-impact.sh`, CI)
- `Tools/MainframeEngine.L10n/` — `mf-l10n` localization tool (extract, update, pseudo, `.po` → `.mo`)
- `Tools/MainframeEngine.Export/` + `.Export.Cli/` — the shared game `ExportRunner` (File › Export in the editor) and `mf-export`
  (presets in `project.mfproj`, publish, macOS bundle/signing, archives, `nativeAot`; replaces `package-game.sh`; ADRs
  0229/0230, 0259); `Tools/MainframeEngine.Symbolicate/` — `mf-symbolicate` for crash reports (G15; NativeAOT frames through
  `NativeSymbols`/`NativeSymbolizer` and `llvm-symbolizer`/`atos`/`addr2line`, ADR 0260)
- `Plugins/Spine/` — Spine C# runtime (vendored, do not modify)
- `Plugins/Facepunch.Steamworks/` — Facepunch.Steamworks 2.4.1 Win64/Posix builds (vendored, do not modify; Valve's
  matching `steam_api` natives are in `MainframeEngine/runtimes/<rid>/native`)
- `Tests/` — shared test assets (`Tests/Content`: showcase fixture scene, glTF/Spine/sky/audio, render-test catalogs), unit tests, render tests (+ host; goldens per driver in
  `Tests/MainframeEngine.RenderTests/Goldens/{moltenvk,lavapipe}`), benchmarks (`baseline.json`); see `docs/tools/testing.md`
- `Native/` — in-house native shims and their sources (`mfrmlui` over RmlUi + FreeType, `mfsvg` over ThorVG, `mfmeshopt`
  over meshoptimizer, `mfbcn` over bc7enc_rdo, `mfjolt` over Jolt Physics, ENet), built per platform by
  `.github/workflows/natives.yml`; the binaries are committed under `MainframeEngine/runtimes/<rid>/native`
  (`Native/natives.lock`, `docs/export/natives.md`)
- `build/` — scripts shared by `justfile` and CI: `shaders.sh` (+ `Shaders.targets`), `Localization.targets`,
  `template-smoke.sh`, `package-example.sh` / `pack-nuget.sh` / `next-version.sh` (release), `linux/` (the Docker Linux test
  environment), `macos/` (the dev `.app` bundles; release bundles: `BundleAppHost.targets` + `sign-app.sh`, the apphost
  alone in `Contents/MacOS` and the app in `Contents/MonoBundle`, `docs/export/release.md#macos-bundle-layout`),
  `brand/`
- `.github/workflows/` — `ci.yml` (build-test on 3 OSes, format, shaders, lavapipe render tests, template smoke, a NativeAOT export per OS;
  `ci-success` is the required check; docs-only PRs skip the heavy jobs, `build/ci-changes.sh`), `publish.yml` (releases), `natives.yml` (native shims), `docs.yml` (docs site → Pages after each release)
- `docs/images/brand/` — the logo (SVG sources, PNG/ICO/ICNS; `just brand` regenerates); app copies in `MainframeEngine/Assets/Brand/`
- `docs/` — design docs, one folder per engine area (`docs/audio/`, `docs/rendering/`, `docs/physics/`, …; each has a `README.md` overview that lists its pages, one topic per file), proposals in `docs/proposals/`, and the roadmap (`docs/milestones.md`); update the matching doc when changing a subsystem
- `docs-site/` — the engine's website (Astro Starlight, editor theme): a landing page at `/` (`src/pages/index.astro`,
  `src/components/landing/`: the key features as screenshots, an Editor card linking to the editor repo) and the docs under `/docs/`, whose
  pages `scripts/sync-docs.mjs` generates from `docs/` (never edit `src/content/docs`; title = latest release tag; `docs/` can be written as an Obsidian vault: wikilinks, embeds, callouts, properties and tags render, `scripts/obsidian.mjs`, `docs/tools/docs-site.md#obsidian-syntax`); `.github/workflows/docs.yml` deploys it to GitHub Pages only
  after a release (`publish.yml`; PRs build it) (`docs/tools/docs-site.md`)

## Key Patterns

### Extending the Engine

**Game projects (M10):** no `Engine` subclass. Games reference the `MainframeEngine` NuGet package (engine, generator,
natives, content; `docs/export/distribution-nuget.md`). `dotnet new mfgame -n MyGame --engine-version X.Y.Z` (or
`--engine-source project --engine-path <checkout>`; template in `Templates/`, `just template-smoke[-package]`) creates
`MyGame` (components, systems, `Game.Setup` + generator), `MyGame.Desktop`
(`return GameHost.Run(args, Game.Setup, typeof(Game).Assembly);`; a game of nodes passes no setup and has a `mainScene`) and `project.mfproj` (`ProjectSettings`: main scene, window,
physics, input map, audio, localization, rendering, Steam, autoloads; versioned JSON with migrations). Steam demo
builds: `isDemo` in `project.mfproj` (or `-p:MainframeDemo=true`) defines `DEMO` for game code (`#if DEMO`) through
`build/MainframeGame.props`, which the template's `Directory.Build.props` imports; `GameHost.IsDemo` at run time. `GameHost` flags:
`--scene`, `--editor-port`, `--max-frames`, `--hidden`, `--fixed-fps`, `--time-scale` (`SceneTree.TimeScale`), `--headless` (`HeadlessHost`: dedicated servers, no window/Vulkan/audio device),
`--seed <n>` (`GameRandom`), `--record-input`/`--replay-input <file.mfinput>` and `--screenshot-at <frames>` (seeded runs and input replay, `docs/input/input-replay.md`),
`--watch-out <file.jsonl>` with `--watch <file.json>` (`WatchRun`: watched values per update and the run's events, for `mfe upgrade baseline`),
`--record <file.mp4>` (gameplay recording through the user's ffmpeg, with `--record-scale <n>` and `--ffmpeg <path>`; the editor records with F10 and passes `--frame-capture` on every launch; `docs/tools/recording.md`). Input actions: `Input.IsActionPressed("jump")`
/ `SceneTree.Input`. Logs are `LogEntry`s routed to `ILogSink`s (`Log.AddSink`; console, `FileLogSink`,
`MemoryLogSink`); filtered `Log.X($"...")` costs nothing. Editor-facing: `EditorLinkServer`/`EditorLinkClient`,
`GameAssemblyLoader` (collectible, GC-verified unload — never keep game objects in locals of the unloading method).
See `docs/engine/project-and-gamehost.md`.

**Engine subclass (the editor, tests):** subclass `Engine` (not an interface) and put nodes in the engine-owned `SceneTree` (Godot model);
the tree processes and renders them. Behaviour is node subclasses (`OnReady`, `OnProcess`,
`OnPhysicsProcess`, `OnInput`, …), not code in the `Engine` subclass:

```csharp
public sealed class Game(in EngineOptions options) : Engine(options)
{
    protected override void OnLoad()
    {
        base.OnLoad();
        Tree.ChangeSceneToFile("Assets/Scenes/Main.mfscene"); // or Root.AddChild(nodeBuiltInCode)
    }
}
```

The legacy hooks `OnUpdate`, `OnShadowPass`, `OnRenderMainPass` are optional virtuals. Call
`base.OnLoad()` at the start of any `OnLoad` override. Call `base.OnClose()` at the end of any `OnClose`
override (frees the scene tree, disposes servers, then renderer, input; keeps the exit code set by
`Quit`). `Quit(code)` closes the window after the current frame — prefer it to `Window.Close()`.

`EngineOptions.EnableValidation` defaults to on in Debug builds and off in Release; set it to override.

### Nodes, servers and scenes

There is no `Node.Initialize`: nodes reach engine servers through `Tree.Servers` (`RenderServer` is
registered in `base.OnLoad()`). Visual nodes (`VisualInstance3D`: `MeshInstance3D`, `Sprite3D`, `SpineNode`, `Grid3D`)
create their GPU objects through the render server when they enter the tree and release them when freed;
lights (`DirectionalLight3D`, `OmniLight3D`, `SpotLight3D`), cameras (`Camera3D`) and the sky
(`WorldEnvironment` + `Sky`) are nodes too. Node constructors must stay cheap and side-effect free (the
type registry instantiates every serialized type; scenes are instantiated outside the tree).
`RenderServer.ShadowsEnabled = false` (before visuals initialize) runs without a `ShadowSystem`: lit
pipelines then bind the "no shadows" fallback set.

Serialized members are `[Export]` (public/internal, read-write) and signals are `[Signal]` C# events; any
project declaring node/resource types references `MainframeEngine.Generators` as an analyzer
(`OutputItemType="Analyzer" ReferenceOutputAssembly="false"`). Scenes are `.mfscene` JSON
(`SceneSaver.Save`, `ResourceLoader.Load<PackedScene>`, `Instantiate()`); see
`docs/assets/scene-serialization.md`. Regenerate the Demo scenes with
`dotnet run --project Examples/Demo/Demo.Desktop -- --write-scenes Examples/Demo/Assets/Scenes`.
`MainframeEngine.Timer` (the Godot node) shadows `System.Threading.Timer` inside `MainframeEngine.*`
namespaces — qualify the latter.

### Physics

`PhysicsServer3D` (Jolt 5.7.0 through `mfjolt`) and `PhysicsServer2D` (Box2D.NET 3.1.654, nodes in pixels,
`EngineOptions.Physics2D.PixelsPerMeter` = 100) are registered in `base.OnLoad()` and step on the tree's fixed tick.
Bodies are nodes with `CollisionShape3D/2D` children holding `Shape3D/2D` resources; move characters with
`CharacterBody*.MoveAndSlide()` from `OnPhysicsProcess`; query through `GetWorld3D().DirectSpaceState`. Moving bodies'
transforms are interpolated render poses outside `OnPhysicsProcess`. Signals fire after the step on the main thread.
Keep every Jolt/Box2D call inside `Src/Physics`. Box2D.NET allocates
inside its own step; engine code must not. See `docs/physics/physics.md`.

### Frame Order

1. `OnUpdate` — game logic (legacy hook)
2. `Tree.Tick` — fixed-step `OnPhysicsProcess` + physics step (60 Hz, ≤5 steps, 0.25 s clamp), physics interpolation, `OnProcess`, deferred calls
   and `QueueFree`, transform sync (`OnTransformChanged`), frame servers (`UiServer`: RmlUi update + render
   into its command list)
3. `RenderServer.PrepareFrame(Root)` — cull/sort meshes, create/update their GPU resources, decide the post state (the
   root world's `PostProcessSettings`, whether the depth prepass runs, the TAA projection jitter); then `Renderer.BeginFrame`
4. `RenderServer.SkinMeshes()` (ADR 0207: compute pre-skinning of the skinned meshes `PrepareFrame` queued, into
   per-instance frame-slot vertex buffers the later passes draw), `RenderServer.SimulateParticles()` (ADR 0303: the GPU
   particle kernels, the sort and the indirect draw counts) and the `BeforeShadows` compute stage, then `OnShadowPass` (no render pass active), then
   `RenderServer.RenderShadows(Root)` — the tree's casters — and
   `RenderServer.RenderOffscreen(Root)` (sub-viewports, object-ID picking)
5. `RenderServer.RenderPrepass(Root)` (ADR 0163) — starts the post effects (`OnBeginFrame`); when an enabled effect needs
   it (SSAO, TAA, the velocity view) or `ForceDepthPrepass`: the depth prepass (opaque + cutout into the scene depth and an
   RG16F velocity buffer, then the sky's velocity) and the `AfterPrepass` stage (SSAO → set 0 binding 5)
6. `RenderServer.RenderMain(Root)` — writes the shared set 0 (`IVulkanContext.Frame.Begin(camera, lights)`),
   then sky, then the tree's visuals; then `OnRenderMainPass` for hand-drawn geometry
   (`node.Draw(camera, lights)`). All of it renders into the HDR scene target (linear colour); after a prepass the scene
   pass loads its depth and prepassed surfaces test it (LESS_OR_EQUAL, cutouts EQUAL without `discard`)
7. `IVulkanContext.BeginOverlayPass` (or `EndFrame`) — UI layers render offscreen, the `BeforeTonemap` stage (TAA, auto
   exposure, glow, light shafts), the tonemap, the `AfterTonemap` stage (FXAA; the last effect draws into the swapchain),
   then the overlay pass draws in `OverlayOrder`: the 2D canvas, the screen gizmos (`RenderServer.ScreenGizmos`), the UI
   layers (sRGB, exact) and, on top, the dev overlay (an RmlUi layer, `DevOverlayVisible`, F12; panels via
   `DevOverlay.AddPanel`). Post effects: `docs/rendering/post-processing.md`

Colours authored by people (lights, shapes, sky, clear colour) are sRGB; the engine converts them to linear.
Exposure: `IVulkanContext.Exposure`. See `docs/rendering/color-pipeline.md`.

Shadow pass and main pass only run when `IVulkanContext.FrameStarted` (a frame can be skipped while the
swapchain is rebuilt; while minimised the engine renders nothing and blocks on window events).

### Per-frame resources

Key per-frame GPU resources (UBOs, dynamic vertex buffers, their descriptor sets) by
`IVulkanContext.FrameSlot` and size them `IVulkanContext.MaxFramesInFlight` — never by swapchain image
(`SwapchainImageCount`/`CurrentImageIndex` are driver-chosen and change on recreation).

GPU memory comes from `IVulkanContext.Allocator` through `GpuBuffer`/`GpuImage`/`GpuTexture`; uploads go
through `IVulkanContext.Uploads` (recorded at frame start — never `vkQueueWaitIdle`), and `Dispose`
hands objects to `IVulkanContext.Deletions` (never `vkDeviceWaitIdle`). Create pipelines through
`IVulkanContext.Pipelines` and shader modules through `IVulkanContext.Shaders`
(`docs/rendering/gpu-resources.md`).

### Game UI (RmlUi, M8)

`UiLayer` nodes (one RmlUi context each, ordered by `Layer`) hold `UiDocument` nodes (`Source = "Assets/UI/x.rml"`).
Create data models in `OnReady` (`CreateDataModel("hud").Bind("hp", this, static d => d.Hp)`) — documents load lazily
afterwards — and call `Model.Dirty(name)` when values change. `GetElementById(id)!.Click += ...` for element events.
Input reaches the UI before `OnInput` (`IInputServer`); a consumed event never reaches nodes. Author sizes in `dp`;
link `/Assets/UI/widgets/widgets.rcss` for the widget library; HUD bodies use `class="hud"` (`pointer-events: none`).
RmlUi is process-global and single-threaded (`UiServer` owns it; tests use the `SerialRmlUi` collection). F8 toggles the
RmlUi debugger; Debug builds hot-reload `.rml`/`.rcss` from the project's `Assets/`. See `docs/ui/game-ui.md`.

### Shadow Pass

`ShadowSystem` (M4): cascades for the first shadowed directional light, one atlas for spot and other directional lights, one cube array for point lights (one resolution, ADR 0285); per-light `CastsShadows`/`ShadowResolution` on the light nodes. `RenderShadows(lights, camera, casterBounds, state, cull, draw)` plans the passes on the CPU (`ShadowPlanner`), calls `cull` for every pass (return false to skip it), then `draw` per rendered pass; the render server does this for the tree. Call it at most once per frame; each sub-pass gets its own light matrix from a per-frame-slot dynamic-offset ring. Use static lambdas with explicit state (no closure allocations). Tree-less code can use the `draw2D`/`drawPoint` overloads (no culling).

### SpineNode

Use `SpineNode` (not `SpineRenderer` directly): set `Folder` (and optionally `Animation`) and add it to the
tree — it advances in `OnProcess` and the render server draws it and its shadows. Tree-less code uses
`new SpineNode(renderer, folder)` + `Advance(gameTime)` + `Draw(camera, lights)`. `SpineScale` applies
immediately; `SetAnimation` replaces track 0 (`QueueAnimation` appends). Shadows are alpha-tested against the atlas
(`ShadowAlphaThreshold`, default 0.5, 0 = quads) and `Billboard` faces the camera on the CPU, shadows included (ADR 0204).

### Localization

Player-facing strings go through `Tr` (`Tr._("…")`, `Tr.P(ctx, "…")`, `Tr.N(singular, plural, n)`) with string
literals at the call site (the extractor only sees literals). Scene text uses `[Export(Translatable = true)]` and is
shown with `Atr(...)` in `OnReady` and `OnLocaleChanged`. After changing strings: `just l10n-extract`, translate the
`.po`, `just l10n-compile` (commit the `.po` and `.mo`). See `docs/localization/localization.md`.

## Rendering Backend

Vulkan 1.2 only for now. `IVulkanContext` must be cast from `IRenderer` to access Vulkan-specific operations (begin render pass, shadow system). Always guard casts:

```csharp
if (Renderer is IVulkanContext vk) { ... }
```

## Unsafe Code

The engine uses `unsafe` for Vulkan buffer/matrix operations. This is expected — do not remove `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>` from the csproj.

## Dependencies

- Silk.NET — windowing + input (SDL2 backend: `Silk.NET.Windowing.Sdl`, `Silk.NET.Input.Sdl`), Vulkan bindings, Assimp
- RmlUi 6.3 + FreeType — game UI, through the in-house `mfrmlui` native shim (`Native/RmlUi`, binaries in
  `MainframeEngine/runtimes/`)
- Facepunch.Steamworks 2.4.1 — Steam platform (vendored; Win64/Posix builds behind the `MainframeEngine.Steamworks` shim;
  optional; only active if Steam is running)
- StbImageSharp — texture/image loading
- SoundFlow 1.4.2 (audio device/mixer, miniaudio natives in the package) and NVorbis 0.10.5 (OGG) — audio (M7)
- Jolt Physics 5.7.0 (3D, a submodule built into `mfjolt`) and Box2D.NET (2D, pinned exactly) — physics
- Clipper2 1.5.4 (Boost licence) — `Geometry2D` polygon booleans and offsets, as Godot's (ADR 0203)
- DotRecast 2026.3.1 (zlib; `DotRecast.Recast`, `DotRecast.Detour`) — 3D navigation mesh baking and queries, every call
  inside `Src/Navigation/Meshes3D` (ADR 0264)

Do not add NuGet packages without discussing the dependency first. Versions are central in
`Directory.Packages.props`.

## Branching & release

- `main` is PR-only: the `ci-success` check must pass, history stays linear (squash merges only — no
  rebase or merge commits), no force pushes. Work on a branch and open a PR.
- Releases: `publish.yml` (manual, `main` only, actor `brogan89`) tags `vX.Y.Z` (patch bump), attaches
  the Demo zip and the `MainframeEngine` + `MainframeEngine.Templates` packages, then pushes them to
  nuget.org via Trusted Publishing (OIDC, policy owned by the `Mainframe-Games` org; no secrets, `NUGET_USER` in the
  workflow is the policy creator). Never bump versions in files. See `docs/export/release.md`.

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

Engine scope (ADR 0290): a new engine feature starts from a game's issue naming what it is blocked on; genre systems
(simulation, economies, crowds) live in the game repo on the engine's API, and the engine adds the hook they need. A
system moves into the engine when a second game needs it.

Animation clips for rigged humanoids are made with the `animate` skill (`.claude/skills/animate/`, G1c): pose scripts
baked, checked and rendered by `just mfe anim …` (docs/animation/animation.md#the-mfe-cli).

## Project memory

These are not loaded automatically. Read them before starting work:

- `memory/README.md`
- `memory/context/current-state.md`
- `just state-pending`: status changes merged since the last state sync, not yet in `current-state.md` or
  `docs/milestones.md` (feature PRs never edit those two; `.agents/workflow.md#state-sync`)

`memory/context/progress-log.md` is the older history. Read it for the background of a past change.
