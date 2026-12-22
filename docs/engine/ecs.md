# ECS

## Purpose

The data-oriented core that 2.0 moves the engine onto ([ECS migration](../proposals/ecs-migration.md)): entities are
handles, components are plain structs stored in contiguous 16 KB chunks, and code reads them as columns. This page
describes what is built. So far that is the storage core (phase 0, issue
[#356](https://github.com/Mainframe-Games/mainframe-engine/issues/356)); nothing in the engine uses it yet, and the node
tree is unchanged.

| Piece | Status |
|---|---|
| `World`, entities, archetypes, chunks, queries | built (this page) |
| `Commands` buffers and change ticks ([#357](https://github.com/Mainframe-Games/mainframe-engine/issues/357)) | not built |
| `[System]` generator, schedules, scheduler on `Jobs` ([#358](https://github.com/Mainframe-Games/mainframe-engine/issues/358)) | not built |
| Benchmarks against Friflo and Arch on the M5 ([#359](https://github.com/Mainframe-Games/mainframe-engine/issues/359)) | not run |
| Analyzers and NativeAOT gates ([#360](https://github.com/Mainframe-Games/mainframe-engine/issues/360)) | not built |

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

world.Get<Position>(ball).Value = Vector3.Zero;    // one entity, by handle
world.Add<Static>(ball);                           // structural: moves the entity to another archetype
world.Despawn(ball);
world.IsAlive(ball);                               // false, also after the index is reused
```

## Key types

| Type | File | What |
|---|---|---|
| `World` | `Src/Ecs/World.cs`, `World.Structure.cs` | Owns the entities and chunks: `Spawn`, `Despawn`, `Add`, `Remove`, `Get`, `Read`, `TryGet`, `Set`, `Has`, `IsAlive`, `Query<…>`, `QueryBuilder`, `TrimExcess`, `Dispose` |
| `Entity` | `Src/Ecs/Entity.cs` | A 64-bit handle: 32-bit index, 32-bit generation; `Entity.Null`, `Bits` / `FromBits` |
| `ComponentType<T>` | `Src/Ecs/ComponentType.cs` | A component type's `Id` (per process, by first use), `Size` and `IsTag` |
| `ITag` | `Src/Ecs/ComponentType.cs` | Marks a struct as a tag |
| `Query`, `QueryBuilder` | `Src/Ecs/Query.cs` | The entities with every component of one set and none of another, as chunks |
| `ChunkView` | `Src/Ecs/ChunkView.cs` | One chunk during iteration: `Count`, `Entities`, `Column<T>`, `ReadColumn<T>`, `TryGetColumn<T>`, `Has<T>` |
| `Archetype`, `Chunk` | `Src/Ecs/Archetype.cs` | Internal: the layout of one component set, and one 16 KB block of it |

## Storage

- **Components** are `unmanaged` structs: no object references, so a chunk is plain bytes. Large or managed data stays
  in a server table and the component holds a handle. A set of components that needs more than 16 KB per entity is
  refused with the component names.
- **An archetype** is one set of component types. An entity is in exactly one archetype; adding or removing a component
  moves its row to another one, copying the components both have. The archetype a move leads to is cached per
  component, so a repeated move looks nothing up.
- **A chunk** is 16 KB of native memory, aligned to 64 bytes, laid out as struct-of-arrays: the entity handles first,
  then one column per component, each aligned for its type. The capacity is whatever fits: 1,365 entities for one
  4-byte component, 512 for a 12-byte position and a 12-byte velocity.
- **Tags** (`ITag`) have no column and take no room. Because changing a tag moves the entity, state that flips often is
  a `bool` or bitmask field instead.
- **Chunks stay full.** A removed row is filled with the last row of the archetype's last chunk, so every chunk but the
  last is full and a loop over an archetype never meets a hole. An emptied chunk goes to the world's pool and is reused
  by any archetype (all chunks are the same size); `TrimExcess` frees the pool.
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

`foreach` visits the chunks that hold at least one entity. Row `i` of every column belongs to `chunk.Entities[i]`.
`Column<T>` throws when the chunk's entities have no `T` (name the component in the query, or use `TryGetColumn<T>`
for an optional one) and for a tag.

## Structural changes

`Spawn`, `Despawn`, `Add` of a new component and `Remove` move rows, which would invalidate the spans a loop holds. The
world therefore refuses them, with an `InvalidOperationException`, while any query is being iterated; the guard ends
when the `foreach` ends, including on `break` or an exception. Writing values (`Get`, `Set`, `Add` of a component the
entity already has, the column spans) is always allowed. Until `Commands` buffers land (#357), collect the changes
during the loop and apply them after it.

Structural changes belong to one thread. Reading and writing columns from jobs is safe as long as two jobs do not write
the same column of the same chunk; the scheduler (#358) will enforce that from each system's access set.

## Allocation

Steady-state use allocates nothing on the managed heap: iterating queries, `Get`/`Set`, spawning into existing
capacity, despawning, and moving between archetypes that already exist (`WorldTests.SteadyStateUseAllocatesNothing`).
What allocates, once: a new archetype, a new query, growth of the entity table, and a new chunk when the pool is empty
(a small object plus 16 KB of native memory).

## Tests

`Tests/MainframeEngine.Tests/Ecs/WorldTests.cs`: values read back, stale and foreign handles, archetype moves, chunk
size and tag layout, column alignment, compaction on despawn, query filters and caching, the structural-change guard,
disposal, 60,000 random changes checked against a dictionary model, and the 0-byte gate.

## Known limits

- No benchmarks yet. The M5 targets in the proposal are checked in #359.
- Component ids are assigned at first use, so they differ between runs; nothing may store one. The generator will
  register components in a fixed order when determinism needs it (#358).
- An entity can have at most 256 components.
- `Spawn` takes up to four components; more are added with `Add`. Bundles and prefab spawning come with #357 and
  phase 6.
