# Engine Lifecycle

## Purpose

`Engine` owns the window, input, renderer, the engine servers and a `SceneTree`, and drives the
game loop through Silk.NET's window events. Games subclass it, put nodes in the tree (usually a scene
loaded from a file) and let the tree run the frame; three optional legacy hooks remain for code that draws
or updates by hand.

## Key types

| Type | File | Notes |
|---|---|---|
| `Engine` | [Engine.cs](../../MainframeEngine/Src/Core/Engine.cs) | `public abstract class Engine : IDisposable`; `Tree` (`SceneTree`), `Root`, `Servers` |
| `EngineOptions` | [Engine.cs](../../MainframeEngine/Src/Core/Engine.cs) | `struct` with `required GameName`, `RenderingBackend = Vulkan`, `WindowSize = 800×600`, `IconPath`, `VSync = true`, `EnableValidation = DefaultEnableValidation` (**true in Debug, false in Release**), `EnableFrameCapture`, `WindowVisible = true`, `MaxFrames` (0 = until closed), `FixedDeltaTime` (0 = wall clock), `PhysicsTicksPerSecond = 60`, `Physics3D`/`Physics2D` (physics settings; `Physics2D.PixelsPerMeter = 100`), `DebugCollisionShapes`, `SteamAppId` (0 = no Steam), `SteamWriteDevAppIdFile` (development runs: `steam_appid.txt`), `Audio` (`AudioOptions`: `Enabled = true`, `Device = Auto`, 48 kHz, 10 ms, `BusLayoutPath`), `EnableUi = true` (registers the `UiServer`, M8), `Ui` (`UiServerOptions`), `DevOverlayVisible = false` (the RmlUi dev overlay; F12 toggles `Engine.DevOverlayVisible`, see [Developer overlay](../tools/dev-overlay.md)) |
| `FrameCapture` | [FrameCapture.cs](../../MainframeEngine/Src/Rendering/FrameCapture.cs) | RGBA8 pixels of a rendered frame, `SavePng(path)` |
| `GameTime` | [GameTime.cs](../../MainframeEngine/Src/Core/GameTime.cs) | `FrameCount`, `DeltaTime`, `FramesPerSecond`, `FramesTimeMs` |
| `FPSCounter` | [FPSCounter.cs](../../MainframeEngine/Src/Core/FPSCounter.cs) | 500 ms sampling window |
| `ExitCode` | [ExitCode.cs](../../MainframeEngine/Src/Core/ExitCode.cs) | `Ok = 0`, `Error = 1`, and those of a [watched run](../tools/run-reports.md#exit-codes) |
| `RenderingBackend` | [RenderingBackend.cs](../../MainframeEngine/Src/Core/RenderingBackend.cs) | `Vulkan` only |

## Writing a game

Game projects normally do not subclass `Engine`: `GameHost : Engine` runs a `project.mfproj` (window, physics,
input map, autoloads, main scene) — see [Projects & GameHost](project-and-gamehost.md). Subclassing `Engine` (as the
editor and render tests do) remains supported:

```csharp
public sealed class Game() : Engine(new EngineOptions { GameName = "My Game" })
{
    protected override void OnLoad()
    {
        base.OnLoad();                                          // input, renderer, servers
        Tree.ChangeSceneToFile("Assets/Scenes/Main.mfscene");   // the tree processes and renders it
    }

    // Optional legacy hooks (virtual since M2): OnUpdate, OnShadowPass, OnRenderMainPass.
}
```

- Call `base.OnLoad()` **first** (it creates input, renderer, the `RenderServer` — and the
  `SteamServer` when `SteamAppId` is set, and `MultiplayerApi` as `Engine.Multiplayer` — and routes input into the tree).
- Call `base.OnClose()` **last** (it frees the scene tree, disposes the servers, clears the resource
  cache, then disposes input and the renderer).
- Behaviour lives in node types (`OnProcess`, `OnPhysicsProcess`, `OnInput`, …), see
  [Scene graph & nodes](scene-graph-and-nodes.md). A game can still keep everything in the legacy hooks:
  an empty tree costs nothing.
- `Run()` blocks until the window closes and returns an `ExitCode`. `Quit(code)` records the code and
  requests shutdown; the window closes at the end of that iteration's render (SDL raises `Closing`
  synchronously inside `Close()`, and `OnClose` disposes the renderer, so closing mid-update would
  dispose it under a running frame). `Run()` then returns the code — covered by the
  `QuitWithErrorReturnsErrorExitCode` render test. `MaxFrames` closes the same way.
- `Engine.FramebufferSize` is the drawable size in **pixels**; `Window.Size` is in points. For a
  camera's aspect ratio inside `OnRenderMainPass`, use `IVulkanContext.SwapchainExtent` — the image
  actually being rendered (it can lag the window by a frame during a resize).

## Startup

1. **Constructor:** stores options → selects SDL (`SdlWindowing`/`SdlInput.RegisterPlatform()`,
   `Window.PrioritizeSdl()`) → `VulkanLoaderBootstrap.Initialize()` (macOS probe +
   `SDL_Vulkan_LoadLibrary` handoff, see [Build & platforms](../export/build-and-platforms.md#windowing-sdl2))
   → creates the window from
   `WindowOptions.DefaultVulkan` (title `"{GameName} ({RenderingBackend})"`, API 1.2) → subscribes
   `Load`, `FramebufferResize`, `Update`, `Render`, `Closing`.
2. **`Load`:** centres the window on its monitor (skipped when none is reported, e.g. a sleeping
   macOS display), then **`OnLoad()`** (base): `Window.CreateInput()` (SDL input) →
   `new VulkanRenderer(Window, { EnableValidation, VSync, EnableFrameCapture })` →
   `Servers.Register(new RenderServer(Renderer))` (+ `SteamServer`, + `MultiplayerApi.Attach(Tree)`)
   → `AudioServer.Create(options.Audio, Tree)` when `Audio.Enabled` (never fails startup: no device means the
   silent null device; see [Audio](../audio/audio.md)) → `PhysicsServer3D`, `PhysicsServer2D` ([Physics](../physics/physics.md))
   → `UiServer` and the `DevOverlay` with its built-in panels ([Developer overlay](../tools/dev-overlay.md)) → `new InputRouter(InputContext, Tree)` → `SetWindowIcon(IconPath)` (StbImageSharp, RGBA).
   The `SceneTree` itself is created in the constructor (no GPU needed), so nodes can be built before
   `OnLoad`; visuals that enter the tree before the render server exists get their GPU objects lazily.

### Deterministic runs and frame capture

Tests and QA tools set `FixedDeltaTime` (every update gets that delta instead of wall-clock time) and
`MaxFrames` (the window closes after that many rendered frames; `RenderedFrameCount` excludes skipped
frames). `CaptureFrame()` — legal from `OnUpdate`, a node's `OnProcess` or a render hook, and only with
`EnableFrameCapture` — copies the frame being built back to the CPU; after `EndFrame` the engine calls
`protected virtual OnFrameCaptured(FrameCapture)`. See [Testing](../tools/testing.md).

## The frame

Update and Render are separate Silk.NET window events. The scene tree ticks **after** the legacy
`OnUpdate` hook, and the shadow pass runs with the command buffer
open but no render pass active.

```mermaid
sequenceDiagram
    autonumber
    participant W as Silk Window
    participant E as Engine
    participant G as Game (subclass)
    participant R as VulkanRenderer

    W->>E: Update(delta)
    E->>E: FPSCounter.Update(), fill GameTime
    E->>G: OnUpdate(gameTime)
    E->>E: Tree.Tick(gameTime) — physics steps, OnProcess, deferred/QueueFree, transform sync, frame servers (UiServer: UI update + render into its command list)

    W->>E: Render(delta)
    alt minimised (WindowState or 0×0 drawable)
        E->>E: ScreenGizmos.Clear() — nothing is drawn
        Note over E,W: after the frame, SDL_WaitEventTimeout blocks until a window event (restore)
    else
        E->>R: BeginFrame() (slot fence wait, acquire, begin cmd buffer)
        alt FrameStarted
            E->>R: RenderServer.SkinMeshes() — compute pre-skinning of the prepared skinned meshes (ADR 0207)
            E->>G: OnShadowPass(gameTime) — no render pass active
            E->>R: RenderServer.RenderShadows(Root) — the tree's shadow casters
            E->>R: BeginRenderPass() — HDR scene target: clear color (linear) + depth
            E->>R: RenderServer.RenderMain(Root) — set 0 (camera + lights), sky, then the tree's visuals
            E->>G: OnRenderMainPass(gameTime) — anything drawn by hand
        else swapchain out of date / being rebuilt
            E->>E: ScreenGizmos.Clear()
        end
        E->>R: EndFrame() — UI layers offscreen, tonemap into the swapchain, then the overlay pass in OverlayOrder (canvas, screen gizmos, UI layers, dev overlay)#59; end pass, submit, present
    end
```

### Minimise

While the window is minimised (`WindowState.Minimized`, or `Engine.FramebufferSize` is 0×0) `OnRender`
renders nothing (the screen gizmos are discarded), then blocks in `SDL_WaitEventTimeout(NULL, -1)` until a window
event arrives (the event stays queued for Silk's pump), so the tree ticks once per window event, as before. It does not
use Silk's `IsEventDriven`: Silk.NET 2.23's `SdlView.DoEvents` then loops on `SDL_PollEvent` without sleeping, a full
core (0.98 s of CPU per second minimised, against 0.04–0.10 s now). The renderer likewise refuses to rebuild a 0×0
swapchain and keeps the request pending (no busy wait).
Covered by the render test `MinimiseAndRestoreIsCleanAndResumesRendering` (the host's `--minimize <frame>`: minimise,
stay minimised 1.5 s while a timer pushes SDL window events so updates keep running, restore): no frames are rendered
while minimised, the process uses at most half a core meanwhile, validation stays clean, and frames captured after the
restore have the right size. (Where the window
system cannot minimise, e.g. a bare Xvfb, the run only proves that nothing breaks.)

### Render on demand

`EngineOptions.RenderOnDemand` (off by default; `Tree.Frames.OnDemand` switches it at run time) is for tools such as
Mainframe Harness, not games: after a frame the loop blocks on window events unless something asked for another frame,
instead of ticking and rendering at the display rate. An idle window then costs almost nothing (the render test's idle
second: 0.01 s of CPU, no frames).

Asking for frames — `SceneTree.Frames` ([FrameRequests.cs](../../MainframeEngine/Src/Scene/FrameRequests.cs)), every
member thread-safe and allocation-free:

| Call | Frames |
|---|---|
| `Request()` | one, as soon as possible |
| `RequestFor(TimeSpan duration)` | continuously until `now + duration` (the latest deadline wins): a spinner, a scroll |
| `RequestIn(TimeSpan delay)` | one no later than `now + delay` (the earliest time wins): a clock label |

```csharp
// Any thread: a stream event, process output, a background job finishing.
Tree.Frames.Request();
// A spinner while it is visible: renew while it shows.
Tree.Frames.RequestFor(TimeSpan.FromSeconds(0.5));
```

What else produces a frame, with no call:

- Every SDL event: input, window resize/expose/focus/move, text input, display changes.
- A skipped frame (`IVulkanContext.FrameStarted` false: the swapchain was rebuilt).
- A scene loading (`SceneTree.IsLoading`), the gameplay recorder while recording, the profiler while recording.
- The game UI: after its update `UiServer.NextUpdateDelay` is RmlUi's `GetNextUpdateDelay` over the updated contexts
  (0 while a transition or animation runs, the caret blink's delay in a focused text field, +∞ when still), and the
  engine turns it into `RequestIn`. UI hot reload wakes the loop when a file changes.

**The loop.** Silk's loop is unchanged (`DoEvents`, `Update`, `Render`). At the end of `OnRender`, while on demand and
nothing is due, the engine marks itself waiting (`FrameRequests.BeginWait`: from then on a request wakes it), checks
again, and blocks in `SDL_WaitEventTimeout(NULL, ms)` until the next `RequestIn` time, or forever when nothing is
scheduled. A null event leaves the event queued, so Silk's next `DoEvents` pumps it and the iteration runs as a normal
frame. A request from another thread while the loop waits pushes one SDL user event (`SDL_PushEvent` is thread-safe;
Silk drops it); requests are coalesced to one push per wait, and a request made while the loop is awake (inside a
frame) pushes nothing. Each frame's update takes the requests made so far (`BeginFrame`), so a request made during a
frame gives the next one.

**Time.** Silk measures each update's delta from the previous update, so the frame after a wait would see the whole
wait. Time spent waiting with no deadline is subtracted from the next delta: idle is a pause, and `GameTime`, the
fixed-step accumulator, `Timer`s, tweens and the UI clock stop, with no catch-up on wake. Time waited toward a scheduled
frame (`RequestIn`, the UI's next update) counts, as a long frame does: RmlUi's caret blink and transitions run on
`UiServer`'s clock, which advances by the tree's delta. The tree's 0.25 s clamp (`SceneTree.MaxFrameDelta`) and its
5-step cap still apply. With `FixedDeltaTime` (`--fixed-fps`) every frame keeps the fixed delta.

**What does not run while idle.** Nodes' `OnProcess`/`OnPhysicsProcess`, timers, tweens, audio-driven signals and
networking tick only on frames. Code that needs time to pass asks for frames.

Covered by `FrameRequestsTests` (the scheduling decision with a test clock: one frame per request, deadlines, the
earliest `RequestIn`, coalesced wakes, no lost request between the check and the wait, the delta rule),
`UiServerTests.NextUpdateDelayFollowsRmlUi`, and the render test `RenderOnDemandIdlesAndWakes` (the host's
`--render-on-demand <frame>`: switched on, 1 s with nothing requested renders nothing, five requests from a worker
thread each render within 100 ms — measured 0.1–3 ms — validation clean).

**Changes from the proposal.** The UI's frames come from the engine reading `UiServer.NextUpdateDelay` after the tree's
tick (the server has no tree), and hot reload asks through `UiServer.RequestFrame`, which the engine sets. RmlUi starts
transitions on class and pseudo-class changes, not on inline `SetProperty`. The engine requests frames for the profiler
only while it records (`Profiler.IsRecording`). No `project.mfproj` setting or `GameHost` flag: a game asks first.

### `MaxFPS` and VSync

- `Engine.MaxFPS` sets both `Window.FramesPerSecond` and `Window.UpdatesPerSecond` (≤ 0 → unlimited).
  It has no effect while VSync is on.
- `Renderer.VSync` changes the present mode by forcing a swapchain rebuild. See
  [Vulkan renderer](../rendering/vulkan-renderer.md#swapchain-recreation).

### `GameTime` and `FPSCounter`

`FPSCounter.Update()` counts frames and, every ≥ 500 ms, computes `Fps = frames / seconds` and
`Ms = 1000 / Fps` (integer). It is ticked from the **Update** event, so it measures update rate,
not presented frames.

`Engine.LastFrameCpuMilliseconds` is the CPU cost of the last rendered frame: its updates (`OnUpdate`, the
tree tick) plus `RenderFrame` (draw-list build, command recording, submit), minus the time the renderer was blocked
on the GPU or the swapchain (`IVulkanContext.LastFrameWaitMilliseconds`: the frame slot's fence, acquire, present and
a capture's read-back). It does not depend on GPU speed, so the render tests' frame-rate gate uses it on CPU Vulkan
devices ([Testing](../tools/testing.md#render-tests)).

## Shutdown

`Closing` → `OnClose()` (base): dispose the input router → `Tree.Shutdown()` (frees every node, so
visuals release their GPU objects and audio players stop) → `Servers.Dispose()` (reverse registration order — registered Render, Steam, Audio, Physics 3D/2D, UI: the UI server
releases RmlUi and its GPU objects first, the physics servers their worlds, the audio server stops the device and
streaming thread; the render server releases anything still alive and its `ShadowSystem` last) → `ResourceLoader.ClearCache()` →
dispose input → dispose renderer.
`Run()` returns the exit code (`Ok` unless `Quit(code)` set another). `Dispose()` disposes the window.

## Invariants

- `Renderer` is `null!` until `base.OnLoad()` runs.
- `Servers.Render` is null until `base.OnLoad()` runs; nodes reach servers through `Tree.Servers`
  (there is no static `Node.Initialize` any more). See [Scene graph & nodes](scene-graph-and-nodes.md).
- Anything drawn by hand must be recorded inside `OnShadowPass` or `OnRenderMainPass`; the command
  buffer is only valid while `IVulkanContext.FrameStarted` is true.

## Known issues

- **`EngineOptions.RenderingBackend` is ignored**; `VulkanRenderer` is always created.
- **FPS counts updates, not presents.**
- README/AGENTS.md show `Game(in EngineOptions options)`; a parameterless primary constructor that passes options
  to `Engine` directly works too.
- The tree runs one fixed-step loop per update event, so physics process follows `UpdatesPerSecond`
  frames (accumulated), not a separate thread.

## Related docs

[Architecture overview](architecture-overview.md) · [Vulkan renderer](../rendering/vulkan-renderer.md) ·
[Demo](../tools/demo.md) · [Build & platforms](../export/build-and-platforms.md) · [Scene graph & nodes](scene-graph-and-nodes.md)
