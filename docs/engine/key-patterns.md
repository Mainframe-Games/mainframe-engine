# Key patterns

How a game uses the engine and how engine code is written: the parts that cut across subsystems, each in short, with the
page that has the rest. The rules that break a build or a test are in `AGENTS.md`.

## Extending the Engine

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

## Nodes, servers and scenes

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

## Physics

`PhysicsServer3D` (Jolt 5.7.0 through `mfjolt`) and `PhysicsServer2D` (Box2D.NET 3.1.654, nodes in pixels,
`EngineOptions.Physics2D.PixelsPerMeter` = 100) are registered in `base.OnLoad()` and step on the tree's fixed tick.
Bodies are nodes with `CollisionShape3D/2D` children holding `Shape3D/2D` resources; move characters with
`CharacterBody*.MoveAndSlide()` from `OnPhysicsProcess`; query through `GetWorld3D().DirectSpaceState`. Moving bodies'
transforms are interpolated render poses outside `OnPhysicsProcess`. Signals fire after the step on the main thread.
Keep every Jolt/Box2D call inside `Src/Physics`. Box2D.NET allocates
inside its own step; engine code must not. See `docs/physics/physics.md`.

## Frame Order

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

`UiLayer` nodes (one RmlUi context each, ordered by `Layer`) hold `UiDocument` nodes (`Source = "Assets/UI/x.rml"`).
Create data models in `OnReady` (`CreateDataModel("hud").Bind("hp", this, static d => d.Hp)`) — documents load lazily
afterwards — and call `Model.Dirty(name)` when values change. `GetElementById(id)!.Click += ...` for element events.
Input reaches the UI before `OnInput` (`IInputServer`); a consumed event never reaches nodes. Author sizes in `dp`;
link `/Assets/UI/widgets/widgets.rcss` for the widget library; HUD bodies use `class="hud"` (`pointer-events: none`).
RmlUi is process-global and single-threaded (`UiServer` owns it; tests use the `SerialRmlUi` collection). F8 toggles the
RmlUi debugger; Debug builds hot-reload `.rml`/`.rcss` from the project's `Assets/`. See `docs/ui/game-ui.md`.

## Shadow Pass

`ShadowSystem` (M4): cascades for the first shadowed directional light, one atlas for spot and other directional lights, one cube array for point lights (one resolution, ADR 0285); per-light `CastsShadows`/`ShadowResolution` on the light nodes. `RenderShadows(lights, camera, casterBounds, state, cull, draw)` plans the passes on the CPU (`ShadowPlanner`), calls `cull` for every pass (return false to skip it), then `draw` per rendered pass; the render server does this for the tree. Call it at most once per frame; each sub-pass gets its own light matrix from a per-frame-slot dynamic-offset ring. Use static lambdas with explicit state (no closure allocations). Tree-less code can use the `draw2D`/`drawPoint` overloads (no culling).

## SpineNode

Use `SpineNode` (not `SpineRenderer` directly): set `Folder` (and optionally `Animation`) and add it to the
tree — it advances in `OnProcess` and the render server draws it and its shadows. Tree-less code uses
`new SpineNode(renderer, folder)` + `Advance(gameTime)` + `Draw(camera, lights)`. `SpineScale` applies
immediately; `SetAnimation` replaces track 0 (`QueueAnimation` appends). Shadows are alpha-tested against the atlas
(`ShadowAlphaThreshold`, default 0.5, 0 = quads) and `Billboard` faces the camera on the CPU, shadows included (ADR 0204).

## Localization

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

## Related docs

[Architecture overview](architecture-overview.md) · [Engine lifecycle](engine-lifecycle.md) · [ECS](ecs.md) ·
[Projects and GameHost](project-and-gamehost.md)
