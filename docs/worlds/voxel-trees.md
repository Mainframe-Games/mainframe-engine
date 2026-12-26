# Voxel trees

## Purpose

Leaf cards are the dear part of a forest at middle distance: each is a few pixels large, alpha-tested and hidden by others. Octahedral impostors are cheap, but nearer than about 80 m
one can see that they are flat. In between, a [`Forest`](procedural-trees.md#forests) can draw its trees as cubes of 5 to 40 cm, each about two pixels large
([ADR 0443](../../memory/decisions/0443-far-trees-are-cubes-drawn-by-compute.md)).

```csharp
world.Spawn(new LocalTransform(), new Forest(ResourceHandle.Of(trees))
{
    Lod1Distance = 50f,       // the finest mesh up to the cubes, which are baked from it: the coarser ones are fuller
    VoxelDistance = 50f,      // meshes up to here, then cubes
    ImpostorDistance = 150f,  // then flat pictures
    LodSelection = TreeLodSelection.PerInstance,
});
```

`VoxelDistance` is 0, off, by default. It turns the depth prepass on.

## Where things are

| Path | What |
|---|---|
| [`Src/Trees/Voxels/TreeVoxels.cs`](../../MainframeEngine/Src/Trees/Voxels/TreeVoxels.cs) | `TreeVoxels`, the cubes of a tree at four sizes, and `TreeVoxelBaker` |
| [`Src/Trees/Voxels/VoxelTreePlan.cs`](../../MainframeEngine/Src/Trees/Voxels/VoxelTreePlan.cs) | Which trees a camera sees as cubes, and of which size |
| [`Src/Trees/Voxels/VoxelTreeRenderer.cs`](../../MainframeEngine/Src/Trees/Voxels/VoxelTreeRenderer.cs) | The buffers, dispatches and the two fullscreen draws |
| [`Assets/Shaders/Voxels/`](../../MainframeEngine/Assets/Shaders/Voxels/) | `VoxelTrees64.vk.comp` and `VoxelTrees.vk.comp` (the kernel, `include/voxel_trees_kernel.slang`), `VoxelTreesDepth.vk.frag`, `VoxelTrees.vk.frag`; the data in `include/voxel_trees.slang` |

## The bake

`TreeVoxelBaker` puts points all over the triangles of a variant's finest mesh, five to the side of a finest cube, and drops those that fail the alpha test. Each adds its colour, normal,
occlusion and area to the cube it is in, on every level. A cube with bark is kept. One with leaves is kept as often as leaves of that area, lying anyhow, would hide what is behind them, so
that a crown lets as much light through as its mesh does. Cubes with six neighbours are left out.

A cube is two 32-bit words: its place (10 bits an axis), and its colour, normal, occlusion and whether it is a leaf. A tree has 50,000 to 800,000 at 5 cm; the 22 variants of the Forest demo
take 44 MB in all. The bake takes up to three seconds a variant and is cached beside the impostors' (`TreeBakeCache`).

## Drawing

1. `VoxelTreePlan` culls the chunks and trees on the CPU, takes for each tree the finest cubes that are at least 1.5 pixels large, and sorts the nearest first.
2. The kernel runs once per tree, one thread per cube. With 64-bit atomics (`VoxelTrees64.vk.comp`) one `InterlockedMax` keeps the nearest cube of a pixel: its depth, which is reversed, is
   in the upper half and the tree and cube in the lower. Devices without them run it twice (`VoxelTrees.vk.comp`): first for the depths, then for the cubes that
   have them. The pictures are the same; `MAINFRAME_NO_ATOMIC64=1` tests the second way.
3. In the depth prepass a fullscreen triangle writes those depths and the motion of the cubes, tested against the meshes. So occlusion, temporal anti-aliasing and reflections see them.
4. In the scene pass another one lights the pixels whose depth is still a cube's, as leaves and bark are lit: PBR, shadows, probes, light through the leaves, fog.

It costs about as much as there are cubes and pixels. Triangles do not matter, and neither does how often leaves lie behind each other, since only the front cube of a pixel is lit. The GPU zone
is `Voxel trees`; the two fullscreen draws are in `Prepass` and `Main pass`.

Between meshes and cubes, and cubes and impostors, a tree fades over ±`LodFadeMargin`: a share of its cubes is drawn.

All these distances are to the nearest point of the tree's height, not to its root (`TreeStand.Distance`, `instanceDistance` in `include/foliage.slang`): a camera among the tree tops is far from
the roots and still right beside the leaves. A forest without cubes keeps measuring to the root.

## Shadows

Cubes cast none. The meshes keep the shadow ranges they have without cubes (`TreeStandSettings.ShadowRange`), so a forest has the same shadows either way.
`ShadowLod1Distance` lets level 1 cast from nearer than it is drawn: the Forest demo draws the finest meshes to 50 m and casts them to 22 m.

## Limits

- Only the main view draws them. Sub-viewports, reflection probes and picking do not see the trees between `VoxelDistance` and `ImpostorDistance`.
- They do not move in the wind. Begin where a swaying leaf is less than a pixel or two.
- At most 4,095 trees of a view, the nearest, are drawn; a level with more than 2²⁰ cubes is skipped for the next.
- A `LowPoly` tree switches with its chunk, as with impostors.

## Tests

`TreeVoxelTests` (bake, ranges, distances, plan, no allocation) and the render test `tree-voxels` (`TreeTests.VoxelsMatchTheMeshAndAllocateNothing`: against the meshes, a golden, validation, no allocation).
