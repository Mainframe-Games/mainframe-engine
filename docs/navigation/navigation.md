# Navigation (grid A*, point graphs, navigation meshes, maps, agents)

Characters find their way over ground that is made of entities: navigation meshes, grids and tile maps, in 2D and 3D. A `PathAgent2D` or
`PathAgent3D` follows a path over it, `AvoidanceAgent2D` keeps a crowd apart (ORCA), and `GroundBaker` makes the ground from the walls of a level.
The pathfinders below it, `AStarGrid2D` and the point graphs `AStar2D`/`AStar3D`, are plain classes that work without a tree. The names and
defaults are mostly Godot 4's. Queries, agents and avoidance allocate nothing and give the same result on every run.

![Visible Navigation in the editor: a grid with its walls, and the paths of its agents](../images/editor-navigation.png)

## Types

| Type | File (`MainframeEngine/Src/Navigation/`) | Role |
|---|---|---|
| `AStarGrid2D`, `GridSearch` | `AStarGrid2D.cs`, `AStarGrid2D.Jps.cs`, `GridSearch.cs` | The grid pathfinder (A*, jump point search) and its search scratch |
| `AStar2D`, `AStar3D`, `PointGraph` | `AStar2D.cs`, `AStar3D.cs`, `PointGraph.cs` | Point-graph A* (waypoints) |
| `WalkableArea2D`, `WalkableArea3D`, `WalkableGrid2D`, `WalkableGrid3D`, `WalkableTiles2D`, `PathLink2D` | `Entities/WalkableComponents.cs` | [Ground of entities](#ground-of-entities): meshes, grids, tile maps and links |
| `GroundBaker`, `GridBake` | `Baking/GroundBaker.cs`, `Entities/WalkableComponents.cs` | [Baking from entities](#baking-from-entities) |
| `PathAgent2D`, `PathAgent3D` | `Entities/PathAgentComponents.cs` | [Following a path](#paths-of-entities) |
| `AvoidanceAgent2D`, `AvoidanceVelocity2D`, `AvoidanceObstacle2D` | `Avoidance/AvoidanceComponents2D.cs` | [Avoidance](#avoidance-of-entities) |
| `NavigationGridData` | `NavigationGridData.cs` | The cells of a grid, as a resource; doors are changed in it |
| `NavigationPolygon`, `NavigationMesh` | `Polygons/NavigationPolygon.cs`, `Meshes3D/NavigationMesh.cs` | The navigation meshes in 2D and 3D, as resources, with the settings of their bake |
| `NavigationServer2D`, `NavigationMap2D`; `NavigationServer3D`, `NavigationMap3D` | `NavigationServer2D.cs`, `NavigationMap2D.cs`, … | The servers and maps: sync, queries, post-processing (`GridLineOfSight`) |
| `NavigationPathQuery2D`, `NavigationPath2D`; `NavigationPathQuery3D`, `NavigationPath3D` | `NavigationTypes.cs`, `NavigationPath2D.cs`, `NavigationPath3D.cs` | A query, and its reusable result |
| `NavigationPathRequest`, `NavigationQueryWorkers` | `NavigationQueryWorkers.cs` | An async query's handle; the server's lanes |
| `NavigationDebugColors`, enums | `NavigationDebugDraw.cs`, `NavigationTypes.cs` | Debug draw colours; `GridDiagonalMode`, `GridHeuristic`, `GridPathStatus`, `NavigationPathPostprocessing` |

Inside: `MapPart` and its kinds (`MapParts.cs`) are what a map is made of; `Orca2D` and `AvoidanceSimulation2D` (`Avoidance/`) are the ORCA solver (an RVO2 2.0
port, Apache-2.0, `LICENSE-RVO2.txt`) and each map's step; `NavMesh2D` and `NavMeshSearch` (`Polygons/`) are the 2D map's mesh and its search;
`NavigationPolygonBuilder`, `PolygonPartition` and `NavigationPolygonBaker2D` turn outlines into convex polygons; `ObstructionOutlines`, `TriangleSoup` and
`TileMapWalls` (`Baking/`) read shapes, meshes and tiles; `RecastBaker` and `DetourMesh3D` (`Meshes3D/`) are the only DotRecast callers. Navigation never calls Box2D
or Jolt: bakes read colliders as components.

## `AStarGrid2D`

```csharp
var grid = new AStarGrid2D { Region = new Rect2I(0, 0, 64, 32), CellSize = new Vector2(16),
    DiagonalMode = GridDiagonalMode.OnlyIfNoObstacles, DefaultComputeHeuristic = GridHeuristic.Octile,
    DefaultEstimateHeuristic = GridHeuristic.Octile };
grid.Update();                                   // allocates storage + scratch; queries after it allocate nothing
grid.FillSolidRegion(new Rect2I(10, 0, 1, 24));
grid.SetPointWeightScale(new Vector2I(4, 4), 3f);
Span<Vector2I> path = stackalloc Vector2I[256];
var status = grid.GetIdPath(new Vector2I(1, 1), new Vector2I(60, 30), path, out var count, allowPartialPath: true);
```

- **Layout.** `Region` (cells, at most 2048² = `MaxCells`), `CellSize`, `Offset` (cell (0, 0)'s corner).
  `GetPointPosition(id)` is the cell **centre** (`Offset + (id + 0.5) · CellSize`), `GetPointAt(position)` its inverse.
  Only `Region` marks the grid dirty (`IsDirty`); `Update()` reallocates and clears the cells only when the region
  changed. Cells and queries throw on a dirty grid.
- **Cells.** `SetPointSolid`, `IsPointSolid`, `SetPointWeightScale` (≥ 0; weights are stored once one differs from 1),
  `FillSolidRegion`, `FillWeightScaleRegion` (clipped), `ClearCells`, `Clear` (empty region); `SolidCount`,
  `WeightedCount`, and `Version` (bumped by every change). Solidity is a `ulong` bitset.
- **Diagonal modes** (Godot's): `Always` (even between two solid cells), `AtLeastOneWalkable`, `OnlyIfNoObstacles` (no
  corner cutting), `Never` (4-way). **Heuristics:** Euclidean, Manhattan, Octile, Chebyshev, in cells, used as step cost
  (`DefaultComputeHeuristic`, times the entered cell's weight) and estimate (`DefaultEstimateHeuristic`).
  `ComputeCost`/`EstimateCost` are virtual (Godot's `_compute_cost`/`_estimate_cost`); the built-in fast path applies
  when the instance is exactly an `AStarGrid2D`.
- **Results.** `GetIdPath`/`GetPointPath` into spans return a `GridPathStatus`: `Found`; `Partial` (with
  `allowPartialPath`, the path to the visited cell with the lowest estimate, then the lowest cost — Godot's rule; also
  when `MaxSearchNodes` stops the search); `NotFound`; `InvalidPoint` (start solid or outside, target outside);
  `BufferTooSmall` (`count` is the size needed). A solid target is `NotFound` at once without partial paths. Allocating
  overloads return arrays (tools, tests).
- **Jump point search** (`JumpingEnabled`) for every diagonal mode, with the pruning rules of the matching PathFinding.js
  variants; every step still passes the same legality check as A*. Like Godot it **ignores weight scales**. Its paths
  list every cell (Godot returns only jump points). A failed JPS search with partial paths reruns plain A* for the
  partial result. JPS is much faster in mazes and slower on open fields (see Benchmarks), so it is opt-in.
- **Memory.** Per cell: g, h, parent, a stamp and a heap slot (≈ 24 bytes, plus a bit of solidity and 4 bytes of weight
  once weighted). Each query bumps a stamp instead of clearing arrays; stamps clear only when the counter wraps.
- **Determinism.** Only `+`, `*` and `MathF.Sqrt` on floats; ties break by f, then h, then the lower cell index;
  neighbours expand right, down, left, up, then the diagonals. A golden maze locks the A* and JPS paths.

## `AStar2D` and `AStar3D`

Godot's point graphs: `AddPoint(id, position, weightScale)` (also moves an existing point), `RemovePoint`,
`ConnectPoints(a, b, bidirectional = true)`, `DisconnectPoints`, `ArePointsConnected`, `SetPointDisabled`,
`GetClosestPoint(position, includeDisabled)` (the lowest id among equally close points), `GetClosestPositionInSegment`,
`ReserveSpace`, `GetAvailablePointId`, `GetPointConnections`, and the same span/array `GetIdPath`/`GetPointPath` with
`GridPathStatus`. Step cost: the distance times the entered point's weight; estimate: the distance (both virtual).
Storage is a `Dictionary<long, int>` from id to a dense slot plus slot arrays (`PointGraph`, positions as `Vector3`
with z = 0 in 2D; distances in scalar code so every CPU agrees). Adding points allocates, queries do not.

## `NavigationServer2D` and maps

```csharp
var map = NavigationServer2D.For(tree).GetMap(viewport.World2D);
var path = new NavigationPath2D();                     // reuse it: grows, never shrinks
map.QueryPath(new NavigationPathQuery2D(start, target), path);
foreach (var point in path.Points) { /* ... */ }
```

- The engine registers the servers right after the physics servers (their fixed step runs after the physics step), and so
  does `HeadlessHost` (dedicated servers run agents). `EngineOptions.DebugNavigation` starts the debug draw on.
- One `NavigationMap2D` per `World2D`, one `NavigationMap3D` per `World3D`. Entities are on the map of the tree's root viewport.
- **Sync points.** Changes to the ground are gathered after each fixed step, or in `Process` on frames without one (a
  paused tree). A sync that changed anything bumps `IterationId`. Every query of a tick sees the same map. `ForceSync()` applies changes now.
- **Query.** A grid that contains the start answers first: the first one on the query's layers. A start in a solid cell moves to the nearest
  walkable cell within 2 cells. A target outside the grid or in a solid cell gives the path to the closest reachable cell (`Partial`) when `AllowPartialPath`.
  Points start at the start and end at the target when it was reached (else the last cell's centre); `Cells` holds the cell
  behind each point, `OwnerEntities` the entity of its ground. Without such a grid the [mesh](#navigation-meshes-g39) answers.
  `GetClosestPoint(point, layers)` snaps a point onto walkable ground.
- **Post-processing** (Godot's enum names): `CorridorFunnel` pulls strings, from each kept cell to the farthest cell
  still in line of sight, an exact integer walk that applies the diagonal mode where the line passes a cell corner and
  never crosses a cell heavier than the path cells it replaces; `EdgeCentered` keeps the corners; `None` every cell.
- **Debug draw** (`DebugDrawEnabled`) into the viewport's `DebugLines`, in `NavigationDebugColors` (static, settable): each grid's outline, cell lines, solid cells
  (outline and cross) and weighted cells (dashed); of meshes the inner edges (faint), borders, edge connections and links (faded while one joins nothing); each agent's
  path, next point and target; obstacles, and avoiding agents with a quarter second of their safe velocity. Culled to the view; a view
  of more than 32 768 cells of one grid draws its outline only. Allocation-free. In a 2D game (a root viewport without a 3D camera) debug lines draw over the
  canvas ([Canvas](../2d/canvas.md#debug-lines)).

## Ground, agents and baking

### Ground of entities

What agents walk on is entities with a component that holds a resource ([ADR 0366](../../memory/decisions/0366-ground-of-entities-on-the-navigation-map.md)):

```csharp
world.Spawn(new LocalTransform2D(island), new WalkableArea2D(ResourceHandle.Of(islandMesh)));
world.Spawn(new LocalTransform2D(shore), new PathLink2D(start: Vector2.Zero, end: new Vector2(220, 0)));   // a ferry
world.Spawn(new LocalTransform2D(cellar), new WalkableGrid2D(ResourceHandle.Of(cellarCells), cellSize: new Vector2(32)));
```

| Component | Ground |
|---|---|
| `WalkableArea2D`, `WalkableArea3D` | a `NavigationPolygon` or `NavigationMesh`, turned and scaled with the entity |
| `WalkableGrid2D`, `WalkableGrid3D` | a `NavigationGridData` with cell (0, 0) at the entity; neither turned nor scaled |
| `WalkableTiles2D` | on the entity of the [`TileLayer`](../2d/tile-maps.md#entities): the used cells of its map, followed as they are painted, with the rules of the [tile map source](#tile-map-source) |
| `PathLink2D` | two points relative to the entity |

- **One map.** All ground of a world is on one map: areas that touch are connected, and links join areas that do not.
- **Changes apply at the next fixed step**, whatever changed: a transform, a field, `Enabled`, the mesh, a spawn or a despawn. Agents then look for new paths, in 3D only those that a
  [change may matter to](#ground-in-tiles). Ground
  that stays as it is costs a comparison each step and no memory.
- **Doors.** `cells.SetCellSolid(cell, solid)` and `SetCellWeight` of the `NavigationGridData` change a grid; `grid.CellAt(origin, point)` and `CenterOf` convert. Grids that
  share the resource share the change, also those of a scene that was spawned twice: give each a copy of its own where that matters.
- **Whose ground.** `OwnerEntities` of a path names the entity at each point. `map.IsLinkConnected(entity)` tells whether both ends of a link found ground.
- Entities are on the map of the tree's root viewport. One with a `Parent` is where its global transform is, which is from the end of the last frame.

### Baking from entities

`GroundBaker.Bake` works out from the walls of a level where agents can go ([ADR 0367](../../memory/decisions/0367-baking-ground-from-components.md)):

```csharp
var mesh = new NavigationPolygon { BakingRect = new Rect2(0, 0, 2000, 1200), AgentRadius = 12f };
var island = world.Spawn(new LocalTransform2D(place), new WalkableArea2D(ResourceHandle.Of(mesh)));
// ... walls with a Body2D and a Collider2D ...
if (!GroundBaker.Bake(world, island, out var error, from: world.Query<Wall>()))
    Log.Warning(error);
```

- **What is read.** Without `from`, an area reads what is attached to its entity, and a grid reads every static body of the world. With a query, both
  read its entities and what is attached to them. Put a tag on the level's walls and query for it.
- **What is a wall:** a `Body2D` or `Body3D` in the `Static` mode with its collider, and a `TileLayer` that collides, on the layers of the mask. Areas also take what is drawn, as their
  resource says (`ParsedGeometryType`): a `Drawing` of a `PolygonDrawing`, a `MeshInstance`. An `AvoidanceObstacle2D` with `CutsGround` cuts its `Outline` out of an area.
- **Settings** of an area are those of its `NavigationPolygon` or `NavigationMesh`. Those of a grid (mask, agent radius, in 3D the height and climb) are in a `GridBake` beside it.
- **The result** goes into the resource, for all who share it, and is on the map from the next fixed step. Doors that were opened in a grid's cells are baked over.
- **When.** At any time on the world's thread, also before the first step, as neither physics nor the global transforms are asked. It allocates, so not every frame.
- **A cell of a grid** is solid when a wall overlaps its rectangle, grown by `AgentRadius` and shrunk by 0.1 px (1 mm in 3D), so a wall that only touches its edge
  leaves it walkable. In 3D the box is from `AgentMaxClimb` (0.25 m) to `AgentHeight` (1.5 m) above the grid: the floor, low steps and what is overhead do not block.

### Paths of entities

`PathAgent2D` makes an entity of the tree's [ECS world](../engine/ecs.md#in-a-scene-tree) follow a path, and `PathAgent3D` does it in metres
([ADR 0337](../../memory/decisions/0337-path-finding-for-entities-in-the-navigation-step.md)):

```csharp
world.Spawn(new LocalTransform2D(place), new PathAgent2D(target: there));

[System(Schedule.FixedUpdate)]
static void Walk(ref LocalTransform2D transform, in PathAgent2D agent, Res<ScheduleTime> time)
{
    if (agent.State == PathAgentState.Following)
        transform.Translation = transform.Translation.MoveToward(agent.Next, 120f * time.Value.Delta);
}
```

- **Settings** and their defaults in 2D / 3D: `Target`; `PathDesiredDistance` (20 px / 1 m: how near a point counts as passed), `TargetDesiredDistance`
  (10 px / 1 m: how near is there), `PathMaxDistance` (100 px / 5 m), `TargetRepathDistance` (0), `Layers` (1), `Postprocessing` (`CorridorFunnel`).
- **`HeightOffset`** (3D) is how far the entity's origin is above the ground: distances are measured from the origin lowered by it, and `Next` is raised by it, so
  a capsule steers level and climbs ramps and stairs.
- **A new path** comes with a target that moved more than `TargetRepathDistance`, a changed map, or a push farther than `PathMaxDistance` off the path. Otherwise an
  agent costs a comparison.
- **`Next`** is the point to move towards, and where the entity stands when there is nowhere to go. It is worked out after each fixed step's map
  sync and read in the next `FixedUpdate`, so a new target takes effect one tick later.
- **`State`** tells how it goes: `Following`, `Arrived`, `Ended` (at the end of a path that does not reach the target),
  `NoPath` (tried again when the map changes) and `Idle` (not `Active`, or not seen yet).
- **The path** is `NavigationServer2D.PathOf(agent)` (`NavigationServer3D` in 3D), with `agent.PathIndex` the point it heads for. On a link the
  agent heads straight for the far end, and `agent.Link` is the entity of a [`PathLink2D`](#ground-of-entities) while it does, for a game that wants to jump.
- **Jobs.** Paths are searched and followed on the job workers, with the same result on any number of them. A map change makes every agent
  on it search in the same tick (in 3D, a [tile](#ground-in-tiles) only those whose way leads over it): raise `TargetRepathDistance` for moving targets, and change the map in one go.
- With avoidance: write the velocity towards `Next` to [`AvoidanceVelocity2D.Preferred`](#avoidance-of-entities) and move with `Safe`.
- Entities are on the map of the tree's root viewport. One with a `Parent` navigates from its global transform.

## Grids

A `WalkableGrid2D` lays the cells of a `NavigationGridData` out from its entity: cell (x, y) covers `origin + (x, y) · CellSize` to `+ CellSize`. It is searched by an
`AStarGrid2D` with the component's `DiagonalMode` (`OnlyIfNoObstacles`: a body cannot squeeze between two diagonal wall corners), `Heuristic` (`Octile`, exact for 8-way
grids) and `Jumping`.

**`NavigationGridData`** (inline or `.mfres`): `Region`, `Solid` (`rle1:` + base64 of LEB128 runs alternating walkable
and solid cells, row-major, walkable first), `Weights` (`rle1:` + base64 of skip/run/float32 triples), `BakedFrom`,
`SolidCount`, `WeightedCount`. A 256 × 256 grid is a handful of lines. Corrupt data or a region
mismatch logs a warning and leaves the grid walkable. Cells that code changed are written when the resource is saved.

### Tile map source

`WalkableTiles2D` reads the `TileMap` of the [`TileLayer`](../2d/tile-maps.md#entities) on its entity:

- **Layout.** `TileSize` is the cell size, and grid cell (x, y) is map cell (x, y). The layer's rotation and scale are ignored.
- **Cells.** A used cell is solid when its tile has collision on the tile set's physics layer `PhysicsLayer`, or when
  its bool custom data `SolidData` (default `"solid"`; absent is fine) is true. The float custom data
  `WeightData` (default: none) gives the weight scale of walkable cells; a tile that leaves it unset weighs 1.
  Empty cells are walkable.
- **Live.** The map is read again after it changed, at most once per sync, so agents repath on the next tick: a click that adds a wall in the Demo reroutes the
  chaser. The re-read is O(used cells) into a reused list and allocates nothing once warm.
- **Errors** leave the grid all walkable with a warning: a non-square `TileShape`, a missing physics layer, `SolidData` that is not `Bool`, `WeightData` that is missing or not `Float`,
  a used rectangle over `AStarGrid2D.MaxCells`.
- One layer per grid: a level whose blocking tiles span several layers puts them on one (the Demo's "Walls" holds stone and water).

## Avoidance (G3.7)

ORCA (optimal reciprocal collision avoidance; van den Berg et al. 2011): each avoiding agent
gets the velocity closest to the one it wants that keeps its radius clear of every neighbour and obstacle for a time
horizon, assuming its neighbours do their half. The solver is a C# port of RVO2 2.0's 2D one (Godot uses the same
library), kept with its Apache-2.0 notice ([Third-party notices](../../THIRD_PARTY_NOTICES.md#rvo2-library)). There is no avoidance in 3D yet.

### Avoidance of entities

An entity with an `AvoidanceAgent2D` and an `AvoidanceVelocity2D` makes way for the others ([ADR 0335](../../memory/decisions/0335-avoidance-on-workers-entities-in-the-same-crowd.md)):

```csharp
world.Spawn(new LocalTransform2D(place), new AvoidanceAgent2D(radius: 4f, maxSpeed: 120f) { NeighborDistance = 60f },
    default(AvoidanceVelocity2D), new Goal { Value = there });

[System(Schedule.FixedUpdate)]
static void Walk(ref LocalTransform2D transform, ref AvoidanceVelocity2D velocity, in Goal goal, Res<ScheduleTime> time)
{
    transform.Translation += velocity.Safe * time.Value.Delta;                               // worked out after the last tick
    velocity.Preferred = (goal.Value - transform.Translation).LimitLength(120f);              // for this one
}
```

- `AvoidanceAgent2D`: `Radius` and `MaxSpeed`, always given; `NeighborDistance` (500 px), `MaxNeighbors` (10), `TimeHorizonAgents` (1 s), `TimeHorizonObstacles`
  (0.5 s; ORCA's obstacle lines divide by it, so 0.01 s is the floor), `Layers` and `Mask` (1), `Priority` (1).
- `Preferred` holds until it is written again. Zero stands still, and still makes way.
- `AvoidanceObstacle2D` is a round obstacle. For a wall, set `Outline` to a `NavigationPolygon`: each of its outlines keeps agents out (either winding), turned and scaled with the entity.
  A radius of 0 leaves the wall only.
- Entities are on the map of the tree's root viewport. One with a `Parent` avoids from its `GlobalTransform2D`, which is from the end of the
  last frame.

### Rules of avoidance

- **Timing.** The server's fixed step, after the physics step and the map sync, works out every agent's `Safe` from the positions then. Systems read it in the next
  `FixedUpdate`. Frames without a fixed step (a paused tree) compute nothing.
- **Neighbours.** Other avoiding agents and round obstacles within `NeighborDistance` (centre to centre) whose layers
  meet the agent's mask, the `MaxNeighbors` nearest. An agent ignores agents of lower `Priority`, which then
  take the whole avoidance on themselves; equal priorities share it half and half (ORCA's reciprocity). A neighbour that
  does not avoid back (an obstacle, a mask that misses, lower priority) is avoided in full.
- **Obstacles** change no path: block the grid's cells too, or cut the area (`CutsGround`), where a path must go round one. ORCA is local: an agent sent dead on
  into a flat face stops at it; paths go round walls, avoidance keeps bodies off each other and off corners. An agent inside an outline ignores it.
  A round obstacle that moves is predicted with its `Velocity`; an outline is not.
- **Symmetry.** Two agents exactly head-on only slow down in plain ORCA (RVO2's examples add random noise). Here an
  exactly collinear, approaching relative velocity tilts 1 % to the left of the line between them: the same rule seen
  from both sides, so they pass on the same side, deterministically.
- **Neighbour search** goes through a [`SpatialGrid`](../engine/nearby-entities.md#how-it-works) of the map's `AvoidanceSimulation2D` (cells of 4 × the largest
  radius, at least 8 px), nearest first. Polygon edges are culled by each polygon's bounds, then RVO2's rules (edges seen from outside within
  `TimeHorizonObstacles × MaxSpeed + Radius`, nearest first).
- **Jobs.** From 384 bodies on, the step solves them on the job workers ([Jobs](../engine/jobs.md)); gathering stays on the main thread.
- **Determinism and memory.** An agent reads only what was gathered, so the number of workers changes nothing; neighbours
  sort by distance, then number; dot and cross products are scalar code (no SIMD reductions), and coincident agents are
  moved apart by number before RVO2 would divide by zero. Every buffer belongs to the map and only grows: a steady crowd
  allocates nothing.

## Navigation meshes (G3.9)

A `WalkableArea2D` puts the convex polygons of its `NavigationPolygon` on the map ([ADR 0261](../../memory/decisions/0261-navigation-meshes-2d.md)); polygons that
share an edge are connected, inside an area and across areas; `PathLink2D`s join points the polygons do not (jumps, ladders, teleporters).

- **`NavigationPolygon`** (a `Resource`, inline or `.mfres`): `Vertices` and `Polygons` (convex, indices; either winding)
  are the mesh; `Outlines` (an outline inside another is a hole), `BakingRect` (clips the outlines, or is the traversable
  area when there are none), `AgentRadius` (10 px), `CellSize` (1 px: the bake's vertex grid), `ParsedGeometryType`
  (`MeshInstances` = drawn polygons, `StaticColliders`, `Both`) and `ParsedCollisionMask` are the bake's input.
  `MakePolygonsFromOutlines()` partitions the outlines alone; `SetMesh`, `AddPolygon`, `AddOutline`, `Clear`, `Version`.
- **The bake**: the traversable outlines shrunk by the agent radius, minus the obstructions grown by it, in the area's local space. Circles and capsules are 24-sided
  polygons. Clipper2 on an integer grid with miter joins, then holes bridged
  into the outer ring, exact ear clipping and Hertel–Mehlhorn merging: the same polygons on every run and CPU.
- **Costs.** `EnterCost` (0) is added when a path enters an area from another one, `TravelCost` (1) multiplies distance inside it. `ConnectsEdges` lets an area join its neighbours.
- **The map's mesh** is rebuilt at a sync after any change. Vertices are welded on `NavigationMap2D.CellSize` (1 px), exact shared
  edges connect, free edges of different areas within `EdgeConnectionMargin` (1 px) that run against each other connect
  over their overlap, and each end of a link attaches to the closest polygon within `LinkConnectionRadius` (4 px). A uniform grid of polygon bounds
  finds polygons. The rebuild reuses its buffers: 0 B once warm. `PolygonCount`.
- **Queries.** The start and target snap
  to the closest point of a polygon on the query's layers. A* over polygons with Godot's cost model: entry points are
  the closest point of each portal to the previous entry, cost the distance times the area's `TravelCost`, plus
  `EnterCost` into another area and a link's `EnterCost` + length × `TravelCost`, and the straight-line estimate; ties
  break by polygon index. `CorridorFunnel` runs the funnel per stretch between links; `EdgeCentered` gives portal
  midpoints; `None` the entry points. A target off the mesh, or unreachable, gives `Partial` (the path to the closest
  point of the polygon closest to it) or `NotFound` without partial paths.

## Async queries (G3.10)

Path queries on the engine's job workers ([ADR 0262](../../memory/decisions/0262-navigation-async-queries.md),
[Jobs](../engine/jobs.md)), delivered at the map's next sync so they stay deterministic:

```csharp
var request = map.QueryPathAsync(new NavigationPathQuery2D(from, to), path); // path: a NavigationPath2D you keep
// … at the next sync (the next physics tick) …
if (request.IsCompleted && request.Status == GridPathStatus.Found)
    Follow(path.Points);
```

- **`NavigationMap2D.QueryPathAsync(in query, NavigationPath2D result)`** queues the query and returns a
  `NavigationPathRequest` (a struct: `IsCompleted`, `Status`, `Result`, `Cancel`, `WasCancelled` until the delivery).
  A job on the shared [job workers](../engine/jobs.md) runs it into a reused slot: one job of `QueryWorkerCount` chunks, the
  lanes, each pulling requests until none are left with a grid and navmesh search scratch of its own (memory per lane,
  not per thread). **Every map sync first waits for the requests submitted before it, then
  copies each result into its caller's path in submission order** — never earlier, whatever the threads did. Nothing
  changes a map between its syncs (cell edits, bakes and moves all apply at the sync, after the wait),
  so the lanes read the live grids and mesh: no snapshots, no copies. A result depends only on the map at submission and
  the query: the same points as `QueryPath`, one sync later, for any lane count. `Cancel()` before the sync leaves the
  result untouched.
- **Lanes.** `NavigationServer2D.QueryWorkerCount` (default a quarter of the processors, 1–4; 0 runs the requests on
  the main thread at the sync, with the same results — tests, platforms without threads). A request submits a new job
  only when the last one finished; the sync completes it (the main thread helps with lanes no worker took) and runs any
  request that arrived after every lane stopped pulling. While no lane runs, `QueryPathAsync` grows every lane's
  scratch to the map and each request's path to the longest any request needed, so growth happens on the main thread
  when a bigger map or a longer path first appears, never at a later tick on whichever thread runs a lane.
  `PendingQueries`; profiler scopes `Navigation async wait` (the sync) and `Navigation async queries` (each lane's run,
  on the worker lanes). Allocation-free once the slots, paths and scratches have grown, on the main thread and the job
  workers (the allocation gate reads both).
- **Agents** need none of this: `PathAgent2D` and `PathAgent3D` search on the job workers anyway.
- **`project.mfproj`** `navigation` section: `{ "workers": 2 }`, applied to the server by `GameHost` and `HeadlessHost`
  ([Project and GameHost](../engine/project-and-gamehost.md)).

## 3D grids (G3.11)

A `WalkableGrid3D` is an `AStarGrid2D` on the XZ plane at its entity's height, for top-down games, tower defence and strategy
([ADR 0263](../../memory/decisions/0263-navigation-3d-grids.md)). Cell (x, z) covers `origin.XZ + (x, z) · CellSize`; its resource is the same `NavigationGridData`.

- **Queries.** `NavigationMap3D.QueryPath(in NavigationPathQuery3D, NavigationPath3D)` runs the 2D map's grid code on the
  XZ plane (the same start snapping, partial paths and post-processing) and lifts the
  points to the grid's height. `GetClosestPoint` snaps onto walkable ground. 0 bytes per query.
- **Debug draw:** each grid's outline on its plane, solid cells (outline
  and cross) and weighted cells 2 cm above it, each agent's path, next position and target ring.

## 3D navigation meshes (G3.12)

`WalkableArea3D` holds a mesh that is baked with Recast and queried with Detour through DotRecast, the C# port (zlib; the owner's
choice: [ADR 0264](../../memory/decisions/0264-navigation-meshes-3d-dotrecast.md)). It is for uneven ground a grid cannot
describe: ramps, stairs, terraces, terrain.

- **`NavigationMesh`** (a `Resource`): the bake settings with Godot's names and defaults (`CellSize`/`CellHeight` 0.25,
  `AgentHeight` 1.5, `AgentRadius` 0.5, `AgentMaxClimb` 0.25, `AgentMaxSlope` 45°, `SamplePartitionType`
  (`Watershed`, `Monotone`, `Layers`), `RegionMinSize` 2, `RegionMergeSize` 20, `EdgeMaxLength` 0, `EdgeMaxError` 1.3,
  `VerticesPerPolygon` 6, `DetailSampleDistance` 6, `DetailSampleMaxError` 1, `ParsedGeometryType`, `CollisionMask`,
  the three `Filter…` switches and `FilterBakingAabb`) and the result:
  `Vertices`/`Polygons` (local, for tools and the debug draw) and `DetourData` (`dtmd1:` + base64 of the Detour
  tile queries load). `IsBaked`, `Clear`, `SetBaked`, `Version`.
- **The bake**: meshes and static colliders as one triangle
  soup in the area's local space (boxes; spheres, capsules and
  cylinders as 16-sided rings; convex hulls; concave faces; height maps), then Recast's voxelise, walkable filters,
  regions, contours, polygons and detail mesh, and Detour's tile. Recast rasterises surfaces only, so the air inside a
  closed shape would read as floor: each solid primitive also marks its footprint unwalkable from its bottom to just
  below its lowest top (a pillar's top and a ramp stay walkable). The same scene bakes to the same bytes.
  Tens of milliseconds for a Demo-sized level, on the calling thread.
- **Queries.** A 3D grid containing the start answers first; otherwise the enabled area (on the query's
  layers) whose surface is nearest the start does, within a search box of two agent radii across and an agent height up
  and down. Paths stay in that area, or in the [tiles](#ground-in-tiles) it is one of; there are no 3D links. Detour's `FindPath` and `FindStraightPath`:
  `CorridorFunnel` is the straight path; `EdgeCentered` and `None` add every polygon-edge crossing. A target off the mesh,
  out of reach or on another island gives `Partial` (the closest point), or `NotFound` without partial paths.
  0 bytes per query (DotRecast's span overloads into reused buffers).

### Ground in tiles

A level that is too large for one bake, or that [streams in cells](../engine/world-streaming.md), has its ground in square tiles that come and go
([ADR 0413](../../memory/decisions/0413-ground-in-tiles.md)). `GroundBaker.SpawnTiles` makes them, side by side on all processors:

```csharp
var settings = new NavigationMesh { TileSize = 128f };
var tiles = GroundBaker.SpawnTiles(world, settings, world.Query<Wall>(), out var error);   // an entity with a WalkableArea3D for each square with ground
StreamedCells.Split(world, "Assets/Worlds/city.mfres", cellSize: 128f);                    // each goes into its cell
```

- **Paths cross** from a tile to the next where both have ground at the border. `OwnerEntities` names the tile at each point.
- **One ground** are the tiles with the same `TileSize`, `Layers` and `VerticesPerPolygon`. Their entities stand a whole number of tiles apart and are neither turned nor scaled; one that is off the grid, or where
  another is already, is left out with a warning. Heights may differ: a bake puts all at 0.
- `TileSize` is a whole number of `CellSize`s. With the size of a streaming cell each cell brings one tile. `GroundBaker.Bake` bakes one tile again: the square around its entity, from what lies in it and an agent's radius around
  it, so give it a query that also finds the neighbours' walls.
- **Where nothing is loaded yet** a path leads to the last ground on the straight line to the target (`Partial`), and goes on when more comes. That line is a guess: a way round by another side is not known before its tiles are there.
- **What a change costs.** An agent looks for a new path when a tile came or went along its way, or when its path did not reach the target. All others keep theirs, also when a shorter way has appeared elsewhere. Any change to
  ground without a `TileSize` is a change everywhere.
- **Limits:** 4,096 tiles at a time, 1,024 polygons in a path; a longer one is `Partial`.
- **Measured** on a cloud machine with 4,000 walls on 640 m by 640 m, in tiles of 128 m: 3 s for the bake; 0.5 ms to add a tile (3 ms the first time) in the sync, after a worker has read it; 4 ms for a path of 420 m round the walls.

## Profiler

Scopes `Navigation sync`, `Navigation query`, `Navigation bake`, `Navigation path agents` and `Navigation avoidance` (their workers: `Navigation path agents job`,
`Navigation avoidance job`), `Navigation async wait`, `Navigation async queries`
and `Navigation debug draw`, plus the server's own
`NavigationServer2D.FixedStep` and `NavigationServer2D` frame-server scopes ([Profiler](../tools/profiler.md)). A running game has a **Navigation** checkbox in the dev
overlay's Physics panel.

## Tests

In `Tests/MainframeEngine.Tests/Navigation/`:

| Suite | Covers |
|---|---|
| `AStarGrid2DTests`, `AStarGridOptimalityTests`, `AStarPointGraphTests` | Corner rules, heuristics, weights, partial paths; 200 seeded grids against Dijkstra, a golden maze for A* and JPS; point graphs |
| `NavigationMapTests`, `NavigationMeshQueryTests` | Sync points, cell edits, post-processing and line of sight on grids; the funnel, links, costs, layers and rebuilds on meshes |
| `WalkableEntityTests`, `TileMapNavigationTests` | Each kind of ground and each change to it, doors, tiles, what can't be read |
| `GroundBakerTests`, `NavigationPolygonBuilderTests` | Baking from entities; outlines to convex polygons, also against Clipper's own area |
| `PathAgentTests`, `NavigationMeshAgentTests` | Following a path, map changes, moved targets and pushes, unreachable targets, 600 agents the same on 0, 1 and 5 workers |
| `EntityAvoidanceTests` | Pairs, gaps, masks, priorities, obstacles that move, 500 agents the same on any number of workers |
| `NavigationAsyncQueryTests` | Delivery at the next sync, 200 queries equal to `QueryPath` with 0, 1 and 4 lanes, cancelling |
| `Navigation3DTests`, `NavigationMesh3DTests` | The bake's height band, queries on the plane; Recast bakes, ramps, a `Character3D` that climbs one, corrupt tiles |
| `NavigationTiles3DTests` | Paths over tiles that come and go, walkers that wait for ground, a moved origin, 20 km out |
| `NavigationGridDataTests`, `NavigationPolygonResourceTests` | The codec and `.mfres` files |
| `NavigationAllocationTests` and one test in each suite of agents | **0 bytes** over hundreds of ticks with edits, moving obstacles and the debug draw on |

- Render test `navigation` (`NavigationRenderTests`): grid, solid cells, mud, paths and targets over the collision shapes (golden).
- Demo: `Navigation2DSceneTests`, `NavigationMesh2DSceneTests`, `Navigation3DSceneTests`, `NavigationMesh3DSceneTests`, `Tiles2DSceneTests` ([Demo](../tools/demo.md#navigation)).
- Benchmarks (Apple M5; `NavigationBenchmarks`): 256² open field A* 8-way ≈ 25 µs, JPS ≈ 0.21 ms, A* 4-way ≈ 31 µs; 256²
  maze A* 8-way ≈ 3.9 ms, JPS ≈ 0.23 ms, 4-way 2.6 ms / 0.4 ms; all 0 B. `AvoidanceBenchmarks` (RVO2's circle scenario through four pillars, one fixed step).
  `NavmeshBenchmarks` (a 2048² hall with 64 slanted pillars): a funnel query corner to corner ≈ 11 µs and 0 B, the map's rebuild ≈ 0.2 ms and
  0 B, `MakePolygonsFromOutlines` ≈ 0.4 ms (allocates its result), measured on a busy machine.

## Limits

- 3D has no avoidance, no async queries of code, no links, and no areas joined at their edges but [tiles](#ground-in-tiles).
- Bakes keep the calling thread waiting.
- Tile maps are read as a whole after a change. A `CellsChanged(Rect2I)` waits for a game that digs or builds every frame and sees the re-read in the profiler.
- Grid polish (G3.8: isometric cells, HPA*, cell painting) was closed without code: no game needed it.

## Related

ADRs: [0227](../../memory/decisions/0227-grid-navigation-core.md) grids, [0228](../../memory/decisions/0228-navigation-server-agents-and-sources.md) the server,
[0250](../../memory/decisions/0250-navigation-avoidance-orca.md) avoidance, [0261](../../memory/decisions/0261-navigation-meshes-2d.md) 2D meshes,
[0262](../../memory/decisions/0262-navigation-async-queries.md) async queries, 0263 and 0264 (above) 3D, and 0335, 0337, 0366 and 0367 (above) entities.

[Physics](../physics/physics.md), [Canvas](../2d/canvas.md), [Dev overlay](../tools/dev-overlay.md),
[Demo](../tools/demo.md), [Tile maps](../2d/tile-maps.md), [Editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md)
