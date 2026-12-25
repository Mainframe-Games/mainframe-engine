# Key patterns

How a game uses the engine and how engine code is written: the parts that cut across subsystems, each in short, with the
page that has the rest. The rules that break a build or a test are in `AGENTS.md`.

## Extending the Engine

**Game projects (M10):** no `Engine` subclass. Games reference the `MainframeEngine` NuGet package (engine, generator,
natives, content; `docs/export/distribution-nuget.md`). `dotnet new mfgame -n MyGame --engine-version X.Y.Z` (or
`--engine-source project --engine-path <checkout>`; template in `Templates/`, `just template-smoke[-package]`) creates
`MyGame` (components, systems, `Game.Setup` + generator), `MyGame.Desktop`
(`return GameHost.Run(args, Game.Setup, typeof(Game).Assembly);`; a game without a setup starts with the `mainScene` alone) and `project.mfproj` (`ProjectSettings`: main scene, window,
physics, input map, audio, localization, rendering, Steam; versioned JSON with migrations). Steam demo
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

**Engine subclass (the editor, tests):** subclass `Engine` (not an interface) and put entities in the world of the engine-owned
`SceneTree`; the tree runs the systems and the engine draws. Behaviour is [systems](ecs.md#systems), not code in the `Engine` subclass:

```csharp
public sealed class Game(in EngineOptions options) : Engine(options)
{
    protected override void OnLoad()
    {
        base.OnLoad();
        Tree.ChangeSceneToFile("Assets/Scenes/Main.mfscene"); // or Tree.World.Spawn(…)
    }
}
```

Call
`base.OnLoad()` at the start of any `OnLoad` override. Call `base.OnClose()` at the end of any `OnClose`
override (ends the scene tree, disposes servers, then renderer, input; keeps the exit code set by
`Quit`). `Quit(code)` closes the window after the current frame — prefer it to `Window.Close()`.

`EngineOptions.EnableValidation` defaults to on in Debug builds and off in Release; set it to override.

<a id="nodes-servers-and-scenes"></a>

## Entities, servers and scenes

A system reaches the engine through [resources of the world](ecs.md#in-a-scene-tree); `Tree.Servers` (`Res<ServerRegistry>`) has the servers behind them
(`RenderServer` is registered in `base.OnLoad()`). [Meshes](../rendering/render-world.md#entities), [lights](../rendering/lights-of-entities.md) and
[cameras](../rendering/camera-and-environment-of-entities.md) are entities, and the sky is in the world's resource
[`SceneEnvironment`](../rendering/camera-and-environment-of-entities.md#environment). Constructors of resource types must stay cheap and side-effect free (the
type registry makes one of every serialized type).
`RenderServer.ShadowsEnabled = false` (before anything is drawn) runs without a `ShadowSystem`: lit
pipelines then bind the "no shadows" fallback set.

Serialized members of a resource are `[Export]` (public/internal, read-write), those of a component its fields; any
project declaring components, systems or resource types references `MainframeEngine.Generators` as an analyzer
(`OutputItemType="Analyzer" ReferenceOutputAssembly="false"`). Scenes are `.mfscene` JSON
(`EntityScene.FromWorld(…).Save`, `ResourceLoader.Load<EntityScene>`, `Spawn(world)`); see
`docs/assets/entity-scenes.md`. Regenerate the Demo scenes with
`dotnet run --project Examples/Demo/Demo.Desktop -- --write-scenes Examples/Demo/Assets/Scenes`.

## Physics

`PhysicsServer3D` (Jolt 5.7.0 through `mfjolt`) and `PhysicsServer2D` (Box2D.NET 3.1.654, in pixels,
`EngineOptions.Physics2D.PixelsPerMeter` = 100) are registered in `base.OnLoad()` and step on the tree's fixed tick.
A body is an entity with `Body3D` and `Collider3D` (`Shape3D` resources), or their 2D twins; a character has a `Character3D` too, and a system in `FixedUpdate` writes its
`BodyVelocity3D`. Query through `ResMut<PhysicsDirectSpaceState3D>`. `LocalTransform` is the simulation's place, `GlobalTransform` the interpolated one for drawing.
Contacts and triggers are events, sent after the step.
Keep every Jolt/Box2D call inside `Src/Physics`. Box2D.NET allocates
inside its own step; engine code must not. See `docs/physics/physics.md`.

## Frame Order

With `rendering.pipelinedFrames` everything from `Renderer.BeginFrame` on runs on a render thread, beside the next frame's tick up to the end of `Update`: see [Pipelined frame](../rendering/pipelined-frame.md).

1. `Tree.Tick` — `FixedUpdate` + physics step (60 Hz, ≤5 steps, 0.25 s clamp), physics interpolation, `Update`, deferred calls,
   `PostUpdate` with the transforms, `Extract`, frame servers (`UiServer`: RmlUi update + render
   into its command list); [Scene tree](scene-graph-and-nodes.md#the-frame-scenetreetick) has each step
2. `RenderServer.PrepareFrame(Root)` — cull/sort meshes, create/update their GPU resources, decide the post state (the
   root world's `PostProcessSettings`, whether the depth prepass runs, the TAA projection jitter); then `Renderer.BeginFrame`
3. `RenderServer.SkinMeshes()` (ADR 0207: compute pre-skinning of the skinned meshes `PrepareFrame` queued, into
   per-instance frame-slot vertex buffers the later passes draw), `RenderServer.SimulateParticles()` (ADR 0303: the GPU
   particle kernels, the sort and the indirect draw counts) and the `BeforeShadows` compute stage, then (no render pass active)
   `RenderServer.RenderShadows(Root)` — the world's casters — and
   `RenderServer.RenderOffscreen(Root)` (views into textures, object-ID picking)
4. `RenderServer.RenderPrepass(Root)` (ADR 0163) — starts the post effects (`OnBeginFrame`); when an enabled effect needs
   it (SSAO, TAA, the velocity view) or `ForceDepthPrepass`: the depth prepass (opaque + cutout into the scene depth and an
   RG16F velocity buffer, then the sky's velocity) and the `AfterPrepass` stage (SSAO → set 0 binding 5)
5. `RenderServer.RenderMain(Root)` — writes the shared set 0 (`IVulkanContext.Frame.Begin(camera, lights)`),
   then sky, then the meshes and the rest. All of it renders into the HDR scene target (linear colour); after a prepass the scene
   pass loads its depth and prepassed surfaces test it (LESS_OR_EQUAL, cutouts EQUAL without `discard`)
6. `IVulkanContext.BeginOverlayPass` (or `EndFrame`) — UI layers render offscreen, the `BeforeTonemap` stage (TAA, auto
   exposure, glow, light shafts), the tonemap, the `AfterTonemap` stage (FXAA; the last effect draws into the swapchain),
   then the overlay pass draws in `OverlayOrder`: the 2D canvas, the screen gizmos (`RenderServer.ScreenGizmos`), the UI
   layers (sRGB, exact) and, on top, the dev overlay (an RmlUi layer, `DevOverlayVisible`, F12; panels via
   `DevOverlay.AddPanel`). Post effects: `docs/rendering/post-processing.md`

Colours authored by people (lights, shapes, sky, clear colour) are sRGB; the engine converts them to linear.
Exposure: `IVulkanContext.Exposure`. See `docs/rendering/color-pipeline.md`.

Shadow pass and main pass only run when `IVulkanContext.FrameStarted` (a frame can be skipped while the
swapchain is rebuilt; while minimised the engine renders nothing and blocks on window events).

## Per-frame resources

Key per-frame GPU resources (UBOs, dynamic vertex buffers, their descriptor sets) by
`IVulkanContext.FrameSlot` and size them `IVulkanContext.MaxFramesInFlight` — never by swapchain image
(`SwapchainImageCount`/`CurrentImageIndex` are driver-chosen and change on recreation).

GPU memory comes from `IVulkanContext.Allocator` through `GpuBuffer`/`GpuImage`/`GpuTexture`; uploads go
through `IVulkanContext.Uploads` (recorded at frame start — never `vkQueueWaitIdle`), and `Dispose`
hands objects to `IVulkanContext.Deletions` (never `vkDeviceWaitIdle`). Create pipelines through
`IVulkanContext.Pipelines` and shader modules through `IVulkanContext.Shaders`
(`docs/rendering/gpu-resources.md`).

## Game UI (RmlUi, M8)

An entity with a `UiPage("Assets/UI/x.rml")` shows a document while it lives; higher `Layer`s draw on top and see input first. Systems set its values
(`ResMut<UiPages>`: `pages.Value[page].Set("hp", 7)`, `data-model="page"` in the document) and read what the player does as `UiAction` events (`action="buy"`).
Input reaches the UI first; what it consumes never reaches the game. Author sizes in `dp`;
link `/Assets/UI/widgets/widgets.rcss` for the widget library; HUD bodies use `class="hud"` (`pointer-events: none`).
RmlUi is process-global and single-threaded (`UiServer` owns it; tests use the `SerialRmlUi` collection). F8 toggles the
RmlUi debugger; Debug builds hot-reload `.rml`/`.rcss` from the project's `Assets/`. See `docs/ui/ui-of-entities.md` and `docs/ui/game-ui.md`.

## Shadow Pass

`ShadowSystem` (M4): cascades for the first shadowed directional light, one atlas for spot and other directional lights, one cube array for point lights (one resolution, ADR 0285); per-light `CastsShadows`/`ShadowResolution` on the lights. `RenderShadows(lights, camera, casterBounds, state, cull, draw)` plans the passes on the CPU (`ShadowPlanner`), calls `cull` for every pass (return false to skip it), then `draw` per rendered pass; the render server does this for the world. Call it at most once per frame; each sub-pass gets its own light matrix from a per-frame-slot dynamic-offset ring. Use static lambdas with explicit state (no closure allocations). Code without a world can use the `draw2D`/`drawPoint` overloads (no culling).

## Spine

An entity with a `SpineFigure` and a `LocalTransform` (lit, with a shadow) or a `LocalTransform2D` (on the canvas) shows a Spine
skeleton; figures share a `SpineModel` with the folder of the export and its scale. Write `Clip` to play another animation. Bones,
tracks and mixes are in the resource `SpineFigures`. See [Spine](../2d/spine.md).

## Large worlds

A world too large for memory is split into cells with `StreamedCells.Split`, and the camera or the player gets a `StreamingSource`. Systems that need the ground under a place ask
`Res<WorldStreaming>`. See [World streaming](world-streaming.md).

## Localization

Player-facing strings go through `Tr` (`Tr._("…")`, `Tr.P(ctx, "…")`, `Tr.N(singular, plural, n)`) with string
literals at the call site (the extractor only sees literals). The text of a component is marked `[Export(Translatable = true)]`, as `TextLabel.Text` is,
and stored untranslated. After changing strings: `just l10n-extract`, translate the
`.po`, `just l10n-compile` (commit the `.po` and `.mo`). See `docs/localization/localization.md`.

## Rendering Backend

Vulkan 1.2 only for now. `IVulkanContext` must be cast from `IRenderer` to access Vulkan-specific operations (begin render pass, shadow system). Always guard casts:

```csharp
if (Renderer is IVulkanContext vk) { ... }
```

## Unsafe Code

The engine uses `unsafe` for Vulkan buffer/matrix operations. This is expected — do not remove `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>` from the csproj.

## Related docs

[Architecture overview](architecture-overview.md) · [Engine lifecycle](engine-lifecycle.md) · [ECS](ecs.md) ·
[Projects and GameHost](project-and-gamehost.md)
