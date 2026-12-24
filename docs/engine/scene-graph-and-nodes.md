# Scene Tree

<a id="the-tree"></a>
<a id="lifecycle"></a>
<a id="signals"></a>

## Purpose

`SceneTree` runs the frame of a game. It has the [`World`](ecs.md) with every entity, the current scene, the engine's
**servers** (rendering, physics, audio, navigation, networking, UI), the input, timers and tweens. The engine owns one
(`Engine.Tree`) and ticks it once a frame; tests and tools make their own.

It has no nodes. In 1.x everything in a game was a node in this tree, with callbacks, groups and signals; since 2.0 a
thing is an entity, what it does is a [system](ecs.md#systems), a group is a component and a signal is an
[event](ecs.md#events). [Upgrade patterns](../upgrade/2.0/patterns.md) lists what became of each. The name `SceneTree`
and the way it counts time are Godot's.

## Key types

| Type | File | Notes |
|---|---|---|
| `SceneTree`, `SceneTreeTimer` | [Scene/SceneTree.cs](../../MainframeEngine/Src/Scene/SceneTree.cs) (+ `.Ecs`, `.EntityScenes`, `.Loading`, …) | the frame, the world and its schedules, scene changes, deferred calls, timers, input |
| `SceneViewport`, `World3D` | [Scene/](../../MainframeEngine/Src/Scene/) | what the window shows: its size and stretch, its camera, the 3D scene |
| `OffscreenView` | [Rendering/Camera/OffscreenView.cs](../../MainframeEngine/Src/Rendering/Camera/OffscreenView.cs) | a view into a texture ([Cameras](../rendering/camera-and-environment-of-entities.md)) |
| `Transform3D`, `Basis`, `Transform2D`, `EulerAngles` | [Scene/](../../MainframeEngine/Src/Scene/) | the math of places; those of entities are [`LocalTransform` and `GlobalTransform`](transforms.md) |
| `NodePath` | [Scene/NodePath.cs](../../MainframeEngine/Src/Scene/NodePath.cs) | the path in a track of an animation clip |
| `Tween` | [Scene/Tween.cs](../../MainframeEngine/Src/Scene/Tween.cs) | values over time |
| `InputEvent*`, `InputRouter` | [Scene/Input/](../../MainframeEngine/Src/Scene/Input/) | SDL/Silk input → tree |
| `IServer`, `ServerRegistry`, `RenderServer` | [Servers/](../../MainframeEngine/Src/Servers/) | |

## The frame (`SceneTree.Tick`)

| Step | What runs |
|---|---|
| 1. Physics | `accumulator += min(dt, MaxFrameDelta = 0.25 s)`; up to `MaxPhysicsStepsPerFrame = 5` steps of `1 / PhysicsTicksPerSecond` (60 Hz) of real time, each given `PhysicsDeltaTime` = `TimeScale / PhysicsTicksPerSecond` of game time (Godot's `Engine.time_scale`: the step count follows real time): the `PhysicsFrame` event, deferred calls, physics timers and tweens, then unless the tree is paused the `FixedUpdate` schedule and `IFixedStepServer.FixedStep`. A backlog beyond the cap is dropped. |
| 2. Process | Deferred calls, the `ProcessFrame` event, a scene change that waits, timers and tweens, the engine's overlays, then unless paused the `Update` schedule, with the frame's delta × `TimeScale`. Timers and tweens count game time; audio does not scale. `TimeScale` 0 freezes game time (the physics servers don't step). |
| 3. Deferred | `CallDeferred` callbacks in order, including ones queued while flushing. |
| 4. Show | `PostUpdate`, the [transforms](transforms.md), `Extract`; then what the renderer reads: the canvas, lights, particles, views, UI pages. |
| 5. Frame servers | `IFrameServer.Process` (physics interpolation, Steam callbacks, the `AudioServer`, the UI). |

The frame's delta is without the physics time that was dropped (the `MaxFrameDelta` clamp and the backlog beyond
`MaxPhysicsStepsPerFrame`), as in Godot, so a stall reads as the steps physics ran (ADR 0114). **A steady-state tick
allocates nothing** (unit-tested over 10 000 entities; see [Testing](../tools/testing.md)).

**Pause.** `SceneTree.Paused` stops `FixedUpdate`, `Update` and the fixed-step servers. `PostUpdate` and `Extract` still
run, so a paused game is drawn and its pause menu works. A sound, music or a timer that goes on says so itself
(`PlaysWhilePaused`, `processAlways`).

**Exceptions are fail-fast** ([Crash reporting](../tools/crash-reporting.md#capture-points), ADR 0222): an exception that leaves a
system propagates out of `Tick` unchanged, and `GameHost` reports it and exits. Before the stack unwinds, an exception
filter that never catches notes the system and its schedule for the report (`CrashContext.NoteSystem`).

## Scenes

A scene is an [`EntityScene`](../assets/entity-scenes.md): a file of entities, or one built in code.
`SceneTree.ChangeScene(EntityScene)` and `ChangeSceneToFile(pathOrUid)` replace the current one, `UnloadCurrentScene()`
takes it away, and a system asks for another with the resource `NextScene`. Outside a tick and outside input dispatch
(start-up, tools) the swap is immediate. During a tick or a `PushInput` (UI clicks run there, outside the tick) it waits
for the next time that timers would run, before them. So a click handler never despawns or builds a scene inside RmlUi's
dispatch. The last change of a frame wins. `Shutdown()` ends everything.

What belongs to the whole game is not in a scene: a game sets it up in [`GameSetup`](project-and-gamehost.md#a-game-of-systems).

<a id="edit-mode-the-editor"></a>

### A tool's view of a scene

A tool renders a viewport with its own camera through `SceneViewport.CameraOverride` (any `ICamera`; it never touches the
cameras of the scene) and draws always-visible handles into `SceneViewport.OverlayLines` (debug lines without depth test)
or `SceneViewport.OverlayGizmos` (pixel-wide anti-aliased lines, shaded solids and icons:
[Gizmos](../rendering/gizmos.md)).

## Transforms

The places of entities, who hangs from whom and what follows a parent are in [Transforms](transforms.md). `Transform3D`
is a `Basis` of column vectors and an origin; `Transform2D` the same in 2D, with Godot's `Skew`. Euler degrees are
applied about X, then Y, then Z (`EulerAngles`; the order the engine always used, so old scenes keep their look).

## Deferred calls, timers

- `CallDeferred(Action)` and the allocation-free `CallDeferred(Action<object?>, state)` run at the next flush: before the
  timers of a physics step, before step 2, or in step 3. Systems use [commands](ecs.md#commands) for changes to the world.
- `SceneTree.CreateTimer(seconds)` returns a one-shot `SceneTreeTimer` (`Timeout` event);
  an entity counts with a [`Countdown`](ecs.md#countdowns).
- `LocaleChanged` is raised after `Tr.SetLocale`: at the end of the frame when it happened during `Tick`, at the next
  `Tick` when it came from another thread ([Localization](../localization/localization.md#scene-strings)).

### Tweens

`SceneTree.CreateTween()` returns a `Tween`, a port of Godot 4.7's: `TweenProperty(target, "modulate:a", value, seconds)`
on any object (Godot property paths; snake_case → the C# property, `:x/:y/:z/:w`, `:r/:g/:b/:a` components),
`TweenInterval`, `TweenCallback`, `TweenMethod`; `SetParallel`/`Parallel`/`Chain`, `SetLoops`, `SetSpeedScale`,
`SetTrans`/`SetEase` (Godot's easing equations, default Linear / InOut), `From`, `AsRelative`, `SetDelay`, `Finished`.
The tree steps tweens after timers (process or physics, `SetProcessMode`), leftover time carried into the next step as
Godot does. A component is moved by a `TweenMethod` that writes it, or by a system.

## Input

`InputRouter` (owned by `Engine`) turns Silk.NET/SDL keyboard, mouse and gamepad callbacks into
`InputEventKey`, `InputEventText`, `InputEventMouseButton`, `InputEventMouseMotion`,
`InputEventMouseWheel`, `InputEventGamepadButton` and `InputEventGamepadAxis` and calls
`SceneTree.PushInput`. The state that is polled (`Tree.Input`, `Input`) sees every event. Then it goes to the engine's
overlays, a rebinding that listens, and every `IInputServer` (the [game UI](../ui/game-ui.md#input-routing)), until one
takes it. What nobody took reaches systems as [`ActionInput` events](../input/cameras-and-input.md) for the actions it
pressed or released, unless the tree is paused. One event instance per type is reused (allocation-free): `Clone()` an
event to keep it. A tool that must see input before the systems registers an `IInputServer`.

<a id="servers-and-render-nodes"></a>

## Servers

A server holds the expensive objects behind a family of components. `Engine` registers them in `OnLoad` (after the
renderer) into `SceneTree.Servers` (`ServerRegistry`), which is a world resource too (`Res<ServerRegistry>`):

| Server | Interface | Status |
|---|---|---|
| `RenderServer` | `IServer` | M2: facade over the renderer and one shared `ShadowSystem` |
| `SteamServer` | `IFrameServer` | M2: registered when `EngineOptions.SteamAppId` ≠ 0; pumps `Steam.RunCallbacks` |
| `MultiplayerApi` | `IFrameServer` | M5: always registered (`Engine.Multiplayer`), idle until started; receives at `SceneTree.ProcessFrame`, sends in `Process` ([Networking](../networking/networking.md#frame-and-tick)) |
| `AudioServer` | `IFrameServer` | M7: registered when `EngineOptions.Audio.Enabled` (default); voices, buses, listener; see [Audio](../audio/audio.md) |
| `PhysicsServer3D`, `PhysicsServer2D` | `IFixedStepServer`, `IFrameServer` | M6: one Jolt / Box2D space per world; stepped after `FixedUpdate`, frozen while paused; debug draw per frame ([Physics](../physics/physics.md)) |
| `NavigationServer2D` | `IFixedStepServer`, `IFrameServer` | G3a: one map for the 2D world; maps sync after each fixed step (registered after the 2D physics server) or in `Process` without one; debug draw per frame ([Navigation](../navigation/navigation.md)) |
| UI (M8) | `IFrameServer` | ticked after transform sync |

`ServerRegistry` holds one server per type (`Register`, `Get<T>`, `GetRequired<T>`, `Render`) and disposes
them in reverse order after the tree has shut down.

**`RenderServer`** draws a viewport's `World3D` with its active camera
(a [`CameraView`](../rendering/camera-and-environment-of-entities.md#camera), else a 2D camera; aspect from the swapchain extent):

- `PrepareFrame(root)` (M3, before `BeginFrame`) — culls and sorts the world's meshes (and those of every
  offscreen view), creates/updates their GPU meshes, materials and textures, completes finished picks.
- `RenderShadows(viewport)` — every shadow-casting mesh into every light's map
  (`ShadowSystem.RenderShadows<TState>` with static lambdas): batched mesh casters as instanced draws, then Spine
  and what a game draws itself.
- `RenderOffscreen(root)` (M3) — offscreen views and object-ID picking passes, before the main pass.
- `RenderPrepass(root)` (ADR 0163) — the main view's depth prepass and motion vectors, and the post effects that run
  on them (SSAO), when an enabled effect needs them or `ForceDepthPrepass` is set
  ([Post-processing](../rendering/post-processing.md)); `DebugView` shows the motion vectors.
- `RenderMain(viewport)` — writes the frame's shared set 0 (`IVulkanContext.Frame.Begin(camera, World3D.Lights)`:
  camera + lights, once per frame), then the sky of the `SceneEnvironment`,
  the opaque mesh batches and the transparent mesh batches back to front, all into the HDR scene target ([Color pipeline](../rendering/color-pipeline.md)).
- `PickAsync(x, y)` / `RequestPick` + `TryGetPickResult` — GPU picking ([Materials & meshes](../rendering/materials-and-meshes.md#picking-object-ids));
  `MeshStats`, `PipelineStates`, `ResidentResources` — diagnostics.
- `ShadowsEnabled = false` runs without a `ShadowSystem` (lit pipelines bind the fallback set).
- It tracks every GPU resource owner it created, so what a game never freed is still released at
  shutdown.

The math cameras are `PerspectiveCamera` / `OrthographicCamera` (`ICamera`), usable without a tree.

## Known issues

- Offscreen views are drawn without shadows.
- Euler angles use X→Y→Z order (engine legacy), not Godot's Y→X→Z.

## Related docs

[ECS](ecs.md) · [Transforms](transforms.md) · [Entity scenes](../assets/entity-scenes.md) · [Scene serialization](../assets/scene-serialization.md) · [Engine lifecycle](engine-lifecycle.md) ·
[Spine](../2d/spine.md) · [Lighting](../rendering/lighting.md) · [Cameras & input](../input/cameras-and-input.md) ·
[Shadow system](../rendering/shadow-system.md) · [Materials & meshes](../rendering/materials-and-meshes.md) ·
[Editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md)
