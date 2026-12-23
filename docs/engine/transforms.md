# Transforms in the ECS

## Purpose

Where entities are, relative to each other and in the world: the components game code writes, the index of which entity hangs
from which, and the pass that works out world positions on all cores. Part of phase 2 of the
[ECS migration](../proposals/ecs-migration.md) (issue [#364](https://github.com/Mainframe-Games/mainframe-engine/issues/364),
[ADR 0328](../../memory/decisions/0328-transform-propagation.md)). A `Node3D` or `Node2D`
has an entity with the same transform ([below](#nodes)).

## From code

```csharp
using MainframeEngine.Ecs;

var tank = world.Spawn(new LocalTransform(new Vector3(10, 0, 0)), default(GlobalTransform));
var turret = world.Spawn(new LocalTransform(new Vector3(0, 2, 0)), default(GlobalTransform), new Parent(tank));

world.Get<LocalTransform>(tank).Translation.X += 1;      // the turret follows
schedules.Run(Schedule.PostUpdate);                      // ends by working out the global transforms
var muzzle = world.Read<GlobalTransform>(turret).Translation;

world.Get<Parent>(turret).Value = otherTank;             // attach it elsewhere
world.Remove<Parent>(turret);                            // or to nothing
foreach (var child in world.Hierarchy.ChildrenOf(tank))  // as of the last PostUpdate
    …
world.Hierarchy.Despawn(tank);                           // with everything attached to it
```

## Key types

| Type | File | What |
|---|---|---|
| `LocalTransform` | `Src/Ecs/Transforms/TransformComponents.cs` | 40 bytes: translation, rotation, scale, relative to the parent. `default` has a scale of zero; use a constructor or `Identity` |
| `GlobalTransform` | same | 48 bytes: a 3×4 matrix stored by rows. `Translation`, `ToTransform3D()`, `From(…)`, `*` |
| `Parent` | same | The entity this one hangs from |
| `LocalTransform2D`, `GlobalTransform2D` | `Src/Ecs/Transforms/TransformComponents2D.cs` | The same for [2D](#2d) |
| `Hierarchy` | `Src/Ecs/Transforms/Hierarchy.cs` | `world.Hierarchy`: `ChildrenOf`, `Despawn`, `Update`, `Count`, `Depth` |
| `World.PropagateTransforms` | `Src/Ecs/World.cs` | The pass itself, for a world without `Schedules` |
| `WorldCell`, `WorldPosition` | `Src/Ecs/Transforms/WorldPosition.cs` | Places in a world of any size, in [cells](#cells) |
| `Node3D.Entity`, `Node2D.Entity`, `SceneTree.NodeOf` | `Src/Scene/Node3D.cs`, `Node2D.cs`, `SceneTree.Ecs.cs` | From a node to its entity and back |
| `NodeEntities` | `Src/Scene/NodeEntities.cs` | Internal: keeps nodes and their entities the same |
| `TransformPropagation` | `Src/Ecs/Transforms/TransformPropagation.cs` | Internal: the pass and its jobs |

## Hierarchy

`Parent` is the only thing to write. There is no `Children` component: the list of children has any length, which a component
cannot have, and two copies of one fact can disagree. `Hierarchy` works the other direction out.

- **Slots.** Every entity with a parent or children has a slot in the index. Slots are ordered level by level, roots first, and
  siblings are neighbours. The descendants of any run of neighbours are therefore one run on every level below.
- **When it is built again.** Only when an entity was attached, detached or despawned, or its `Parent` has a new value. That
  goes over the whole index. Spawning and despawning entities without a parent or children does not cause it, and neither does
  writing the same parent again.
- **Rows that move.** A slot points at the entity's transforms in their chunks. When rows moved, only the slots of the entities
  in chunks that got rows are pointed at their new place.
- **A dead parent counts as none.** The child stays and is placed as a root is. `Hierarchy.Despawn` takes the whole tree.
- **A circle is an error**, thrown by the next propagation, which names an entity in it.
- **An entity without both transforms** can still be a parent; its children are placed as roots are.

`ChildrenOf` answers as of the last `Update`, which the end of `PostUpdate` does, so systems may call it from any thread.

## Propagation

`Schedules.Run(Schedule.PostUpdate)` ends with it, after the systems and their commands, so systems in `Extract` and everything
after them see where things ended up. Three jobs run in order:

1. **Entities without a parent**, one job per chunk, skipping chunks whose `LocalTransform` nobody wrote.
2. **The top of the trees**, on one thread, down to the level the trees are cut at. That is normally the roots, so there is
   nothing to do; it is lower when one tree holds much of the whole.
3. **The trees**, about 2,048 entities per job. A job takes a run of slots and goes down all their levels by itself, so no job
   waits for others between levels.

An entity is worked out when its chunk's `LocalTransform` column was written or its parent's global transform changed. The
result is compared with what is there: only a different one is stored, passed on to children, and marks the chunk's
`GlobalTransform` column changed. Below 2,048 entities to do, everything runs on the calling thread.

A `GlobalTransform` written directly on an entity without a parent stays until its `LocalTransform` column is written again, and
its children follow it. That is for poses that are only for drawing.

An entity with a moving [body](../physics/physics.md#bodies-of-entities) is placed between its last two physics steps instead of at its
`LocalTransform`, in every frame, and its children with it.

Products are never fused into multiply-adds, so every processor gives the same bits, and the result does not depend on the
number of workers. Nothing is allocated in steady state, also when the index is built again at the same size.

On the M5 (10 cores), with 100,000 entities in trees of 100 that all moved: 0.17 to 0.18 ms, 0.52 ms on one thread. With one tree or
nothing moved: 2 µs. With one entity attached elsewhere, which builds the index again: 1.9 ms
(`TransformBenchmarks`, `just bench`).

## 2D

`LocalTransform2D` (translation in pixels, rotation and skew in radians, scale) and `GlobalTransform2D` (a `Transform2D`) work as the
3D ones do, in the same index and the same pass, with the same `Parent`. An entity under one of the other kind is placed as a root
is, as a `Node2D` under a `Node3D` is. An entity has the transforms of one kind; if it has both, only the 3D ones count once it
has a parent or children.

## Cells

A float steps by 4 mm at 50 km, so a position that far out cannot be one float vector. With a `WorldCell` component, an entity's
transforms are relative to the middle of a 64 m cube of the world ([World coordinates](../proposals/world-coordinates.md),
[ADR 0323](../../memory/decisions/0323-world-coordinates.md)).

```csharp
var ship = world.Spawn(new LocalTransform(new Vector3(3, 0, 0)), default(GlobalTransform), new WorldCell(15_000, 0, -200));
world.Get<LocalTransform>(ship).Translation += velocity * dt;   // as anywhere else

var position = new WorldPosition(world.Read<WorldCell>(ship), world.Read<GlobalTransform>(ship).Translation);
Vector3 toShip = position - cameraPosition;                     // exact to micrometres, however far out both are
```

- **The propagation keeps offsets small.** An entity without a parent that is more than 40 m from the middle of its cell goes to the
  one it is in: its `WorldCell` and `LocalTransform` change, the place does not. The next border is 72 m back, so walking along one
  changes nothing.
- **A tree has the cell of its root**, copied to every entity in it that has the component; writing the cell of an attached entity
  has no effect. Transforms in a tree are never converted between cells.
- **An entity without the component is in cell (0, 0, 0)** and stays there, however far it goes. 2D has no cells.
- **`WorldPosition`** is a cell and an offset for code to pass around. `a - b` and `a.RelativeTo(cell)` give a `Vector3`; there is no
  conversion that does not name an origin.
- **Nodes** are relative to `World3D.OriginCell`, which is (0, 0, 0) unless a game sets it before it places nodes far out. They do not
  change cells by themselves. `Node3D.GlobalWorldPosition` has the cell too.

The renderer draws nodes far from the origin without jitter ([render origin](../rendering/render-origin.md)). It draws nodes only, and
so does not read the cells of entities yet.

## Nodes

`tree.World` is the ECS world beside a scene tree. The first use makes it, and from then on every `Node3D` in the tree has an
entity with a `LocalTransform`, a `GlobalTransform` and, under another `Node3D`, a `Parent` (ADR 0329). A `Node2D` has the 2D ones,
and no `Parent` while it is `TopLevel`. A game that never uses it
pays nothing.

```csharp
tree.World.Add(crate.Entity, new Velocity { Value = Vector3.UnitX });   // a system now moves the node
var flame = tree.World.Spawn(new LocalTransform(Vector3.UnitY), default(GlobalTransform), new Parent(torch.Entity));
```

- **Before and after every schedule** the two are made the same: a transform set on the node goes to its entity, one a system wrote
  goes to the node, with everything that follows from setting it there (children, `OnTransformChanged`, the renderer, a physics
  body counts it as moved). When both were written, the node's counts. Outside schedules, write to the node.
- **Only what was written is visited:** nodes that were set, and the rows of chunks a system wrote.
- **A node's global transform is right at any time**, as before. The entity's is as of the last `PostUpdate`, and then has the same
  bits. The exception is a matrix assigned to `Node2D.Transform`: the node keeps it as it is, the entity gets its parts, and the two
  differ by rounding.
- **The entity goes when the node leaves the tree.** Entities attached to it stay, as ones without a parent.

## Limitations and future work

- Systems must not add, free or move nodes: they run on several threads, and the world refuses new entities meanwhile.

- Attaching or detaching one entity builds the whole index again.
- `Commands` cannot despawn a tree yet; call `Hierarchy.Despawn` between schedules.
- Entities without a node are not drawn yet.

## See also

- [ECS](ecs.md): the storage, change ticks and schedules under this
- [Render world](../rendering/render-world.md): what draws from global transforms
