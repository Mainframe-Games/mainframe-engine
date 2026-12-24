# Lights, decals and probes of entities

An entity of the tree's [ECS world](../engine/ecs.md#in-a-scene-tree) can be a light, a decal or a probe
([ADR 0340](../../memory/decisions/0340-lights-decals-and-probes-of-entities.md)). It needs the component and, except for light probes, a `LocalTransform`. The
tree collects them once a frame, after its last schedule, and the renderer draws them with those of the nodes, in the world of the tree's root.

| Component | Node | In the component |
|---|---|---|
| `DirectionalLightSource` | `DirectionalLight3D` | Every setting of the node |
| `OmniLightSource` | `OmniLight3D` | Every setting of the node |
| `SpotLightSource` | `SpotLight3D` | Every setting of the node |
| `DecalProjector` | `Decal` | Size and colour; textures and fades are in a `DecalSettings` |
| `ReflectionProbe` | `ReflectionProbe3D` | Every setting; `FollowsSun` is its update mode |
| `LightProbes` | `LightProbeVolume` | What it draws with: the baked data, energy, occlusion |
| `DayCycle` | `DayNightCycle` | Every setting, and the entities of the sun and the moon. It needs no place |

## Lights

```csharp
var lamp = world.Spawn(new LocalTransform(place), new OmniLightSource { Color = new(1f, 0.8f, 0.5f), Energy = 2f, Range = 6f });
world.Get<OmniLightSource>(lamp).Energy = 0f;                    // off

world.Spawn(place, new SpotLightSource { Shadow = new() { Casts = true } });
```

They shine along `-Z`, have the nodes' defaults, and take part in everything the [nodes' lights](lighting.md) do: the clusters, the choice of
the nearest shadowed ones, the shadow maps, and for the first sun the physical sky. `OmniLightSource.From(node)` and its twins take the settings of a node.

## Decals

```csharp
var hole = ResourceHandle.Of(new DecalSettings { TextureAlbedo = texture, DistanceFadeEnabled = true });
world.Spawn(new LocalTransform(hit, rotation), new DecalProjector(hole) { Size = new(0.2f), Modulate = new(1f, 1f, 1f, 0.8f) });
```

Thousands may share one `DecalSettings`. A view still draws the nearest `ShaderLimits.MaxDecals`, nodes and entities together
([decals](rendering-features.md)).

## Probes

A `ReflectionProbe` captures once when it appears and again on `Update()`; `CaptureCount` says how often it has. With `FollowsSun` it captures whenever
the sun of a [`DayCycle`](#day-and-night) has moved a step.

`LightProbes` draws a bake and does not make one: a `LightProbeVolume` bakes, relights and re-bakes. A world uses one set of light probes, a visible
volume of a node first.

The baker reads nodes only, so lights and [meshes](render-world.md#entities) that are entities are not in a bake yet.

## Day and night

```csharp
var sun = world.Spawn(LocalTransform.Identity, new DirectionalLightSource());
var moon = world.Spawn(LocalTransform.Identity, new DirectionalLightSource());
var day = world.Spawn(new DayCycle(sun, moon) { TimeOfDay = 10.5f, DayLengthSeconds = 24f * 60f, DayAmbient = 0.8f });

world.Get<DayCycle>(day).TimeOfDay = 22f;           // the night
var dark = world.Read<DayCycle>(day).Daylight < 0.1f;
```

A `DayCycle` does what the [`DayNightCycle`](lighting.md#daynight-cycle) node does, with the same code: it turns, colours and dims its two lights, lets the
higher one cast the shadows, and gives the night to the sky and the ambient light of the [`SceneEnvironment`](camera-and-environment-of-entities.md#environment).
`SunElevation`, `Daylight` and `SunSteps` are for the game to read. There is no system to add
([ADR 0390](../../memory/decisions/0390-day-listener-and-music-of-entities.md)).

- A world has one. Its sun is the first directional light, whichever was spawned first, so it is the sun of a physical sky.
- The lights keep what it does not set, such as the size of their shadow maps. They need a `LocalTransform` and no `Parent` that is turned.
- `DayAmbient` is the ambient energy by day. A node takes it from its environment when it is ready; an entity is told.
- It stands still while the game is paused, and does nothing in the editor's edit mode.

## Tests

`EntityLightingTests` and `DayCycleTests` in the unit tests; in the render tests, a test of the same name compares scenes with their nodes, meshes included, turned into entities. Any render
test runs that way, against its own golden:

```bash
RENDER_ENTITIES=1 just test-render-filter ShadowTests
```
