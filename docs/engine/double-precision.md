# Double precision

Time is counted in doubles, and there are vectors of doubles for places and distances that a float would round. What is drawn and simulated
stays in floats, close to the camera or to the middle of a [cell](transforms.md#cells), where a float is exact enough
([ADR 0457](../../memory/decisions/0457-time-and-far-places-are-doubles.md)).

## Time

| What | Type | |
|---|---|---|
| `ScheduleTime.Delta` | `double` | The seconds the running schedule advances by |
| `ScheduleTime.Elapsed` | `double` | The game's clock: the sum of those steps. It stands still while the game is paused |
| `ScheduleTime.Tick` | `ulong` | Which step it is, from 1 on |
| `SceneTree.GameSeconds`, `FixedSeconds` | `double` | The same clocks, for code outside a system |
| `GameTime.DeltaTime`, `EngineOptions.FixedDeltaTime` | `double` | The frame's own time |
| `Countdown`, `SceneTree.CreateTimer`, `DayCycle.TimeOfDay` and `DayLengthSeconds` | `double` | |

`FixedUpdate` has the clock of the fixed steps, every other schedule that of `Update`. `PostUpdate` and `Extract` also run while the game is paused: `Elapsed` and `Tick` then stay as they
were, though `Delta` is not 0.

A float clock that has run for three days steps by 16 ms, a whole frame. A double steps by half a microsecond after a hundred years.

```csharp
[System(Schedule.FixedUpdate)]
static void Move(ref LocalTransform place, in Velocity velocity, Res<ScheduleTime> time) =>
    place.Translation += velocity.Value * time.Value.Delta;        // Vector3 * double is a Vector3

[System]
static void Bob(ref LocalTransform place, in Bobbing bobbing, Res<ScheduleTime> time) =>
    place.Translation.Y = (float)Math.Sin(time.Value.Elapsed * bobbing.Speed);   // no counter of its own that drifts
```

- **`Vector2` and `Vector3` times or divided by a double** stay float vectors (`VectorDoubleOperators`): the number is rounded to a float first.
- **A plain `float` needs a cast:** `angle += speed * (float)time.Value.Delta`, or make the field a double.
- `SceneTree.TimeScale` is a float.

## Vectors

`Vector2D` and `Vector3D` have what `Vector2` and `Vector3` have: operators, `Dot`, `Cross`, `Length`, `Distance`, `Normalize`, `Lerp`, `Min`, `Max`, `Clamp` and `Abs`.
A float vector becomes one by itself; the way back rounds, so it is a cast: `(Vector3)place`.

They can be fields of a component: scenes save them to the last digit, `[Replicated]` sends them whole (and `Interpolate` blends them), and
edit mode shows and changes them.

## Places in the world

An entity's `LocalTransform` holds floats. With a `WorldCell` they count from the middle of a 64 m cube, so they are exact to micrometres up to 137 million km from the origin.
`WorldPosition` goes between the two:

```csharp
var ship = new WorldPosition(new Vector3D(4_000_000_000.5, 0, 12.25));   // which cell, and where in it
world.Spawn(new LocalTransform(ship.Offset), default(GlobalTransform), ship.Cell);

Vector3D metres = ship.ToVector3D();                                     // from the origin of the world
double far = WorldPosition.Distance(ship, station);
Vector3D way = WorldPosition.Difference(station, ship);                  // station - ship as doubles
ship += way * 0.5;
```

`new WorldPosition(…)` throws an `ArgumentOutOfRangeException` for a place that no cell reaches. `a - b` is a `Vector3`, exact where the two are near each other.

## What stays a float

- **Physics** (Jolt and Box2D): it simulates around [the cell of the player](../physics/physics.md), at a fixed step.
- **What the GPU gets**: positions are relative to the [render origin](../rendering/render-origin.md).
- **The inside of animations, particles and tweens**, which run for seconds: the delta is rounded where it goes in. A tween of a double goes through floats too, so move something far away by an offset.

## Tests

`DoubleVectorTests` (arithmetic, conversions, `WorldPosition` at 100 million km), `EntitySceneTests.DoublesComeBackToTheLastDigit`, `SceneTreeTests.TheClockOfTheGameIsTheSumOfItsSteps`,
`DayCycleTests.ALongDayPassesAtAnyFrameRate`.
