# What is near a place

## Purpose

What an enemy sees, whom an explosion hurts, the closest pickup: questions about the entities around a place. `NearbyEntities` answers them for a system in under a
microsecond each, also among 100,000 entities that all move, without a physics body for any of them ([ADR 0408](../../memory/decisions/0408-one-grid-for-what-is-near.md),
[#446](https://github.com/Mainframe-Games/mainframe-engine/issues/446)).

## From a game

Give the entities that are to be found a `Findable`, with the layers they are on. Systems take the resource `NearbyEntities`:

```csharp
world.Spawn(new LocalTransform(place), new Findable(Layers.Player), new Player());

[System(Schedule.FixedUpdate)]
static void Look(ref Guard guard, in LocalTransform transform, Entity self, Res<NearbyEntities> nearby) =>
    guard.Target = nearby.Value.TryFindNearest(transform.Translation, 20f, out var found, Layers.Player, except: self) ? found.Entity : Entity.Null;

[System(Schedule.FixedUpdate)]
static void Explode(in Explosion explosion, in LocalTransform transform, Res<NearbyEntities> nearby, EventWriter<Hurt> hurt)
{
    foreach (var hit in nearby.Value.FindInRadius(transform.Translation, explosion.Radius, Layers.Living))
        hurt.Send(new Hurt(hit.Entity, explosion.Damage / (1f + hit.DistanceSquared)));
}
```

| Question | 3D: `NearbyEntities` | 2D: `NearbyEntities2D` |
|---|---|---|
| All within a distance | `FindInRadius(center, radius, layers)` | the same |
| All in a box | `FindInBox(min, max, layers)` | `FindInRect(min, max, layers)` |
| The nearest few, nearest first | `FindNearest(center, radius, found, layers, except)`; `found` is a span, such as `stackalloc NearbyEntity[8]` | the same |
| The nearest one | `TryFindNearest(center, radius, out var found, layers, except)` | the same |

- An entity with a `LocalTransform` is in the 3D one, one with a `LocalTransform2D` in the 2D one. It is a point there: a query does not know how large things are.
- **When.** The scene tree fills both before the systems of each `FixedUpdate`. All systems of the step see where things were when it began, whatever order they run
  in. Systems of `Update` see the last step's. An entity with a `Parent` is where the last frame drew it.
- An entity that was despawned since then is still found. `Lookup<T>.TryGet` says no to it, and `Commands` ignore it.
- Positions are world coordinates, as the physics has them: metres from the middle of `World3D.OriginCell` ([Transforms › Cells](transforms.md#cells)).
- What a query finds is in the same order in every run and on any number of workers. `FindNearest` puts two that are as far away in the order of their handles.
- Any number of systems may ask at once: `Res<NearbyEntities>`, not `ResMut`. Nothing allocates.
- A world without a scene tree, or a test: `world.SetResource(new NearbyEntities())`, and `Rebuild(world)` when things have moved.

### Or the physics?

| Ask the grid | Ask the physics |
|---|---|
| Many askers, or many that have no body | How far a ray gets, what a shape touches |
| By distance or in a box, as points | By the real shape and size |
| Perception, area damage, flocking, "closest" | Line of sight, landing, sweeps, areas that tell who came in |

A guard that must also see its target asks both: the grid for who is near, then one ray.

### Cell size

`CellSize` (8 m, 128 px) is best near the radius that most queries have. It changes only the speed. A query with a much larger radius than a cell looks at every entity instead,
which is right when it finds many of them anyway.

## How it works

`SpatialGrid` (`Src/Ecs/Nearby/SpatialGrid.cs`) is a uniform hash grid, built from nothing each time:

- **Build.** The items' cells give buckets; a counting sort puts the items in order of bucket, positions and layers in one array, handles in another. From 8,192 items
  on it runs on the job workers: each block of 4,096 items is dealt into 64 ranges of buckets, then each range is sorted on its own. Both steps keep the
  order of the items, so the result does not depend on the number of workers.
- **Rows.** A cell's bucket is a hash of its Y and Z, plus X. The cells of a row along X are therefore next to each other in memory, and a query reads one run of items per
  row. An item of another row in the same bucket is told by its own cell.
- **Nearest** goes outwards in rings of cells, and stops when the next ring is farther away than the farthest item it would keep.
- **Bounds.** The build notes the cells that have items at all, so a flat world costs no rows above and below, and 2D is the same grid with Z 0.
- A query over more cells than there are items goes through the items.
- Distances are added up in a fixed order, not with SIMD sums, so every processor finds the same.

[Avoidance](../navigation/navigation.md#rules-of-avoidance) uses the same class with a grid of its own: it needs the agents after the step has moved them, by number, and filters by
priority.

## Measured

100,000 entities on a square kilometre, 0 B (`NearbyBenchmarks`), on an M5 with 10 cores (2026-12-25), against the targets of #446:

| | Measured | Target |
|---|---|---|
| Building the grid, all workers | 0.23 ms | at most 0.5 ms |
| 1,000 questions on one thread: all within 8 m (20 entities) | 0.11 ms | at most 0.2 ms |
| 1,000 questions on one thread: the nearest 8 within 20 m | 0.15 ms | |

## Testing

`NearbyEntitiesTests`: every kind of query against a look at each entity in turn (few and many entities, sparse, dense, layers), in 3D and 2D; the same order on 0, 1 and 7 workers; places
that are not numbers or very far away; cells of the world and parents; a system in a scene tree; 0 B.
