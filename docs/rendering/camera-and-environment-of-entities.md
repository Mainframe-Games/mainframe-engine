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

## Known limits

- Only the tree's root viewport is seen through a `CameraView`; sub-viewports need camera nodes. For 2D there is [`CameraView2D`](../2d/sprites-of-entities.md#camera), which shows the 3D world too while no `CameraView` is `Enabled`.
- A `DayNightCycle` drives the sky of a `WorldEnvironment` node only. For the resource there is [`DayCycle`](lights-of-entities.md#day-and-night).
