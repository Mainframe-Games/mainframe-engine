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
| `ReflectionProbe` | `ReflectionProbe3D` | Every setting but the update mode |
| `LightProbes` | `LightProbeVolume` | What it draws with: the baked data, energy, occlusion |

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

A `ReflectionProbe` captures once when it appears and again on `Update()`; `CaptureCount` says how often it has. It does not follow a `DayNightCycle` by itself.

`LightProbes` draws a bake and does not make one: a `LightProbeVolume` bakes, relights and re-bakes. A world uses one set of light probes, a visible
volume of a node first.

The baker reads nodes only, so lights and [meshes](render-world.md#entities) that are entities are not in a bake yet.

## Tests

`EntityLightingTests` in the unit tests; in the render tests, a test of the same name compares scenes with their nodes, meshes included, turned into entities. Any render
test runs that way, against its own golden:

```bash
RENDER_ENTITIES=1 just test-render-filter ShadowTests
```
