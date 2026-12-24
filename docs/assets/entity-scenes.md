# Scenes of entities

## Purpose

A `.mfscene` file with `"format": 3` holds entities and their components: a level, or one thing to spawn many of. It loads as an `EntityScene`, which is a
[prefab](../engine/ecs.md#prefabs) with names for its entities. Files with a lower format hold [nodes](scene-serialization.md), and both kinds load side by side
([ADR 0354](../../memory/decisions/0354-scenes-of-entities.md)).

```json
{
  "format": 3,
  "uid": "scn_3kq8fj2m1abz",
  "resources": {
    "crate": { "type": "BoxMesh", "props": { "Size": [1, 1, 1] } },
    "lamp": { "path": "Assets/Scenes/Lamp.mfscene" }
  },
  "entities": [
    {
      "id": "crate",
      "components": {
        "LocalTransform": { "Translation": [0, 4, 0] },
        "MeshInstance": { "Mesh": { "res": "crate" } },
        "Health": { "Points": 20 }
      }
    },
    { "id": "lid", "parent": "crate", "components": { "LocalTransform": { "Translation": [0, 0.5, 0] } } },
    { "id": "east", "scene": { "res": "lamp" }, "components": { "LocalTransform": { "Translation": [9, 0, 0] } } }
  ]
}
```

## From code

```csharp
var lamp = ResourceLoader.Load<EntityScene>("Assets/Scenes/Lamp.mfscene");
var street = level.Spawn(world);                      // once, as it is in the file
world.Read<OmniLightSource>(street["east/bulb"]);     // its entities by name; street.All has every one
street.Despawn(world);
world.Spawn(lamp.Prefab, places);                     // many at once; commands.Spawn(lamp.Prefab, place) from a system
```

A project whose `mainScene` is such a file starts with its entities in the world. They are there when the game's
[setup](../engine/project-and-gamehost.md#a-game-of-systems) runs, and systems find them in the resource `Res<SceneEntities>`.

## Changing scenes

```csharp
[System]
private static void Play(EventReader<UiAction> actions, ResMut<NextScene> next)
{
    foreach (ref readonly var it in actions)
        if (it.Action == s_play)
            next.Value.Path = "Assets/Scenes/Street.mfscene";
}
```

One scene is current, of entities or of nodes, and `NextScene` or `SceneTree.ChangeSceneToFile` puts another in its place ([ADR 0380](../../memory/decisions/0380-one-current-scene-of-nodes-or-entities.md)).
It happens between the callbacks of a frame, and the last change counts.

- The entities of the old scene are despawned with everything attached to them. What systems spawned beside them stays, such as a player who goes from level to level: attach to an entity of the scene what should go with it, or give it the tag `WithScene`. The tag is for what
  moves by itself, such as a crate that falls: a body that is attached goes where its parent goes.
- An `environment` goes with its scene. One that the game set as the world's `SceneEnvironment` itself stays.
- `Res<SceneEntities>` has the entities of the new scene, and its file as `Path`. `Find` gives none, and no error, for a name that this scene does not have, so systems can run in every scene.
- `SceneTree.CurrentScenePath` is the file. `CurrentScene` is a node, so it is null in a scene of entities.
- The file is read at once, and the game stands still meanwhile. `new NextScene { Path = …, WithLoadingScreen = true }` reads it on a worker behind the project's
  [loading screen](../ui/game-ui.md#loading-screen-adr-0183), and `SceneTree.ChangeSceneToFileAsync` does without one. The old scene goes on until the new one is ready, and for good if that cannot be read.
- A project's start scene loads that way too. The [setup](../engine/project-and-gamehost.md#a-game-of-systems) of the game runs once its entities are there, before the first system.

## Models

A model file (`.glb`, `.gltf`, `.fbx`, `.obj`, `.dae`) loads as an `EntityScene` too, made from the same import as the model of nodes
([ADR 0357](../../memory/decisions/0357-models-stay-references.md), [ADR 0402](../../memory/decisions/0402-models-are-read-into-parts.md)):

```csharp
var guard = ResourceLoader.Load<EntityScene>("Assets/Models/guard.glb");
var one = guard.Spawn(world);
world.Get<Animator>(one["guard"]).Play("idle");    // the root is called after the file, and has the clips
world.Spawn(guard.Prefab, places);                 // a crowd: one call, shared meshes, materials and clips
```

Nodes become entities with the names they have in the file. Skinned meshes, bones, clips and levels of detail come along ([Characters of entities](../animation/entities.md)).

In a scene file a model stands like a scene: `"scene": { "res": "guard" }`, with `components` and `overrides` for what is different here. An entity can have one of its entities as `parent`: `"parent": "guard1/Skeleton"`.

## The file

| Key | What |
|---|---|
| `format` | 3 |
| `uid` | the stable name of the file, as in every scene |
| `componentVersions` | the versions of the component types that are not at version 1 |
| `resources` | what the components refer to with `{ "res": key }`: written here, or a file by `ref` (UID) and `path`, as in [scenes of nodes](scene-serialization.md#file-format) |
| `environment` | a `SceneEnvironment`, which spawning makes the world's |
| `entities` | the list |

An entity has:

- `id`: a name, unique in the file. Only those need one that something refers to: a `parent`, an `Entity` field, or code.
- `parent`: the `id` of the entity it is attached to. Entities may come in any order.
- `components`: by the name of the struct, each with the fields that differ from a new one. `{}` is a component as it is made.
- `scene`: a scene that stands here, instead of a new entity. That scene must have one entity without a parent. `components` then changes that entity, field by field,
  and `overrides` the others: `"overrides": { "bulb": { "OmniLightSource": { "Energy": 5 } } }`. Its entities are called `east/bulb`.

An entity with a parent, and its parent, get their `GlobalTransform` by themselves. Everything else that is needed is written down.

A name that nothing has (a component, a field, an entity, a key) is an error that says where it is. Nothing is skipped.

## Components

```csharp
[Component]
public struct Health()
{
    public int Points = 100;   // saved
    internal int HitsThisStep; // not saved
}
```

`[Component]` makes a struct fit for scene files. The generator writes a `ComponentSchema` for it at compile time, so nothing is looked up by reflection and NativeAOT games load scenes too.

- **Public fields are saved.** Properties and fields that are not public are left out: they are the place for what is only true at run time.
- **Types of fields**: what an [`[Export]`](scene-serialization.md#property-model) takes, `T?`, `Entity`, `ResourceHandle<T>`, `StringName`, `AudioBusName`, and structs with public fields of these.
  Others are reported as MFG017.
- **Defaults** come from the constructor without parameters. Without one, a new component is all zeros.
- **An `Entity` field** needs `IEntityReferences`, so that each copy of a scene refers to its own entities.
- `[TypeName("…")]` gives it another name in files. `[SerializedVersion(2)]` with a `[SerializedMigration(1)]` method on a `PropertyBag` brings old files along, as for
  [resources](scene-serialization.md#versioning).
- `[Component(Computed = true)]` says that an entity has it, and saves no value.

The engine's own components have the attribute.

## Saving

```csharp
using var world = new World();
var player = world.Spawn(new LocalTransform(start), default(GlobalTransform), new Health());
EntityScene.FromWorld(world, new Dictionary<string, Entity> { ["player"] = player }, environment).Save("Assets/Scenes/Level.mfscene");
```

This is how a tool or a game's own code writes levels. A file keeps its UID when it is written again, entities stay in the order they were made, and those that need a name and have none are called `entity1`, `entity2`.
A component without `[Component]` cannot be saved, and the error names it.

A scene that was loaded, and has scenes or models in it, is written with references to them and what differs on their entities. A file cannot say that a component or an entity was taken out of one, so that is an error. `FromWorld` does not know what the
entities of a world came from: it writes them all out, with the meshes of a model. Give it what `Spawn` returned, and it writes references:

```csharp
var guard = ResourceLoader.Load<EntityScene>("Assets/Models/guard.glb").Spawn(world);
world.Get<LocalTransform>(guard["guard"]).Translation = post;
EntityScene.FromWorld(world, new Dictionary<string, Entity> { ["east"] = guard["guard"] }, environment, scenes: [guard]).Save(path);
```

## From nodes

```bash
mfe scene upgrade --check                      # what would not convert, by node
mfe scene upgrade                              # every scene of nodes in Assets/, or nothing
mfe scene upgrade Assets/Scenes/Lamp.mfscene   # these files
```

The nodes are not the engine's. `Tools/MainframeEngine.Upgrade` has the node types of 1.x as data, with the properties and defaults that they had and no behaviour ([ADR 0403](../../memory/decisions/0403-nodes-of-1x-are-data.md)):
`NodeScene.Load` reads scenes in formats 1 and 2 into them, with the scenes and models within a scene, and `NodeSceneConverter` turns them into entities.

`NodeSceneConverter` has an entry for each node type that says what its entity gets. A property that is not at its default and has no place in a component is a problem, as is
a node type without an entry, a persistent group or a signal connection. Problems are listed with the node, and then no file is written.

- **Bodies** take the shape node under them as their `Collider3D`. A dynamic body or a character is attached to nothing and stands where it was, because an attached body does not fall.
- **A plain `Node`** gives no entity. What is under it is attached to nothing, as before.
- **A hidden node** gives meshes, labels and what is drawn in 2D that are not `Visible`. Other things cannot be hidden, so a hidden light is a problem.
- **Files keep their UID.** Scenes within a scene are written out as entities; models stay references, with what the scene changed on them. A scene that is part of one that stays is a problem.
- **What is drawn in 2D** gets the colour, z, material, filter and layer that it had from the nodes above it, and its place in the order as `DrawOrder.Order`.
- **A game's own node types** become components by hand. Until then they are a problem that names the type. Code that references `MainframeEngine.Upgrade` and converts scenes itself can teach the converter a class that derives from its `Node`: `NodeSceneConverter.Add<Door>((to, door) => to.Entity(new Lock { Code = door.Code }), nameof(Door.Code))`.

Entries exist for: places, meshes, multimeshes, 3D sprites, the camera, the environment, day and night, lights, light and reflection probes, decals, GPU particles, sound players, the listener, adaptive music, timers with `Autostart`, paths and their followers,
skeletons, animation players, models, ragdolls, Spine characters,
sprites, tile maps, 2D polygons with their skeletons, groups and clips, particles, labels, lights, cameras and canvas layers, navigation areas, grids, links, agents and obstacles, joints, and bodies,
characters and areas with any number of shapes, terrain, water, trees and forests, reference grids. For the multiplayer nodes there are none. Nodes that are work and not things have none either, and the problem says what to do
instead: a system casts rays (`RayCast3D`), asks for a key (`InputRebinder`), a `CanvasBone` or a `Parent` replaces a `RemoteTransform2D`,
and what is in a `SubViewport` is spawned into the world of an [`OffscreenView`](../rendering/camera-and-environment-of-entities.md#views-into-a-texture).

## Tests

The `mfgame` template has a level and a prefab in this format, which `build/template-smoke.sh` runs from the folder, from an encrypted pack and as NativeAOT.

`Tests/MainframeEngine.Tests/Ecs/EntitySceneTests.cs`: spawning, saving and loading again, every engine component at its defaults, scenes in scenes, versions, errors, a game's main scene.
`ComponentGeneratorTests.cs`: fields and MFG017. `NodeSceneConverterTests.cs`: the converter and the command. `Upgrade/NodeSceneTests.cs`: scenes of nodes read as data. `ModelEntityTests.cs`: models, alone and in files. The render tests `EntityLightingTests.AConvertedSceneLooksTheSame`
draw a scene as nodes, and again converted, written and loaded.

## Known limits

- `mfe upgrade` leaves these files alone: old component versions are brought along when a game loads them.
- A main scene of entities is read in one go, without the loading screen.
- A model that changes on disk is new to those who load it after that, not to what is spawned.
- Reloading a scene from the editor replaces the entities of the scene. What systems made is left.
