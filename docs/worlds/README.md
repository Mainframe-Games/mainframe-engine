# Terrain and worlds

Outdoor worlds are built from three systems that know about each other. A terrain draws and collides a heightmap
with painted layers, foliage and placed objects. Water covers ponds, lakes, rivers that carve the terrain, and an
open ocean with waves that gameplay can query. Trees are generated from a seed and scattered as forests with levels of
detail and wind.

## Pages

| Page | What it covers |
|---|---|
| [Terrain](terrain.md) | `Terrain`: heightmaps, levels of detail, collision, painted layers, foliage and objects |
| [Terrain generation](terrain-generation.md) | `TerrainRecipe`: landscapes from a seed, with eroded slopes and surfaces that fit them, and `mfe terrain` |
| [Worlds of tiles](terrain-worlds.md) | `TerrainWorld`: generated land of many kilometres, whose tiles are made while the game runs |
| [Water](water.md) | Ponds and lakes, `River`, `Ocean`, the water material and water queries |
| [Surf](surf.md) | `Surf`: waves that are simulated on a terrain, break and run up the beach |
| [Procedural trees](procedural-trees.md) | The tree generator, `TreeInstance`, tree materials and `Forest` |
| [Voxel trees](voxel-trees.md) | `Forest.VoxelDistance`: trees at middle distance as cubes, drawn by compute |

## Planned

Proposals for work that is not built yet, or that records how a shipped feature was designed.

- [Terrain](../proposals/terrain.md): the proposal the terrain was built from
- [Terrain generation](../proposals/terrain-generation.md): the plan for what is still to come there: the look, and a panel in edit mode
- [Water](../proposals/water.md): the proposal the water was built from
- [A beach that simulates its water and sand](../proposals/beach-simulation-demo.md): a demo with flowing water, wet sand
  and floating bodies on the GPU

## Related

- [Sky](../rendering/sky.md): the sky over the world
- [Clouds](../rendering/clouds.md): clouds and their shadows
- [Paths](../navigation/paths.md): curves fitted to the terrain
