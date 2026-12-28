# Making games with the engine alone

A game is made, run, debugged and exported with the engine alone. There is no separate editor.

## The tools

| Task | Tool |
|---|---|
| New project | `dotnet new mfgame -n MyGame --engine-version X.Y.Z` (the `MainframeEngine.Templates` package; [Projects & GameHost](project-and-gamehost.md)) |
| Day to day | [Mainframe Harness](https://github.com/Mainframe-Games/mainframe-harness): the project's Claude Code sessions, docs, Git and `just` recipes in one window |
| Play | A `just` recipe run from the harness, or `dotnet run --project MyGame.Desktop` (`GameHost` flags in [Projects & GameHost](project-and-gamehost.md); `--scene <path>` starts another scene) |
| Check a change | `.mainframe/mfe run` and `.mainframe/mfe test`, as the game's `AGENTS.md` says ([Tools](../tools/README.md#mfe)) |
| Look inside a running game | `.mainframe/mfe debug` ([Debug link](../tools/debug-link.md)) |
| Debug | Any .NET debugger on `MyGame.Desktop` (Rider, Visual Studio, VS Code with the C# extension) |
| Build a level | A `.mfscene` file of entities ([Scenes of entities](../assets/entity-scenes.md)), or code that spawns entities and prefabs ([recipes](#recipes)). Scenes can be generated from code, as the Demo does (`--write-scenes`, [Demo](../tools/demo.md)). Press F9 in the running game to move and change what is in it and keep it in the file ([edit mode](../tools/edit-mode.md)) |
| Project settings | Edit `project.mfproj` (versioned JSON, migrated on load) |
| Export | `mf-export` / `just export` with the presets in `project.mfproj` ([Game export](../export/game-export.md)) |
| Profile | F12 dev overlay → Profiler ([Developer overlay](../tools/dev-overlay.md)); `--profile-trace` for a Chrome trace ([Profiler](../tools/profiler.md)) |
| Record gameplay | `--record <file.mp4>` ([Recording](../tools/recording.md)) |
| Animation clips | The `animate` skill and `mfe anim …` ([Animation](../animation/animation.md#the-mfe-cli)) |
| Music | The `compose` skill, [`mfe music`](../audio/studio-cli.md) and [Studio's window](../audio/daw.md), after `.mainframe/mfe add studio` |
| Localization | `mf-l10n` ([Localization](../localization/localization.md)) |

## A day's loop

1. Change systems and components, from a Claude Code session in the harness or in your own editor.
2. Run the game to try it; attach a debugger to step through it.
3. `mf-export --preset <name>` when a build is due.

## Recipes

A game is components (data), systems (what happens to it) and a setup that adds both to the world. The template is a small complete one: `Game.Setup`, a level file, a spinner, crates that fall, and a save.
These are the usual next steps; each system goes into a `static partial class` whose `AddSystems` the setup calls ([Systems](ecs.md#systems)).

**A thing in the world** is an entity with components: a place, a look, a body, and data of the game's own.

```csharp
world.Spawn(new LocalTransform(place), new Body3D(mass: 5f), new Collider3D(new BoxShape3D()),
    new MeshInstance(ResourceHandle.Of<Mesh>(new BoxMesh()), ResourceHandle.Of<Material>(paint)));
```

**Many of them** are copies of a [prefab](ecs.md#prefabs), spawned by the setup with `world.Spawn(prefab, places)` or by a system with `commands.Spawn(prefab, place)`. They share their mesh, material and shape.

**Something that moves with another** has a `Parent`, and both have a `GlobalTransform` ([Transforms](transforms.md)).

```csharp
world.Spawn(new LocalTransform(new Vector3(0f, 1.6f, 0f)), default(GlobalTransform), new Parent(player), new CameraView());
```

**A player that walks** is a `Character3D`; a fixed-step system writes its velocity from the input and the physics does the rest ([Characters of entities](../physics/physics.md#characters-of-entities)).

**A pickup, a door, a damage zone** is a trigger, and a system that reads its events ([Contacts and triggers](../physics/physics.md#contacts-and-triggers-of-entities)).

```csharp
[System]
static void Collect(EventReader<TriggerEntered> entered, ResMut<Score> score, Commands commands)
{
    foreach (ref readonly var it in entered)
    {
        score.Value.Coins++;
        commands.Despawn(it.Trigger);
    }
}
```

**Something that lasts for a while** has a `Countdown` ([Countdowns](ecs.md#countdowns)).

**One system telling another** what happened sends an [event](ecs.md#events) of the game's own type.

**A sound at a place** is an `AudioEmitter3D` ([Sounds of entities](../audio/audio.md)), **sparks and smoke** a `ParticleEmitter3D` ([Particles](../rendering/particles-3d.md)), **a lamp** an `OmniLightSource`
([Lights of entities](../rendering/lights-of-entities.md)).

**The score, the settings, the wave number**, whatever there is one of, is a world resource: `world.SetResource(new Score())`, then `Res<Score>` or `ResMut<Score>`.

**Menus and the HUD** are entities with a `UiPage`. Systems set the values it shows, and read what the player presses as `UiAction` events ([UI of entities](../ui/ui-of-entities.md)).

## Not covered yet

A preview of a scene or a `.rml` document outside a game: run the game with `--scene` instead. Debug builds reload scenes,
models, shaders, textures and UI files as they change ([Hot reload](../assets/hot-reload.md)).

Terrains, tile maps, sprite animations and trees are built in code (`TerrainData`, `TileMap`, `SpriteFrames`,
`TreeOptions`) or as JSON, and landscapes from a [recipe](../worlds/terrain-generation.md); there is no tool that paints them by hand.
