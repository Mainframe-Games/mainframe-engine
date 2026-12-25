# Code reload

Change the C# of a game while it runs. The world stays as it is: entities, their components, resources, the scene and what the player did. It works in Debug builds. Release builds and exports do not have the code.

Why it is so: [ADR 0442](../../memory/decisions/0442-new-code-takes-over-the-running-world.md).

There are two ways, and both keep the state:

| | How | What it can change | How long it takes |
|---|---|---|---|
| [`reload.code`, `--watch-code`](#reload) | The engine builds the game and swaps its assemblies | Anything in the game's own projects, also the fields of a component | About 1.5 s for the Demo |
| [.NET Hot Reload](#net-hot-reload) | `dotnet watch` or an IDE changes methods in the running code | Bodies and parameters of systems, new methods, new systems | Less |

## Reload

```sh
mfe run --scene Assets/Scenes/Level.mfscene --debug-port 0 --frames 0 &
# change the code
mfe debug reload.code
```

It answers when the new code runs, with what it did and with notes on what was added or lost. When the build fails it answers with the compiler's errors, and the game runs on with the code it had.

To reload whenever a `.cs` file is saved, start the game with `--watch-code`, with or without a debug port. The result is in the log then.

### What happens

1. `dotnet build` compiles the projects of the game in the background, without the projects they refer to. The game runs on.
2. Between two frames, the new assemblies are loaded beside the old ones, and everything of the old code gets a successor in the new.
3. If anything of that fails, nothing has changed yet, and the game keeps its old code.
4. Otherwise the new takes the place of the old, all at once.

| Of the game | What becomes of it |
|---|---|
| Components | converted in place. Fields go by name; numbers convert, enums go by the name of their value. A new field has the default that the component gives it. When `SerializedVersion` went up, its [migrations](../assets/entity-scenes.md) run |
| Entities | keep their id, order and change ticks, so nothing looks changed that was not |
| Systems | the new version runs at the place of the old. Its fields keep their values. New ones are added when the game already runs systems of that class |
| Resources, and objects that the game holds | converted the same way, wherever they are referred to from. Handlers and lambdas go on to the new version of their method |
| Static fields | the value in the new code wins. A field that the new code leaves empty (`null`, 0, an empty list) takes what the old one had |
| Events | those not read yet are kept |

So a constant in a static field can be edited and seen, while a cache or a counter goes on.

**What ran at the start does not run again.** `OnLoad` and other setup code is new after a reload, but has done its work. A change there needs a restart.

## .NET Hot Reload

```sh
dotnet watch run --project MyGame.Desktop -- --scene Assets/Scenes/Level.mfscene
```

The runtime replaces the methods. The engine follows it: when the parameters of a system changed, the system is made again at its place in the schedule, so that it waits for the right others. A new `[System]` in a class whose systems
already run is added.

.NET refuses some changes, above all to the fields of a struct. `dotnet watch` then offers a restart; use `reload.code` to keep the world instead. After a `reload.code`, .NET Hot Reload does not reach the running code any more: it knows only the
assemblies that the game started with. The game says so in the log. Stay with `reload.code` from there.

## Limits

- Only the game's own projects are reloaded: those that import `build/MainframeGame.props`, as the template does. A change to the engine, to a package or to a project file needs a restart.
- A `Task` (an `async` method) that is under way goes on in the old code. The notes say so.
- A system in a class that none of the running systems come from is not added, because the game's setup did not ask for it. The notes name it.
- Not while a scene is loading: `reload.code` waits for it. Not in a network session that replicates components of the game, because the other side has the old ones.
- Each reload runs the initializers of the game's static fields again, so a reload costs a little memory. That does not matter for an evening's work.
- A recording made across a reload does not replay the same. The [run report](run-reports.md#the-report) lists each under `reloads`.

## Where it lives

| Type | File | Role |
|---|---|---|
| `CodeHotReload` | [CodeHotReload.cs](../../MainframeEngine.DevTools/Code/CodeHotReload.cs) | Watches, builds in the background, and starts the swap between two frames |
| `CodeBuild`, `CodeContext` | [CodeBuild.cs](../../MainframeEngine.DevTools/Code/CodeBuild.cs), [CodeContext.cs](../../MainframeEngine.DevTools/Code/CodeContext.cs) | Runs `dotnet build`; loads the result so that it can be unloaded |
| `CodeSwap` | [CodeSwap.cs](../../MainframeEngine.DevTools/Code/CodeSwap.cs) | Plans the swap, and carries it out: systems, resources, events, statics |
| `ComponentConversions` | [ComponentConversions.cs](../../MainframeEngine.DevTools/Code/ComponentConversions.cs) | Converts a component to its new layout |
| `ObjectSwap`, `TypeSwap` | [ObjectSwap.cs](../../MainframeEngine.DevTools/Code/ObjectSwap.cs), [TypeSwap.cs](../../MainframeEngine.DevTools/Code/TypeSwap.cs) | Finds the game's objects and gives them successors; which type and method follows which |
| `World.Swap` | [World.Swap.cs](../../MainframeEngine/Src/Ecs/World.Swap.cs) | Exchanges component types in the chunks |
| `CodeUpdates` | [CodeUpdates.cs](../../MainframeEngine.DevTools/Code/CodeUpdates.cs) | Follows .NET Hot Reload |

## Tests

[`CodeSwapTests`](../../Tests/MainframeEngine.Tests/Debugging/CodeSwapTests.cs) compiles two versions of a small game and swaps them under a running tree. To check a reload in a real scene, compare [`state.hash`](debug-link.md) at the
same tick of two seeded runs, one with a `reload.code` in the middle.
