# Render world

## Purpose

The renderer keeps its own copy of what it needs from every mesh instance, as entities in the [ECS](../engine/ecs.md). A frame
then reads a few bytes per instance from contiguous memory instead of asking each node, and only nodes that changed are
read again. This is the first step of moving rendering onto the ECS
([ECS migration](../proposals/ecs-migration.md), issue [#361](https://github.com/Mainframe-Games/mainframe-engine/issues/361),
ADR 0325). Game code does not see it: nodes work as before.

## How it works

Each `World3D` has a `RenderWorld` with one entity per `GeometryInstance3D` in its tree:

| Component | Holds |
|---|---|
| `RenderInstance` | which node and mesh, the mesh's generation, flags (visible, casts shadows, mirrored, …) |
| `RenderModel` | the model matrix |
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
- **Out of view means not touched.** An instance outside a view's range or frustum, which casts no shadow, costs only its row.
- **Nodes that cannot report changes are asked for every view**, as before: skinned meshes, sprites, labels, UI panels,
  multimeshes, spray and terrain chunks. A game's subclass of `MeshInstance3D` is read from the columns, but its
  `IsInVisibilityRange` is called for every view, because it may be overridden.
- **Nodes without anything to draw yet** (no mesh, an empty mesh, a load that is still pacing its GPU uploads) stay on the list.

All instances share one archetype, so rows keep the order in which nodes entered the tree, and draw lists are the same as
when every node is asked.

## Adding a property the renderer reads

Its setter has to call `MarkRenderDirty()` when the node's class says `ReportsRenderChanges`; `MeshInstance3D` and `TreeLod3D`
do. Forgetting it shows as a change that only appears after the node moves. Add the property to `RenderExtractionScene`, which
changes nodes at random and compares both ways of building the lists.

## Cost

100,000 boxes and spheres in one view, about 800 of them visible, on a 4-core cloud machine:

| Moving | Asking every node | Render world | With shadows: every node | With shadows: render world |
|---|---|---|---|---|
| none | 17.0 ms | 1.7 ms | 25.8 ms | 20.1 ms |
| 1,000 | 17.5 ms | 2.1 ms | 25.2 ms | 24.5 ms |
| 10,000 | 14.8 ms | 2.4 ms | 24.9 ms | 23.5 ms |
| all 100,000 | 25.1 ms | 25.4 ms | 33.7 ms | 49.3 ms |

The machine is shared, so single values vary by a few milliseconds. When everything moves, each instance is copied into the
columns first, which costs more than it saves until transforms live in the ECS themselves (phase 2).

The remaining cost with shadows is one shadow-caster entry per mesh, visible or not. Issue
[#362](https://github.com/Mainframe-Games/mainframe-engine/issues/362) culls casters before listing them and splits the work
over all cores.

## Tests

- `RenderExtractionTests.RenderExtractionMatchesNodePath` (render tests): 300 instances of every kind, 12 random changes a frame
  for 240 frames, both draw lists compared every frame.
- `RenderWorldTests` (unit tests): order, reuse of places, what marks a node, leaving the tree while changed.
