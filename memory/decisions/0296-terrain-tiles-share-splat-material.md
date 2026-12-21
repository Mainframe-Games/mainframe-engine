# ADR 0296 — Terrain tiles share one splat material; neighbours close the border seams

- **Date:** 2026-12-15
- **Status:** accepted
- **Docs:** docs/worlds/terrain.md#tiles-several-terrains-one-material, docs/rendering/materials-and-meshes.md#terrainsplatmaterial3d-adr-0156

## Context

A Realistic `Terrain3D` is at most 2048 m. Walkaway (solarpunk-colonysim) generates 2880 m islands, and 13 of 30 seeds
need two tiles. A `TerrainSplatMaterial3D` served one terrain (`Terrain` link, one GPU entry per material), so each tile
needed its own material and the renderer packed every layer texture twice: about 0.4 GB more at 2K (#265). The issue
offered two hooks: tiles sharing one material (preferred, smallest), or larger vertex spacing for bigger maps.

## Decision

- **Tiles, not bigger terrains.** Several `Terrain3D` nodes draw one `TerrainSplatMaterial3D`.
- **The mesh renderer keys a splat material by (material, terrain)** for terrain chunks: each terrain gets its own
  `MaterialGpu`, its own `TerrainSplatGpu` (weight-map array and set 2) and its own draws. The packed layer arrays and the
  parameter UBO move to `TerrainSplatArrays`, one per material, prepared once a frame and reference-counted. Other meshes
  keep one entry per material, reading the material's linked terrain as before.
- **Neighbours on `Terrain3D`** (`NeighborNegativeX/PositiveX/NegativeZ/PositiveZ`, mutual, runtime only): a border
  facing a neighbour hangs its LOD skirts, and its edge vertices take central differences across the edge from the
  neighbour's heights. Without them two tiles crack where their edge chunks pick different levels (border skirts
  collapse) and shade the edge from one-sided differences.
- **Weights stay per tile**: each tile's last half cell clamps to its edge cell. Documented, not fixed.

## Ruled out

- **Larger vertex spacing** (option 2): coarser geometry everywhere for one game's map size, and the layer memory
  question comes back at the next world size.
- **One node managing a world of tiles** (World Partition proxies): a new system; the engine adds the hook (ADR 0290).
- **A cache of packed arrays keyed by content stamp** (sharing between distinct materials with equal layers): the stamp is
  a hash, and a game can share the material itself.
- **Per-terrain clone materials** made by `Terrain3D`: every material edit would need copying, and code that reads
  `Terrain3D.Material` would see the clone.
- **Seamless weights** by padding each tile's weight maps with the neighbour's edge cells: a whole-map copy on every
  paint stroke, or the neighbour's maps bound in the shader. Weights from one world function leave a one-cell step.
- **Unity's one-way `SetNeighbors`**: a mutual link cannot be left half set.

## Consequences

- Two tiles of the same ground hold one copy of the layer arrays; the render test's map as 2 × 2 tiles matches the
  one-terrain golden within 0.25% of the pixels.
- A terrain sharing a material costs its own set and draws (chunks of different tiles do not merge into one draw).
- Foliage, objects, water, collision, queries and the macro texture (one terrain per world) stay per tile.

## Revisit when

- A game paints weights across tile edges by hand and the half-cell step shows.
- A game needs `TerrainBlend` or the macro texture across tiles, or a shared Faceted `TerrainMaterial3D`.
