# MyGame

Instructions for any coding agent, or person, working on this game. `CLAUDE.md` only imports this file.

A game on the [Mainframe Engine](https://github.com/Mainframe-Games/mainframe-engine) (C#, Vulkan). What it has is **entities** with components; what it does is
**systems**. There are no nodes and no scripts on objects.

| Where | What |
|---|---|
| `MyGame/Src/` | the game: components, systems, and `Game.Setup`, which adds the systems |
| `MyGame.Desktop/` | the executable. It only starts `GameHost` |
| `project.mfproj` | settings: main scene, window, input actions, physics, export presets |
| `Assets/Scenes/*.mfscene` | levels, and entities that are spawned as copies. JSON: edit them by hand |
| `Tests/Scenarios/` | what must keep working |

## Verify a change

`mfe` is the engine's command-line tool. Building the game writes a starter for it, so build once first:

```bash
dotnet build MyGame.slnx      # 0 warnings: they are errors
.mainframe/mfe run            # Windows: .mainframe\mfe run
```

| You changed | Run | It passes when |
|---|---|---|
| Anything | `.mainframe/mfe run --screenshot-at 60,300` | exit code 0. It prints errors with frame, file and line, frame times, and where the pictures are: **look at them** |
| Something a scenario covers | `.mainframe/mfe test` | exit code 0. `--update` when a picture should change: look at it before committing it |
| Something that only shows while playing | the [debug link](#look-inside-a-running-game) | you saw what you looked for |
| Something that must behave as before | before: `.mainframe/mfe run --record-input <file>`; after: `.mainframe/mfe run --replay-input <file> --fail-on divergence` | exit code 0 |
| Code that runs each frame | `.mainframe/mfe run --configuration Release --fail-on alloc` | exit code 0: no garbage |
| Speed | `.mainframe/mfe perf <scenario>`, after `--update` on the version before | not `slower` |
| A song (`.mfsong`; the game has Studio after `.mainframe/mfe add studio`) | `.mainframe/mfe music check <song>`, then `mfe music bake <song>` or `render` | no errors. Then ask the person to listen: `mfe music open <song>`. The `compose` skill says how to write one |
| A scene or resource from an older engine | `.mainframe/mfe upgrade --check` | nothing to upgrade |

Without a GPU or a display, add `--headless` to `run`: no pictures, everything else. `.mainframe/mfe help` lists all commands, and `mfe <command> help` their options.

A bug: use the `verify-game` skill (`.claude/skills/verify-game/SKILL.md`). It reproduces the bug first, and leaves a test behind.

### Look inside a running game

```bash
.mainframe/mfe run --debug-port 0 --frames 0 &       # until it is told to quit
.mainframe/mfe debug --wait 60 run.pause             # waits for the scene
.mainframe/mfe debug inspect.get spinner             # an entity: its place and components
.mainframe/mfe debug ecs.query Crate,LocalTransform  # all entities with these
.mainframe/mfe debug ecs.systems component=Spinner   # who reads and writes it, in order
.mainframe/mfe debug inspect.set spinner Spinner.DegreesPerSecond 720
.mainframe/mfe debug input.send '[{"action": "drop", "hold": 2}]'
.mainframe/mfe debug run.step 30                     # 30 fixed steps, then it stands still again
.mainframe/mfe debug capture.screenshot after.png    # not with --headless
.mainframe/mfe debug reload.code                     # changed C#: builds it and goes on in the same world
.mainframe/mfe debug run.quit
```

`.mainframe/mfe debug` alone lists the methods.

## Add something

- **A component:** a `struct` with public fields and `[Component]`, which lets scenes hold it. Data only.
- **A system:** a static method with `[System]` in a `static partial class`. Its parameters say what it reads (`in`, `Res<T>`) and writes (`ref`, `ResMut<T>`); it runs for each entity that has them.
  Call the class's generated `AddSystems` in `Game.Setup`.
- **An input:** an action in `project.mfproj` under `input`, read with `InputState.IsActionJustPressed("name")`.
- **An entity of a level:** in the scene file, with an `id`. `SceneEntities["id"]` finds it.
- **A check:** `RunReport.Check("reached the exit", passed)` where the game knows it. It does nothing for players; in a run it is in the report, and a failed one ends it with exit code 3.
- **A scenario:** `Tests/Scenarios/<name>.mfscenario.json`. `drop.mfscenario.json` replays inputs from an `.mfinput` file, which is written by hand, or recorded while you play: `dotnet run --project MyGame.Desktop -- --record-input <file>`.

## Rules

Breaking one of these fails a build, a test or a player's game.

- **Read content with `ContentFiles` or `ResourceLoader`**, by its path from the project (`Assets/…`), never with `File`: exports keep it in a pack.
- **Random numbers come from `GameRandom`**, never `Random.Shared` or `new Random()`: a run with the same seed and input must be the same game (warning MF2001).
- **Things that move by physics or decide the game run in `Schedule.FixedUpdate`**, with `ScheduleTime.Delta`. `[System]` alone is once per frame.
- **Systems spawn, despawn, add and remove through `Commands`.**
- **Code that runs each frame allocates nothing**: no LINQ, no captured variables, no string formatting.
- **Saves:** a changed `SaveData` needs a new schema version and a migration (`SaveGame.cs`).
- **Do not commit** `.mainframe/`, `artifacts/` or `export/`. Commit the `.spv` files next to a changed `.slang`.

## Export

`mf-export` makes the players' builds from the presets in `project.mfproj` (`"export"`); its path is `dotnet msbuild MyGame.Desktop -getProperty:MainframeExportTool`. Exports have no debug link.

How the engine works: its [documentation](https://github.com/Mainframe-Games/mainframe-engine/tree/main/docs), above all `docs/engine/ecs.md`, `docs/engine/key-patterns.md` and `docs/tools/`.
