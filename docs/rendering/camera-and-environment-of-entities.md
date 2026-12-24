# Camera and environment of entities

A game of [systems](../engine/ecs.md#systems) needs no `Camera3D` and no `WorldEnvironment`: the camera is a component and the environment a resource of the tree's
[ECS world](../engine/ecs.md#in-a-scene-tree) ([ADR 0351](../../memory/decisions/0351-a-game-of-systems.md)).

## Camera

```csharp
var camera = world.Spawn(new LocalTransform(new(0f, 2f, 6f)), new CameraView { Fov = 60f });
```

It looks along its `-Z`. With a [`Parent`](../engine/transforms.md) it needs a `GlobalTransform` too, and then follows it. Of several cameras the enabled one with the highest `Priority` is used,
and among equals the one in use stays, so a cut is one write:

```csharp
world.Get<CameraView>(cutscene).Priority = 10;
```

| Field | Default |
|---|---|
| `Fov` | 45°, vertical |
| `Near`, `Far` | 0.1 m, 1000 m |
| `Priority`, `Enabled` | 0, `true` |
| `ShadowQualityLimit` | `High`, as [`Camera3D.ShadowQualityLimit`](shadow-system.md) |
| `Attributes` | none; a handle to a `CameraAttributesPractical` ([depth of field, film effects](post-processing.md)) |

The tree picks it once a frame, after its last schedule, and shows it to the root viewport. A `Camera3D` there, or `CameraOverride`, comes first. Everything that follows the
view does so with either: level of detail, terrain, the ocean, 3D sound, UI markers and panels. `CameraView.From(node)` takes the settings of a node.

A system finds the ray under the mouse, and where the camera is, in the resource [`SceneView`](../engine/ecs.md#input). Code that has the camera's components asks them:

```csharp
var (origin, direction) = view.RayThrough(place, pixel, viewSize);
```

## Environment

```csharp
world.SetResource(new SceneEnvironment
{
    Sky = new Sky { Mode = SkyEnvironmentType.Physical },
    AmbientSource = AmbientSource.Sky,
    FogEnabled = true,
});

[System]
static void Storm(ResMut<SceneEnvironment> environment, Res<ScheduleTime> time) =>
    environment.Value.WindStrength += 0.1f * time.Value.Delta;
```

It has every property of the `WorldEnvironment` node: [sky](sky.md), ambient and reflected light, wind, [fog](lighting.md) and [post-processing](post-processing.md). The node has a
`SceneEnvironment` of its own, `Settings`, and one in the root's world comes before the resource. Its clouds drift while the game runs and stand still while it is paused.

## Views into a texture

An `OffscreenView` is a picture that the engine draws beside the window's. It is drawn for as long as an entity of the game has a `RendersTo` with it
([ADR 0399](../../memory/decisions/0399-views-of-entities.md)). There are two kinds.

**Another look at the game's world**, through the camera on the same entity: a security camera, a mirror, a map.

```csharp
var view = new OffscreenView(320, 180);
world.Spawn(new LocalTransform(above, down), new CameraView { Fov = 70f }, new RendersTo(ResourceHandle.Of(view)));
screenMaterial.AlbedoTexture = view.Texture;
```

That camera is none for the window. With a `CameraView2D` instead of a `CameraView` the view shows the 2D canvas: layer 0 alone, as the others are the UI of the window. A sprite that shows
the view is not in its picture. If the camera is not `Enabled`, the last picture stays.

**A world of its own**, which nothing else shows: an item in the inventory, a portrait. Asking for `World` makes it.

```csharp
var icon = new OffscreenView(128, 128) { TransparentBackground = true, UpdateMode = SubViewportUpdateMode.Once };
swordScene.Spawn(icon.World);
icon.World.Spawn(new LocalTransform(new(0f, 0f, 2f)), new CameraView());
icon.World.Spawn(sunPlace, new DirectionalLightSource());
world.Spawn(new RendersTo(ResourceHandle.Of(icon)));
```

Its environment is its resource `SceneEnvironment`; an environment belongs to one world. It is 2D when it has a `CameraView2D` and no `CameraView`. Clips, Spine, particles and transforms go on
by themselves while the view is shown and drawn, and stand still while the game is paused.

| `OffscreenView` | |
|---|---|
| `Width`, `Height` | 512; a change shows from the next frame |
| `ClearColor`, `TransparentBackground` | what is behind everything |
| `UpdateMode` | `Always`; `Once` draws one frame and becomes `Disabled`, which keeps the picture |
| `PostProcessing`, `AntiAliasing` | off; the effects of the world's environment, not in 2D and not on a transparent background |
| `Texture` | for sprites, materials and particles |
| `Capture(callback)` | the pixels, once; not in 2D |
| `PickAsync(x, y)`, `PickRegionAsync(x, y, w, h)` | what is seen at a pixel, and in a rectangle: the entities, a couple of frames later; not in 2D |

In the UI it is an image after `Tree.Servers.Get<UiServer>()!.RegisterTexture("map", view)`: `<img src="engine://map"/>`. When the entity goes, so does the picture. To keep one without the
view, `Capture` it and make a `Texture2D.FromPixels`.

## Known limits

- Offscreen views have no shadows: the shadow maps are fitted to the window's camera. At most 7 are drawn in a frame, as with [`SubViewport`s](materials-and-meshes.md#offscreen-views-subviewport).
- The systems of the game do not run in a view's own world, nor do physics and navigation, and terrain, water and trees of entities are not shown there.
- In another look at the game's world, the levels of terrain and ocean are those for the window's camera.
- A view can be drawn for one entity at a time; a second one waits until the first is gone.
- Only the window and the entity of a `RendersTo` see through a `CameraView`; `SubViewport` nodes need camera nodes. For 2D there is [`CameraView2D`](../2d/sprites-of-entities.md#camera), which shows the 3D world too while no `CameraView` is `Enabled`.
- A `DayNightCycle` drives the sky of a `WorldEnvironment` node only. For the resource there is [`DayCycle`](lights-of-entities.md#day-and-night).
