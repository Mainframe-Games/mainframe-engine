# Render world

## Purpose

The renderer keeps its own copy of what it needs from every mesh instance, as entities in the [ECS](../engine/ecs.md). A frame
then reads a few bytes per instance from contiguous memory instead of asking each node, and only nodes that changed are
read again. This is the first step of moving rendering onto the ECS
([ECS migration](../proposals/ecs-migration.md), issue [#361](https://github.com/Mainframe-Games/mainframe-engine/issues/361),
ADR 0325). Game code does not see it: nodes work as before.

## How it works

Each `World3D` has a `RenderWorld` with one entity per `GeometryInstance3D` in its tree, and one per [mesh of an entity](#entities):

| Component | Holds |
|---|---|
| `RenderInstance` | which node and mesh, the mesh's generation, flags (visible, casts shadows, mirrored, …) |
| `RenderModel` | the model matrix |
| `RenderPreviousModel` | the model matrix before the last change, for motion vectors |
| `RenderBounds` | the world bounds |
| `RenderRange` | visibility range, level-of-detail bias, largest scale |

```mermaid
flowchart LR
    N["Node: a property or<br/>transform changes"] -->|MarkRenderDirty| D["Changed list"]
    D --> X["MeshRenderer.Extract<br/>once per frame"]
    X --> C["Columns"]
    C --> V["Each view: range,<br/>frustum, casters"]
    V --> L["Draw lists"]
```

- **Changes are reported.** Setting a property the renderer reads, moving the node or a parent, and showing or hiding
  either puts the node on a list. `Extract` empties it before the first view of the frame.
- **Meshes are checked once per frame each**, not per instance. When one changed, the instances that show it are read again.
- **Out of view means not touched.** An instance outside a view's range or frustum costs only its row, casting or not.
- **Nodes that cannot report changes are asked for every view**, as before: skinned meshes, sprites, labels, UI panels,
  multimeshes, spray and terrain chunks. A game's subclass of `MeshInstance3D` is read from the columns, but its
  `IsInVisibilityRange` is called for every view, because it may be overridden.
- **Nodes without anything to draw yet** (no mesh, an empty mesh, a load that is still pacing its GPU uploads) stay on the list.

A view draws the same instances as when every node is asked, in another order.

## Entities

An entity of the tree's [ECS world](../engine/ecs.md#in-a-scene-tree) is drawn with a `MeshInstance` and a `LocalTransform`, in the world of the tree's root
([ADR 0350](../../memory/decisions/0350-meshes-of-entities.md)):

```csharp
var crate = ResourceHandle.Of<Mesh>(new BoxMesh());
var wood = ResourceHandle.Of<Material>(new StandardMaterial3D { AlbedoTexture = planks });
var entity = world.Spawn(new LocalTransform(place), default(GlobalTransform), new MeshInstance(crate, wood));

world.Get<MeshInstance>(entity).Visible = false;                         // hidden, its shadow too
world.Add(entity, new VisibilityRange(0f, 80f) { EndMargin = 5f });      // fades out around 80 m
```

- **It needs a `GlobalTransform`** to have a `Parent`, or to be drawn between two physics steps when it is a body.
- **`EntityMeshes` reads the game's world once a frame**, before the first view, and only chunks whose [change ticks](../engine/ecs.md#change-ticks) are new.
  Instances that only moved are written on the job workers.
- **Entities with the same mesh, material and overlay share an `EntityLook`**: the GPU resources and the set they are drawn with. They are in one batch
  with nodes that look the same.
- **100,000 of them** cost nothing while they stand still, 0.5 ms when 1,000 spread over all of them moved and 8 ms when all did, on a 4-core cloud machine
  (reading as many nodes takes 14 ms there).
- **Picking** returns it in `PickResult.Entity`.
- **A mesh with a `Skinned`** follows [a skeleton](../animation/entities.md) and has a look of its own.
- **Not yet:** a mesh that changes every frame has all entities compared again, about a millisecond for 100,000.

### Billboards

`FacesCamera` turns an entity's `MeshInstance` to every camera that sees it, its shadow to the main one, as [`Sprite3D.Billboard`](materials-and-meshes.md#billboards-adr-0199) does:

```csharp
var quad = ResourceHandle.Of<Mesh>(new QuadMesh { Size = new(0.5f, 0.5f) });
var flame = ResourceHandle.Of<Material>(new StandardMaterial3D { AlbedoTexture = fire, ShadingMode = ShadingMode.Unshaded, Transparency = AlphaMode.Blend });
world.Spawn(new LocalTransform(place), new MeshInstance(quad, flame), new FacesCamera(BillboardMode.FixedY));
```

This is also what a `Sprite3D` is for entities: `MeshInstance.From(sprite)` makes the quad and the material, and `mfe scene upgrade` shares them between sprites that look alike. Every view turns each of them on the main
thread and draws it alone, so use a [multimesh](#multimeshes) or [particles](particles-3d.md) for thousands.

### Multimeshes

A `MultiMeshInstance` draws a [`MultiMesh`](materials-and-meshes.md#multimesh-adr-0151) where its entity is, as `MultiMeshInstance3D` does for a node
([ADR 0368](../../memory/decisions/0368-multimeshes-of-entities.md)):

```csharp
var rubble = new MultiMesh { Mesh = stone, InstanceCount = 500 };
rubble.SetTransforms(places);                                            // from the entity
world.Spawn(new LocalTransform(quarry), new MultiMeshInstance(ResourceHandle.Of(rubble)), new VisibilityRange(0f, 120f));
```

- **For copies that nothing moves or asks one by one**, such as grass and rubble, or that [a compute pass places](../shaders/compute.md#gpu-instance-sources).
  Things that live their own lives are an entity each with a `MeshInstance`: those are drawn together too, and culled one by one.
- **It is culled as a whole**, has one level of detail and does not dither at the end of its `VisibilityRange`.
- **Change the resource and it shows**: `SetInstanceTransform`, `VisibleInstanceCount` and the rest. Several entities may share one; each has a buffer of its own.
- `EntityMultiMeshes` looks at all of them once a frame, and each view tests all. They have no rows in the `RenderWorld`.

## Areas

Instances near each other share chunks, so culling can skip a whole chunk by the bounds its rows have in common (issue
[#441](https://github.com/Mainframe-Games/mainframe-engine/issues/441), ADR 0331).

```mermaid
flowchart LR
    B["Block, 512 m<br/>up to 1,024 instances"] -->|more| C["Its cells, 64 m each"]
    W["Wider than 64 m"] --> G["One group for the world"]
```

- **An area is a block of 512 m along X and Z**, all heights together. When a block gets more than 1,024 instances it splits into its
  64 cells of 64 m, until it is empty again. A thinly filled world would otherwise have a 16 KB chunk for every few props.
- **An instance changes its area when it is 8 m past the border**, so one that moves to and fro on a border stays put.
- **Rows move once per frame**, before the first view, because views refer to rows. What changes its area later in the frame is moved in
  the next one; until then its chunk only has larger bounds.
- **Instances wider than a cell** (terrain-sized meshes) are in one group and tested by row: their bounds would spoil an area's.
- **Nodes that are asked every frame** (skinned meshes, sprites) and those with nothing to draw yet are in no area.

Areas are groups of the [ECS](../engine/ecs.md#how-it-works): entities with the same components in chunks of their own.

## Culling

`RenderCulling` tests the rows on all cores with [jobs](../engine/jobs.md) and hands back **batches** instead of one entry
per mesh (issue [#362](https://github.com/Mainframe-Games/mainframe-engine/issues/362), ADR 0326).

```mermaid
flowchart LR
    R["Rows, in slices<br/>of whole chunks"] -->|workers| T["Test: range, frustum,<br/>level of detail"]
    T --> B["Count per batch"]
    B -->|main thread| A["Add up, prepare materials,<br/>give each batch its places"]
    A -->|workers| W["Note each row<br/>in its place"]
```

- **A set** (`RenderSet`) is a mesh with the materials it is drawn with, found by content: 100,000 boxes in four materials are
  four sets. **A batch** is one draw of a set (a surface, a next pass, an overlay) at one level of detail. One batch is one
  entry in the draw list, however many instances it has, so sorting and recording cost the same for ten as for ten thousand.
- **Chunks are tested before rows.** Each knows the bounds of its drawn instances and of its casters, how many there are, their
  furthest visibility range and which sets cast (`RenderChunk`). The worker that meets a chunk reads its rows again only when one
  changed. A chunk out of view or out of range is then one test, and still counts in the statistics and the casters' bounds. In one that
  is in view as a whole, no row is tested.
- **What makes a chunk go by row:** an instance whose node must be asked (a game's class that may override
  `IsInVisibilityRange`), one that casts from beyond its range, or, out of view, any with a range.
- **Each shadow pass reads the rows itself**, with its own frustum and the view's levels of detail, instead of filtering a list of
  every caster. A chunk whose casters all lie outside the pass is skipped.
- **A set's materials are prepared once a view or a pass needs it.** When that changes what culling was told (a material became
  see-through), the cull runs again.
- **The result does not depend on the number of workers.** Slices are the same whatever runs them and are added up in order. A
  world with one slice (about 2,000 rows) is culled without waking a worker.
- **Some instances still go one by one** on the main thread: those the columns do not describe (skinned meshes, sprites,
  multimeshes, a game's own range test), blended materials, which sort by depth, and instances fading at the end of their range.

The GPU can do this for the main view and its shadow passes instead: [GPU scene](gpu-scene.md).

## Writing instances

Culling notes 8 bytes per instance: its row and the decals that reach it. `InstanceWriter` then copies model matrix, object ID
and decal mask from the columns straight into the mapped instance buffer, on all cores (issue
[#363](https://github.com/Mainframe-Games/mainframe-engine/issues/363), ADR 0327).

- **It happens as soon as the frame records**, in `RenderServer.SkinMeshes`, before a game's compute or shadow passes run. Rows
  move when an instance enters or leaves the world, so a view must not refer to them for longer. If that happened anyway
  (`RenderWorld.RowVersion`), the view draws no meshes that frame.
- **Motion comes from the columns.** An instance that moved this frame has its last matrix in `RenderPreviousModel`; any other had
  the one it has now. An instance that just appeared, or whose world was not drawn the frame before, starts at rest.
- **Instances added one by one** carry their own matrix (`SingleInstance`), because a sprite's faces the view's camera. Nodes
  that are asked every frame keep their previous matrix themselves (`GeometryInstance3D.Motion`).
- **Shadow passes** write their instances the same way, while they cull.

The columns are also what GPU-driven rendering ([proposal](../proposals/gpu-driven-rendering.md)) would upload: matrices and
bounds lie packed per chunk, and each chunk knows when a column last changed.

## Adding a property the renderer reads

Its setter has to call `MarkRenderDirty()` when the node's class says `ReportsRenderChanges`; `MeshInstance3D` and `TreeLod3D`
do. Forgetting it shows as a change that only appears after the node moves. Add the property to `RenderExtractionScene`, which
changes nodes at random and compares both ways of building the lists.

## Cost

100,000 boxes and spheres in one view, about 800 of them visible, on a 4-core cloud machine. Shadows here are finding the
casters; a pass is extra.

| Moving | Asking every node | Render world | With shadows: every node | With shadows: render world |
|---|---|---|---|---|
| none | 17.7 ms | 0.4 ms | 15.6 ms | 0.5 ms |
| 1,000 | 7.8 ms | 1.0 ms | 14.3 ms | 0.7 ms |
| 10,000 | 8.0 ms | 1.7 ms | 14.6 ms | 1.8 ms |
| all 100,000 | 14.8 ms | 14.2 ms | 20.7 ms | 17.1 ms |

The machine is shared, so single values vary by a few milliseconds. Four shadow passes that draw 111,000 casters between
them take another 1.9 ms there, 5.0 ms on one core. When everything moves, reading the nodes into the columns is nearly all of
the time; that goes away when transforms live in the ECS themselves (phase 2).

The same parts alone, for 100,000 instances (`MeshDrawListBenchmarks`):

| | M5, 10 cores | 4-core cloud machine |
|---|---|---|
| Cull and batch a view | 230 µs | 475 µs |
| the same, all in view | 323 µs | 701 µs |
| Cull and batch a shadow pass, with its instance data | 155 µs | 295 µs |
| Write 100,000 instances | 142 µs | 412 µs |
| the same with previous matrices | 283 µs | 630 µs |

## Tests

- `RenderExtractionTests.RenderExtractionMatchesNodePath` (render tests): 300 instances of every kind, 12 random changes a frame
  for 240 frames; the instances drawn in the view and in four shadow passes compared every frame.
- `EntityMeshesTests` (unit tests): what of an entity reaches the columns, and 5,000 moving ones on three workers. `EntityLightingTests` (render tests) compares
  scenes with their nodes turned into entities ([how to run any test that way](lights-of-entities.md#tests)).
- `EntityMeshBenchmarks`: 100,000 meshes of entities, still, 1,000 moved and all moved, 0 B.
- `RenderCullingTests` (unit tests): 9,000 rows on 0, 1, 3 and 7 workers against a plain loop, and the same places on any number;
  again in a 1.2 km world with areas, while instances move and leave.
- `CellCullBenchmarks`: 100,000 instances in 1,600 cells: a view, a shadow pass, and a view after 1,000 moved, 0 B.
- `MeshDrawListBenchmarks`: a view, a shadow pass and writing the instances of 100,000 rows, 0 B.
- `InstanceWriterTests` (unit tests): 10,000 instances in runs of 1 to 5,001 on 0, 3 and 7 workers, and what counts as motion.
- `RenderWorldTests` (unit tests): order, which instances share chunks, when an area splits, reuse of places, what marks a node, leaving the tree while changed.
