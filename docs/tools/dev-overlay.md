# Developer overlay & screen gizmos

## Purpose

The in-engine debug tools. The **dev overlay** (F12) is an RmlUi layer of collapsible panels that shows frame, profiler, renderer,
shadow, GPU, audio, physics and network numbers and lets a game add its own panels. **Screen gizmos** are Vulkan-drawn
screen-space shapes (light icons, the corner axes) that the overlay toggles. RmlUi is the engine's only UI stack: the
former ImGui overlay is gone ([ADR 0115](../../memory/decisions/0115-remove-imgui.md)).

## The overlay

Files: [Debugging/DevOverlay/](../../MainframeEngine/Src/Debugging/DevOverlay/) ·
[Assets/UI/dev/overlay.rcss](../../MainframeEngine/Assets/UI/dev/overlay.rcss).

| Aspect | Detail |
|---|---|
| Toggle | F12 (`Engine.DevOverlayKey`). `EngineOptions.DevOverlayVisible` sets the start state (default hidden); `Engine.DevOverlayVisible` reads and sets it at runtime. The editor keeps it off. |
| Access | `Engine.DevOverlay`, or `Tree.Servers.Get<DevOverlay>()` (null when `EngineOptions.EnableUi` is off). Works for `GameHost` games and `Engine` subclasses alike: no hook to override. |
| Layer | One screen named `DevOverlay` at `DevOverlay.LayerOrder` (`int.MaxValue`, above every game layer) with one document composed from the panels (`DevOverlayDocument`, a `UiOverlay`). It is created the first time the overlay is shown; hidden, it does no work. It is a `UiScaleMode.Project` layer: it scales with the game's UI ([Game UI → Scaling](../ui/game-ui.md#scaling), ADR 0181) — 1:1 at 1920×1080 in a game scaling from 1080p, 2× at 4K. |
| Layout | A 504 dp column at the top right (17 dp text), at most 50 % of the viewport wide, scrolling when taller than the window. Each panel is a collapsible section: its title toggles the body. Only the column takes the mouse; the rest of the overlay passes input through to the game. |
| Server | `DevOverlay` is an `IServer` and `IFrameServer`, registered by `Engine.OnLoad` next to `UiServer`. |

### Built-in panels

| Id | Title | Contents |
|---|---|---|
| `frame` | Frame | FPS, frame ms (average / min / max over the refresh window), frame counter, VSync and fullscreen toggles (borderless, not saved), UI draw calls |
| `profiler` | Profiler | The [frame profiler](profiler.md#dev-overlay-section) (G10), **collapsed** by default: Pause, Save trace, a spike threshold slider (0–100 ms) and Freeze on spike, a 60-frame graph, the selected frame's CPU / GPU / wait ms, the top 5 CPU scopes and GPU zones, a counters line |
| `renderer` | Renderer | Exposure slider and reset, colour pipeline description, mesh counters (draw calls, surfaces, instances, culled, pipeline and material binds, shadow and ID draws), resident meshes / materials / textures, pipeline cache |
| `shadows` | Shadows | Cascade colours, stable cascades, filter and radius, pass and draw counters, map sizes and memory, CPU / GPU ms, and the shadow-map images (see below) |
| `gpu` | GPU memory | Allocator totals and per-memory-type usage, staging ring, pending uploads, deletion queue, pipeline cache and shader modules |
| `textures` | Textures | [Texture streaming](../rendering/texture-streaming.md#textures-panel), **collapsed** by default (with streaming off the renderer works out mip requests only while it is shown and expanded): texture count, resident MiB against what streaming would keep, the ten largest textures (full, resident and requested size), each terrain layer's requested size; with streaming on, the budget, bias, bytes in flight and reads, and real resident sizes |
| `audio` | Audio | Device name, voices / steals / underruns, emitters without a voice, how many a second got one, rays for walls, and one row per bus: dB fader, mute, solo, peak meter (writes go through `AudioServer` commands) |
| `music` | Music | Added at the first refresh that finds adaptive music playing ([Adaptive music](../audio/adaptive-music.md#editor-link-and-dev-overlay)). Per playing instance: the music, section and bar.beat, the scheduled transition and its countdown, a gain bar per layer, a slider, stepper or label buttons per parameter, Fire per stinger and Next (the matching transition, else the first from the section). Writes go through the instance, like game code |
| `physics` | Physics | Toggles for collision shapes, navigation (G3a: `NavigationServer2D.DebugDrawEnabled`), light gizmos and the axis gizmo; 3D and 2D body counts (awake), joints (active) and joints broken per second |
| `network` | Network | Mode, tick, networked entities, clients, bytes per second in and out; "Offline" while no `MultiplayerApi` session is active |
| `entities` | Entities | The world of the [ECS](../engine/ecs.md), **collapsed** by default: [below](#entities) |
| `edit-mode` | Edit mode | A button that opens and closes [edit mode](edit-mode.md). Only in Debug builds of a game, which have it |
| `studio` | Studio | A button that opens [Studio](../audio/daw.md), the music editor. Only in Debug builds of a game that has it |

A panel whose server is not registered (no `RenderServer`, no `AudioServer`, ...) shows "—" instead of its rows.

### Entities

The sets of components that entities have, with how many have each, the most common first. Click one for its entities (20 to a page, with the names of those that the scene file names), and an entity for its components with the values of all
their fields, private ones too. The values follow the game four times a second, and a field that names another entity is a link to it. It only shows; nothing can be changed there.

While the section is collapsed or the overlay hidden, nothing is read and nothing allocated. Open, it makes text, which allocates. A game exported with NativeAOT may lack the names of some fields; those are left out.

`WorldInspector` is what reads the world, also for a tool of your own: `Archetypes(world)`, `Entities(world, archetype, skip, span)`, `Describe(world, entity)`, `NameOf(world, entity)`. Editors get the same over the
[editor link](../engine/project-and-gamehost.md#editor-link).

### Opening the tools from a game

`DevOverlay.ToggleEditMode()` and `DevOverlay.OpenStudio(song)` open [edit mode](edit-mode.md) and [Studio](../audio/daw.md) at the next update, for a button of the game's own. `HasEditMode` and `HasStudio` say whether the build has
them, so that a Release build shows no button. The [Demo](demo.md#navigation) does this in its nav bar.

### Adding a panel

`DevOverlay.AddPanel(id, title, rml, bind)` appends a section and returns its `DevOverlayPanel`. `rml` is an RML
fragment (the section body); `bind` runs once the overlay document can create data models, with `panel.Model` set (the
model is named `dev_{id}`). Duplicate ids throw. `RemovePanel(id)` removes one. Add panels in the game's [setup](../engine/project-and-gamehost.md#a-game-of-systems):

```csharp
public static void AddTo(GameSetup game)
{
    if (game.Tree.Servers.Get<DevOverlay>() is not { } overlay)
        return; // --headless
    var world = game.World;
    var enemies = world.Query<Enemy>();
    var panel = overlay.AddPanel("enemies", "Enemies", """
        <div class="dev-row"><span>Alive</span><span class="v">{{alive}}</span></div>
        """, p => p.Model!.Bind("alive", enemies, static q => q.EntityCount));
    overlay.Refreshed += () => panel.Dirty("alive"); // 4 Hz, only while visible
}
```

Use the overlay's classes (`dev-row`, `dev-heading`, `dev-button`, `dev-slider`, `v` for values; see `overlay.rcss`) and
the shared widget library for controls. `DevOverlayPanel.Expanded` is the open state and `ExpandedChanged` fires when
it changes; `DevOverlay.VisibleChanged` fires when the overlay is shown or hidden. A panel that holds something only
while someone looks (the Profiler section holds `Profiler.Acquire()` while it is expanded and the overlay visible, and
releases it otherwise) listens to both. `Dirty(name)` marks a bound value changed and does nothing until the panel is
bound.

### Refresh model

| Event | When | Use |
|---|---|---|
| `DevOverlay.Refreshed` | Every `refreshInterval` seconds (default 0.25, 4 Hz) while visible, and on the first frame after showing | Copy numbers into bound fields, then `Dirty` them |
| `DevOverlay.Frame` | Every frame while visible, with the delta time | Accumulate per-frame samples (the Frame panel's min / max) |

Neither fires while the overlay is hidden. Per-frame code must not allocate (the allocation gate runs with the overlay
visible):

- Bind numbers as `int` / `float` and format them in RML (`{{ms | format(2)}}`) instead of building strings.
- Cache text and rebuild it only when its source changes; keep list rows in reused objects (`BindList`).
- Look servers up through the registry in `static` lambdas; no closures per refresh.
- Built-in panels keep one snapshot object each (`DevOverlayStats.cs`) that `Refresh()` fills; `Dirty` only what changed
  (the views touch the DOM only where the text differs).

### Shadow-map images

The Shadows panel shows each cascade layer and the atlas as `<img src="engine://dev-shadow-cascade-N"/>` and
`engine://dev-shadow-atlas`. They are registered through the engine-internal `UiServer.RegisterTexture(name, Func<UiTextureView> source,
flags)` (not public API), which asks the source every frame the image is drawn, so the view survives shadow-map re-creation:

- `UiTextureView(View, Sampler, Layout, Width, Height, Generation)`; a zero `View` means "nothing to show" and nothing is
  drawn. `Generation` identifies the image's incarnation: change it whenever the image is recreated, so the UI writes a
  new descriptor set instead of binding a destroyed view.
- The depth maps are sampled in `DepthStencilReadOnlyOptimal` with `UiTextureConversion.DepthToGray`: `.r` becomes grey
  with alpha 1. The image must be in the layout the source reports when the UI renders.
- An `engine://` source image with no view at document load reports 0×0, so size such `<img>` elements explicitly in
  RCSS (the overlay does: `img.dev-map` 78 dp square, `img.dev-atlas` 256 dp).

Other engine textures (a `GpuTexture`, a `RenderTarget` colour attachment, e.g. an offscreen view) are published with the
public `RegisterTexture` overloads; see [Game UI](../ui/game-ui.md).

## Screen gizmos

Files: [Rendering/Gizmos/](../../MainframeEngine/Src/Rendering/Gizmos/) · shaders `Assets/Shaders/Gizmos/ScreenGizmo.vk.{vert,frag}`.

`RenderServer.ScreenGizmos` is a `ScreenGizmoBatch`: immediate-mode shapes tessellated into triangles on the CPU and drawn
by `ScreenGizmosRenderer` in the overlay pass, then cleared. It grows on demand and then never allocates.

| Aspect | Detail |
|---|---|
| Coordinates | Framebuffer **pixels**, origin top left, +Y down (not points: multiply layout sizes by `RenderServer.GizmoScale`, which `Engine` sets each frame from the UI content scale) |
| Colour | `Vector4`, straight-alpha **sRGB**; blended in sRGB space like the UI. The fragment shader linearises only when the overlay target encodes sRGB on store (`IVulkanContext.OverlayEncodesSrgb`) |
| Shapes | `Line`, `Polyline`, `Circle`, `FilledCircle`, `FilledRect`, `Triangle`, `Arrow`, and `Glyph` (stroke X / Y / Z letters, no font). Lines get a 1 px feathered edge for anti-aliasing |
| Lifetime | Fill it any time before the frame's overlay pass. One draw per frame into a per-frame-slot dynamic vertex buffer. `Engine` clears it on frames that are not drawn (minimised, swapchain rebuild) so shapes never pile up |
| Order | `OverlayOrder`: `Canvas` 0 (2D canvas), `Gizmos` 100, `Ui` 200. Gizmos sit above the canvas and below every UI layer, the dev overlay included |

Helpers (all take the batch, the camera, the viewport size in pixels and a scale):

| Helper | Draws | Toggle |
|---|---|---|
| `LightGizmos.Draw(batch, camera, viewport, lights, scale)` | Point lights as a dot with three range rings, spot lights with apex, cone rim and inner / outer circles, directional lights as a sun with a direction arrow | `RenderServer.ShowLightGizmos` |
| `AxisGizmo.Draw(batch, camera, viewport, scale)` | The top-right XYZ axes (X red, Y green, Z blue), depth-sorted back to front with stroke labels | `RenderServer.ShowAxisGizmo` |
| `GizmoProjection.TryProject(world, viewProjection, viewport, out pixel)` | World to framebuffer pixel; false at or behind the camera plane | none |

`RenderServer.RenderMain` queues the light and axis gizmos for the tree's root viewport when their flags are set; the
Physics panel's checkboxes drive the flags. Game code can draw its own shapes through `ScreenGizmos` the same way, using
`GizmoProjection` to place them.

## Logging

`Log` and its sinks (console, rotating file, memory ring) are described in
[Project & GameHost](../engine/project-and-gamehost.md#log-routing).

## Related docs

[Game UI](../ui/game-ui.md) · [Engine lifecycle](../engine/engine-lifecycle.md) · [Color pipeline](../rendering/color-pipeline.md) ·
[Shadow system](../rendering/shadow-system.md) · [Lighting](../rendering/lighting.md) · [Profiler](profiler.md) · [Testing](testing.md)
