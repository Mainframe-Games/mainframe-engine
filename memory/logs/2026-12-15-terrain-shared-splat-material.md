---
summary: >-
  Terrain tiles share one TerrainSplatMaterial3D (#265, ADR 0296): the renderer keys splat entries by (material,
  terrain) with one packed copy of the layer arrays per material; Terrain3D neighbours hang border skirts and shade edge
  vertices across the edge.
---

# 2026-12-15: Terrain tiles sharing one splat material

Branch `feature/terrain-shared-splat-material`. Medium change (issue #265, option 1), no plan file.

## What changed

- `MeshRenderer`: `_materials` is keyed by `(Material, Terrain3D?)` (`MaterialKeyComparer`); terrain chunks with a splat
  material acquire `(material, chunk.Terrain)`. `MaterialGpu.Terrain`. `TerrainSplatArrays` (new, in
  `TerrainSplatGpu.cs`): the packed arrays and the parameter UBO, one per material in `_splatArrays`, prepared once a
  frame, reference-counted; `TerrainSplatGpu` keeps the terrain's weight maps and set. `MeshRenderer.SplatArrayCount`.
- `Terrain3D.NeighborNegativeX/PositiveX/NegativeZ/PositiveZ` (mutual, runtime only): border skirts hang where a
  neighbour continues the ground; edge vertex normals reach into the neighbour's heights (same vertex count and
  spacing); setting a neighbour, building, and height edits within one vertex of the edge refill the facing chunks.
- Docs: terrain.md § Tiles, materials-and-meshes.md, testing.md, README + landing feature line. ADR 0296.
- Tests: `Terrain3DTests.NeighboursAreMutualAndHangTheirBorderSkirts`,
  `EdgeNormalsMatchAcrossTheTileEdgeAndOneLargeTerrain`; render test
  `TerrainTilesSharingOneSplatMaterialRenderLikeOneTerrain` (`terrain-splat --count 4`, compared with the
  `terrain-splat` golden at 0.25%).

## Decisions

- ADR 0296: tiles over larger spacing; mutual neighbours; weights stay per tile.

## Dead ends

- None in code. Measured (moltenvk): the 2 × 2 tiles differ from the one-terrain golden in ~500 pixels with neighbours
  and ~1750 without (the default 0.5% tolerance, 1536, would barely catch the regression, so the test uses 0.25%).

## Verified

- See the PR body (gates). `terrain-splat --count 4 --alloc 150:240`: 0 B, validation clean.

## Not verified

- No lavapipe run of the tiles test locally: it compares against the existing lavapipe `terrain-splat` golden in CI.
- Walkaway's 2880 m islands not tried; a 2048 m tile pair not measured for memory.

## State changes

- None.

## Next

- Walkaway: after the next engine release, share one material across its two tiles and link them as neighbours.
