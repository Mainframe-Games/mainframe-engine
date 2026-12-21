# Keeping the game the same

An upgraded game must be the same game: the same inputs give the same pictures and the same values at every tick,
within stated tolerances. This page lists what makes a run differ between 1.3 and 2.0, and what to do about each on 1.3,
before the port. The commands that compare the two (`mfe upgrade baseline`, `mfe upgrade verify`) arrive with the 2.0
previews; this page gains their sections then.

## What 1.3 already gives

- **Seeded runs:** `--seed <n>` seeds `GameRandom`, so a run's random numbers repeat
  ([input replay](../../input/input-replay.md)).
- **Input replays:** `--record-input` writes a `.mfinput` file and `--replay-input` plays it back at the same ticks.
- **A fixed frame step:** `--fixed-fps 60` makes every frame one fixed tick, whatever the machine's speed.

A baseline is these three together: one recorded replay per scene, played with the same seed and step.

## Pitfalls

| What differs | Why | What to do on 1.3 |
|---|---|---|
| Random numbers | `Random.Shared` and `new Random()` give other numbers every run | Use `GameRandom` ([MF2001](patterns.md#MF2001)) |
| Update order | Nodes run in tree order and by `ProcessPriority`; systems run in schedule order | Note every type that relies on another running first ([MF2003](patterns.md#MF2003)) |
| Signals | A signal runs its handlers at once; a 2.0 event is read later in the frame | Do not rely on a handler's result in the line after the signal ([MF2005](patterns.md#MF2005)) |
| Group order | A query's order is not a group's order | Do not rely on the order of `GetNodesInGroup` ([MF2006](patterns.md#MF2006)) |
| Spawn timing | An instantiated node exists at once; a spawned entity appears at the next sync point | Do not read a spawned object's state in the same frame unless you set it ([MF2007](patterns.md#MF2007)) |
| Asynchronous loads | A load finishes on another frame from run to run | Record and compare with `--sync-load` |
| Wall clock | `DateTime.Now` and stopwatch reads in gameplay differ every run | Use the `GameTime` the callbacks pass |
| Float sums | Parallel systems may add floats in another order | Compare with a tolerance, never exact equality |

## Tolerances

The comparison will use: positions 0.1 mm, angles 0.01°, other floats 1e-5 relative, integers and strings exact, pictures
by the render tests' threshold on the same driver. Each loosening is a reviewed change.

## Saves

2.0 must read the saves a 1.x build wrote. A player's `.mfsave` file is upgraded on their machine by the game's own
`SaveSchema` migrations, not by `mfe upgrade`. A save that stores node paths needs a migration that maps each path to
its entity; the entry for that is written with the 2.0 scene converter.
