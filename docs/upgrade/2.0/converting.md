# Converting a game

`mfe upgrade --to 2.0` takes a 1.x game over the step from nodes to entities. Afterwards the game's scenes hold entities with the game's own components, its code builds
against 2.0 without a warning, and `upgrade-report.json` lists what is left: the bodies of the callbacks, which are ported by hand with
[Node patterns in 2.0](patterns.md).

## Before

1. Record the baseline on 1.3 and commit it ([Keeping the game the same](sameness.md#recording-a-baseline)). 2.0 cannot record it any more.
2. Point the game's package references at 2.0. The game does not build at this point, and does not have to: the command reads the code without building it.
3. Commit. The command stops when there are uncommitted changes, so that its work is one diff.

## The command

```bash
mfe upgrade --to 2.0 --check          # what it would do, and what is in the way; writes nothing
mfe upgrade --to 2.0                  # do it
```

`--json`, `--force` and `--project` are those of [`mfe upgrade`](files.md#mfe-upgrade), whose work is done first. A second run changes nothing.

The command converts all scenes or none. When one has a node of a type that is neither the engine's nor in the game's code, it names the node, writes no scene and no code, and
ends with exit code 1. Change or remove that node, and run it again.

| It writes | What is in it |
|---|---|
| Every `.mfscene` | The entities of the scene ([Scenes](#scenes)) |
| The `.cs` files with node classes, or with code that uses nodes | Components, systems to fill, and code that is switched off ([Code](#code)) |
| `UpgradedGame.cs` | The game's [setup](../../engine/project-and-gamehost.md#a-game-of-systems): all systems, what the autoloads were, and a tag for each group |
| `project.mfproj` | Without `autoloads` |
| `upgrade-map.json` | The entity that each node of each scene became. [`mfe upgrade verify`](sameness.md#comparing-on-20) reads it |
| `upgrade/watch.json` | The `entity` of each watched node that is called otherwise now |
| `upgrade-report.json` | The [worklist](#the-worklist) |

## Scenes

The engine's nodes become entities as with [`mfe scene upgrade`](../../assets/entity-scenes.md#from-nodes). What is the game's goes with them:

| In the 1.x scene | In the 2.0 scene |
|---|---|
| A node of a game class | The entity of the engine type it derived from, with a component for each class of the game in that line |
| A value of an `[Export]` property | The field of the component. A value the scene did not have is the component's default, which is the class's |
| A `NodePath` to a node of the scene | An `Entity` field with that entity |
| A `PackedScene` or a `Resource` | A `ResourceHandle<EntityScene>` or `ResourceHandle<T>` |
| What the constructor sets on the engine type | On the entity's components |
| A `Node2D` class that only draws | A [`Drawing`](../../2d/sprites-of-entities.md#drawings) with the class as its picture |
| A group | A tag: `"enemies"` is `EnemiesGroup` |
| A signal connection, a `ProcessPriority` | Nothing; a note in the report |
| A node of an engine type without components (a `Ragdoll3D`, a `RayCast3D`) | An entity with its place; a note in the report |

A component that would have the name of one of the engine's gets `Game` in front.

## Code

A node class is replaced where it stands. This one:

```csharp
public partial class Player : CharacterBody2D
{
    [Export] public float Speed { get; set; } = 220f;
    [Signal] public event Action<int>? Hurt;

    private int _steps;

    protected override void OnPhysicsProcess(float delta) => MoveAndSlide();
}
```

becomes this:

```csharp
[Component]
public struct Player()
{
    public float Speed = 220f;
}

public readonly record struct PlayerHurt(Entity Source, int Value);

public static partial class PlayerSystems
{
    [System(Schedule.FixedUpdate)]
    private static void OnPhysicsProcess(ref Player self, Res<ScheduleTime> time)
    {
        // 1.x, to be ported here (docs/upgrade/2.0/patterns.md#MF2003):
        // protected override void OnPhysicsProcess(float delta) => MoveAndSlide();
    }
}

// 1.x: what else Player had. Port it, then delete this comment.
//
// private int _steps;
```

- **`OnReady` and `OnEnterTree`** are one system that runs once for each entity: the tag `PlayerReady` says that it has.
- **Constants and nested enums and structs** stay in the component when they need nothing that is gone.
- **Fields that an unmanaged component cannot hold** (strings are a `StringName`; arrays, lists and `System.Drawing.Color` have no counterpart) are left in the comment, and the report has
  the values that the scenes gave them.
- **Other code that uses nodes,** and code that uses that code, is put in `#if MAINFRAME_1X`. Port it and take the lines out, or delete it. Nothing defines that symbol.
- **`Random.Shared`** becomes `GameRandom` ([MF2001](patterns.md#MF2001)).
- **`GameHost.Run`** gets the new setup and its assembly.

The code is read, not compiled, so a type is known by its name. Look over what was switched off when a class of the game has the name of a node type that is gone.

## The worklist

`worklist` in `upgrade-report.json` has an entry for each class to port:

```json
{
  "type": "Player",
  "file": "MyGame/Src/Player.cs",
  "became": "Player",
  "base": "CharacterBody2D",
  "callbacks": ["OnReady", "OnPhysicsProcess"],
  "signals": ["Hurt"],
  "groups": ["\"player\""],
  "paths": ["\"Hurtbox\""],
  "guide": ["MF2002", "MF2003", "MF2004", "MF2005", "MF2006"]
}
```

`groups` and `paths` are what the code asks for, `notes` what the command could not carry over, and `guide` the entries of [Node patterns in 2.0](patterns.md) that apply. The notes of each scene
are in `scenes`.

## After

1. Build. The game starts and shows its scenes, and nothing in them has behaviour.
2. Port one class at a time: write the body of each system, move what is left in comments, and delete the comments. Start with what the watch list has.
3. Run [`mfe upgrade verify`](sameness.md#comparing-on-20) after each class. It names the first tick and value that differ.
4. When it passes, delete `upgrade-report.json`, and the code in `#if MAINFRAME_1X` that is not needed. Keep `upgrade-map.json` as long as the baseline is compared.

[The sample](sameness.md#the-sample) shows a game before and after.
