# Voxel global illumination

**Decision:** [ADR 0448](../../memory/decisions/0448-probes-lit-through-a-coarse-copy-of-the-world.md) · **Related:**
[Lighting → Light probes](lighting.md#light-probes) (the baked ones, and how surfaces read both),
[Screen-space global illumination](screen-space-gi.md), [Voxel trees](../worlds/voxel-trees.md)

Shade under trees, the glow of a sunlit meadow on what stands beside it, a dark cave: the light that comes from
everywhere but the sun. `VoxelGi` works it out on the GPU while the game runs. Nothing is baked, so it follows the time
of day, what is built and what is felled, in a world of any size.

```csharp
world.Spawn(new VoxelGi());
```

| `VoxelGi` | Default | What it does |
|---|---|---|
| `Energy` | 1 | Scales the bounced light. 1 is physical; a leafy scene may want more, because light through leaves is lost here |
| `SkyOcclusion` | 1 | How much of the hidden sky is dark, 0 to 1, as on `LightProbes` |
| `OcclusionTint` | white | The colour of the light that a lower `SkyOcclusion` leaves |

The first entity with one lights the world, in place of its [`LightProbes`](lighting.md#light-probes). It needs no
transform.

## How it works

`VoxelGiRenderer` (`Src/Lighting/Voxels/`) keeps two things around the camera.

- **A coarse copy of the world:** five grids of 64 × 32 × 64 voxels, with voxels of 0.5, 1, 2, 4 and 8 m. A voxel has a
  colour, a normal, how much it hides, and the light it gives off. The terrain is a height and a colour per column; in a world of
  tiles ([terrain worlds](../worlds/terrain-worlds.md)) `GiGrounds` finds the tile of each column.
- **Light probes:** three grids of 48 × 8 × 48, their columns 2, 5 and 10 m apart. Over a terrain their layers follow the
  ground, from 0.3 to 28 m above it. Without one they are boxes, 1, 3 and 9 m apart.

Every frame, before anything is drawn:

1. **Splat** (`Gi/VoxelGiSplat`). One of the five grids moves to the camera and is made again from the points of what
   stands in it. The first frame makes all five.
2. **Resolve** (`Gi/VoxelGiResolve`). The sums become voxels, and each gets its light: the sun, tested through the voxels,
   and the nearest probe's sky and bounce. So light bounces on, once more each time.
3. **Trace** (`Gi/VoxelGiTrace`). An eighth of the probes send 32 rays each, turned at random. A ray gets coarser with the
   distance, and crosses an empty brick of 4 × 4 × 4 voxels in one step. What it brings goes into the probe's average. A probe that mostly sees backs of surfaces is inside of
   something.
4. **Publish** (`Gi/VoxelGiPublish`). All probes go into the 3D texture at set 0 binding 6. A probe that is inside of
   something shows its neighbours; one that was not traced yet, the nearest that was.

A surface samples it as it samples baked probes (`include/probes.slang`): the finest grid that it is in, faded into the next
over the last four probes.

### Points

`GiPoints` turns a mesh into points of 0.25 m and coarser, with a colour, a normal and an area, once, on a worker thread.
`VoxelGiScene` finds what has some: static meshes and multimeshes (`GIMode.Static`), trees and forests. A mesh that comes
into the world later is left out until its points are there; the first frame waits for them. A tree that is
[taken out](../worlds/procedural-trees.md) is gone from the voxels when their grid is next made.
Of a forest it takes only the trees around the camera, in cells of 64 m, and it cuts a forest into those cells when the
camera first comes near: a land has tens of thousands of trees and the voxels reach 256 m.

## Cost and limits

- GPU memory: about 25 MB, and the points. `EngineMarkers.GpuVoxelGi` ("Voxel GI") has its time, and "Voxel GI splat",
  "light", "trace" and "publish" the parts; tracing is most of it. It allocates nothing per frame.
- Only the sun and the sky light the voxels. Lamps and glowing materials do not bounce yet;
  [screen-space GI](screen-space-gi.md) adds those that are on screen.
- A change is seen within five frames in the voxels, and fades into the probes over about two seconds.
- A room smaller than two voxels, or a wall between two probes, leaks. The grids are too coarse for contact shade: that is
  [ambient occlusion's](post-processing.md#ambient-occlusion-binding).
- Points stay for as long as the world does, also those of meshes that are gone. A mesh that is edited keeps its first ones.
- Skinned meshes, moving things (`GIMode.Dynamic`), grass and water are not in the voxels; they take the light.

## Tests

`LightProbeRenderTests` (`probes`, counts 10 to 12): the floor by the red wall is redder (golden), a shed is as dark as the
bake says within a quarter, 0 B per frame. `VoxelGiTests`: the points of a mesh, and what the scene finds. `GiGroundsTests`: the grounds
around the camera, and which one a point is on.
