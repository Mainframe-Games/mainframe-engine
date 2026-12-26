# Render world

## Purpose

The renderer keeps its own copy of what it needs from every mesh, as entities in an [ECS](../engine/ecs.md) world of its own. A frame
then reads a few bytes per instance from contiguous memory, and only what changed in the game's world is read again
(issue [#361](https://github.com/Mainframe-Games/mainframe-engine/issues/361), ADR 0325). A game does not see it: it has
[entities with a `MeshInstance`](#entities).

## How it works

Each `World3D` has a `RenderWorld` with one row per [mesh of an entity](#entities):

| Component | Holds |
|---|---|
| `RenderInstance` | whose row it is, the set it is drawn with, flags (visible, casts shadows, mirrored, …) |
| `RenderModel` | the model matrix |
| `RenderPreviousModel` | the model matrix before the last change, for motion vectors |
| `RenderBounds` | the world bounds |
| `RenderRange` | visibility range, level-of-detail bias, largest scale |

```mermaid
flowchart LR
    N["Chunks of the game's world<br/>with new change ticks"] --> X["MeshRenderer.Extract<br/>once per frame"]
    X --> C["Columns"]
    C --> V["Each view: range,<br/>frustum, casters"]
    V --> L["Draw lists"]
```

- **Only what changed is read.** `Extract` looks at the change ticks of the game's chunks before the first view of the frame.
- **Meshes are checked once per frame each**, not per instance. When one changed, the instances that show it are read again.
- **Out of view means not touched.** An instance outside a view's range or frustum costs only its row, casting or not.
- **Some are posed for every view**: skinned meshes, what faces the camera and multimeshes. Labels, panels, particles and Spine
  have renderers of their own.
- **What has nothing to draw yet** (no mesh, an empty mesh, a load that is still pacing its GPU uploads) is not `Ready` and is looked at again.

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
- **Entities with the same mesh, material and overlay share an `EntityLook`**: the GPU resources and the set they are drawn with. They are in one batch.
  A look is brought up to date every frame only while an entity with it is `Visible`. Hidden ones, such as the levels of a terrain's chunks that are not drawn, cost
  nothing: they are made when the entity comes, and what changed since is read in the frame in which one is shown.
- **100,000 of them** cost nothing while they stand still, 0.5 ms when 1,000 spread over all of them moved and 8 ms when all did, on a 4-core cloud machine.
- **Picking** returns it in `PickResult.Entity`.
- **A mesh with a `Skinned`** follows [a skeleton](../animation/entities.md) and has a look of its own.
- **Not yet:** a mesh that changes every frame has all entities compared again, about a millisecond for 100,000.

### Billboards

`FacesCamera` turns an entity's `MeshInstance` to every camera that sees it, its shadow to the main one ([how](materials-and-meshes.md#billboards-adr-0199)):

```csharp
var quad = ResourceHandle.Of<Mesh>(new QuadMesh { Size = new(0.5f, 0.5f) });
var flame = ResourceHandle.Of<Material>(new StandardMaterial3D { AlbedoTexture = fire, ShadingMode = ShadingMode.Unshaded, Transparency = AlphaMode.Blend });
world.Spawn(new LocalTransform(place), new MeshInstance(quad, flame), new FacesCamera(BillboardMode.FixedY));
```

A `Sprite3D` of 1.x becomes such a quad, facing the camera or not; `mfe scene upgrade` shares the mesh and the material between sprites that look alike. Every view turns each of them on the main
thread and draws it alone, so use a [multimesh](#multimeshes) or [particles](particles-3d.md) for thousands.

### Multimeshes

A `MultiMeshInstance` draws a [`MultiMesh`](materials-and-meshes.md#multimesh-adr-0151) where its entity is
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
- They have no rows in the `RenderWorld`: `EntityMultiMeshes` reads those that changed, and each view asks it for those `Near` the camera. The trees of a forest say from
  where they can be seen (`IMultiMeshRange.Reach`: a box and two distances), so the tens of thousands of batches in a large world cost a comparison of two boxes each until the
  camera comes near. The impostors that cast into the coarse shadow passes from any distance are left out when no shadow of theirs reaches the view (`ShadowReach`: they are
  not between the sun and what its cascades and the far shadow cover).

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
- **What is posed for every view** (skinned meshes, what faces the camera) and those with nothing to draw yet are in no area.

Areas are groups of the [ECS](../engine/ecs.md): entities with the same components in chunks of their own.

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
- **What makes a chunk go by row:** an instance that casts from beyond its range, or, out of view, any with a range.
- **Each shadow pass reads the rows itself**, with its own frustum and the view's levels of detail, instead of filtering a list of
  every caster. A chunk whose casters all lie outside the pass is skipped.
- **A set's materials are prepared once a view or a pass needs it.** When that changes what culling was told (a material became
  see-through), the cull runs again.
- **The result does not depend on the number of workers.** Slices are the same whatever runs them and are added up in order. A
  world with one slice (about 2,000 rows) is culled without waking a worker.
- **Some instances still go one by one** on the main thread: those the columns do not describe (skinned meshes, multimeshes,
  what faces the camera), blended materials, which sort by depth, and instances fading at the end of their range.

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
- **Instances added one by one** carry their own matrix (`SingleInstance`), because a billboard's faces the view's camera.
- **Shadow passes** write their instances the same way, while they cull.

The columns are also what GPU-driven rendering ([proposal](../proposals/gpu-driven-rendering.md)) would upload: matrices and
bounds lie packed per chunk, and each chunk knows when a column last changed.

## Adding a property the renderer reads

`EntityMeshes` reads it from the component into the row, and `RenderCulling` and the [GPU scene](gpu-scene.md)'s kernels follow it. A property
that decides which entities share a draw belongs in the `EntityLook` they are matched by.

## Cost

For 100,000 instances (`MeshDrawListBenchmarks`):

| | M5, 10 cores | 4-core cloud machine |
|---|---|---|
| Cull and batch a view | 230 µs | 475 µs |
| the same, all in view | 323 µs | 701 µs |
| Cull and batch a shadow pass, with its instance data | 155 µs | 295 µs |
| Write 100,000 instances | 142 µs | 412 µs |
| the same with previous matrices | 283 µs | 630 µs |

## Tests

- `EntityMeshesTests` (unit tests): what of an entity reaches the columns, and 5,000 moving ones on three workers. `EntityLightingTests` (render tests) compares
  scenes with their nodes turned into entities ([how to run any test that way](lights-of-entities.md#tests)).
- `EntityMeshBenchmarks`: 100,000 meshes of entities, still, 1,000 moved and all moved, 0 B.
- `RenderCullingTests` (unit tests): 9,000 rows on 0, 1, 3 and 7 workers against a plain loop, and the same places on any number;
  again in a 1.2 km world with areas, while instances move and leave.
- `CellCullBenchmarks`: 100,000 instances in 1,600 cells: a view, a shadow pass, and a view after 1,000 moved, 0 B.
- `MeshDrawListBenchmarks`: a view, a shadow pass and writing the instances of 100,000 rows, 0 B.
- `InstanceWriterTests` (unit tests): 10,000 instances in runs of 1 to 5,001 on 0, 3 and 7 workers, and what counts as motion.
- `RenderWorldTests` (unit tests): which instances share chunks, when an area splits, reuse of places.
