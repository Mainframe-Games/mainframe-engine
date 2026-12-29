# Keeping the game the same

An upgraded game must be the same game: the same inputs give the same pictures and the same values at every tick,
within stated tolerances. This page lists what makes a run differ between 1.3 and 2.0, and what to do about each on 1.3,
before the port. `mfe upgrade baseline` records what the game does on 1.3 ([below](#recording-a-baseline));
`mfe upgrade verify` compares a 2.0 build with that record ([further below](#comparing-on-20)).

## What 1.3 already gives

- **Seeded runs:** `--seed <n>` seeds `GameRandom`, so a run's random numbers repeat
  ([input replay](../../input/input-replay.md)).
- **Input replays:** `--record-input` writes a `.mfinput` file and `--replay-input` plays it back at the same ticks.
- **A fixed frame step:** `--fixed-fps 60` makes every frame one fixed tick, whatever the machine's speed.

A baseline is these three together: one recorded replay per scene, played with the same seed and step.

## Recording a baseline

Record the baseline on 1.3, before any port, and commit it. It is the record the 2.0 build is compared with.

```bash
# 1. One replay per scene worth comparing: play it, the devices are written to the file.
dotnet run --project MyGame.Desktop -- --scene Assets/Scenes/level1.mfscene --fixed-fps 60 --seed 7 \
    --record-input upgrade/replays/level1.mfinput

# 2. Record: every scene with a replay, and the main scene.
mfe upgrade baseline

# 3. Later, on the same engine or a newer one: run again and compare.
mfe upgrade baseline --check
```

`mfe upgrade baseline` runs each scene hidden, with its replay (which carries the seed, the fixed step and the
synchronous load), and saves `upgrade/baseline/<name>/`:

- **`watch.jsonl`:** one line per update with the watched values, and a line per event: a scene change, a sound
  started (`AudioServer` plays, by the stream's file) and a save written (`SaveServer`, by slot).
- **Four screenshots,** evenly spaced over the run (`frame-000136.png`, …).

A scene without a replay still runs: 300 frames with seed 1 and no input, so its first frames have pictures and values.
The main scene is always included; `--scene <path>` (repeatable) limits or adds scenes. Each run gets an empty
user-data folder, so it starts without saves and never touches the player's own. Other options: `mfe upgrade baseline
help`.

### mfe on 1.3

The `MainframeEngine` package has `mfe` in it from 2.0 on (`tools/mfe`), and only 1.3 can record. Run the one of the last 1.x release from a checkout, with the project folder of the game:

```bash
git clone --recurse-submodules --branch v1.3.1 https://github.com/Mainframe-Games/mainframe-engine.git engine-1.3
dotnet run --project engine-1.3/Tools/MainframeEngine.Cli -c Release -- upgrade baseline --project MyGame
```

### The watch list

A game whose scenes have no physics bodies, such as a city builder or one of menus, has nothing to watch without a list: write one, or only pictures are compared.

Without a list, the watched values are the global position and rotation of every physics body that can move (every
`PhysicsBody2D`/`3D` except plain static bodies). `upgrade/watch.json` names the values instead:

```json
{
  "format": 1,
  "watch": [
    { "node": "Player", "values": ["position", "Health"] },
    { "node": ".", "values": ["Coins"] },
    { "node": "Enemies/Enemy0", "values": ["position"] }
  ]
}
```

`node` is a path from the scene's root (`.` is the root). `position` and `rotation` are the global ones; any other name
is an `[Export]` property of the node. A node that is not in the scene at a tick is written as `null`, so a node that
spawns one tick late is a difference. Keep the list short: the values that say the game played the same (the player,
the score, a few enemies), not every node.

### Reading a failure

`--check` stops at the first difference and exits with code 1:

```text
Assets/Scenes/Main.mfscene
FAIL tick 293  Player
     Health  3 -> 2  (integers are exact)
     first divergent value; 293 ticks matched
```

The tick is the first one that differs, so the cause is in the step before it. Replay to that tick with
`--replay-input upgrade/replays/main.mfinput --max-frames 293` and look there. Events are compared in order, with
their tick; a save's tick is not compared, because the save worker finishes on another update from run to run.
Pictures are compared only on the device that recorded them (the header's `device`); on another GPU the check says so
and compares the values and events.

## Comparing on 2.0

```bash
mfe upgrade verify            # the same as `mfe upgrade baseline --check`, --baseline <dir> for one in another place
```

It plays the replays of `upgrade/replays` on the ported game and compares with `upgrade/baseline`, as above.

### Watching entities

The entries of `upgrade/watch.json` keep their `node`, which is the name in the recording, and say which entity stands for it now:

```json
{
  "format": 1,
  "watch": [
    { "node": "Player", "entity": "player", "values": ["position", "Health"] },
    { "node": ".", "entity": "game", "values": ["Coins"] },
    { "node": "Enemies/Enemy0", "entity": "Enemy.Number=0", "values": ["position"] }
  ]
}
```

| `entity` | Finds |
|---|---|
| `player` | The entity that the scene file calls so |
| `Enemy.Number=0` | The first entity whose component has that value: for what a system spawned. Give such a component a number, where the node had a name |
| Left out | The entity that is called as the node, else as the last part of its path. The scenes that `mfe scene upgrade` writes have these names |

| Value | Is |
|---|---|
| `position`, `rotation` | The place in the world, where it is drawn, as a node's global position. 2D rotations are one number |
| `Health` | That field of whichever component of the entity has it. When several do, the run stops and says which |
| `Health=Vitals.Left` | A field that has another name now |

`mfe upgrade --to 2.0` fills in `entity` for the nodes of scenes that are called otherwise now. For what code spawned, write it yourself.

Only fields that a scene file can hold are found. A value of a world resource has to be in a component to be watched. Without a list, the bodies of the scene that can move are written by the names in its file, and
`verify` finds the one that a recorded node became in `upgrade-map.json` ([Converting a game](converting.md#the-command)).

### The sample

`Examples/UpgradeSample` in the engine repository is a small complete game, twice. `v1` is on the nodes of 1.x, with a replay, a watch list
and the baseline that 1.x recorded: a character controller, a spawner, a timer, signals, a group loop, an `AnimationPlayer`, a data-bound
HUD, audio, an autoload and a save. `v2` is the same game of entities and systems. CI runs `mfe upgrade verify` on `v2` with the baseline of
`v1` on every pull request, so read the two side by side to see how each part is ported:

| `v1` | `v2` |
|---|---|
| `Box : Node2D` with `OnDraw` | `Box : CanvasDrawing`, shown by a `Drawing` |
| `Player : CharacterBody2D` | The components `Player` and `Character2D`, moved by the system `Walk` |
| `BodyEntered` of an `Area2D` | `TriggerEntered` events, read by `Hurt` and `Collect` |
| `CallGroup("enemies", …)` | The system `Chase`, which runs on each `Enemy` |
| `Timer` and `PackedScene.Instantiate` | A `Countdown`, and `commands.Spawn(scene.Prefab, place)` |
| `AnimationPlayer` | An `Animator` with the same clip, and an `AnimationTarget` |
| `UiDocument` with a data model | A `UiPage`, whose values the system `ShowHud` sets |
| The autoload `SaveGame` | A world resource that `Game.Setup` makes. The save format is the same, so players keep theirs |

## Pitfalls

| What differs | Why | What to do on 1.3 |
|---|---|---|
| Random numbers | `Random.Shared` and `new Random()` give other numbers every run | Use `GameRandom` ([MF2001](patterns.md#MF2001)) |
| Update order | Nodes run in tree order and by `ProcessPriority`; systems run in schedule order | Note every type that relies on another running first ([MF2003](patterns.md#MF2003)) |
| Signals | A signal runs its handlers at once; a 2.0 event is read later in the frame | Do not rely on a handler's result in the line after the signal ([MF2005](patterns.md#MF2005)) |
| Group order | A query's order is not a group's order | Do not rely on the order of `GetNodesInGroup` ([MF2006](patterns.md#MF2006)) |
| Spawn timing | An instantiated node exists at once; a spawned entity appears at the next sync point | Do not read a spawned object's state in the same frame unless you set it ([MF2007](patterns.md#MF2007)) |
| The first step of a clip | An `AnimationPlayer` with `Autoplay` had gone one step on at the first picture; an `Animator` shows the start first | On 2.0, call `Seek` with one step in the setup if it matters (`Game.Setup` of the sample does) |
| Asynchronous loads | A load finishes on another frame from run to run | Record and compare with `--sync-load` |
| Wall clock | `DateTime.Now` and stopwatch reads in gameplay differ every run | Use the `GameTime` the callbacks pass |
| 3D physics after a contact | 2.0 runs on Jolt: piles and thrown props end up elsewhere | Watch what the game decides (a goal reached, a door open), not where a crate stopped ([MF2010](patterns.md#MF2010)) |
| The display's scale | On a Retina display the pictures have twice the size; `verify` stops at the first one and names both sizes | Record and compare on the same display. Without the PNGs in the baseline's folder only values and events are compared |
| The time of a frame | 1.x rounded 1/60 s to a float, 2.0 has it as a double: after ten seconds a thing drawn between two physics steps is 0.0001 px off | `mfe upgrade verify` runs the game with `--float-delta`, which rounds as 1.x did ([MF2015](patterns.md#MF2015)) |
| Float sums | Parallel systems may add floats in another order | Compare with a tolerance, never exact equality |

## Tolerances

The comparison uses: positions 1e-4 (0.1 mm in 3D, a ten-thousandth of a pixel in 2D), rotations 1e-4 (a quaternion
component, or radians in 2D; about 0.01°), other floats 1e-5 relative, integers and strings exact, events in order and at most one tick later (a signal handler ran
within the physics step; a system reads the event after it), pictures by the
render tests' threshold (a channel may differ by 4, at most 0.5% of the pixels by more) on the same device. They live
in `BaselineTolerances` (`Tools/MainframeEngine.Cli/Upgrade/Baseline.cs`); each loosening is a reviewed change.

## Saves

2.0 must read the saves a 1.x build wrote. A player's `.mfsave` file is upgraded on their machine by the game's own
`SaveSchema` migrations, not by `mfe upgrade`. A save that stores node paths needs a migration that maps each path to
its entity; the entry for that is written with the 2.0 scene converter.
