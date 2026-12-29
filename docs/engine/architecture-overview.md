# Architecture Overview

## Purpose

Mainframe Engine is a C# (.NET 11) game engine built on Vulkan 1.4 through Silk.NET. It is
built on an [ECS](ecs.md): a game is a project (`project.mfproj`) of components and systems that
`GameHost` runs (or, for tests, an `Engine` subclass), with its entities in the world of the engine's `SceneTree`,
usually loaded from a scene file. The engine provides windowing, a Vulkan renderer, the ECS with servers behind
it, scene/resource files, materials and model import, lighting, cascaded shadows, skies, Spine skeletal animation,
RmlUi game UI, physics, audio, replication, localization and an RmlUi developer overlay (F12) and
[edit mode](../tools/edit-mode.md) (F9).

![Architecture layers](../images/architecture-layers.svg)

## Assemblies

| Project | Kind | Role |
|---|---|---|
| [`MainframeEngine`](../../MainframeEngine/MainframeEngine.csproj) | class library | The engine. Ships `Assets/**` (compiled `.spv` shaders, assets) to dependants' output; shaders compile during the build (`build/Shaders.targets`). |
| [`MainframeEngine.Generators`](../../MainframeEngine.Generators/MainframeEngine.Generators.csproj) | Roslyn source generator (netstandard2.0, referenced as an analyzer) | Registers components, systems and the `[Export]` properties of resource types. See [Scene serialization](../assets/scene-serialization.md#source-generator). |
| [`MainframeEngine.L10n`](../../Tools/MainframeEngine.L10n/MainframeEngine.L10n.csproj) (`mf-l10n`) | exe (build tool) | Localization tooling: RML/scene extraction, `.po` update, pseudo-locale, `.po` → `.mo` compiler run by `build/Localization.targets`. See [Localization](../localization/localization.md). |
| [`MainframeEngine.Testing`](../../Tools/MainframeEngine.Testing/MainframeEngine.Testing.csproj) | class library (no game ships it) | Scenario files, golden images and their comparison, results; `mfe test` and the render tests use it. See [Scenario tests](../tools/scenario-tests.md). |
| [`MainframeEngine.DevTools`](../../MainframeEngine.DevTools/MainframeEngine.DevTools.csproj) | class library (Debug builds of games only) | The debug server behind `--debug-port` and `mfe debug`, and edit mode (F9). See [Debug link](../tools/debug-link.md) and [Edit mode](../tools/edit-mode.md). |
| [`MainframeEngine.Studio`](../../MainframeEngine.Studio/MainframeEngine.Studio.csproj) | class library (tools and Debug builds that want it) | Songs, their engine, synth, effects and baking. See [Studio](../audio/studio.md). |
| [`MainframeEngine.Studio.Daw`](../../MainframeEngine.Studio.Daw/MainframeEngine.Studio.Daw.csproj) | class library (Debug builds of games that want it) | Studio's window, in which songs are made; packed as `MainframeEngine.Studio`. See [Studio's window](../audio/daw.md). |
| [`MainframeEngine.SteamAudio`](../../MainframeEngine.SteamAudio/MainframeEngine.SteamAudio.csproj) | class library (optional package) | HRTF and room acoustics. See [Steam Audio](../audio/steam-audio.md). |
| [`MainframeEngine.Steamworks`](../../MainframeEngine.Steamworks/) | class library (one build for Windows, one for macOS and Linux) | The shim over Facepunch.Steamworks. See [Steamworks](../networking/steamworks.md). |
| [`Tools/*`](../../Tools/) | exes and libraries | `mfe` (`Cli`), `mf-export` (`Export`, `Export.Cli`), `mf-shaders` (`ShaderBuild`), `mf-symbolicate` (`Symbolicate`) and `Upgrade`, which reads the scenes of 1.x. |
| [`Examples/Demo`](../../Examples/Demo/) | game project (own solution, not in `MainframeEngine.slnx`) | The Demo: a `GameHost` game with one scene per engine feature. See [Demo](../tools/demo.md). |
| [`Examples/Beach`](../../Examples/Beach/), [`Examples/Scale`](../../Examples/Scale/), [`Examples/UpgradeSample`](../../Examples/UpgradeSample/) | game projects (own solutions) | The simulated beach, the city that [`mfe perf`](../tools/perf-runs.md) times, and the game that checks the [upgrade](../upgrade/README.md) from 1.x. |
| [`mainframe-engine-showcase`](https://github.com/Mainframe-Games/mainframe-engine-showcase) | separate repository (the engine as a submodule) | The Forest and Neon showcases, moved out with their history ([ADR 0289](../../memory/decisions/0289-editor-and-showcase-repos.md)). |
| [`Templates/MainframeEngine.Templates`](../../Templates/MainframeEngine.Templates/) | `dotnet new` template package (not in the solution) | `mfgame`: a game's library of components and systems + `GameHost` desktop project + `project.mfproj`. See [Projects & GameHost](project-and-gamehost.md). |
| `Tests/*` | xUnit v3 test projects, render-test host, BenchmarkDotNet | See [Testing](../tools/testing.md). |
| `Plugins/Spine/spine-csharp` | class library (git submodule) | Spine C# runtime. Vendored — do not modify. |

## Source layout (`MainframeEngine/Src`)

| Folder | Contents | Doc |
|---|---|---|
| `Core/` | `Engine`, `EngineOptions`, `GameTime`, `FPSCounter`, `ExitCode`, `RenderingBackend` | [Engine lifecycle](engine-lifecycle.md) |
| `Scene/` | `SceneTree`, `SceneViewport`, `World3D`, `SceneEnvironment`, `Transform3D`/`Transform2D`, `NodePath`; `Input/`, `Sprites/`, `Tiles/`, `Terrain/`, `Water/`, `Particles/`, `Paths/` | [Scene tree](scene-graph-and-nodes.md) |
| `Rendering/Resources/` | `Mesh`/`ArrayMesh`/`MeshSurface`, primitive meshes, `StandardMaterial3D`, `Texture2D` | [Materials & meshes](../rendering/materials-and-meshes.md) |
| `Rendering/Meshes/` | `MeshRenderer` (batching), `PipelineStateCache`, `DrawList`, `Aabb`/`Frustum`, picking, sub-viewport compositor | [Materials & meshes](../rendering/materials-and-meshes.md) |
| `Resources/Import/` | `AssetImporters`, `TextureImporter`, `ModelImporter` (Assimp) | [Asset pipeline](../assets/asset-pipeline.md) |
| `Servers/` | `IServer`, `ServerRegistry`, `RenderServer` | [Scene tree](scene-graph-and-nodes.md#servers-and-render-nodes) |
| `Resources/` | `Resource`, `ResourceLoader`, `ResourceSaver`, `AssetDatabase`, `AssetUid` | [Scene serialization](../assets/scene-serialization.md) |
| `Serialization/` | attributes, `TypeRegistry`, `ResourceTypeInfo`, codecs, scene reader/writer | [Scene serialization](../assets/scene-serialization.md) |
| `Rendering/Vulkan/` | `VulkanRenderer`, `IVulkanContext`, `VulkanLoaderBootstrap` | [Vulkan renderer](../rendering/vulkan-renderer.md) |
| `Rendering/Shadows/` | `ShadowSystem` | [Shadow system](../rendering/shadow-system.md) |
| `Rendering/Sky/` | `SkyEnvironment` + Procedural/Panoramic/Cubemap | [Sky](../rendering/sky.md) |
| `Rendering/Spine/` | `SpineRenderer`, `SpineTextureLoader` | [Spine](../2d/spine.md) |
| `Rendering/SceneGrid/` | `SceneGrid`, `SceneGrid2d`, `SceneGrid3d` | [Scene grid](../rendering/scene-grid.md) |
| `Rendering/Camera/` | `ICamera`, `PerspectiveCamera`, `OrthographicCamera` (math; `CameraView` and `CameraProjection` are the components) | [Cameras & input](../input/cameras-and-input.md) |
| `Rendering/Gizmos/`, `Debugging/DevOverlay/` | `GizmoDrawList`, `GizmoIconAtlas`; `ScreenGizmoBatch`, `LightGizmos`, `AxisGizmo`, `DevOverlay` | [Gizmos](../rendering/gizmos.md), [Developer overlay](../tools/dev-overlay.md) |
| `Debugging/`, `Utils/` | `Log` and its sinks | [Project & GameHost](project-and-gamehost.md#log-routing) |
| `Lighting/` | `LightEnvironment`, `Light` + Directional/Point/Spot | [Lighting](../rendering/lighting.md) |
| `Networking/` | `MultiplayerApi` (replication, messages as events), messages, transports (ENet, loopback, simulated), `PeerId`, `NetBuffer*` | [Networking](../networking/networking.md) |
| `Physics/` | `PhysicsServer3D` (Jolt), `PhysicsServer2D` (Box2D.NET), components for bodies, shapes, joints and characters, queries, `DebugLines` | [Physics](../physics/physics.md) |
| `Navigation/` | `AStarGrid2D` (A*, JPS), `AStar2D`/`AStar3D`, `NavigationServer2D` and maps, `WalkableGrid2D` and the other ground, `GroundBaker`, `PathAgent2D` | [Navigation](../navigation/navigation.md) |
| `Audio/` | `AudioServer` (SoundFlow), buses, components for sounds and music, streams, decoders | [Audio](../audio/audio.md) |
| `Recording/` | `GameRecorder` (`SceneTree.Recorder`), ffmpeg child-process backend, `.mfcap.json` sidecar | [Recording](../tools/recording.md) |
| `UI/` | `Rml/` binding over `mfrmlui`, `VulkanUiRenderer`, `UiServer`, `UiPage` | [Game UI](../ui/game-ui.md) |
| `Project/`, `EditorLink/` | `ProjectSettings`, `GameHost`/`GameSession`, `InputMap`, `GameAssemblyLoader`; the protocol between a game and a tool | [Projects & GameHost](project-and-gamehost.md) |
| `Imaging/` | `Png` codec | [Testing](../tools/testing.md#frame-capture) |
| `Steamworks/` | Static Steam wrappers, `SteamServer` | [Steamworks](../networking/steamworks.md) |
| `Localization/` | `Tr`, `LocalizationOptions`, `LocaleId`, catalogs, `RmlLocalization`, `ITextTranslator`, `FontFallbackTable` | [Localization](../localization/localization.md) |

## Structure map

Where each part of the repository lives, in more detail than the tables above: the folder, its main types, and the
decision and page behind it. Paths are relative to the repository root. A pull request that adds or moves a subsystem
updates its entry here.

- `MainframeEngine/Src/Core/` — `Engine` base class, `GameTime`, `FPSCounter`, `Time` (ticks, Unix time), `GameRandom` (the run's seeded
  random numbers; gameplay code uses it instead of `Random.Shared`, analyzer MF2001); `Content/` — `ContentFiles`,
  the read-only content file system with `IContentSource` mounts (G19, `docs/assets/asset-pipeline.md#content-file-system`),
  and `.mfpak` packs (`PackWriter`, `PackReader`, `PackContentSource`, AES-256-CTR `PackCipher`; exports ship an encrypted
  `Assets.mfpak`, which `GameHost` mounts with the key the generator compiled into the game from `-p:MainframePackKey`,
  `PackKeys`; the project's `packKey`, format 6; `docs/assets/asset-pipeline.md#packs`, ADRs 0240, 0247)
- `MainframeEngine/Src/Math/` — `Vector2D`, `Vector3D`, `VectorDoubleOperators` (ADR 0457, `docs/engine/double-precision.md`); 2D value types from GodotSharp (MIT): `Mathf`, `Vector2I`, `Rect2I`, `Color`/`Colors`, Godot's
  `Vector2` members as extensions on `System.Numerics.Vector2` (the one 2D vector). See `docs/math/math.md`
- `MainframeEngine/Src/Scene/` — `SceneTree` (the frame: `docs/engine/scene-graph-and-nodes.md`), `SceneViewport`, `World3D`, transforms, `NodePath`,
  input events, and what entities show in 2D and 3D (sprites, tiles, paths, terrain, water, particles)
- Render world (#361, ADR 0325, `docs/rendering/render-world.md`): `Rendering/Meshes/RenderWorld.cs`, one row per
  mesh of a `World3D` with its model matrix, bounds and ranges in columns; `MeshRenderer.Extract` reads only what changed; `RenderWorld.Areas.cs`/`.Chunks.cs`
  (#441, ADR 0331) keep neighbours in the same chunks (blocks of 512 m, cells of 64 m) and what a chunk shares, so culling skips whole chunks; `RenderCulling.cs` (#362, ADR 0326) culls the
  rows on the workers for a view or a shadow pass into batches of a `RenderSet` (mesh + materials,
  `MeshRenderer.Batches.cs`): one `MeshDrawItem` per batch, its instances in `MeshViewDraws.Instances`;
  `InstanceWriter.cs` (#363, ADR 0327) writes them from the columns into the instance buffer on the workers
- GPU scene (#442, ADR 0410, `docs/rendering/gpu-scene.md`; `RenderServer.GpuCulling`, off by default): `Rendering/Meshes/GpuScene.cs` (the render world's rows in tables on the GPU, changed chunks copied), `DepthPyramid.cs` (last frame's farthest depths, for `RenderServer.OcclusionCulling`: #444, ADR 0409), `GpuCull.cs` (a view's or a frame's shadow passes'
  buckets and three compute passes, `Assets/Shaders/Mesh/Scene*.vk.comp.slang` with `include/gpu_scene.slang`), `GpuSetDistances.cs` (distances read back for texture requests), `MeshRenderer.GpuScene.cs`; a new row field or rule in `RenderCulling` needs the same in the kernels; `RENDER_GPU_CULLING=1` runs any render test with it
- Pipelined frame (#443, ADR 0437, `docs/rendering/pipelined-frame.md`; `rendering.pipelinedFrames`, off by default): `Rendering/RenderLane.cs`, the thread that records a frame beside the next update; `Engine.RecordFrame` is what it runs, and a
  `RenderLane.Join()` goes before every write to what a recording reads
- Meshes of entities (#374, ADR 0350, `docs/rendering/render-world.md#entities`): `Rendering/Meshes/MeshComponents.cs` (`MeshInstance`, `VisibilityRange`), `EntityMeshes.cs` (changed chunks of the
  game's world into the render world, on the workers), `MeshRenderer.Entities.cs` (`EntityLook`: mesh and materials that entities share), `EntityMultiMeshes.cs` (`MultiMeshInstance`, ADR 0368; which are near a view), `ShadowReach.cs` (what can throw a shadow into it), `FacesCamera` (billboards, posed per view in `MeshRenderer.Entities.cs`)
- A game of systems (#374, ADR 0351, `docs/rendering/camera-and-environment-of-entities.md`): `Rendering/Camera/` (`CameraView`, `CameraProjection`; engine code asks `SceneViewport.ViewCamera`),
  `Scene/SceneEnvironment.cs` (a world resource with the sky, fog, wind and effects; the renderer reads `World3D.ActiveEnvironment`), `Project/GameSetup.cs` (`GameHost.Run(args, setup, …)`, `GameExit`)
- Views into a texture (ADR 0399, `docs/rendering/camera-and-environment-of-entities.md#views-into-a-texture`): `Rendering/Camera/OffscreenView.cs` (`OffscreenView`, `RendersTo`), `OffscreenViews.cs` (an internal `SubViewport` for each; a world of its own is worked out there too, so what the tree does each frame to show its world must be done in `Studio` as well)
- Lights, decals and probes of entities (#371, ADR 0340, `docs/rendering/lights-of-entities.md`): `Lighting/Entities/` (`OmniLightSource`, `SpotLightSource`,
  `DirectionalLightSource`, `ReflectionProbe`, `LightProbes`; `EntityLighting` gathers all once a frame), `Rendering/Meshes/EntityDecals.cs`
  (`DecalProjector` + `DecalSettings`); `LightProbeBake` and the world resource `LightProbeBakes` (ADR 0397), on `Lighting/Probes/ProbeBaking.cs`; `DayCycle` (ADR 0390; `DayCycles` moves its lights before `PostUpdate`)
- Render origin (#440, ADR 0323, `docs/rendering/render-origin.md`): `Rendering/RenderOrigin.cs`; whatever is written for a shader
  is relative to `World3D.RenderOrigin` (`FrameContext.Origin`), CPU code stays in world coordinates;
  shader patterns fixed to the world put it back (`originToWorld`, `renderOriginUv` in `include/frame.slang`); `RENDER_ORIGIN=1024,-2048` runs any render test
  with one. Game surface shaders and compute passes keep world coordinates: `SurfaceShaderCompiler` and
  `Mesh/InstancesRelative.vk.comp` convert
- Rendering features (G6, `docs/rendering/rendering-features.md`): mesh levels of detail (ADR 0245: `MeshLod` in
  `Rendering/Resources/Mesh.cs`, `Rendering/Meshes/LodSelection.cs`, authored `_LODn` import in
  `Resources/Import/ModelLods.cs`), forward decals (ADR 0246: `Rendering/Meshes/DecalSelection.cs`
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
  target of both (planar for 2D), with per-particle `ParticleRandom` streams and `ParticleCurveTables`;
  `ParticleEmitterDriver`, the clock and target switch both share; `ParticleSimulationTarget`, `ParticleState`; `ParticleEffect3D` + `ParticleEmitter3D`, run by `ParticleEmitters`:
  particles of entities, #370, ADR 0339; `ParticleEffect2D` + `ParticleEmitter2D` on the canvas, run by `ParticleEmitters2D`, ADR 0365; `ParticleQuads`),
  `Scene/Particles/ParticleEmitter3D.cs`, `Rendering/Particles/` (`ParticleRenderer`, its
  own pipelines, not `MeshRenderer`; `ParticleSimulator`: the GPU target's compute kernels
  `Assets/Shaders/Particles/ParticleSimulate`/`ParticleInstances`/`ParticleSort` (bitonic) with `include/particles.slang`,
  GPU `EmitParticle`, and indirect draws; 2D draws in the canvas, `Canvas/CanvasParticle.vk.vert`, one
  `vkCmdDrawIndirect` per emitter); see `docs/rendering/particles-3d.md`
- Paths (ADRs 0215, 0242, 0243): `Scene/Paths/` (`PathMotion`, `CurveTerrainFit`) over `Resources/Curve3D.cs`
  (`Closed`, tangents, `UpVectorEnabled`) and `Resources/Curve2D.cs`, both baked (with a closest-point grid) by
  `Resources/CurveBaker.cs`; followers in `Ecs/Paths/PathFollowers.cs` (ADR 0336, curves through `ResourceHandle<T>`); moving platforms are kinematic bodies that a `Character3D`/`2D` rides; see
  `docs/navigation/paths.md`
- Terrain (`docs/worlds/terrain.md`): `Scene/Terrain/` (`TerrainGround`, the terrain itself, and `Entities/Terrains.cs`, which shows it for the `Terrain` component, ADR 0394; `TerrainFoliage` likewise);
  `Generation/` makes `TerrainData` from a `TerrainRecipe` (ADR 0446; the water is `ValleyErosion` and `HydraulicErosion` on `TerrainDrainage`, ADR 0447, and the lakes and rivers `RiversAndLakes`; `TerrainSurfaces` lays the splat layers and `TerrainGroundMap` their colours and wet ground; `GeneratedTerrain` finds a terrain's recipe and makes it anew; `docs/worlds/terrain-generation.md`; `mfe terrain` in `Tools/MainframeEngine.Cli/TerrainCommands.cs`, its pictures in `TerrainPreview/`); `Worlds/` is `TerrainWorld`, land of many kilometres whose tiles are made while the game runs (ADR 0452, `docs/worlds/terrain-worlds.md`), each a `TerrainTile` that the game puts trees on (ADR 0453); `TerrainHole` is a place without ground;
  materials and meshes are keyed by `TerrainData`; `Generated` marks entities that the engine made and scenes leave out
- Trees of entities (ADR 0396, `docs/worlds/procedural-trees.md#trees-of-entities`): `Src/Trees/Entities/` (`TreeInstance` of a `TreeSpecies`, `Forest` of `TreePlacements`), on `Src/Trees/TreeStand.cs` and the materials that stands share (`TreeLevelMaterials.cs`);
  `SurfaceMaterials` is a material per surface behind one handle, `MultiMesh.Range` who sees a batch, `Physics/3D/CompoundShape3D.cs` several shapes in one collider
- Water (G8c, ADR 0395, `docs/worlds/water.md`): `Scene/Water/` (`RiverWater` with its builder, `RiverChannel` for carving, `WaterQueries`;
  `OceanSurface`, a camera-centred clipmap, and `OceanWaves`, the CPU replica of the 12 Gerstner waves, ADR 0298; `SprayMesh`), its `Entities/` (`River`, `Ocean`, `SprayCards`; `Rivers`),
  `Rendering/Resources/WaterMaterial3D.cs`, `Rendering/Water/` (`WaterTextures`, the scene copy), `Assets/Shaders/Water/`
- Floating (`docs/worlds/water.md#floating`): `Scene/Water/Buoyancy.cs` (the forces), `Entities/Floaters.cs` (`Floating3D`, `WaterEntered`; driven by `SceneTree` before the physics)
- Surf (ADR 0449, `docs/worlds/surf.md`): `Scene/Water/SurfWater.cs` (the simulation), `SurfWaves.cs`, `StepClock.cs`, `Entities/Surfs.cs` (the `Surf`s of a world), `SurfReport.cs` and `SurfBody.cs` (what `WaterQueries` know of it), `SurfPress.cs` (what it gives way to), `SurfTracks.cs` (tracks in the sand around the camera), `Assets/Surf/` (kernels and look, built with `mf-shaders`); an `Ocean` draws it through `include/surf_patch.slang`, and `TerrainSplat.vk.frag` wets the ground through `include/surf_cells.slang` and draws the tracks
  with `include/water.slang`, `include/ocean_waves.slang` and `include/hex_tiling.slang` (shared with the terrain splat)
- `MainframeEngine/Src/Jobs/` — the job system (#242, ADR 0293): static `Jobs` (`Schedule`/`Run`/`CompleteAll`,
  `WorkerCount`, `project.mfproj` `jobs.workers`), `JobHandle` (`Combine` for fan-in, `Complete` helps), `JobLane` (frame before background), the internal
  `JobGraph` (a fixed graph replayed each frame, ADR 0321), `IJobChunk` (thread
  index for per-thread scratch), the internal `JobScheduler` (dedicated workers, per-worker allocation totals for the
  gates); navigation's async queries run on it; see `docs/engine/jobs.md`
- `MainframeEngine/Src/Ecs/` — the ECS core that the engine and its games run on (ADR 0319, `docs/engine/ecs.md`): `World` (entities as generational `Entity` handles; `Spawn`/`Despawn`/`Add`/`Remove` are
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
  `SceneTree.Schedules` (`Scene/SceneTree.Ecs.cs`, run by `Tick`); `Timers/Countdown.cs` (a timer); `Nearby/` (`NearbyEntities`: what is near a place, ADR 0408, `docs/engine/nearby-entities.md`); `Streaming/` (`StreamedCells`, `WorldStreaming`: worlds in cells that load near a `StreamingSource`, #445, ADR 0411, `docs/engine/world-streaming.md`); `EntitySlots.cs` (what a server keeps on the heap for an entity); 0 B in steady state; see `docs/engine/ecs.md`
- `MainframeEngine/Src/Ecs/Scenes/` — scenes of entities (#375, ADR 0354, `docs/assets/entity-scenes.md`): `EntityScene` (`.mfscene` format 3, a `Prefab` with names; `SceneEntities`; the tag `WithScene`: spawned beside a scene and despawned with it), `EntitySceneReader`,
  `SceneWriter.Entities.cs`, `ComponentSchema` (generated for every `[Component]` struct by `MainframeEngine.Generators/ComponentGenerator.cs`, MFG017; new engine components need the attribute and a parameterless constructor with their defaults);
  models load as `EntityScene`s made from the importer's `ModelPart`s (`Resources/Import/ModelPart.cs`, ADR 0402; `EntityScene.FromModel`, ADR 0357) and stay references in files (`SceneInstance`)
- `MainframeEngine/Src/Navigation/` — ground, paths and avoidance of entities ([ADRs 0227/0228](../../memory/decisions/0227-grid-navigation-core.md)): `AStarGrid2D` (Godot's grid
  A*, jump point search, span queries, 0 B, deterministic), `AStar2D`/`AStar3D`; `NavigationServer2D`/`NavigationServer3D` with one map per world, synced after each fixed
  step; `Entities/` (ADRs 0337 and 0366: `WalkableArea2D`/`3D`, `WalkableGrid2D`/`3D` with a `NavigationGridData`, `WalkableTiles2D`, `PathLink2D`, compared with the map's
  parts, `MapParts.cs`, before each sync by `WalkableEntities`; `PathAgent2D`/`PathAgent3D`, moved on by the servers after the sync as a job, paths in slots, `PathOf(agent)`);
  `Baking/` (ADR 0367: `GroundBaker` bakes ground from components, without physics; `TileMapWalls` reads tiles); `Avoidance/` (G3.7, ADR 0250: `Orca2D`, an RVO2 port under
  Apache-2.0 with `LICENSE-RVO2.txt`, and the per-map `AvoidanceSimulation2D`, a job from 384 bodies on, ADR 0335); `Polygons/` (G3.9, ADR 0261:
  `NavigationPolygon`, the Clipper2 bake and own convex `PolygonPartition`, the map's `NavMesh2D` + `NavMeshSearch`: polygon A* and the funnel);
  `Meshes3D/` (G3.12, ADR 0264: `NavigationMesh`, `RecastBaker`, `DetourMesh3D`, and `DetourTiles3D` for ground in tiles (#447, ADR 0413), the only DotRecast callers);
  `NavigationQueryWorkers` (G3.10, ADR 0262: `QueryPathAsync` in lanes on the shared job workers, delivered at the next sync); see
  `docs/navigation/navigation.md`
- `MainframeEngine/Src/Animation/` — `Animation` (transform, value, bezier, method, audio and event tracks; cubic, transitions),
  `AnimationLibrary` (ADRs 0207, 0244), `Rig`, `SkeletonPose` (bones and pose),
  `Entities/` (ADR 0355, `docs/animation/entities.md`: `Skeleton` of a `Rig`, `Skinned`, `BoneAttachment`; `Skeletons` has the poses, finished at the start of the transform propagation; ADR 0356: `Animator`, `AnimationTarget`, `ClipEvent`, played by `Animators` before `PostUpdate`; `ClipClock`, `PoseMixer` and `RootMotionTracks` do the work; ADR 0400: `EntityValues.cs`, value tracks into component fields through `ComponentSchema`; ADR 0358: `BoneIk`, an entity per limb, `BoneChain`; ADR 0359: `Walker`, `WalkerJoint`, `WalkerSettings`, walked by `Walkers`), `AnimationValueOps` (values as floats); `Humanoid/` (G1c, ADR 0281: `HumanoidBone` (VRM set), `JointAngles`,
  `HumanoidMap.Detect` (names, structure, `.mfmeta` `humanoid` overrides), `HumanoidRig` (canonical angles ↔ rig rotations),
  `HumanoidLimits`, `HumanoidPoses`); `Authoring/` (on `HumanoidRig.Pose`, from `Rig.CreatePose`, ADR 0401; G1.13, ADR 0282: `PoseScript` + `PoseScriptParser`, `TwoBoneIk`,
  `PoseBaker` (sparse cubic keys, refinement), `ClipSampler`, `AnimationHash` → `Animation.BakedHash`, `PoseLibrary`
  (library `.mfres` write and the `.mfmeta` `libraries` link the importer reads); G1.14: `ClipDescriber` (clips read back
  in canonical terms), `PoseEditScript` + `PoseScriptParser.ParseEdit`, `PoseEditor` (edits on top of the keys), `TrackKeys`; G1.15: `AnimationChecks` (ground, foot slide, range, flips,
  spikes, loop, start/end, root, physics; `AnimationCheckReport`, named tolerances)); `Procedural/` (G1g.1:
  `GaitStyle` (built-ins `walk`, `run`, `sneak`, `limp` in code), `GaitCore` (phase clock, foot timing, landing
  prediction; structs), `LocomotionRecorder` (an entity's motion → clip for the checks and `mfe anim gait`); G1g.2: `Inertializer` (switches); stairs through `GaitStyle.StepHeight` and
  `Character3D.MaxStepHeight`, `AnimationCheckOptions.Ground`; `WalkerCore` (the walker itself, in the world through a `WalkerHost`, ADR 0359); `WalkerBatch` (G1g.2d: all walkers updated
  together: the feet (on Jolt, ADR 0345), then the pose maths and the skeletons' writes (ADR 0333), one job each; the camera for the levels of detail);
  G1g.3: `Balance` (capture point, support), `GetUpMotion` (canonical get-up from face up or down)); `Matching/` (G1g.4a:
  `MotionDatabase` + `.mfmotiondb` frames, `MotionFeatures`, `MotionDatabaseBuilder`; `mfe anim motiondb`; G1g.4b:
  `MotionSearch` (SIMD brute force) + `MotionSearchBounds` (block boxes), `MotionDatabase.Search`; G1g.4c:
  `WalkerSettings.Database`, playback in `Procedural/WalkerCore.Matching.cs`); `Import/` (G1g.4d:
  `BvhFile`, `BvhImport`: retarget onto any rig, 100STYLE's XSens map; `mfe anim bvh`, BVH in `mfe anim motiondb build`) with
  `HumanoidRig` over a skeleton's bones or a robot's `WalkerJoint`s (`RigJoints`);
  `Animation/Skin.cs`; compute pre-skinning in `Rendering/Meshes/MeshSkinning.cs`; skinned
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
  `AudioStream`, the sounds of entities in `Emitters/` (#370, ADR 0338: `AudioEmitter3D`/`2D`, `AudioEmitter` without a place,
  `AudioBusName`, `AudioListener`, and `MusicPlayer` + `MusicPlayers` for adaptive music, ADR 0390; gathered by `AudioServer.Process`; which of them have a voice: `AudioServer.Virtual.cs`, ADR 0415; what walls do to them: `AudioServer.Occlusion.cs`, ADR 0416); adaptive music in `Music/` (`MusicDirector`,
  `.mfmusic`, ADR 0196, shared with Studio's songs; the runtime: `AdaptiveMusic` resource, `AdaptiveMusicInstance`,
  `MusicVoice` in `Graph/` per `AudioBusInfo.MusicVoices`); DSP shared with Studio in
  `Dsp/` (`Svf`); audio-thread code in `Graph/`, lock-free
  rings + streaming in `Threading/`, decoders in `Decoding/`. Game code never calls SoundFlow: it goes through
  `AudioServer` (commands to the audio thread). `Synthesis/GranularSound.cs` + `Graph/GranularSource.cs`: textures of
  grains with parameters (`Emitters/GranularParams.cs`, `AudioServer.SetParameter`; ADR 0420, `docs/audio/granular.md`). `Synthesis/ImpactSound.cs` + `Graph/ModalSource.cs`: hits made from tones,
  played for contacts by `AudioServer.Impacts.cs` (`Emitters/ImpactSounds.cs`; ADR 0418, `docs/audio/impacts.md`), `Graph/SlideSource.cs` + `AudioServer.Slides.cs`: the same while a body scrapes or rolls (ADR 0421),
  and the steps of walkers by `AudioServer.Steps.cs` (`Emitters/Footsteps.cs`, `Synthesis/StepSounds.cs`; ADR 0419).
  See `docs/audio/audio.md`
- `MainframeEngine/Src/Recording/` — gameplay recording (ADR 0190): `GameRecorder` (`SceneTree.Recorder`: `Start`/`Stop`/`Mark`/`Keep`/`Skip`),
  an ffmpeg child process for the encode and mux (the engine never links an encoder), a float WAV, and the `.mfcap.json` sidecar
  Cutback reads; fed by the renderer's `IFrameStreamSource` and the audio server's capture tap. See `docs/tools/recording.md`
- `MainframeEngine/Src/Physics/` — physics: `PhysicsServer3D` (Jolt) / `PhysicsServer2D` (Box2D.NET) with one space each, shape resources, queries (`PhysicsDirectSpaceState*`), what moves a
  character (`CharacterMover3D`, `CharacterMover2D`), joints' maths and debug draw; `docs/physics/physics.md`
- `MainframeEngine/Src/Physics/3D/Jolt/` — the only code that calls Jolt (ADRs 0313, 0341, 0343, 0344, 0347; large shapes made on the workers side by side, ADR 0346): `MfJolt` (the
  `mfjolt` C ABI), `JoltShape`, `JoltWorld` (bodies, poses and rays in arrays; steps on the job workers), `JoltBackend3D` + `JoltShapes` (what `PhysicsSpace3D` runs on); joints in `JoltWorld.Joints.cs`
- `MainframeEngine/Src/Physics/3D/Entities/` — bodies of entities (#372, ADR 0348): `Body3D`, `Collider3D`, `BodyVelocity3D`, `Character3D` (moved together by `EntityBodies3D.Characters.cs` with `CharacterMover3D`); `EntityBodies3D` syncs written chunks into Jolt and awake
  bodies out of it; `TransformPropagation` draws them between two steps; `docs/physics/physics.md#bodies-of-entities`
- `Physics/3D/PhysicsFocus3D.cs` and `PhysicsSpace3D.MoveOrigin` — the simulation counts metres from the player's cell (#447, ADR 0412); `docs/physics/physics.md#far-from-the-origin`
- `MainframeEngine/Src/Physics/2D/Entities/` — the same in 2D (#373, ADR 0349): `Body2D`, `Collider2D`, `BodyVelocity2D`, `Character2D`; `EntityBodies2D` writes back from Box2D's move events; `PhysicsSpace2D.Queries.cs` (`SpaceQuery2D`: one per thread) has every query
- Joints of entities (ADR 0369, `docs/physics/physics-joints.md#joints-of-entities`): `Physics/JointComponents.cs` (`JointAxis`, `JointState`, `JointBroke`), `BodyJoint3D`/`BodyJoint2D` and what they hold with in
  `EntityJoints3D`/`EntityJoints2D`; the 3D ones are one constraint of the engine's in Jolt's solver (`BodyJoint3D.Describe`, `Native/Jolt/shim/joints.cpp`, ADR 0344), the 2D ones Box2D's (`JointMaker2D`)
- `MainframeEngine/Src/Physics/ContactEvents.cs` — contacts and triggers of entities as events (ADR 0353): `ContactBegan`/`ContactEnded` (`ReportsContacts` on a body; where and how hard, ADR 0417), `TriggerEntered`/`TriggerExited`
  (`Trigger3D`, `Trigger2D`); `EntityPairs` compares steps; `EntityBodies*.Contacts.cs`
- `MainframeEngine/Src/Resources/`, `Src/Serialization/` — `Resource`, loader and saver, `AssetDatabase`;
  the `[Export]` attribute, `TypeRegistry`, JSON scene format
- `MainframeEngine.Generators/` — Roslyn source generator for components, systems and resource types (referenced as an analyzer)
- `MainframeEngine.SteamAudio/` — the only code that touches Steam Audio (`phonon`): an `AudioSpatializer` with an HRTF and an `AudioAcoustics` for the reverb of a place, as a NuGet package of its own; `build/fetch-steam-audio.sh`
  downloads the library (ADR 0422, `docs/audio/steam-audio.md`). The engine's side is `Src/Audio/AudioSpatializer.cs`, `AudioAcoustics.cs`, `AudioServer.Acoustics.cs`, `Threading/AcousticsWorker.cs` (surfaces, ADR 0423; it has `SoundPaths.cs`, the ways around corners of every game, ADR 0424), `Graph/RoomMix.cs` and `Graph/SpatialSmoother.cs`
- `MainframeEngine.Studio/` — songs (`.mfsong`), their engine, wavetable synth, effects, rendering, baking and MIDI, for tools: no game loads it (ADR 0425, `docs/audio/studio.md`); `Src/Sounds/` finds the tones of a recorded hit for `mfe sfx fit`; `Src/Plugins/` plays VST3 plugins in `mfplughost` (ADR 0438, `docs/audio/studio-plugins.md`); `Src/Authoring/` describes, edits and checks songs for `mfe music` (`Tools/MainframeEngine.Cli/MusicCommands.cs`, ADR 0426, `docs/audio/studio-cli.md`)
- `MainframeEngine.Steamworks/` — the only code that touches Facepunch.Steamworks: `Src/` built twice under one assembly
  name (`Win64/`, `Posix/`, against Facepunch's two builds), copied to `<output>/steamworks/{win64,posix}/`
- `MainframeEngine/Src/Rendering/` — Vulkan renderer, meshes/materials/textures, camera math, sky, shadows, scene grids,
  Spine renderer, `DebugLines`, `Gizmos/` (`GizmoDrawList`: the tools' pixel-wide anti-aliased lines, shaded solids and
  SVG icons, `docs/rendering/gizmos.md`; `ScreenGizmos`: light + axis gizmos), `Post/` (ADR 0163: `PostEffect` stages and
  stack, the depth prepass and motion vectors, auto exposure, glow, light shafts, FXAA; `docs/rendering/post-processing.md`),
  `UpscalerEffect` with `TemporalUpscaler`, DLSS's place in the frame, and `Rendering/Dlss/` (ADR 0445, its shim in `Tools/MainframeEngine.Cli/Dlss/`, `docs/rendering/post-processing.md#dlss`),
  screen-space reflections (ADR 0299: `include/hiz.slang`'s Hi-Z trace for water and opaque PBR, `Post/ScreenSpaceReflections.cs`
  and `include/ssr.slang`, set 0 binding 10; `docs/rendering/screen-space-reflections.md`,
  screen-space global illumination (ADR 0444: `Post/SsgiEffect.cs`, `include/ssgi.slang`, `screenLight` in set 0 binding 5;
  `docs/rendering/screen-space-gi.md`)
- World-space UI (G11, `docs/ui/world-space-ui.md`): `Rendering/Text/` (labels: multi-line, fallbacks, `FixedSize` via
  `Rendering/Meshes/Billboard.cs`), `Text/TextLayout.cs` (line breaking), `Text/LocaleFallbackFonts.cs`,
  `UI/World/` (`MarkerRows` + `Assets/UI/markers/`, ADR 0254; `PanelHost` + `UiPanelTarget`, ADRs
  0252/0253), `UI/IUiContextHost.cs` (layers and panels own contexts), `UI/UiServer.Panels.cs` (gating, ray input),
  `UI/Rendering/VulkanUiRenderer.Panels.cs` (segments replayed before the scene through `IPreSceneRenderer`, resolve +
  mips), `Texture2D.FromGpuSource`; `Rendering/Text/Text3DRenderer.cs` (unshaded labels batched with atlas page groups,
  ADR 0258; `Assets/Shaders/Text/`, `include/text3d.slang`), `IgnoreExposure` on labels and panels (ADR 0257: auto
  exposure read back in `Rendering/Post/AutoExposure.cs`, `PostExposure`)
- `MainframeEngine/Src/UI/` — game UI (M8): `Rml/` managed RmlUi binding over the `mfrmlui` C ABI, `Rendering/`
  `VulkanUiRenderer`, `UiServer`/`UiScreen`/`UiView`/`UiElement`; widget library and fonts in `Assets/UI/`
- Input, rays and the camera for systems (ADR 0373, `docs/engine/ecs.md#input`): `Scene/Input/ActionInput.cs` (events sent by `SceneTree.PushInput` when nobody took the input), `Rendering/Camera/SceneView.cs`, `PhysicsDirectSpaceState3D`/`2D` as world resources (`Scene/SceneTree.Ecs.cs`), `Scene/Input/InputRebinding.cs` ("press a key", on `InputCapture`)
- Ragdolls of entities (ADR 0371, `docs/animation/entities.md#ragdolls`): `Animation/Entities/RagdollComponents.cs` (`Ragdoll`, `RagdollBone`), `Physics/3D/Entities/EntityRagdolls3D.cs` (bodies, joints and drives around a step), `Physics/Ragdoll/RagdollPose.cs`, `RagdollPart.cs`; walkers fall with them through `Animation/Procedural/WalkerRagdoll.cs` (ADR 0372)
- Spine of entities (ADR 0370, `docs/2d/spine.md`): `Animation/Entities/SpineFigure.cs`, `SpineFigures.cs` (clips, vertices on the workers, drawing), `Rendering/Spine/SpineModel.cs`, `SpineAtlasTextures.cs` (of the figures of an export), `SpineCanvas.cs` (triangles on the 2D canvas), `SpineFolder.cs`, `SpineSkeletonDataResource.cs`
- 2D of entities (ADRs 0362 to 0365, `docs/2d/sprites-of-entities.md`): `Rendering/Canvas/Entities/` (`Sprite`, `DrawOrder`, `CanvasLook`; `EntityCanvas` culls, sorts and writes them on the workers into the `CanvasFrame`; `SpriteAnimator`,
  with `SpriteClock`; `Drawing` of a `CanvasDrawing` (`PolygonDrawing`), `TileLayer` of a `TileMap`, a resource (`Scene/Tiles/TileMap.cs`), `CanvasLabel` for `TextLabel`s, `CanvasLight`, `CanvasProfile` in `SceneEnvironment.Canvas`; ADR 0398: `SpriteGroup` for groups and clips, `CanvasBone` + `CanvasSkin` in `CanvasBones.cs`, with `PolygonSkin`), `Rendering/Camera/` (`CameraView2D`, the `CanvasView` resource; `CameraScroll2D`)
- Screens of the engine (ADR 0381, `docs/ui/game-ui.md#screens-of-the-engine`): `UI/UiOverlay.cs` (`SettingsMenu`, `LoadingScreen`, `CrashPrompt`, `DevOverlayDocument`), run by `Scene/SceneTree.Overlays.cs`
- UI of entities (ADR 0360, `docs/ui/ui-of-entities.md`): `UI/Entities/` (`UiPage`, `UiPages` + `UiValues`, `UiAction`), shown by `SceneTree.Tick` before the frame servers;
  `UiScreen` and `UiView` are its layer and its document; `GamePause` (`Project/GameSetup.cs`);
  in the world (ADR 0361): `UiMarker` + `MarkerBoard` (`MarkerRows`), `UiPanel` (`PanelHost`); `Rendering/Text/` `TextLabel`, `LabelStyle`, `LabelTexts` (`LabelRun`; `docs/ui/labels-of-entities.md`)
- `MainframeEngine/Src/Text/` — canvas text (ADR 0118): `Font` (.ttf), managed `TrueTypeFont` reader and `GlyphRasterizer`
- `MainframeEngine/Src/Lighting/` — `LightEnvironment`, `DirectionalLight`, `PointLight`, `SpotLight`; `LightClusters` (ADR
  0306: unshadowed omni/spot lights binned on the CPU into froxels, set 0 binding 11, `include/light_clusters.slang`; the
  lights UBO keeps the shadow casters); `Probes/` (light probe
  volumes, ADR 0170; `ProbeRelighter`: the bounce follows a `DayCycle`, ADR 0300; `ReflectionProbe`, ADR 0307: captured
  by `Rendering/Sky/ReflectionProbeAtlas.cs` one face a frame from `Servers/RenderServer.ReflectionProbes.cs`, bound at set 0
  binding 2 as cubes 1..N after the sky's cube 0; `docs/rendering/reflection-probes.md`); `Voxels/` (ADR 0448: `VoxelGi`,
  `VoxelGiRenderer`, `GiPoints`, `Assets/Shaders/Gi/`, `include/voxel_gi.slang`; `docs/rendering/voxel-gi.md`)
- `MainframeEngine/Src/Networking/` — messages, transports, `MultiplayerApi` replication (`[Replicated]` components, codecs generated by `MainframeEngine.Generators`); entities with a `Networked` in `Replication/Entities/` (ADR 0414 for who gets which, `EntityReplication.Interest.cs`; ADR 0393,
  `docs/networking/replication-of-entities.md`: slots shared by all peers, change ticks, `IReplicationCodec<T>` from `ReplicatedComponentGenerator.cs`; game messages as events, `Received<T>`, in `Replication/MultiplayerApi.Messages.cs`, ADR 0407)
- `MainframeEngine/Src/Steamworks/` — Steam API wrappers over Facepunch.Steamworks via the `MainframeEngine.Steamworks` shim
  (`SteamworksLoader` loads this OS's shim build; see `docs/networking/steamworks.md`)
- `MainframeEngine/Src/Debugging/` — `Log` + `ILogSink` sinks (console, rotating file, JSON Lines, memory ring); `Runs/` — run reports (#420, ADR 0430, `docs/tools/run-reports.md`: `RunSession` behind `--report`, `--fail-on`, `--timeout`, `--budget`; `RunReport.Check`/`Value` for games); `DevOverlay/` — the F12 developer
  overlay (RmlUi panels; games add panels with `DevOverlay.AddPanel`; see `docs/tools/dev-overlay.md`)
- `MainframeEngine/Src/Debugging/Profiling/` — the G10 frame profiler: static `Profiler` (consumers via `Acquire`/`Release`;
  `ProfilerMarker`/`ProfilerScope`/`ProfilerCounter`, 0 B recording; other threads record once `SetThreadName`d), history ring
  + spikes (`ProfilerSnapshot`), trace export (`ChromeTraceWriter`, `--profile`/`--profile-trace`/`--profile-frames`),
  `EngineMarkers`/`EngineCounters`; GPU zones in `Rendering/Vulkan/GpuProfiler.cs` (the one timestamp pool, debug-utils labels;
  pass-level timing always on); the overlay's Profiler section (`DevOverlay/DevOverlayProfiler.cs`); the
  editor link streams it. See `docs/tools/profiler.md`
- `MainframeEngine/Src/Localization/` — `Tr` (gettext catalogs, locale switching), RML text contract, font fallback
- `MainframeEngine/Src/Saves/` — G4 save games: `SaveServer` (slots, `.mfsave` header + payload, worker, durable writes with
  backups, recovery, thumbnails), `SaveSchema<T>` (game `JsonTypeInfo` + `JsonMigration`s; trim/AOT analyzers are errors
  here), `ISaveStorage`/`ICloudSaveBackend` (M13 seam). `Src/Serialization/` also holds `JsonMigrations`, `DurableFile`,
  `ConfigFile` and `FileFormats` (#425: every file kind's current version and upgrade steps, shared with `mfe upgrade`; a
  version bump needs a step and a fixture in `Tests/Assets/Formats/<kind>/v<n>`, `FileFormatFixtureTests`); `Src/UI/Settings/` the drop-in `SettingsMenu`
- Seeded runs and input replay (#419, #429, `docs/input/input-replay.md`): `Scene/Input/Replay/` (`InputRecorder`, `InputReplay`,
  `InputReplayHeader`: `.mfinput` JSON Lines, format 1, events keyed by fixed tick, 0 B per event), `Project/InputRun.cs` (the
  host's seed, recording or replay, and the state hash of each tick), `InputState.DeviceRecorder`/`DevicesIgnored` (read by `InputRouter`),
  `MainframeEngine.Generators/UnseededRandomAnalyzer.cs` (MF2001);
  `Src/Ecs/StateHash/` (#421, ADR 0431: `StateHash`, `StateLayout`, `StateDump`, `[NoStateHash]`) and `Tools/MainframeEngine.Cli/ReplayCommands.cs` (`mfe replay bisect`)
- `Tools/MainframeEngine.Testing/` (#422, ADR 0432: `Scenario`, `ScenarioJudge`, `ScenarioResults`, `GoldenImage`, `ImageComparison`, `PerfBaseline`, `PerfJudge`) and `Tools/MainframeEngine.Cli/TestCommand.cs` and `PerfCommand.cs` (`mfe test`, `mfe perf`, ADR 0433); scenarios of the Demo in `Examples/Demo/Tests/Scenarios`
- `MainframeEngine.Studio.Daw/` (#387, ADR 0428, `docs/audio/daw.md`: `StudioTool`, `DawWindow`, `DawBar`, `SongPanel`, `SongTab`, `SongView`, `SongCanvasController`, `SynthWindow`, `PluginWindow`, `AdaptivePanel`, `DawSettings`; `Src/Sounds/`: impact and granular sounds, ADR 0436), Studio's window, found by name from `MainframeEngine/Src/Debugging/EditMode/StudioLink.cs`; `SceneTree.OpenTool` is the developer tool that is open. Its project packs `MainframeEngine.Studio` (ADR 0429, `build/package/MainframeEngine.Studio.targets`), which `Tools/MainframeEngine.Cli/AddCommand.cs` and the template's `--studio` add to a game
- `MainframeEngine.DevTools/Shell/` (#386, ADR 0427, `docs/tools/tool-shell.md`: `ToolShell`, `ToolDocument`, `PopupMenu`, `ToolTips`, `MessageDialog`, `FilePicker`, `ToolCanvas`, `ToolView`; `Assets/` with the theme and the icons, which `build/tool-icons/` makes)
- `MainframeEngine.DevTools/EditMode/` (#411-#415, ADRs 0450 and 0451, `docs/tools/edit-mode.md`: `EditMode`, `EditCamera`, `EntityList`, `EditPanels`, `EntityBox`; `Inspector`, `Slot`, `Numbers`, `ComponentSwitch`, `EditHistory`; `RecipePreview` for terrains; `TransformHandles`, `HandleView`, `EntityIcons`; `EntityCopy`, `EntitySwitch`, `ChangeReview`, `PendingChange`, `FilePlace`, `EditedFile`, `EditsFile`), found by name from `MainframeEngine/Src/Debugging/EditMode/`;
- `MainframeEngine.DevTools/` (#423, ADR 0434, `docs/tools/debug-link.md`: `DebugServer`, `DebugMethods`, `EcsMethods`, `EntityJson`), found by name from `MainframeEngine/Src/Debugging/Link/`; `Src/Scene/SceneTree.Hold.cs` (hold and step);
  `Tools/MainframeEngine.Cli/DebugCommand.cs` and `DebugClient.cs` (`mfe debug`); hot reload of the game's files (#431, ADR 0441, `docs/assets/hot-reload.md`: `AssetHotReload`, `SceneDiff`, `SpawnedScenes`, `ModelReload`, `ShaderBuilds`); reload of the game's code (#435, ADR 0442, `docs/tools/code-reload.md`: `MainframeEngine.DevTools/Code`, `Src/Ecs/World.Swap.cs`)
- `MainframeEngine/Src/Project/` — `ProjectSettings` (`project.mfproj`), `UserSettings` (`settings.json`), `GameHost`/`GameSession`, `GameAssemblyLoader`
  (collectible code reload), `DebouncedFileWatcher`; `Src/EditorLink/` — the protocol between a game and a tool (version 9: includes `StartRecording`/`StopRecording` and the `Recording` message, the profiler's `ProfilerStart`/`ProfilerStop` with `ProfileMarkers`/`ProfileFrame`/`ProfileDropped`; `ProfilerStreamer`; G15's `CrashReport` message; and adaptive music's watch/parameter/stinger/section/reload commands and `Music` message, `MusicLink`; entities through `Ecs/WorldInspector.cs`, which the overlay's Entities panel shows too), client and server
- `Templates/MainframeEngine.Templates/` — `dotnet new mfgame` template (a game of systems: `Game.Setup`, a level of entities in `Assets/Scenes`), the `MainframeEngine.Templates` NuGet package
  (defaults to the `MainframeEngine` package of its own version, `--engine-source project`
  for a checkout; `build/template-smoke.sh`)
- `build/package/` — the engine package's `buildTransitive` props/targets (content copy, localization; ADR 0188,
  `docs/export/distribution-nuget.md`); `build/pack-nuget.sh` packs both packages
- `Examples/Demo/` — the Demo game (a `GameHost` project of its own: `Demo`, `Demo.Desktop`, `Demo.Tests`): one scene per feature, nav bar; README screenshots (`just demo-screenshots`). Standalone, not part of `MainframeEngine.slnx` (`Examples/Demo/Demo.slnx`); see `docs/tools/demo.md`
- `Examples/Scale/` — the scale scene (#422, `docs/tools/perf-runs.md#the-scale-scene`): a game that is a city of 454,400 pieces and 100,000 pedestrians, timed by `mfe perf`. Standalone like the Demo (`Scale.slnx`)
- `Examples/Beach/` — the simulated beach (#668, `docs/proposals/beach-simulation-demo.md`): the engine's `SurfWater` with logs, moving sand and tracks as passes of its own, and `Surf` on an island and along a coast (`CoastWalk`), with trunks that fall into it (`Driftwood`) and footprints (`Footprints`); its trials are scenarios. Standalone like the Demo (`Beach.slnx`)
- `Examples/UpgradeSample/` — the upgrade sample (issue #430): a small complete game (character controller, spawner, timer,
  pickups, a clip, RmlUi HUD, audio, save). `v1/` is its source on the nodes of 1.x, which no longer builds, with the replay
  (`upgrade/replays`) and the baseline that 1.x recorded (`upgrade/baseline`); `v2/` is the same game of entities and systems,
  standalone like the Demo (`UpgradeSample.slnx`). `just upgrade-sample` compares the two (`docs/upgrade/2.0/sameness.md`)
- The Forest and Neon showcases are not here: they live in `Mainframe-Games/mainframe-engine-showcase` with the engine as a
  submodule (ADR 0289); `build/check-moved-paths.sh` (CI) fails on a project, script, recipe or workflow that names them
- `Tools/MainframeEngine.Upgrade/` — scenes of 1.x (ADR 0403, `docs/assets/entity-scenes.md#from-nodes`): the node types as data without behaviour (`Nodes/`; `NodeTypes` reads them by reflection), `NodeScene` (formats 1 and 2, models),
  `NodeSceneConverter` (#376: node types to components, `mfe scene upgrade`; an engine component that replaces a node gets an entry) with `ComponentsOfNodes`;
  `GameTypes`, `GameNodeType` and `GameSceneParts` for a game's own node classes (#433)
- `Tools/MainframeEngine.Cli/` — `mfe`, the engine CLI (`MfeCli`, `MfeProject`; `anim` commands for G1c animation
  authoring and `mfe anim gait` (G1g.1, `AnimCommands.Gait.cs`), docs/animation/animation.md#the-mfe-cli; `ContactSheet/`: `mfe anim render`, an `Engine` with a hidden window,
  G1.17; `sfx` commands: placeholder `.wav`s rendered with SoundFlow, `ImpactSound` and `GranularSound` as files, tones from a recording; `Sfx/`, docs/audio/audio.md#placeholder-sounds-mfe-sfx;
  `Upgrade/`: `mfe upgrade` (`ProjectUpgrade`, `LegacyFileNames`, `ReadinessScan`), docs/upgrade/2.0/files.md,
  `mfe upgrade --to 2.0` (#433, ADR 0440: `NodeUpgrade`, `GameCode` reads the node classes with Roslyn, `CodeScaffold` writes components and systems), docs/upgrade/2.0/converting.md, and
  `mfe upgrade baseline [--check]` (`BaselineCommand`, `Baseline`: a game's watched values, events and screenshots per
  scene in `upgrade/baseline/`, issue #430, docs/upgrade/2.0/sameness.md#recording-a-baseline))
- The 2.0 upgrade path (#425, #426, #428, `docs/upgrade/2.0/`): every change a game must make has an `MF2xxx` id with an
  entry in `docs/upgrade/2.0/patterns.md` (anchor = the id). `[Obsolete(DiagnosticId, UrlFormat)]` through `Core/UpgradeGuide.cs`
  only where the replacement exists already (none now: 2.0 removed what 1.3 had marked); otherwise an info rule in `MainframeEngine.Generators/UpgradeReadinessAnalyzer.cs`
  (MF2002–MF2007, never a warning before its replacement ships). A PR that edits `CompatibilitySuppressions.xml` or
  `Tests/Assets/Formats/` fills in its `## Upgrade impact` section or adds a guide entry (`build/upgrade-impact.sh`, CI)
- `Tools/MainframeEngine.L10n/` — `mf-l10n` localization tool (extract, update, pseudo, `.po` → `.mo`)
- `Tools/MainframeEngine.Export/` + `.Export.Cli/` — the shared game `ExportRunner` and `mf-export`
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
- `build/models/dummy.py` — writes the dummies, the standard humanoids (ADR 0455, `docs/tools/demo.md#the-dummies`)
- `build/` — scripts shared by `justfile` and CI: `shaders.sh` (+ `Shaders.targets`), `Localization.targets`,
  `template-smoke.sh`, `package-example.sh` / `pack-nuget.sh` / `next-version.sh` (release), `linux/` (the Docker Linux test
  environment), `macos/` (the dev `.app` bundles; release bundles: `BundleAppHost.targets` + `sign-app.sh`, the apphost
  alone in `Contents/MacOS` and the app in `Contents/MonoBundle`, `docs/export/release.md#macos-bundle-layout`),
  `brand/`
- `.github/workflows/` — `ci.yml` (build-test on 3 OSes, format, shaders, lavapipe render tests, template smoke, a NativeAOT export per OS;
  `ci-success` is the required check; docs-only PRs skip the heavy jobs, `build/ci-changes.sh`), `publish.yml` (releases), `natives.yml` (native shims), `docs.yml` (docs site → Pages after each release)
- `docs/images/brand/` — the logo (SVG sources, PNG/ICO/ICNS; `just brand` regenerates); app copies in `MainframeEngine/Assets/Brand/`
- `docs/` — design docs, one folder per engine area (`docs/audio/`, `docs/rendering/`, `docs/physics/`, …; each has a `README.md` overview that lists its pages, one topic per file), proposals in `docs/proposals/`, and the roadmap (`docs/milestones.md`); update the matching doc when changing a subsystem
- `docs-site/` — the engine's website (Astro Starlight, in the look of the engine's tools): a landing page at `/` (`src/pages/index.astro`,
  `src/components/landing/`: the key features as screenshots) and the docs under `/docs/`, whose
  pages `scripts/sync-docs.mjs` generates from `docs/` (never edit `src/content/docs`; title = latest release tag; `docs/` can be written as an Obsidian vault: wikilinks, embeds, callouts, properties and tags render, `scripts/obsidian.mjs`, `docs/tools/docs-site.md#obsidian-syntax`); `.github/workflows/docs.yml` deploys it to GitHub Pages only
  after a release (`publish.yml`; PRs build it) (`docs/tools/docs-site.md`)

## Dependency graph

```mermaid
flowchart LR
    Demo["Examples/Demo<br/>(GameHost desktop project)"] --> Engine["MainframeEngine"]
    Game["mfgame projects<br/>(GameHost desktop project)"] --> Engine
    Game -. analyzer .-> Gen
    Demo -. analyzer .-> Gen["MainframeEngine.Generators"]
    Demo -. build tool .-> L10n["mf-l10n<br/>(Tools/MainframeEngine.L10n)"]
    L10n --> Engine
    Engine -. analyzer .-> Gen
    Engine --> SpineRT["spine-csharp<br/>(submodule)"]
    Engine --> Silk["Silk.NET<br/>Windowing + Input (SDL2) · Vulkan · MoltenVK"]
    Engine --> Stb["StbImageSharp"]
    Engine --> ENet["ENet-CSharp"]
    Engine --> Steam["Facepunch.Steamworks"]
    Engine --> Jolt["mfjolt (Jolt, 3D physics)"]
    Engine --> Box2D["Box2D.NET (2D physics)"]
    Engine --> GetText["GetText.NET"]
    Engine --> Audio["SoundFlow · NVorbis"]
    Engine --> Rml["mfrmlui<br/>(RmlUi + FreeType, in-house native shim)"]
    Engine --> Assimp["Silk.NET.Assimp"]
```

## Design principles in the current code

- **Games are libraries of components and systems.** `GameHost` runs a game from its setup and `project.mfproj` (no
  `Engine` subclass). An `Engine` subclass is still supported (the render-test host).
- **The engine owns the scene.** A `SceneTree` has the world and runs its schedules, physics, scene changes, deferred
  calls and input once a frame; behaviour is systems. Scenes are data (`.mfscene`) loaded through `ResourceLoader`;
  components and properties are discovered by a source generator, not reflection.
- **Components are front-ends to servers.** Components hold editable state; servers (`RenderServer`, the physics servers
  `PhysicsServer3D`/`PhysicsServer2D` (M6), `NavigationServer2D` (G3a), `AudioServer` (M7), `UiServer` (M8)) hold GPU, simulation, audio and native
  objects and are reached through `SceneTree.Servers`. Physics library calls (Jolt, Box2D.NET) never leave the
  physics spaces ([Physics](../physics/physics.md)).
- **Vulkan is the only backend.** `IRenderer` is backend-neutral in name, but everything that draws
  casts to `IVulkanContext`. `EngineOptions.RenderingBackend` is not consulted.
- **Shared GPU state.** Meshes are batched by the render server with pipelines from a state-hash
  `PipelineStateCache`, shared per-frame descriptor sets (set 0/1) and memory from the in-house `GpuAllocator`
  ([GPU resources](../rendering/gpu-resources.md), [Materials & meshes](../rendering/materials-and-meshes.md)); the sky, grid and Spine
  renderers keep their own pipelines, created through the render server when they are first needed.
- **Per-frame-slot resources.** Uniform buffers, dynamic vertex buffers and their descriptor sets are
  indexed by `IVulkanContext.FrameSlot` (`MaxFramesInFlight = 2`), never by swapchain image, so they
  survive swapchain image-count changes (see [Vulkan renderer](../rendering/vulkan-renderer.md#per-frame-slot-resources)).
- **No static service locators.** Per-world state lives in `World3D` and in the resources of the ECS world, so one engine can render several worlds.

## Ownership & disposal

| Object | Created by | Disposed by |
|---|---|---|
| Window | `Engine` ctor | `Engine.Dispose` |
| `SceneTree` (root viewport, `World3D` with its `LightEnvironment`) | `Engine` ctor | `Engine.OnClose` (`Tree.Shutdown()` ends the world) |
| Input context, `VulkanRenderer`, servers (`RenderServer` → `ShadowSystem`, `DebugLinesRenderer`; `PhysicsServer3D/2D` → one space per world) | `Engine.OnLoad` | `Engine.OnClose` (servers after the tree, before the renderer) |
| Entities and their GPU objects (meshes, Spine, sky, grid) | the game (GPU objects: the render server when they are first drawn) | `Despawn` or the end of their scene, else the tree shutdown; orphans by the render server |
| Loaded resources (`EntityScene`, `.mfres`) | `ResourceLoader.Load` | last `Release()`, else `ResourceLoader.ClearCache()` in `Engine.OnClose` |

## Related docs

[Engine lifecycle](engine-lifecycle.md) · [Build & platforms](../export/build-and-platforms.md) ·
[Milestones](../milestones.md)
