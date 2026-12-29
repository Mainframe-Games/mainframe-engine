# ECS

## Purpose

The data-oriented core that 2.0 moves the engine onto ([ECS migration](../proposals/ecs-migration.md)): entities are
handles, components are plain structs stored in contiguous chunks of 16 or 128 KB, and code reads them as columns. This page
describes what is built. So far that is the storage core, command buffers, change ticks, and systems with their
schedules (phase 0, issues [#356](https://github.com/Mainframe-Games/mainframe-engine/issues/356),
[#357](https://github.com/Mainframe-Games/mainframe-engine/issues/357) and
[#358](https://github.com/Mainframe-Games/mainframe-engine/issues/358)); the renderer keeps its mesh
instances in it ([Render world](../rendering/render-world.md)), and since phase 7 everything in a game is an entity in it.

| Piece | Status |
|---|---|
| `World`, entities, archetypes, chunks, queries | built (this page) |
| `Commands` buffers and change ticks | built (this page) |
| `[System]` generator, world resources, `Schedules` on a fixed job graph | built (this page, [Jobs](jobs.md)) |
| Transform components, the hierarchy index and parallel propagation ([#364](https://github.com/Mainframe-Games/mainframe-engine/issues/364)) | built ([Transforms in the ECS](transforms.md)) |
| Benchmarks against Friflo and Arch on the M5 ([#359](https://github.com/Mainframe-Games/mainframe-engine/issues/359)) | done: 2.0 keeps this ECS ([comparison](ecs-comparison.md)) |
| Analyzers, 0 B benchmarks and the NativeAOT smoke ([#360](https://github.com/Mainframe-Games/mainframe-engine/issues/360)) | built (this page) |

## From code

```csharp
using MainframeEngine.Ecs;

public struct Position { public Vector3 Value; }
public struct Velocity { public Vector3 Value; }
public struct Static : ITag;                       // a tag: a flag with no data

using var world = new World();
var ball = world.Spawn(new Position(), new Velocity { Value = Vector3.UnitX });

var moving = world.Query<Position, Velocity>();    // one object per filter: keep it in a field
foreach (var chunk in moving)
{
    var positions = chunk.Column<Position>();      // Span<Position>, for writing
    var velocities = chunk.ReadColumn<Velocity>(); // ReadOnlySpan<Velocity>
    for (var i = 0; i < chunk.Count; i++)
        positions[i].Value += velocities[i].Value * delta;
}

var commands = world.GetCommands();                // structural changes from inside a loop
foreach (var chunk in moving)
{
    if (!chunk.HasChanged<Position>(lastRun))      // skip chunks nobody wrote since this code last ran
        continue;
    for (var i = 0; i < chunk.Count; i++)
        commands.Add<Static>(chunk.Entities[i]);
}

world.ApplyCommands();                             // the sync point

world.Get<Position>(ball).Value = Vector3.Zero;    // one entity, by handle
world.Add<Static>(ball);                           // structural: moves the entity to another archetype
world.Despawn(ball);
world.IsAlive(ball);                               // false, also after the index is reused
```

## Key types

| Type | File | What |
|---|---|---|
| `World` | `Src/Ecs/World.cs`, `World.Structure.cs`, `World.Commands.cs` | Owns the entities and chunks: `Spawn`, `Despawn`, `Add`, `Remove`, `Get`, `Read`, `TryGet`, `Set`, `Has`, `IsAlive`, `Query<…>`, `QueryBuilder`, `GetCommands`, `CreateCommands`, `ApplyCommands`, `ChangeTick`, `AdvanceChangeTick`, `TrimExcess`, `Dispose` |
| `Commands` | `Src/Ecs/Commands.cs` | A buffer of structural changes: `Spawn`, `Despawn`, `Add`, `Remove`, `Apply`, `Clear` |
| `Entity` | `Src/Ecs/Entity.cs` | A 64-bit handle: 32-bit index, 32-bit generation; `Entity.Null`, `Bits` / `FromBits` |
| `ComponentType<T>` | `Src/Ecs/ComponentType.cs` | A component type's `Id` (per process, by first use), `Size` and `IsTag` |
| `ITag` | `Src/Ecs/ComponentType.cs` | Marks a struct as a tag |
| `Query`, `QueryBuilder` | `Src/Ecs/Query.cs` | The entities with every component of one set and none of another, as chunks |
| `ChunkView` | `Src/Ecs/ChunkView.cs` | One chunk during iteration: `Count`, `Entities`, `Column<T>`, `ReadColumn<T>`, `TryGetColumn<T>`, `Has<T>`, `HasChanged<T>`, `ChangeTick<T>` |
| `[System]`, `[With]`, `[Without]`, `[Changed]`, `[After]`, `[Before]`, `Schedule` | `Src/Ecs/Systems/SystemAttributes.cs` | Mark a static method as a system and say when and on what it runs |
| `Schedules` | `Src/Ecs/Systems/Schedules.cs` | A world's systems: `Add`, `Run(schedule)`, `Describe(schedule)`, `Count(schedule)` |
| `EcsSystem`, `SystemAccess` | `Src/Ecs/Systems/EcsSystem.cs` | One system and its declared access; what the generator emits |
| `Lookup<T>`, `LookupMut<T>` | `Src/Ecs/Systems/Lookup.cs` | A system's access to a component of other entities than the one it runs on |
| `Res<T>`, `ResMut<T>` | `Src/Ecs/Systems/Resources.cs` | A system's access to a world resource; `World.SetResource`, `Resource<T>`, `HasResource<T>` |
| `EventReader<T>`, `EventWriter<T>`, `EventCursor<T>` | `Src/Ecs/Systems/Events.cs` | [Events](#events) in a system, and outside with `World.SendEvent` and `ReadEvents` |
| `ResourceHandle<T>` | `Src/Ecs/ResourceHandle.cs` | A `Resource` (a curve, …) as a component can hold it: `ResourceHandle.Of(resource)`, `Value`, `ResourceHandle.Release(resource)` |
| `Archetype`, `Chunk` | `Src/Ecs/Archetype.cs` | Internal: the layout of one component set, and one 16 or 128 KB block of it |

## Storage

- **Components** are `unmanaged` structs: no object references, so a chunk is plain bytes. Large or managed data stays
  in a server table and the component holds a handle; for a `Resource` that is `ResourceHandle<T>`, which keeps it in memory until it is
  released ([ADR 0336](../../memory/decisions/0336-path-followers-and-resource-handles.md)). A set of components that needs more than 16 KB per entity is
  refused with the component names.
- **An archetype** is one set of component types. An entity is in exactly one archetype; adding or removing a component
  moves its row to another one, copying the components both have. The archetype a move leads to is cached per
  component, so a repeated move looks nothing up.
- **A chunk** is a block of native memory, aligned to 64 bytes, laid out as struct-of-arrays: the entity handles first,
  then one column per component, each aligned for its type.
- **Two chunk sizes.** An archetype's first eight chunks are 16 KB, the ones after them 128 KB. A loop over many entities
  needs long columns: on an M5, 1M entities in 16 KB chunks took about 50% longer than in 128 KB ones
  ([ECS comparison](ecs-comparison.md)). Small archetypes keep small chunks, so a world with many of them wastes little. The
  capacity is whatever fits: 1,365 entities with one 4-byte component in 16 KB, about eight times as many in 128 KB.
- **Tags** (`ITag`) have no column and take no room. Because changing a tag moves the entity, state that flips often is
  a `bool` or bitmask field instead.
- **Chunks stay full.** A removed row is filled with the last row of the archetype's last chunk, so every chunk but the
  last is full and a loop over an archetype never meets a hole. An emptied chunk goes to the world's pool and is reused
  by any archetype, at the same size; `TrimExcess` frees the pool.
- **Groups** (internal, used by the [render world](../rendering/render-world.md#areas)). `World.SetGroup` moves an
  entity to chunks that hold only its group: an archetype object of its own with the same components, which queries find like any
  other. An entity in a group cannot gain or lose components. A spare group and a spare small chunk are kept, so an entity that travels
  from group to group allocates nothing.
- **Handles.** The world keeps one record per entity index: its chunk, its row and its generation. A despawn raises the
  generation and puts the index on a free list, so an old handle fails `IsAlive`, and `Get` on it throws, even after
  the index is reused.
- **Chunk memory is native.** Dispose the world. A world that is collected without being disposed frees its chunks in
  its finalizer.

## Queries

A query matches archetypes, not entities: it keeps the list of archetypes that have all of its `With` components and
none of its `Without` ones, and extends the list when the world gets a new archetype. `world.Query<A, B>()` returns the
same object for the same filter in any order, without allocating after the first call. `QueryBuilder` adds exclusions
and more than four components: `world.QueryBuilder().With<Position>().Without<Static>().Build()`.

`foreach` blocks structural changes until it ends, which costs a very tight loop written inside it about 15% on an M5.
Systems do not pay that; elsewhere, put such a loop in a method of its own that takes the spans.

`foreach` visits the chunks that hold at least one entity. Row `i` of every column belongs to `chunk.Entities[i]`.
`Column<T>` throws when the chunk's entities have no `T` (name the component in the query, or use `TryGetColumn<T>`
for an optional one) and for a tag.

## Structural changes

`Spawn`, `Despawn`, `Add` of a new component and `Remove` move rows, which would invalidate the spans a loop holds. The
world therefore refuses them, with an `InvalidOperationException`, while any query is being iterated; the guard ends
when the `foreach` ends, including on `break` or an exception. Writing values (`Get`, `Set`, `Add` of a component the
entity already has, the column spans) is always allowed. Inside a loop, record the change in a command buffer.

Structural changes belong to one thread. Reading and writing columns from jobs is safe as long as two jobs do not write
the same column of the same chunk; the scheduler (#358) will enforce that from each system's access set.

## Commands

A `Commands` buffer records spawns, despawns, adds and removes as bytes and makes them later, in the order recorded.
Recording is allowed at any time, including while queries are iterated; applying is a structural change and is refused
during iteration, so a loop never sees a chunk move.

- **Buffers.** `world.GetCommands(thread)` returns the world's buffer for a thread index: 0 for the main thread, a
  job's thread index inside a job, so no two threads write one buffer. `world.ApplyCommands()` is the sync point: it
  applies those buffers, thread 0 first. `world.CreateCommands()` makes a separate buffer that only its own `Apply`
  applies, for code that needs its own order. Get the buffer for a new thread index on the main thread first.
- **Spawns return their handle at once.** `commands.Spawn(...)` reserves the entity index when it is recorded, so the
  handle can go into later commands and into components (a child storing its parent) before the entity exists. The
  entity is not alive until the buffer is applied. Reserving is the one world operation that is safe from any thread.
  A spawn's components are applied together: the entity goes straight to its final archetype.
- **Dead targets are skipped.** A command whose entity is no longer alive when it is applied does nothing, so two
  systems may despawn the same entity. Removing a component the entity does not have does nothing either.
- **`Clear`** drops the recorded commands and gives back the indices their spawns reserved.
- **A throwing command empties the buffer.** The commands before it were made; none is applied twice.

## Prefabs

A `Prefab` is a set of entities to spawn copies of: a tree, or everything in a world. Build it with the ordinary calls, capture it,
and spawn it in any world ([ADR 0330](../../memory/decisions/0330-prefabs-captured-from-a-world.md)).

```csharp
using var workshop = new World();
var tank = workshop.Spawn(LocalTransform.Identity, default(GlobalTransform), new Health { Value = 100 });
workshop.Spawn(new LocalTransform(Vector3.UnitY), default(GlobalTransform), new Parent(tank));
var prefab = Prefab.Capture(workshop, tank);              // the entity and everything attached to it

var one = world.Spawn(prefab, new LocalTransform(place)); // the root, at a place of its own
world.Spawn(prefab, places, roots);                       // many at once
commands.Spawn(prefab, new LocalTransform(place));        // from a system, at the next sync point; a LocalTransform2D for one on the canvas

var block = Prefab.Capture(blockWorld);                   // a part of a level, with any number of roots
world.Spawn(block, new WorldCell(12, 0, 3));              // added to the cell of everything in it
world.Despawn(world.Query<Enemy>());                      // the other way: all that match, by chunk
```

- **Components are kept by column**, one part per set of components, and copied into chunks in blocks. 100,000 entities with
  transforms, a cell and a parent take a few milliseconds, whether they are one copy or many (`PrefabBenchmarks`).
- **Copies refer to themselves.** A `Parent` in a copy names the copy's own entity. So does an `Entity` field of any component that
  implements `IEntityReferences`; one that does not keeps the handle it had. A handle to something outside the prefab becomes null.
- **A prefab never changes** and does not keep the world it came from.
- **From a file**: a [scene of entities](../assets/entity-scenes.md) loads as a prefab with names for its entities.
- What a captured root is attached to is left out; attach a copy with `Add(copy, new Parent(…))`.

## Change ticks

The world has a clock, `ChangeTick`, starting at 1, and every chunk stores one tick per column: the clock's value at
the last write to that column in that chunk. Ticks are `ulong`, so they never wrap. A system keeps the tick of its previous run and asks
`chunk.HasChanged<T>(lastRun)` to skip chunks nobody wrote since.

```csharp
var since = _lastRun;                  // 0 the first time: everything counts as changed
foreach (var chunk in query)
{
    if (!chunk.HasChanged<LocalTransform>(since))
        continue;
    // …
}

_lastRun = world.ChangeTick;
world.AdvanceChangeTick();             // after each system, so a later write is newer than _lastRun
```

- **What stamps a column:** `chunk.Column<T>()` and `TryGetColumn<T>()`, `world.Get<T>()`, `Set`, `Add` (also when it
  only overwrites), and a command's write when it is applied. Asking for a column for writing counts as a write,
  whether or not anything is then written.
- **What does not:** `ReadColumn<T>()`, `world.Read<T>()`, `TryGet`, `Has`. Read through these, or every reader marks
  the data changed.
- **Rows count as changes.** A row added to a chunk, or moved into a freed row by a despawn or an archetype move,
  stamps every column of that chunk: its data at some row is new.
- **Granularity is the chunk**, not the entity: one write marks up to 128 KB of rows as changed. Readers that need the
  exact entities compare values.
- The clock is 32 bits and comparisons survive its wrap, as long as a system runs at least once every 2 billion ticks.
  The scheduler (#358) will advance it after each system; until then, the caller does.

## Systems

A system is a static method marked `[System]` in a `partial` class. Its parameters say what it touches, and the
generator (`MainframeEngine.Generators/SystemGenerator.cs`) turns it into an `EcsSystem` nested in the class
(`IntegrateSystem` for `Integrate`) with the chunk loop written out, and gives the class `AddSystems(Schedules)`.

```csharp
public static partial class MovementSystems
{
    [System(Schedule.FixedUpdate)]
    [Without(typeof(Frozen))]
    static void Integrate(ref Position position, in Velocity velocity, Res<FixedTime> time) =>
        position.Value += velocity.Value * time.Value.Delta;

    [System(Schedule.FixedUpdate), After(typeof(MovementSystems), nameof(Integrate))]
    static void Reap(Entity entity, in Health health, Commands commands)
    {
        if (health.Value <= 0)
            commands.Despawn(entity);
    }
}

var schedules = new Schedules(world);
MovementSystems.AddSystems(schedules);
world.SetResource(new FixedTime { Delta = 1f / 60f });
schedules.Run(Schedule.FixedUpdate);   // the host calls this once per fixed tick
```

| Parameter | Meaning |
|---|---|
| `ref T` | writes component `T` (the column is marked changed) |
| `in T` | reads component `T` |
| `Entity` | the row's entity |
| `Span<T>`, `ReadOnlySpan<T>`, `ReadOnlySpan<Entity>` | whole columns: the method is called once per chunk instead of once per entity |
| `Res<T>`, `ResMut<T>` | reads or writes the world resource `T` |
| `Lookup<T>`, `LookupMut<T>` | reads or writes component `T` of [other entities](#other-entities) |
| `EventReader<T>`, `EventWriter<T>` | reads the events `T` sent since the system last ran, or sends some ([Events](#events)) |
| `Commands` | the system's own command buffer, applied at the next sync point |
| `World` | everything, structural changes too: the system [runs alone](#the-whole-world) |

| Attribute | Meaning |
|---|---|
| `[System(schedule)]` | the schedule; `Update` when left out |
| `[With(typeof(A), …)]` | only entities that also have these components or tags |
| `[Without(typeof(A), …)]` | not entities with any of these |
| `[Changed(typeof(A), …)]` | skips a chunk unless one of these was written since the system last ran |
| `[After(typeof(C), nameof(C.M))]`, `[Before(…)]` | order against another system of the same schedule |

A system with no component parameter and no `[With]` runs once per run (a spawner, a timer). A method the generator
cannot turn into a system is a build error that says what to change: MFG013 for the method (not static, class not
partial, `ref` mixed with `Span`, a component taken twice, two systems with one name) and MFG014 for a parameter (a
struct with references, a tag, a type a system cannot take).

Resources are one value per world for data that belongs to no entity: `world.SetResource(value)`,
`world.Resource<T>()` (by reference), `world.HasResource<T>()`. A system that needs a resource the world does not have
throws when its schedule runs, naming the resource. Resources may be classes; components may not. The engine sets some itself, such as
`InputState` and [`CanvasView`](../2d/sprites-of-entities.md#camera).

Hand-written systems subclass `EcsSystem` (`Name`, `Schedule`, `Describe(SystemAccess)`, optional `Bind(World)`,
`Execute(ChunkView)`) and are added with `schedules.Add`. `Describe` must declare everything `Execute` touches: the
scheduler trusts it.

### Other entities

What a system reads of another entity than the one it runs on, such as a target, a parent, or one of the scene's by name, comes from a `Lookup<T>`
([ADR 0391](../../memory/decisions/0391-systems-look-up-other-entities.md)):

```csharp
[System]
static void Aim(ref LocalTransform place, in Turret turret, Lookup<GlobalTransform> places)
{
    if (places.TryGet(turret.Target, out var target)) // false when it is gone
        place.Rotation = Facing(place.Translation, target.Translation);
}
```

- It does not pick entities: `Aim` runs on turrets, whether they have a `GlobalTransform` or not.
- `lookup[entity]` throws for an entity that is gone or has no `T`; `Has` and `TryGet` do not.
- `LookupMut<T>` writes. The system then runs on one thread, so prefer a `Lookup<T>` in a system that runs on the entities that are written.
- A system cannot take the `T` it writes as a `Lookup<T>` too (MFG013), because another thread may be writing it. It takes `Entity` and a `LookupMut<T>` instead.

### The whole world

For what needs more than parameters can say, such as baking the ground of a level again or saving, a system takes the `World`
([ADR 0392](../../memory/decisions/0392-a-system-can-take-the-world.md)):

```csharp
[System]
static void Rebuild(World world, EventReader<WallMoved> moved)
{
    foreach (ref readonly var it in moved)
        GroundBaker.Bake(world, it.Level, out _);
}
```

- It runs alone, on the calling thread, once. The commands of the systems before it are applied, and it can spawn, despawn, query and bake at once.
- It takes resources, events and `Commands` besides, but no components, `Lookup`, `[With]` or `[Without]` (MFG013).
- Every such system is a sync point where all workers wait, also in a frame in which it does nothing. So a game has a few of them, not one for each thing.

### Analyzer rules

Errors, reported while typing and in the build (`MainframeEngine.Generators`):

| Id | What | Why |
|---|---|---|
| MFG013, MFG014 | a method or parameter that cannot be a system | above; for a component with a reference in it, the message names the field |
| MFG015 | a lambda in a system (a `[System]` method or `EcsSystem.Execute`) that captures a variable or `this` | it allocates on every call; a lambda that captures nothing is allocated once |
| MFG016 | a struct with `ITag` and a field | tags store no data, so the value would be lost |
| MFG017 | a `[Component]` that a scene file cannot hold | [Scenes of entities](../assets/entity-scenes.md#components); the message says what to change |

A component with a reference in it (a string, an array, a class) also fails to compile wherever it reaches the world
outside a system (`Spawn`, `Add`, `Query`: CS8377), because components are `unmanaged`. MFG015 does not see a local
function passed as a delegate.

### Events

What happened, as opposed to what is, goes from system to system as an event: any type, usually a small struct.

```csharp
public readonly record struct Hit(Entity Target, float Damage);

[System(Schedule.FixedUpdate)]
static void Shoot(in Gun gun, EventWriter<Hit> hits) { ... hits.Send(new Hit(target, gun.Damage)); }

[System]
static void Sparks(EventReader<Hit> hits, Commands commands)
{
    foreach (ref readonly var hit in hits) ...
}
```

- **Each system sees each event once**, whichever schedule it and the sender run in: a frame with no physics step loses none for a `FixedUpdate` system, and one with three does not repeat them
  ([ADR 0352](../../memory/decisions/0352-events-with-a-cursor-per-system.md)).
- A reader that runs after the writer sees the event in the same run of the schedule, else the next time it runs. Use `[After]` where that matters.
- Every entity of a system with component parameters sees the same events. When the system had no entities to run on, the events of that run are over for it.
- A system with an `EventWriter` runs on one thread, as one with `Commands` does, so events have the same order every time.
- Events are kept until every reader has seen them, and dropped at once when nothing reads their type. Adding a system starts its reading.

The engine sends `ContactBegan`, `ContactEnded`, `TriggerEntered` and `TriggerExited` ([Physics](../physics/physics.md#contacts-and-triggers-of-entities)).

Outside systems, `world.SendEvent(new Hit(...))` sends, and `world.ReadEvents<Hit>()` gives an `EventCursor<Hit>` whose `Read()` returns the events since the last call. Dispose the cursor when done.

## Schedules

`Schedules` holds a world's systems in four schedules, which the host runs in this order: `FixedUpdate` (0 or more
times a frame), `Update`, `PostUpdate`, `Extract`. Each schedule is planned once, when it first runs after a system
was added:

1. The systems are sorted by name, then moved as little as `[After]` and `[Before]` require. A circle, or a name that
   is not in the schedule, is an error.
2. Each system waits for the earlier systems it conflicts with or must follow. Two systems conflict when one writes a
   component or resource the other reads or writes, or when both record commands. A `[Changed]` component counts as
   read.
3. Where a system must run after one that records commands, the schedule gets a **sync point** in between: everything
   before it finishes and the commands recorded so far are applied. A conflict alone does not add one, so a system that
   needs to see another's spawns has to say `[After]`. Commands are always applied by the end of `Run`.

`schedules.Describe(schedule)` returns the plan as text: one line per system with what it waits for after `<-`, and
`-- sync` at each sync point.

The systems between two sync points are one fixed job graph (`JobGraph`, [Jobs](jobs.md#scheduler)) that is replayed
every run: a system starts as soon as the systems it waits for have finished, and is split on the job workers into runs
of rows, four per thread. The unit is a 16 KB chunk or an eighth of a 128 KB one (claiming them one by one cost a cheap
system more than its work), so a per-chunk system can get a large chunk in pieces.
A system that records commands or writes a resource runs its chunks in order on one thread instead, so the entities it
spawns and the resource it leaves behind do not depend on thread timing. Rows cannot move between sync points. At a
sync point the command buffers are applied in system order.

Every system runs at a change tick of its own, in plan order, and what it writes is stamped with it. A `[Changed]`
system therefore sees everything written since its last run, also by systems that run after it, and never its own
writes.

The plan depends only on names and declared access, and nothing depends on which thread ran what, so a run gives the
same world on any number of workers: `SchedulesTests.SchedulerIsDeterministicAcrossWorkerCounts` runs 600 frames of
six systems (spawning, despawning, integrating) at 0, 1 and 9 workers and compares entity handles, row order and
every value.

When a system throws, the systems that wait for it do not run, the others finish, the commands recorded since the last
sync point are dropped, and the exception is rethrown from `Run`.

### In a scene tree

`tree.Schedules` holds the systems of `tree.World` and `SceneTree.Tick` runs them, so a game adds its systems once: in its
[setup](project-and-gamehost.md#a-game-of-systems):

```csharp
MovementSystems.AddSystems(game.Schedules);
```

| Schedule | When in the tick |
|---|---|
| `FixedUpdate` | in every physics step, before the physics servers |
| `Update` | once a frame, after timers and tweens, before deferred calls |
| `PostUpdate` | after those; ends with the global transforms ([Transforms](transforms.md#propagation)) |
| `Extract` | last, before the renderer reads the world |

The world has these resources from the start:

| Resource | What a system does with it |
|---|---|
| `ScheduleTime` | `Res`: `Delta`, the seconds the running schedule advances by, `Elapsed`, the game's clock, and `Tick`; [in doubles](double-precision.md#time) |
| `InputState` | `Res`: the [input actions](project-and-gamehost.md#input-actions). "Just pressed" is true for one frame in `Update` and for one step in `FixedUpdate`. `ResMut` to set the `MouseMode` |
| `SceneView`, `CanvasView` | `Res`: the ray, or the place on the canvas, [under the mouse](#input), and where the camera is |
| `PhysicsDirectSpaceState3D`, `PhysicsDirectSpaceState2D` | `ResMut`: [rays and other queries](../physics/physics.md#queries) against the bodies of the tree's root |
| `NearbyEntities`, `NearbyEntities2D` | `Res`: [which entities are near a place](nearby-entities.md) |
| `SettingsScreen` | `ResMut`: `Open` shows the engine's settings menu, and tells whether it is open ([the settings menu](../ui/ui-of-entities.md#the-settings-menu)) |
| `ServerRegistry` | `ResMut`: the engine's servers, for what has no resource of its own, such as the volume of a bus: `servers.Value.Get<AudioServer>()`, null without one |
| `GamePause` | `ResMut`: `Paused` stops `FixedUpdate` and `Update`, not `PostUpdate` ([a pause menu](../ui/ui-of-entities.md#a-pause-menu)) |
| `SceneEnvironment` | `ResMut`: the sky, the fog and the other settings of the [environment](../rendering/camera-and-environment-of-entities.md#environment); null while there is none |
| `DebugLines` | `ResMut`: lines in the 3D world for this frame, as `Root.DebugLines` |
| `UiPages` | `ResMut`: the values of the [UI pages](../ui/ui-of-entities.md) |
| `LabelTexts` | `ResMut`: what [labels](../ui/labels-of-entities.md#text-from-systems) and markers say that is made up at run time |
| `SpineFigures` | `Res`: the skeletons and animation states of [Spine characters](../2d/spine.md#more-of-spine) |
| `SceneEntities` | `Res`: the entities of the current [scene](../assets/entity-scenes.md) by name |
| `NextScene` | `ResMut`: `Path` goes to [another scene](../assets/entity-scenes.md#changing-scenes), `WithLoadingScreen` behind the loading screen |
| `GameExit` | `ResMut`: `Quit()` ends the game after the frame |

```csharp
[System(Schedule.FixedUpdate)]
[With(typeof(Player))]
static void Jump(ref BodyVelocity3D velocity, Res<InputState> input)
{
    if (input.Value.IsActionJustPressed("jump"))
        velocity.Linear.Y = 5f;
}
```

#### Input

`InputState` tells what is held, also when a UI took the click. What the player pressed for the game comes as an event, `ActionInput`, once no UI has taken it
([ADR 0373](../../memory/decisions/0373-systems-see-actions-and-cast-rays.md)):

```csharp
[System]
static void Shoot(EventReader<ActionInput> input, Res<SceneView> view, ResMut<PhysicsDirectSpaceState3D> space, EventWriter<Hit> hits)
{
    foreach (ref readonly var it in input)
    {
        if (it.Action != s_fire || !it.Pressed)
            continue;
        var (from, direction) = view.Value.RayThrough(it.Position);
        if (space.Value.RayCast(from, from + direction * 100f, out var hit))
            hits.Send(new Hit(hit.Entity, 10f));
    }
}
```

- An event has the name of the action, whether it was pressed or released, where the mouse was, and with `ByMouse` whether a mouse button did it: only then the player means that place. Name every button in the [input map](project-and-gamehost.md#input-actions); then players can rebind it.
- `view.Value.TryPointAt(position, out var point)` goes the other way: where something in the world is in the window, for a selection box or aim assistance.
- In 2D, `Res<CanvasView>` has `ToCanvas(it.Position)`.
- None come while the tree is paused. A pause menu's system reads `InputState`.
- `SceneView` shows the last frame, as the player saw it.
- Take the physics as `ResMut`, also to ask it only: then no two systems ask it at once.

A menu that has the player choose a key asks the resource [`InputRebinding`](../input/cameras-and-input.md). Neither the UI nor the game sees what is pressed:

```csharp
[System(Schedule.PostUpdate)] // goes on while the game is paused
static void Rebind(ResMut<InputRebinding> rebinding, ResMut<ControlsMenu> menu, Res<InputState> input)
{
    if (rebinding.Value.TryTake(out var result, out var binding) && result == InputRebindingResult.Captured)
        input.Value.Map.Rebind(menu.Value.Action, InputDeviceClass.KeyboardMouse, binding);
}

rebinding.Value.Begin(InputDeviceClass.KeyboardMouse); // when the player clicks the button
```

`SceneEnvironment` is one the game sets itself ([Camera and environment of entities](../rendering/camera-and-environment-of-entities.md)). `FixedUpdate` and `Update` stand still while the tree is
paused. Where entities are: [Transforms in the ECS](transforms.md).

### Countdowns

`Countdown` times out every so many seconds, or once:

```csharp
Countdowns.AddSystems(tree.Schedules);                         // counts in Update
world.Spawn(new Countdown(0.5), new Turret());                // new Countdown(3, oneShot: true) stops after the first

[System(Schedule.Update)]
static void Fire(in Countdown countdown, ref Turret turret) { if (countdown.TimedOut) turret.Shots++; }
```

Steps that add up to the time but for their rounding are the time: 90 steps of 1/60 s end one of 1.5 s.

`TimedOut` is true for one step, so every system that runs once a frame sees each timeout once, whether it runs before the count or after it. An
entity has one `Countdown`; for a second one, or one on the fixed tick, put it in a field of a component of the game and call
`Advance(delta)` from a system.

What else has entities: [sounds](../audio/audio.md#emitters-as-entities), [paths](../navigation/navigation.md#paths-of-entities) and
[avoidance](../navigation/navigation.md#avoidance-of-entities), [followers](../navigation/paths.md#pathfollower3d).

## Allocation

Steady-state use allocates nothing on the managed heap: iterating queries, `Get`/`Set`, spawning into existing
capacity, despawning, moving between archetypes that already exist (`WorldTests.SteadyStateUseAllocatesNothing`), and
recording and applying commands once a buffer has reached its working size
(`CommandsTests.RecordingAndApplyingAllocateNothingOnceWarm`), and running schedules
(`SchedulesTests.ASteadyFrameAllocatesNothing`: 600 frames on three workers, the workers' allocations counted).
What allocates, once: a new archetype, a new query, growth of the entity table, and a new chunk when the pool is empty
(a small object plus its native memory).

## Tests

`Tests/MainframeEngine.Tests/Ecs/WorldTests.cs`: values read back, stale and foreign handles, archetype moves, chunk
size and tag layout, column alignment, compaction on despawn, query filters and caching, the structural-change guard,
disposal, 60,000 random changes checked against a dictionary model, and the 0-byte gate.

`Tests/MainframeEngine.Tests/Ecs/CommandsTests.cs`: nothing happens before the sync point, order, handles stored before
they are alive, dead targets, recording during iteration with applying refused, buffer order by thread, `Clear`, spawns
recorded on eight threads at once, which calls stamp a column, rows arriving and moving, skipping unchanged chunks, and
the 0-byte gate.

`Tests/MainframeEngine.Tests/Ecs/SchedulesTests.cs`: generated systems over their entities (per entity, per chunk and
with no query), the plan and its sync points, four writers of one component never inside at once over 200 frames, `[Before]` and
`[After]`, circles and unknown names, `[Changed]` (also with a writer that runs later in the schedule), commands, a failing system, a missing
resource, determinism across worker counts, and the 0-byte gate. `SystemGeneratorTests.cs`: the emitted source
compiles without warnings, and twelve kinds of method that cannot be a system each report MFG013 or MFG014.

`Tests/MainframeEngine.Tests/Ecs/PrefabTests.cs`: copies whole and referring to themselves over many chunks, cells, commands,
despawning by query, and the 0-byte gate.

`EcsAnalyzerTests.cs`: MFG015 and MFG016. CI's `bench-allocations` holds `EcsBenchmarks` (100,000 entities, 1,000 spawns
and despawns through commands, 40 systems) and the job graph at 0 B. `build/template-smoke.sh` gives its game three
generated systems and checks what they left behind; CI's `native-aot` job runs them compiled by ILC on three systems.

## Known limits

- The M5 targets in the proposal are checked in #359. Until then the ECS entries in `baseline.json` have a mean of 0,
  which `just bench` does not compare.
- A system with little work (under roughly 10,000 entities of simple maths) runs slower with workers than without: waking
  them costs more than the work. Measured on a 4-core cloud machine; to be tuned on the M5.
- Component ids are assigned at first use, so they differ between runs; nothing may store one. The plan does not
  depend on them.
- Two systems that conflict without an `[After]` run in name order, so renaming a system can change the order.
- A `ref T` system marks every chunk it visits as changed, whether or not it changed a value.
- `[System]` methods must be in a top-level, non-generic partial class or struct.
- An entity can have at most 256 components.
- `Spawn` takes up to five components; more are added with `Add`. Bundles, and prefabs in files, come in phase 6.
- A component with an `Entity` field that does not implement `IEntityReferences` is copied by prefabs without a warning.
- `World.GetCommands(thread)` buffers are applied by thread index, and which thread runs which chunk of a job is not
  fixed, so entities spawned from hand-rolled parallel jobs can get different indices from run to run. Systems do not
  have this problem: each has its own buffer and records in chunk order.
- There is no per-entity change or "added" filter, and no event for a removed component.
