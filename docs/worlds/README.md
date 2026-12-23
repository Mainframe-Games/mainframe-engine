# Terrain and worlds

Outdoor worlds are built from three systems that know about each other. `Terrain3D` draws and collides a heightmap
with painted layers, foliage and placed objects. Water covers ponds, lakes, rivers that carve the terrain, and an
open ocean with waves that gameplay can query. Trees are generated from a seed and scattered as forests with levels of
detail and wind.

## Pages

| Page | What it covers |
|---|---|
| [Terrain](terrain.md) | `Terrain3D`: heightmaps, levels of detail, collision, painted layers, foliage and objects |
| [Water](water.md) | Ponds and lakes, `River3D`, `Ocean3D`, the water material and water queries |
| [Procedural trees](procedural-trees.md) | The tree generator, `Tree3D`, tree materials and `TreeScatter` forests |

## Planned

Proposals for work that is not built yet, or that records how a shipped feature was designed.

- [Terrain](../proposals/terrain.md): the proposal the terrain was built from
- [Water](../proposals/water.md): the proposal the water was built from

## Related

- [Sky](../rendering/sky.md): the sky over the world
- [Clouds](../rendering/clouds.md): clouds and their shadows
- [Paths](../navigation/paths.md): curves fitted to the terrain
