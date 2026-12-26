# Terrain

## Purpose

An entity with a `Terrain` component draws and collides a square heightmap terrain from a `TerrainData` resource: chunked meshes with LOD,
per-chunk trimesh collision built from the exact render triangles, exact height/normal/surface/water queries and an
analytic raycast. Layers live as PNG images next to the scene. This is the core of G8a ([proposal](../proposals/terrain.md),
[ADR 0149](../../memory/decisions/0149-terrain-trees-water-engine-features.md),
[ADR 0153](../../memory/decisions/0153-terrain3d-core.md), [ADR 0156](../../memory/decisions/0156-terrain-splat-material.md), foliage:
[ADR 0157](../../memory/decisions/0157-terrain-foliage-scatter.md), objects:
[ADR 0273](../../memory/decisions/0273-terrain-objects-list-and-nodes.md), tiles:
[ADR 0296](../../memory/decisions/0296-terrain-tiles-share-splat-material.md)); the design is modelled on
[TerraBrush](https://github.com/spimort/TerraBrush) (MIT, © 2023 spimort) — no TerraBrush code or art is used.

Built so far: the data and its files, both profiles' knobs, the Realistic profile's geometry (smooth normals,
geomipmapped chunk LOD with skirts), collision (`CollisionMode.All`), queries, the edit API with undo tiles, the
layers saved beside the scene, the Realistic look (`TerrainSplatMaterial3D` with `TerrainLayer`s), the [Faceted look](#faceted-look)
(`TerrainMaterial3D`), [foliage scatter](#foliage) (grass, ferns, pebbles), [object scatter](#objects) (scenes with
stable ids), and the editor's [Terrain dock](#editing) (create, sculpt, paint, water, foliage, objects; ADR 0270) with
painted foliage density, and [worlds of several terrains](#tiles-several-terrains-one-material) sharing one splat
material. [Terrain generation](terrain-generation.md) makes the heights from a recipe. Not yet: the objects' `MultiMesh` render mode, a foliage build radius outside a [world of tiles](terrain-worlds.md),
`CollisionMode.NearBodies` (a stub that builds every chunk) and sub-rectangle texture uploads.

## Terrains of entities

An entity with a `LocalTransform` and a `Terrain` is a terrain ([ADR 0394](../../memory/decisions/0394-the-ground-is-neither-node-nor-entity.md)). Its place is the corner of the map; it is never turned or scaled.

```csharp
world.Spawn(new LocalTransform(new Vector3(-128, 0, -128)),
    new Terrain(ResourceHandle.Of(data), ResourceHandle.Of<Material>(splat)) { MacroTexture = true });

[System]
private static void KeepOnTheGround(ref LocalTransform place, in Sheep sheep, Res<Terrains> terrains)
{
    if (terrains.Value.TryGetHeight(place.Translation.X, place.Translation.Z, out var height))
        place.Translation.Y = height;
}
```

- **`Terrains`** is in the world of every scene tree. `Of(entity)` gives the `TerrainGround` with all the [queries](#queries) and [edits](#edits), `At(x, z)` the one whose map is over a place, and `TryGetHeight` its height. A system that edits asks for
  `ResMut<Terrains>`, so that no other one reads meanwhile.
- **When**: a terrain is there from the start of the frame after it was spawned, before the first step of physics, and one spawned in `Update` from the end of that phase. Until then `Of` gives null. An edit shows in the same frame, and its collision is there in the next step.
- **Its chunks, water and plants are entities** attached to it, made and despawned by the engine. They are not part of a saved scene. `Visible = false` hides them, and the ground stays solid.
- **Terrains of one size that stand edge to edge** are [neighbours](#tiles-several-terrains-one-material) by themselves.
- **Objects**: `ScatterObjectType.Scenes` are the variants, models or scenes, each with one entity that has no parent. That entity gets a `ScatteredObject` with the id and the terrain. Objects are not attached to the terrain,
  so one with a dynamic body moves freely. `Terrains.ObjectOf(terrain, id)` finds one, and `Of(terrain).Data.RemoveObject(id)` takes it away.
- **Scenes**: saving writes the layers beside the scene ([below](#layers-and-files)), and a scene that loads behind a loading screen builds the ground on the loading thread.
- **From 1.x**: `mfe scene upgrade` turns a `Terrain3D` into one.

## Key types

All in [`Src/Scene/Terrain/`](../../MainframeEngine/Src/Scene/Terrain/).

| Type | What |
|---|---|
| `TerrainData : Resource` | knobs (exported) + layers (in memory, PNG on disk); quantising, load/save, edits |
| `Terrain` (component), `Terrains` (world resource) | the terrain of an entity, and what finds and shows them ([above](#terrains-of-entities); in `Terrain/Entities/`) |
| `TerrainGround` | what `Terrains.Of(entity)` gives: meshes, levels, collision shapes, queries, edits, `Changed` |
| `TerrainGrid` (struct) | the grid maths: diagonal rule, `HeightAt`, normals, `Raycast` (2D DDA over chunks, then quads) |
| `TerrainEdit`, `TerrainEditRecord`, `TerrainEditTile` | `Begin(layers)` / `End()`: before/after chunk tiles, `Undo()` / `Redo()` |
| `TerrainProfile`, `TerrainDiagonal`, `TerrainLayers`, `TerrainCollisionMode` | enums |
| `TerrainHit`, `TerrainChange` | `(Position, Normal, Distance)`; `(Layers, Cells, Chunks, FromUndo)` |
| `TerrainSurface : Resource`, `TerrainMaterial3D : Material` | the Faceted look ([below](#faceted-look); in `Src/Rendering/Resources/`) |
| `TerrainLayer : Resource`, `TerrainSplatMaterial3D : Material` | the Realistic look ([below](#terrainsplatmaterial3d); in `Src/Rendering/Resources/`) |
| `TerrainLayerPacker`, `TerrainSplatArrays`, `TerrainSplatGpu`, `TerrainSplatParams` (internal) | layer arrays (per material), per-terrain GPU state, parameter block (`Src/Rendering/Terrain/`) |
| `FoliageType : Resource` | one kind of foliage in `TerrainData.FoliageTypes` ([Foliage](#foliage), in `Terrain/Foliage/`) |
| `TerrainFoliage` | the plants of a terrain (`TerrainGround.Foliage`): one multimesh per (tile, type), thinned for the camera every frame |
| `GrassMesh` | procedural `Clump`, `Fern`, `Rock` meshes with the foliage streams, and `CreateMaterial()` |
| `ScatterObjectType : Resource` | one kind of object in `TerrainData.ObjectTypes` ([Objects](#objects), in `Terrain/Objects/`) |
| `TerrainObject`, `TerrainObjectChange` (record structs) | `(Id, Type, X, Z, YawDegrees, Scale)`; `(Instance, Added)` |
| `ScatteredObject` (component) | on the entity of an object: its id and its terrain |

## Coordinates and grid

- **Origin at the map corner.** Terrain-local X and Z run from 0 to `SizeMeters`; world = the entity's position + local.
  A terrain is never turned or scaled.
- `N = SizeMeters / VertexSpacing` quads per side; vertex `(i, j)` sits at `(i·s, h, j·s)`. Heights are stored row by
  row (`j·(N+1) + i`), X along a row, Z down the rows, row 0 first — the same layout as the images.
- **Cells** (paint layers): one per quad (Realistic, `CellSize = VertexSpacing`) or four per quad (Faceted, half a quad).
- **Chunks**: `ChunkQuads = ChunkMeters / VertexSpacing` quads per side, even and dividing `N` (`Validate`). Neighbours
  repeat their shared edge vertices from the same heights, so edges match bit for bit.
- **Diagonal rule.** `Checkerboard` (default) splits quad `(i, j)` along A `(i+1, j)–(i, j+1)` when `i + j` is even,
  B `(i, j)–(i+1, j+1)` when odd; `Uniform` is A everywhere. Triangles are counter-clockwise from above: A
  `(00, 01, 10)`, `(10, 01, 11)`; B `(00, 11, 10)`, `(00, 01, 11)`. Chunk origins are even, so every chunk (and every
  LOD level's own grid) shares one index pattern.

| Knob (`TerrainData`) | `Create(Realistic, …)` | `Create(Faceted, …)` | Notes |
|---|---|---|---|
| `Profile` | Realistic | Faceted | fixed once loaded |
| `SizeMeters` | caller | caller | ≤ 2048 (Realistic), ≤ 1024 (Faceted); ≤ 2049² vertices |
| `VertexSpacing` | caller (0.5–1) | caller (2) | |
| `ChunkMeters` | 64 quads' worth | 16 quads' worth | the forest: 32 m at 0.5 m (64 quads, 8 × 8 chunks for 256 m) |
| `HeightMin` / `HeightMax` | −64 / 192 m | −16 / 48 m | 16-bit range: 3.9 mm / 1 mm steps |
| `Diagonal` | Checkerboard | Checkerboard | |
| `MaxWaterDepth` | 1.2 m | 1.2 m | depth of a full water layer |
| `CollisionLayer` / `CollisionMask` | 1 / 0 | 1 / 0 | of the chunks' bodies |
| `CollisionMode` | `All` | `All` | `NearBodies` is a stub (= `All`); `None` builds no bodies |
| `CastShadows` | true | true | of the chunks |

The layout knobs throw once the layers are loaded (`EnsureLoaded`); change them by importing into new data.

## Layers and files

`TerrainData` holds no pixels in its JSON. The layers are images in its folder (`LayerFolder`: the folder of
`ResourcePath`, or set explicitly):

| File | Profile | Format | Contents (default) |
|---|---|---|---|
| `terrain.mfres` | both | JSON | the knobs |
| `heightmap.png` | both | 16-bit grey, (N+1)² | `h = HeightMin + v / 65535 · (HeightMax − HeightMin)` (flat at 0) |
| `splat-0.png`, `splat-1.png` | Realistic | RGBA8, cells | weights of layers 0–3 and 4–7, sum 255 with `splat-2.png` (layer 0) |
| `splat-2.png` | Realistic | RGBA8, cells | weights of layers 8–11 (0; only once one of them holds weight) |
| `ground.png` | Realistic | RGBA8, cells | the ground map: RGB multiplies the colour of the layers (128 = 1), A = how wet the ground is (128, 128, 128, 0; only once it changes something) |
| `surface.png` | Faceted | RGBA8, cells | R = surface id (0) |
| `user.png` | both | RGBA8, cells | four game channels (0) |
| `water.png` | both | RGBA8, (N+1)² | R = depth fraction of `MaxWaterDepth`; G, B, A reserved (0) |
| `foliage-0.png`, `foliage-1.png` | both | RGBA8, cells | painted foliage density of types 0–3 and 4–7 (only once painted) |
| `objects.json` | both | JSON | the scattered objects and the next id ([Objects](#objects); only once an object existed) |

- **Heights are quantised as they are written** (`QuantizeHeight`), so save → load gives the same floats.
- A missing file loads as its default; code-made data (`TerrainData.Create`) works with no folder at all — the forest
  generates its terrain in code (`SetHeightsFrom`, `SetWeightsFrom`, `SetWaterDepthFrom`).
- `SaveLayers(folder)` writes only dirty layers (all non-default ones when the folder changes), each to `x.tmp` then
  renamed; a layer back at its default deletes its file. No `.png.mfmeta` sidecars are written yet.
- **Water and the bed.** The stored height is the water surface; the **bed** (`BedHeights` = height − depth) is what is
  drawn, collided and queried. `HeightAt + WaterDepthAt` is the water surface. Wet chunks draw a water surface
  (`GetChunkWater`, `WaterMaterial`, default a `WaterMaterial3D`) and the terrain is an `IWaterBody3D` in
  `World3D.Water` ([water.md → ponds](water.md#ponds), ADR 0159).
- **Carve records.** [`Rivers.Carve`](water.md#carving) keeps the heights it replaced in the data, saved by `SaveLayers` as
  `carve_<id>.json` ([water.md → carving](water.md#carving)).
- **Scene save.** Saving a scene of entities (`EntityScene.Save`) also writes the terrains in it: inline data goes to `<scene>_terrain/terrain.mfres` with
  its layers beside it (it becomes external, so the scene references it by UID); external data rewrites its `.mfres` and dirty layers in its own folder.
- **Ground map** (Realistic; `TerrainLayers.Ground`, `HasGroundMap`): how the colour of the ground varies, and where it is wet. The generator writes it from a
  [`GroundLook`](terrain-generation.md#colour-and-wet-ground); a game may write it with `SetCells`. It is layer 3 of the splat maps' array, so it takes no image binding of its own.
  The macro texture has its colours too; the probe bake and the foliage do not.
- **Splat layers** (Realistic): up to `MaxLayers` (12) in three maps of four. The third map (layers 8–11) exists only
  once one of those layers holds weight (`SplatImageCount` 2 or 3): a terrain that never uses them keeps the two-map
  format — the same `splat-0/1.png` bytes, no `splat-2.png` (a stale one is deleted on save), no third map in memory or
  on the GPU — and an older terrain folder loads unchanged. `SetWeights` takes 1–12 weights per cell (eight, as ever,
  for layers 0–7; nine for a ninth layer: `weights.Length / cells.Area`, missing layers 0); a `SetWeightsFrom`
  generator gets a 12-long span of zeros. Each cell sums to 255 over all three maps; while layers 8–11 are zero it is
  normalised over the first eight exactly as before. `PaintSurface`, `GetLayerWeight`, `GetSurface` / `SurfaceTagAt`,
  `GetCells`/`SetCells` (`Surface` image 2), undo tiles, foliage masks, the macro texture and the probe bake all take
  layers 8–11.
- `GetSplatTexture(0|1|2)`: the splat maps as linear, unmipmapped, bilinear, clamped `Texture2D`s (texel centres at
  cell centres: UV = local XZ ÷ size; map 2 is zero until used), kept in sync with edits — each edit re-uploads the
  whole map for now. The splat material binds the maps in use as one `Texture2DArray` (internal `GetSplatArray`, two
  or three layers), so twelve layers cost no extra image binding.

## Chunks and LOD

A terrain builds one mesh per chunk and level, and `Terrains` shows them with one entity each, attached to the terrain. The entity of a chunk's finest level has
its collider as well. They are `Generated`: scenes leave them out. Other `Data` builds the terrain again.

- **Meshes.** One `ArrayMesh` per (chunk, level): chunk-local positions (the entity stands at the chunk's origin), smooth
  normals from central differences of the full heightmap (one-sided at the map edge, so seams agree; across it into a
  [neighbour's](#tiles-several-terrains-one-material) heights), UV = terrain-local
  XZ ÷ `SizeMeters`. All chunks of a level share one index array. Drawn by the normal mesh renderer (culling,
  batching, shadows, ID picking) with `Terrain.Material` (any `Material`; none: `TerrainGround.DefaultMaterial`, matte grey).
- **Geomipmapping with skirts (Realistic).** Up to four levels (vertices every 1st, 2nd, 4th, 8th quad; fewer when a
  level would have an odd quad count). Each level is a separate compact mesh (≈ 1.33× the LOD 0 vertices) because G6.4's
  index-only `MeshSurface.Lods` do not exist yet; showing one
  level means toggling the visibility of prebuilt entities, which is free. Every level carries a skirt: each edge vertex repeated
  below, triangles in both windings, so a chunk next to any level shows no crack. It hangs as deep as two levels can be apart
  at that part of the edge, plus one quad, and not beside a [hole](#holes): deeper ones hung into caves. Skirts on the map border collapse (zero depth, degenerate), unless a neighbouring terrain continues the ground
  there.
- **Selection** (once a frame, when the camera's place is final): per chunk, the coarsest level
  whose error (the largest height difference from LOD 0 over the chunk, `GetChunkLodError`) projects to at most 1 px at
  the camera's distance to the chunk box — `error · 935 · LodBias ≤ distance` (1080 px over 60°). With fine noise the
  1 px rule keeps LOD 0 out to ~50 m per 5 cm of error; `LodBias` < 1 drops levels sooner. Shadow casters draw the
  level the camera sees. Allocation-free.
- **Faceted** builds one level and no skirts.

## Faceted look

`TerrainMaterial3D` (G8a.4, `Src/Rendering/Resources/TerrainMaterial3D.cs`, `Terrain/TerrainFaceted.vk.frag.slang`): the
Faceted profile's flat palette look. A Faceted terrain with no `Material` draws with its own default instance
(`TerrainGround.RenderMaterial`, `TerrainMaterial3D.CreateDefault()`: Grass, Meadow, Dirt, Sand, Rock, Snow, Path and a banded
Lawn, with footstep tags).

![The terrain-faceted render test: palette facets with a dirt path, a sand beach, rock on the crest, a banded lawn and a box's shadow](../../Tests/MainframeEngine.RenderTests/Goldens/moltenvk/terrain-faceted_frame0010.png)

| Export | Default | |
|---|---|---|
| `Surfaces` | `[]` (default instance: 8) | `TerrainSurface { Name, Tag, Color, Stripes, StripeColor }`, the index is the id in `surface.png` (append-only); at most 32 |
| `StripeWidth`, `StripeAngleDegrees` | 1 m, 0° | two-tone bands of surfaces with `Stripes`, world-aligned |
| `TintChannel`, `TintColor`, `TintStrength`, `BandStart` | −1, olive, 1, 0.5 | a user channel tints toward the colour and, where it is at least `BandStart`, lets the bands show (grass that turns banded when cut) |
| `Roughness`, `ShadingMode` | 0.9, `Pbr` | lit like `StandardMaterial3D` (Blinn-Phong uses a 0.05 / 8 matte) |

Per fragment: the exact **face normal** from the position's derivatives (flat facets on shared vertices, flipped up), the
cell's id fetched from the surface map (`TerrainData.GetSurfaceTexture()`, nearest; UV = terrain UV), its palette colour
(`TerrainMaterial3D.Palette`, a 32 × 2 sRGB texture: row 0 colours, row 1 stripe colours with alpha = bands; ids past the
palette are magenta), bands **box-filtered** over the pixel footprint (an exact integral of the square wave, so far bands
fade to the mix instead of shimmering), the tint from the user map (`GetUserTexture()`), decals, the standard lighting and
fog. It runs on the shared mesh pipeline layout (`ShaderSetId.MeshTerrainFaceted`; albedo slot = surface map, normal slot
= palette, emission slot = user map), is prepassed and takes decals; casters and the ID pass draw it as any opaque surface.
The maps follow edits: `TextureGpu` re-uploads a code-created one-level texture of the same size and sampling **into the
same image** (`GpuTexture.Update2D`), so painting allocates nothing (`terrain-faceted`'s 0 B gate repaints every frame) —
the whole map, not a sub-rectangle yet. `SurfaceTagAt` reads the surfaces' tags.

## TerrainSplatMaterial3D

The Realistic look (ADR 0156): a `TerrainSplatMaterial3D { Layers = [...] }` as the `Material` of a `Terrain`. The chunks draw it
with their own terrain's splat maps; no other wiring. Several terrains can share one material
([Tiles](#tiles-several-terrains-one-material)). On another mesh, or on a Faceted terrain, layer 0 covers everything.

| `TerrainLayer` | Default | What |
|---|---|---|
| `Name`, `Tag` | "" | display name; game key (`TerrainGround.SurfaceTagAt(x, z)` returns the strongest layer's tag: footsteps) |
| `Albedo`, `Normal`, `Orm`, `Height` | null | sRGB colour; OpenGL normal map; occlusion/roughness/metallic; optional height (R) |
| `TilingMeters` | 4 | world metres per repeat (layer UV = world XZ ÷ tiling) |
| `HeightBlendContrast` | 0.2 | 0 = the higher layer wins outright; 1 = a soft weight blend |
| `Tint`, `NormalScale` | white, 1 | multiplies the albedo; scales the normal map's slopes |
| `ColorMap` | 1 | how much of the ground map's colour the layer takes: less for rock, 0 for snow |
| `Porosity` | 0 | How much water the ground soaks up: where the waves of a [`Surf`](surf.md#wet-sand) have been it is dark and smooth. Sand is 1 |

| `TerrainSplatMaterial3D` | Default | What |
|---|---|---|
| `Layers` | [] | up to `MaxLayers` (12); index = splat channel (0–3 in `splat-0.png`, 4–7 in `splat-1.png`, 8–11 in `splat-2.png`) |
| `LayerTextureSize` | 1024 | packed size of every layer image (3 × 8 × 1024² RGBA8 with mips ≈ 128 MB, 12 layers ≈ 192 MB; 512 is a quarter); up to 4096 packed whole, up to 8192 when the arrays stream (block compression and `rendering.textureStreaming`, [Texture streaming](../rendering/texture-streaming.md#what-streams)) |
| `TriplanarStartDegrees` / `EndDegrees` | 35° / 45° | slope range over which every layer fades from planar to triplanar |
| `AntiTiling` | true | hex-tiling in the near band |
| `DetailDistance` / `FarDistance` / `FarTilingScale` | 60 m / 150 m / 4 | the near band to `DetailDistance`, the far band past `FarDistance`, both blended between |
| `MacroStrength` / `MacroScaleMeters` | 0.15 / 48 m | low-frequency brightness and warmth variation |

- **Packing** (`TerrainLayerPacker`, on the render thread when the layers' textures change): three `Texture2DArray`s of
  `LayerTextureSize`² with full GPU mips — albedo (sRGB), normal and ORM (linear) — one layer per `TerrainLayer`.
  Images of another size are box-filtered down or bilinearly resampled up with wrapping (the layers tile). Missing
  textures pack as white albedo, a flat normal and ORM (1, 0.9, 0).
- **Block compression** (ADR 0301, [Texture compression](../assets/texture-compression.md#terrain-arrays)): when every layer
  texture asks for `compression`, the arrays are BC7 sRGB albedo, BC5 normal, BC7 UNORM ORM and a BC4 height array,
  copied block for block from each texture's own chain when it is a `LayerTextureSize × 2ᵏ` square, packed on the
  thread pool (the old arrays stay bound meanwhile): 3.4× less GPU memory.
- **Height** (the albedo array's alpha, or the BC4 height array) comes from `Height` when set; else the albedo's own alpha when it has one (any
  texel below 255: the common "albedo + height" packing, also Godot Terrain3D's); else the ORM's occlusion (crevices are
  low); else 0.5.
- **Per fragment** (`Terrain/TerrainSplat.vk.frag`): the splat maps (layers of one array) bilinear at the chunk UV —
  the third only for a material past eight layers on a terrain that has it → the four strongest
  weights (two in the far band; nothing painted = layer 0) → each layer sampled: planar on world XZ with an analytic
  frame (+X, +Z), hex-tiled in the near band, and/or triplanar (three plain lookups weighted by |N|⁴) on slopes →
  height blending `wᵢ' = max(hᵢ + wᵢ − (maxⱼ(hⱼ + wⱼ) − contrastᵢ), 0)`, normalised → albedo × tint, ORM, normals
  blended in world space after a whiteout blend per projection (Golus) → macro noise → `shadeLightsPbr` →
  `applyFog`. Every lookup is `SampleGrad` with gradients taken first, so skipped layers and the band and slope
  branches keep mip selection defined.
- **Hex-tiling** is written from Mikkelsen 2022 (JCGT 11(2)): a triangle grid over the UV plane, a random rotation and
  offset per vertex (a PCG hash), three lookups blended by barycentrics^7 weighted towards the brighter sample, normals
  rotated back. 9 fetches per layer instead of 3; off in the far band.
- **Cost** in texture fetches: 2 for the weights (3 with layers 8–11); per layer with a non-zero weight (at most 4 near, 2 far) 9 near
  (hex), 3 far, plus 9 on slopes (triplanar); the transition band between the distances pays both bands.
- **Rendering** is the mesh renderer's, with the material's own set 2 and pipeline layout
  ([Materials & meshes](../rendering/materials-and-meshes.md#terrainsplatmaterial3d-adr-0156)): chunks keep LOD, skirts, culling,
  batching, picking and shadows (opaque casters, no material). Painting re-uploads the splat-map array through its
  version (a third map arrives as a new array), and the set follows. Set 2 holds three layer arrays, the one
  weight-map array and the height array (the albedo array again when uncompressed, ADR 0301): 5 images, 15 in the
  fragment stage ([Binding budget](../rendering/materials-and-meshes.md#binding-budget-adr-0172-0175)). The arrays and the parameter
  block are the material's, once; the set and the weight maps are per terrain (ADR 0296).
- **Mip requests and streaming** (ADR 0302, [Texture streaming](../rendering/texture-streaming.md#terrain)): while streaming is on or
  the dev overlay's Textures panel looks, each visible chunk asks for the finest level of every layer painted on it, from `LayerTextureSize`, the layer's
  tiling and the band, into the material's shared arrays (tiles ask together). `TerrainData.ChunkLayerMask` lists a
  chunk's layers (weight over 8/255 in some cell), rebuilt lazily after splat writes. With streaming on and block
  compression, the three arrays stream whole as one entry, resident from the finest layer request, from per-layer KTX2
  (each layer's own chain or one cache encode, heights from their own entry) and hold no managed pixels.

## Tiles: several terrains, one material

A Realistic terrain is at most 2048 m (`MaxVerticesPerSide` 2049 at 1 m). A larger world is a grid of terrains
(ADR 0296, issue #265), each with its own `TerrainData`, all drawing **one** `TerrainSplatMaterial3D`:

```csharp
var material = ResourceHandle.Of<Material>(new TerrainSplatMaterial3D { Layers = [grass, dirt, rock, sand] });
world.Spawn(new LocalTransform(Vector3.Zero), new Terrain(ResourceHandle.Of(westData), material));
world.Spawn(new LocalTransform(new Vector3(2048, 0, 0)), new Terrain(ResourceHandle.Of(eastData), material));
```

- **One copy of the layers.** The mesh renderer keys a splat material's GPU entry by (material, terrain): each terrain
  gets its own set binding its own weight-map array, and every set binds the material's one `TerrainSplatArrays` (the
  packed layer arrays and the parameter UBO, packed and uploaded once a frame at most, reference-counted by the
  terrains). Two 2048 m tiles at 2K layers hold one copy of the arrays, not two (`MeshRenderer.SplatArrayCount`).
  Each terrain's chunks still batch among themselves; a material change re-uploads the shared block once.
- **Placement.** Tiles sit edge to edge by their positions (tile size apart) and repeat the shared edge's row of
  heights: generated from one world function (`SetHeightsFrom((x, z) => H(x + ox, z + oz))`) they meet bit for bit.
  Layer UVs, triplanar projection and the macro noise are world-space, so the textures continue across the edge.
- **Streaming.** One terrain for each cell of a [streamed world](../engine/world-streaming.md) loads and goes with it.
- **Generated tiles.** A [`TerrainWorld`](terrain-worlds.md) makes them from a recipe while the game runs, so they need no files.
- **Neighbours** are found by the engine: terrains of one size that stand edge to edge (`TerrainGround.NeighborNegativeX` and so on). They
  close the two gaps a lone terrain leaves at its border. Border chunks facing a neighbour hang their LOD
  skirts, so a coarse level beside the neighbour's fine one shows no crack (a lone terrain's border skirts collapse). Edge
  vertices take central differences across the edge from the neighbour's heights (when its data is Realistic with the
  same vertex count and spacing), so both tiles shade the edge alike, as one large terrain would. A new neighbour
  and a height edit within one vertex of the edge refill the facing border chunks.
- **Seams left.** The splat weights are not shared: each tile's last half cell (0.25–0.5 m) is clamped to its edge cell,
  so a weight that changes across the edge steps there instead of blending over one cell. Weights from one world
  function (`SetWeightsFrom`) make it a one-cell step; hand-painted edges should match. `terrain-splat --count 4` (the
  render test's map as 2 × 2 tiles of 32 m) matches the one-terrain golden within 0.25% of the pixels.
- **Not shared yet.** Foliage, objects, water, collision and queries are per tile (ask `Terrains.At` for the one under a point). The macro texture (ADR 0175) binds one terrain per world, so `TerrainBlend` surfaces on other tiles do not blend. `SmoothNormalAt` and the macro bake
  still use one-sided edge normals. A shared Faceted `TerrainMaterial3D` would read one terrain's surface map.

## Macro texture (ADR 0175)

An "RVT-lite" (G8e.7): `Terrain.MacroTexture` (off by default) bakes the terrain's surface from above into a
`TerrainMacroTexture`: a two-layer `Texture2DArray` of `MacroTextureResolution`² (2048: 12.5 cm over 256 m; 32 MB RGBA8,
43 MB with mips) covering the terrain. Layer 0: albedo stored as its square root (precision in the shade) and roughness;
layer 1: the world normal's x and z, and the ground height as a 16-bit code in blue and alpha (`HeightMin` +
code × `HeightStep`, sub-millimetre). Surfaces with `StandardMaterial3D.TerrainBlend` blend towards it near the ground
([Materials & meshes](../rendering/materials-and-meshes.md#terrain-blend-adr-0175)).

- **Bake** (`TerrainMacroTexture.Bake(data, material, resolution)`, CPU, every core): per texel the splat weights
  bilinear between cell centres, the four strongest, each layer's albedo and height at a 32² level of the packed layer
  images (`TerrainLayerPacker`), the splat shader's height blending, tints and macro noise (the same PCG value noise),
  each layer's mean roughness, and the terrain's smooth normal and bed height. A non-splat material bakes its albedo
  colour. ≈ 1.5–2 s at 2048² over eight 1024² layers (most of it decoding the layer images).
- **When**: on a worker thread when the terrain is built (the world blends from the frame it lands, a second or two
  later), and again half a second after the last edit (a stroke edits every frame) or a material change;
  `TerrainGround.RebakeMacroTexture()` bakes now. `IsBakingMacroTexture` while the build's bake runs.
- **Binding**: the world's first visible terrain with a macro texture is bound at set 0 binding
  7 (`FrameContext.TerrainMacroBinding`, a sampled image: shaders sample it with their own sampler and clamp the UV) with
  `FrameData.terrainMacroRect` (the corner's world XZ, 1 / size) and `terrainMacroHeight` (code 0's world height, metres
  per code, texels per side, 1 while bound). The render server uploads it the first frame it binds it and after each
  re-bake (`Texture2DArrayGpu`, deletion-queued). The terrain is translated, never rotated or scaled.
- **Not yet**: the proposal's distant-terrain shading from the macro and the probe baker's albedo from it.

## Foliage

`TerrainData.FoliageTypes` lists `FoliageType`s (append new ones at the end: the index is part of the placement hash).
Each type is drawn as one multimesh per **tile** (a chunk, or a chunk ÷ `Subdivisions` per side), an entity attached to the terrain, with the type's `Material`,
`CastShadows` and `CullDistance`.

| `FoliageType` | Default | |
|---|---|---|
| `Mesh`, `Material` | — | e.g. `GrassMesh.Clump(...)` + `GrassMesh.CreateMaterial()` |
| `Density` | 1 | instances per m² at full weight (grid spacing 1/√density) |
| `Jitter`, `RandomYaw`, `ScaleMin`/`ScaleMax` | 1, on, 0.8/1.2 | offset in the grid cell, rotation about up, uniform scale |
| `AlignToNormal`, `SinkMeters` | 0.3, 0.03 | tilt towards `SmoothNormalAt`; base pushed down (× scale) |
| `Seed` | 0 | another arrangement |
| `LayerMask` | 0 | splat layers (bits) whose summed weight is the growth probability (Faceted: surface ids); 0 = everywhere |
| `SlopeMaxDegrees`, `HeightMin`/`HeightMax` | 40°, ±100 km | limits (the slope fades over its last 5°; heights terrain-local) |
| `CullDistance`, `ThinBand` | 60, 25 m | full density to cull − band, none at cull |
| `Subdivisions` | 1 | tiles per chunk side: smaller tiles follow the thinning more closely, more draws |
| `CastShadows` | off | |

- **Painted density** (G8a.8): `foliage-0.png` (types 0–3 in RGBA) and `foliage-1.png` (types 4–7), one texel per cell,
  made on the first paint (no file and no memory before; all-zero maps are not written). A point's growth probability is
  the larger of the type's own rule (`LayerMask`, when `AutoGrowth`, the default) and its painted density, so painting
  adds foliage to a type that already grows and `AutoGrowth = false` makes a type grow only where painted. Edits record
  `TerrainLayers.Foliage` (both images) for undo and rebuild the touched tiles.
- **Placement** is deterministic: one jittered grid per type over the whole map; each grid point's values (accept,
  jitter, tile fuzz, yaw, scale, thinning key) are SplitMix64 hashes of (seed, type index, grid x, grid z). A point
  grows when its accept hash is below the layer weight × slope fade, it is dry (no water on its triangle) and inside the
  height limits. Same data, same instances; tiling and neighbour rebuilds never move them.
- **Fuzzy tiles, smooth thinning.** A point belongs to the tile under its position moved by a hashed offset of up to
  half a tile on each axis. Each tile's instances are sorted by a uniform hash key, and every frame it draws the first
  `f · n` (`MultiMesh.VisibleInstanceCount`), `f` = clamp((`CullDistance` − d) / `ThinBand`, 0, 1) with d the camera's
  distance to the tile centre; at 0 the tile hides. As membership near an edge is shared at random, the
  drawn density between tile centres blends their factors linearly — no line at tile edges or at the cull distance;
  single instances pop. 0 B and no upload: a `VisibleInstanceCount` change only moves the draw count (see
  [MultiMesh](../rendering/materials-and-meshes.md#multimesh-adr-0151)), and tiles set `MultiMesh.CustomAabb`.
- **Runtime quality scales** ([ADR 0180](../../memory/decisions/0180-forest-settings-menu.md)): `Terrain.FoliageDensity`
  (0–1) multiplies `f`, so every tile draws an even share of its sorted instances, and `Terrain.FoliageDistance`
  (0.1–2) multiplies `CullDistance` and `ThinBand`, and each tile's `VisibilityRangeEnd` follows. Both apply the next frame
  without a rebuild or an upload (a settings menu's ground cover density and distance). Density stays at most 1:
  more would need more instances, a rebuild.
- **Rebuilds.** A `Changed` with heights, splat weights or water rebuilds the tiles within half a tile (+ a vertex) of
  the touched cells; user channels rebuild nothing. A changed type (or its mesh) rebuilds that type; a new list
  rebuilds all. Every tile of the map is placed at load; only the tiles of a [`TerrainWorld`](terrain-worlds.md) place their plants when the camera comes near.
- **A meadow in one line:** `data.FoliageTypes = GrassMesh.Meadow(layerMask: 1, Color.FromArgb(98, 118, 54))`. It is four types: fine and fresh grass that closes the ground up to some 40 m, coarser grass out to `reach` (120 m), and tall dry
  stalks. Give the ground under it about the same colour, since that is what it fades into. It places 18 tufts per square metre, and an ordinary terrain places all of its plants when it loads, 0.8 GB for 1 km²: paint it where it is
  needed, or use a [world of tiles](terrain-worlds.md), which grows its plants only near the camera.
- **Meshes** (`GrassMesh`, vertex colours, no textures): `Clump(blades, height, width, bend, seed)` — tapered blades
  of four segments crossing at random yaws on a small disc, curving outward; `Fern(fronds, length, width, leaflets,
  seed)` — fronds arching up and drooping with a leaflet triangle each side per step; `Rock(radius, roughness, seed)`
  — a flattened, lobed icosphere sunk into the ground (draw it with `StandardMaterial3D`). Plants carry `Custom0` =
  (wind weight 0 at the root → 1 at the tip, 1 = leaf flutter, per-blade phase, AO darker at the root), UV v = 0 at the
  tip, colours root → tip, and normals leaning halfway to up; `CreateMaterial()` is a `FoliageMaterial3D` with no
  cut-out, `BackFace = Keep`, translucency 0.45, PBR, wind strength 0.6 and bend 0.5.

## Objects

Objects that need collision, scripts or removal (rocks, stumps, crates) are an explicit list with stable ids (G8a.9,
[ADR 0273](../../memory/decisions/0273-terrain-objects-list-and-nodes.md)), not foliage: a saved id always means the same
object, so a game can remove one (a felled tree) and remember that in its save.

| `ScatterObjectType` | Default | |
|---|---|---|
| `Name` | "" | the stable key games look the type up by (`TerrainData.ObjectTypeIndex(name)`) |
| `Scenes` | none | the variants, models or scenes (`EntityScene`): a hash of its id picks an object's |
| `SpacingMeters` | 4 | the Scatter brush's grid: at most one instance of the type per cell |
| `Jitter` | 0.4 | offset within the cell, a fraction of the spacing (at most 0.45, so each instance stays in its cell) |
| `RandomYaw`, `ScaleMin`/`ScaleMax` | on, 0.9/1.1 | for new instances |
| `SinkMeters` | 0 | the base sits this far under the ground (× scale) |
| `SlopeMaxDegrees`, `AvoidWater` | 40°, on | the Scatter brush skips steeper ground and water |

- **The list.** `TerrainData.ObjectTypes` (append new types at the end: instances store the index), `Objects`
  (`TerrainObject(Id, Type, X, Z, YawDegrees, Scale)`, terrain-local metres), `NextObjectId`, `AddObject(type, x, z, yaw,
  scale)` → id, `RemoveObject(id)` (0 B), `RestoreObject(o)` (puts a record back with its own id: undo; the next id never
  moves back), `GetObject(id)`, and the `ObjectsChanged` event. Ids start at 1 and are never reused. Y is not stored.
- **The file.** `objects.json` beside the layers: `{ "format": 1, "nextId": n, "objects": [[id, type, x, z, yaw,
  scale], …] }`, read on first use through `ContentFiles`, written by `SaveLayers` only when the list changed (or the
  folder moved). A terrain that never had an object has no file; one whose objects were all removed keeps it, for the
  next id. A file with a duplicate id, or an id at or above `nextId`, fails to load (`InvalidDataException`).
- **Spawning**: each object is its prefab, spawned at `(X, HeightAt − SinkMeters × Scale, Z)` with its yaw and scale. Its root, the one entity without a parent, gets a
  `ScatteredObject` with the id and the terrain, so a query over `Added<ScatteredObject>` sees new ones, and `Terrains.ObjectOf(terrain, id)` finds one. Objects are
  not attached to the terrain, so one with a dynamic body moves freely, and they are not saved with the scene.
- **Following the ground.** After a height or water edit (undo included) the objects over the touched triangles are put back on the new bed.
- **Removal.** `TerrainData.RemoveObject(id)` removes the record, and the entity is despawned the same frame, also when a system of the object's own asks for it. A
  change to the type list or to a type (a new variant, another sink depth) spawns every object again. An object whose type has no variant keeps its record and
  draws nothing.
- **Limits.** One full prefab per object: keep to about 2,000 per terrain (the dock warns above that). Forests of
  thousands of trees are a [`Forest`](procedural-trees.md#trees-of-entities), not
  terrain objects (ADR 0274).
- **Trees.** The tree inspector's Bake Variants writes tree scenes (a static body with the baked tree and its trunk
  capsule) and a `ScatterObjectType` listing them; add it to `ObjectTypes` and the Objects mode scatters them
  ([Procedural trees → Variants and scatter scenes](procedural-trees.md#variants-and-scatter-scenes), G8b.7).

## Collision

One static body per chunk (at the chunk's origin) whose `ConcavePolygonShape3D.Faces` are copied from the chunk's
LOD 0 render triangles (same heights, diagonal and winding — bit for bit). `HeightMapShape3D` is not used: its origin
and diagonal differ. An edit rewrites the faces array in place and reassigns it (the body rebuilds at the next step);
inside a `TerrainEdit` the touched chunks' collision waits for `End()`. See [Physics](../physics/physics.md#terrain-collision).

## Holes

A cave, a mine or a cellar needs a place without ground. `TerrainData.Holes` is a list of `TerrainHole`s, each a rectangle or an ellipse (`Round`) with a `Position` from the corner of the map, a
`Size` and a `YawDegrees`. Every quad whose middle it covers is neither drawn nor solid, rays pass through it, and no plant grows there.

```csharp
data.Holes = [new TerrainHole { Position = new(120f, 84f), Size = new(5f, 7f), YawDegrees = 30f }];
```

- The edge follows the quads, so it is jagged. Let rocks, a frame or a lip of the cave's own mesh stand over it.
- Assign a new list to change the holes: a change inside the list is not seen. The holes are saved in the resource, not in an image, and an undo does not record them.
- A chunk with a hole always shows its finest level, because a coarser one would close the hole.
- In a [`TerrainWorld`](terrain-worlds.md) the holes are the land's (`TerrainWorld.Holes`), with places in the world, and each tile takes those that reach into it. The stand-ins far away have none.

## Queries

World space, metres; outside the map they clamp to the edge. Main thread, 0 B.

| Query | Returns |
|---|---|
| `Contains(x, z)` | whether the point is over the map |
| `HeightAt(x, z)` | ground (bed) height on the drawn LOD 0 triangle — exact, not bilinear |
| `IsHole(x, z)` | whether a [hole](#holes) is there; `HeightAt` answers as if there were ground |
| `NormalAt(x, z)` | that triangle's face normal (what physics sees) |
| `SmoothNormalAt(x, z)` | vertex normals interpolated across the triangle (placement, shading) |
| `SurfaceAt(x, z, ignoreWater)` | strongest splat layer (Realistic; ties → lower index) or surface id (Faceted); `WaterSurface` (255) where there is water |
| `LayerWeightAt(layer, x, z)` | the cell's weight of a splat layer, 0..1 |
| `UserChannelAt(channel, x, z)` | the cell's user channel byte |
| `WaterDepthAt(x, z)` | water depth above the bed, interpolated on the same triangle; 0 when dry |
| `Raycast(origin, dir, max, out TerrainHit)` | analytic: clip to the map box, 2D DDA over chunks (each chunk's min/max rejects), then quads, both triangles from either side; vertical rays read `HeightAt` |

## Edits

Edits go to `TerrainGround.Data`, and the terrain follows. A system that edits asks for `ResMut<Terrains>`:

- heights: `GetHeights` / `SetHeights(Rect2I vertices, ReadOnlySpan<float>)`, `SetHeightsFrom(Func<x, z, h>)`;
- splat weights (Realistic): `SetWeights(Rect2I cells, ReadOnlySpan<float>)` (1–12 per cell, the same count for
  every cell — 8 as ever, 9 for a ninth layer — normalised to sum 255 by largest remainders),
  `SetWeightsFrom(TerrainWeightGenerator)` (a 12-long span per cell), `PaintSurface(center, radius, layer, strength)`
  (layers 0–11; the layer moves toward 1, the others scale; Faceted: writes the id);
- water: `SetWaterDepth(Rect2I vertices, depths)`, `SetWaterDepthFrom(...)`;
- raw texels: `GetCells` / `SetCells(TerrainLayers, image, Rect2I, uint RGBA)` for Surface (splat 0/1/2 or surface),
  User and Water.

Every write raises `TerrainGround.Changed(TerrainChange)` synchronously: the layers, the touched cells (for height/water:
the quads around the touched vertices) and the chunk rectangle. Height and water writes rebuild the meshes (all levels,
errors and skirts) of every chunk holding a vertex within one of the rectangle (normals use neighbours) and their
collision; paint rebuilds nothing. `TerrainGround.Edit.Begin(layers)` records, the first time a write touches a chunk, its
tile of each recorded layer (heights `(ChunkQuads + 1)²`, cells per splat image); `End()` rebuilds the deferred
collision and returns a `TerrainEditRecord` whose `Undo()` / `Redo()` write the tiles back (raised with `FromUndo`).

## Editing

> The editor and its panels know the scenes of 1.x: a `Terrain3D` below is that node. See [Editor phase-out](../proposals/editor-phase-out.md).

The editor's **Terrain dock** ([`MainframeEngine.Editor/Src/Terrain/`](https://github.com/Mainframe-Games/mainframe-editor/tree/main/MainframeEngine.Editor/Src/Terrain) in the editor repo, on the [viewport-tool API](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#viewport-tool-api),
[ADR 0270](../../memory/decisions/0270-viewport-tool-api.md)): while a `Terrain3D` is the only selection in a 3D tab, the
inspector shows a **Terrain** tab (`mountain` icon) and the view's left button edits the ground under a brush ring.

![The Terrain dock: Sculpt mode with the Raise tool, the brush settings, and the brush ring draped over a raised hill with its label](../images/editor-terrain.png)

- **No data:** the tab shows **Create terrain data** (profile, size, spacing); Create sets `Data` to
  `TerrainData.Create(...)` as one undo entry. The scene save writes the folder (`<scene>_terrain/`) through
  `Terrain3D`'s save hook.
- **Modes** (icon tabs): **Sculpt** (`mountain`): Raise, Lower, Smooth, Flatten (toward the first stamp's weighted mean),
  Set height (toward a target; Cmd/Ctrl+click picks it), Ramp (two clicks: a slope one brush wide between the two
  heights). **Paint** (`brush`): Faceted surface ids (crisp: a cell takes the id where the shape ≥ max(1 − strength,
  0.05)) or Realistic splat layers (the layer moves toward 1 by the weight, the others scale, renormalised to 255), and
  user channels (Value: blend toward a value; Id: write it under ≥ half the brush). **Water** (`droplet`): depth above the
  bed moves toward the Level. **Foliage** (`plant-2`): the chosen `FoliageType`'s painted density (types 0–7) moves
  toward the Density (Shift clears; see [Foliage](#foliage)). **Objects** (`cube`): the chosen `ScatterObjectType`
  (the list shows each type's count, and the total turns red above 2,000) with **Scatter** (`grain`: every grid cell of
  the type's spacing under the brush gets an instance when the brush weight is above the cell's hash and it holds none
  of the type yet, so painting over the same ground adds nothing; slope and water limits) or **Place** (`target`: one
  object per click); Shift removes the type's objects under the brush (Place: the nearest one), Cmd/Ctrl+click picks the
  type of the nearest object (see [Objects](#objects)). Paint, Water and Foliage also fill a dragged **rectangle**
  (snapped to cells or vertices).
- **Brush** (`TerrainBrush`): circle or square, size 1–256 m, strength (remembered per group: Sculpt 25 %, Paint and
  Water 100 %), falloff (the fraction of the radius that fades, smoothstep), spacing (5–100 % of the size), slope limits.
  Weight = shape × strength × slope pass. `TerrainStroke` lays stamps along the drag every spacing × size with the
  leftover carried over (at most 32 per move), so the stamps do not depend on the event rate; height tools also stamp
  under the pointer whenever 0.1 s passes without one, so holding the button keeps raising.
- **Keys and modifiers** (pointer over the view): Shift inverts (Smooth for Raise/Lower/Flatten/Set height, the eraser
  surface or layer, 0 for channels, dry for water), Cmd/Ctrl+click picks (height, surface, channel value, depth),
  `[` / `]` resize, `-` / `=` change strength (Alt+wheel and Shift+wheel too), Esc drops a ramp start or a rectangle.
- **Cursor:** a 48-point ring draped 5 cm above the ground (on top, not depth-tested) and an inner ring where the fade
  starts; blue, orange while Shift inverts, green while Cmd/Ctrl picks. The label beside the pointer reads
  "Raise · 16 m · 25 % · h 3.4 m · 12°" and is rebuilt only when a shown value changes.
- **Undo:** a stroke, ramp or rectangle runs inside `Terrain3D.Edit.Begin/End` and commits one `TerrainEditAction`
  (the chunk tiles before and after, uncompressed); undo and redo write them back, so foliage and collision follow. An
  Objects stroke or click commits one `TerrainObjectsAction` (the added and removed records), whose undo and redo put the
  same ids back.
- Every stamp reads its rectangle once and writes once (`TerrainBrushOps`), so undo is bit-exact and stamps have no
  order bias. The terrain's collision trimesh is hidden from Visible Collision Shapes (it is the drawn triangles).

Tested in the editor repo's `Tests/MainframeEngine.Editor.Tests/Terrain/` (brush, spacing, every tool through the real input path, undo,
save) and its `editor-walkthrough.qa` Terrain steps.

## Performance

Apple M5, Release, the forest's 256 m at 0.5 m (513² vertices, 8 × 8 chunks of 64 quads, 524k collision triangles):

| What | Measured |
|---|---|
| Generate heights (`SetHeightsFrom`) | ≈ 30 ms |
| Build chunks (4 levels each) | ≈ 40 ms |
| Collision, from entering the tree to the end of the first step | 24 ms, on the job workers |
| `HeightAt` | ≈ 23 ns, 0 B |
| `Raycast` across the map | ≈ 1 µs, 0 B |
| A 20 × 20 vertex `SetHeights` | ≈ 3 ms (+ the touched chunks' collision meshes, made on the job workers) |
| Steady-state frame | 0 B (unit gate with a walking character; render gate with an orbiting camera through LOD switches) |
| Foliage: place 472k instances (grass 7/m² in 16 m tiles, ferns, pebbles; 384 tiles) | ≈ 0.2–0.3 s at load |
| Foliage: per-frame thinning over 384 tiles | ≈ 8 µs, 0 B |
| Foliage: a 20 × 20 vertex `SetHeights` (terrain + foliage tiles) | ≈ 7–11 ms |
| Foliage drawn around a walker (grass to 45 m) | ≈ 27k clumps, 46 draws; GPU-bound ≈ 8.7 ms per frame at 1920 × 1080, ≈ 10.2 ms at 2560 × 1440 (≈ 8.3 ms display-capped without foliage) |

`CollisionMode.NearBodies` (building only chunks near moving bodies) is planned for larger maps.

## Testing

- Unit ([`Tests/MainframeEngine.Tests/Terrain/`](../../Tests/MainframeEngine.Tests/Terrain/)): `TerrainGridTests`
  (diagonal rule, winding, `HeightAt` on every triangle plane and continuous across edges, clamping, face/smooth
  normals, raycast against brute force for random, vertical, grazing, from-below and missing rays);
  `TerrainDataTests` (knobs and validation, idempotent quantising over all 65536 values, exact save/load, defaults
  not written, dirty-only writes, weight normalisation, `SurfaceAt`, splat texture sync, water bed; layers 8–11: the
  third map's round trip, an 8-layer terrain's unchanged `splat-0/1.png` bytes and no `splat-2.png`, stale-file
  deletion, 1–12 weights per cell, painting layer 10 and the splat array);
  `TerrainGroundTests` (headless tree: mesh layout and UVs, collision faces = LOD 0 triangles bit
  for bit, `HeightAt` = drawn triangles, world raycast, edits rebuild only touched chunks and raise `Changed`, LOD errors
  and selection, skirts, undo/redo bit-exact, data replacement, Faceted, water, a character's capsule standing
  1 cm (its safe margin) above the surface, a sphere resting on it, physics rays agree); `TerrainSaveTests` (scene
  save writes `<scene>_terrain/`, reload); `TerrainAllocationTests` (0 B queries and frames).
- Objects: `TerrainObjectsTests` (ids never reused and restored as they were, lookup by name, `objects.json` written only
  when changed, kept for the next id once emptied, carried to a new folder, a bad file reported; a copy of its prefab per object on the ground with its yaw and scale, coming and
  going with the list, height edits put them back on the ground, variants by id, type edits spawn again); the dock's Scatter, Shift removal and Place in
  `TerrainDockTests`.
- Foliage: `TerrainFoliageTests` (bit-identical placement wherever the terrain is and whatever the tiling, instances
  on `HeightAt`, density = the masked weights ± 6 %, water/slope/height exclusions, edits rebuild only nearby tiles,
  distance thinning monotonic within ± 8 % of the factor and hidden past the cull distance, unsaved, list changes);
  `TerrainFoliageAllocationTests` (0 B frames and updates with a moving camera); `GrassMeshTests` (streams, winding,
  determinism, closed outward rocks).
- PNG: [`PngGray16Tests`](../../Tests/MainframeEngine.Tests/Imaging/PngGray16Tests.cs).
- Splat material ([`TerrainSplatMaterialTests`](../../Tests/MainframeEngine.Tests/Terrain/TerrainSplatMaterialTests.cs)):
  packing (sizes, colour spaces, resampling both ways, defaults, the height sources in order, the content stamp),
  the parameter block, layer subscription and the 12-layer cap, the shader set, the terrain link and `SurfaceTagAt`
  (a ninth layer's tag too),
  and a scene round trip; the fragment-stage budget with the terrain set is in `ImageBasedLightingTests`.
- Render ([`TerrainFoliageRenderTests`](../../Tests/MainframeEngine.RenderTests/TerrainFoliageRenderTests.cs), scene
  `terrain-foliage`): grass, ferns and pebbles on the hill in the wind, golden at frame 30 (t = 0.5 s); a 0 B gate
  while the camera walks (tiles thin, hide, return); and a report of the cost on a 256 m map (`--count 1`, against
  `--count 2` without foliage).
- Render ([`TerrainRenderTests`](../../Tests/MainframeEngine.RenderTests/TerrainRenderTests.cs), scene `terrain`): a
  64 m noise hill at 0.5 m lit and shadowed by a low sun, golden at frame 10 (moltenvk, lavapipe), self-checks (one
  level per chunk, coarser far chunks, ray = `HeightAt`), and a 0 B allocation gate while the camera orbits.
- Entities: `EntityTerrainTests` (one level per chunk, heights as the data's, solid from the first step, edits, water, neighbours, objects, nothing left behind, not in saved scenes, 0 B frames), `TerrainSaveTests` (saved and loaded, the ground built beforehand).
- Render, scene `terrain-splat` (`TerrainSplatScene`): rolling ground, a mound and a plateau behind a steep cliff,
  four layers generated in code (grass, dirt with pebbles, layered rock, moss; height in the albedo alpha): a
  triplanar rock face, a dirt path and moss patches height-blended into the grass, the far band behind. Golden at
  frame 10 (moltenvk, lavapipe), self-checks (`SurfaceTagAt` on the cliff, the path and the meadow; every chunk drawn), and a
  0 B allocation gate while the camera orbits.
- Render, scene `terrain-splat-layers` (`TerrainSplatLayersScene`, no golden): two flat terrains with twelve-layer
  materials of plain tints; the captured frame shows layers 0, 4, 9 and 11 where painted on the one with a third map,
  and no layer 8 read from the second map on the one without.

## Changes from the proposal (editing)

- The dock is the inspector's third icon tab with generated RML (`data-tool-action`, `data-tool-field`), not a separate
  "Inspector | Terrain" strip over an RmlUi `viewport_tool` data model (ADR 0270).
- Undo tiles are kept uncompressed (no Deflate); TerraBrush-style brush mask PNGs, the X/Z axis lock and the Ramp's two
  extra edge-smoothing passes are not built (the band's cross-section is the brush fade).
- Height tools repeat every 0.1 s while the button is held, moving or not (the proposal: only while still), so a slow
  drag raises as much as a held click.
- Set height steps with the dock field, not Ctrl+wheel (Command keys belong to the view); Alt+wheel resizes and
  Shift+wheel changes strength.
- Falloff is the fraction of the radius that fades (0: a hard edge), the proposal's "fraction where the fade begins"
  read from the edge; the default 0.5 is the same.

## Changes from the proposal (objects)

- The list is `objects.json` (plain JSON like the carve records), not `objects.mfres` (ADR 0273).
- Only the `Nodes` render mode: `RenderMode` and the `MultiMesh` mode (flattened scenes, one compound body per chunk)
  are not built. G8b.7 left them out too: forests are `Forest`'s, which batches and collides per chunk already
  ([ADR 0274](../../memory/decisions/0274-tree-variants-and-scatter-scenes.md)).
- One `Objects` container for every instance, not one per chunk (`Objects/c<chunk>`); re-heighting walks the list and
  places only the instances over the edited triangles.
- No `AlignToNormal`: instances stand upright (yaw only).
- Shift removes the chosen type only (not "or all"); the single-click tool is called Place, and Shift+Place removes
  the nearest object of the type. Cmd/Ctrl+click picks the type of the nearest object.
- `RemoveObject` raises the data's `ObjectsChanged`, not `TerrainGround.Changed` (which reports image layers and
  rectangles).
- The sink is `SinkMeters × scale`, as foliage's.

## Changes from the proposal (Faceted look)

- `TerrainMaterial3D` shades PBR by default (roughness 0.9; Blinn-Phong through `ShadingMode`), as the engine's default
  shading moves to PBR (G6); the proposal used Blinn-Phong only.
- The palette lives on the material (`Surfaces`), not on `TerrainData`; a Faceted terrain without a material gets its own
  default instance rather than the shared grey `DefaultMaterial`.
- The cell modes (`Cell` / `Triangle`) and the editor overlays (Id-channel legend tint, a soft brush disc in the material)
  are not built: cells are the 1 m surface cells (`SurfaceAt`'s), and the dock draws its ring as overlay lines.
- Edits re-upload a map into the same GPU image (in place, 0 B) instead of recreating it; sub-rectangle uploads (G8a.1)
  remain open.
- Chunk sizes for new terrains are picked so they divide the map (`TerrainEditorTool.ChunkMetersFor`): the profile
  defaults (16 or 64 quads) only fit some sizes.

## Known gaps (next waves)

- Painting re-uploads whole maps (in place since G8a.4, 0 B); `Texture2D.SetPixelsRect` + region uploads (G8a.1/G8a.15)
  would upload only the touched rectangle. The Faceted material's `Triangle` cell mode and editor overlays (Id-channel
  legend tint, brush disc) are not built.
- The splat material has no per-layer triplanar/anti-tiling flags (every layer goes triplanar on
  slopes, every layer hex-tiles near) and no Blinn-Phong fallback; packing (decoding and resampling every layer image)
  runs synchronously on the render thread when a layer texture changes.
- Foliage: the build radius for a terrain of its own (the tiles of a `TerrainWorld` have it), `ChannelCutoff`, and `FoliageMaterial3D.FadeMode.Shrink` (G8b) so thinning
  instances shrink instead of popping.
- Objects: `AlignToNormal`, per-chunk containers, painting a forest from a terrain density layer (ADR 0274).
- `CollisionMode.NearBodies`, the analytic physics-ray registration (decision 2 of the proposal), brush mask PNGs and
  the X/Z axis lock.
- Inspector edits of a loaded `TerrainData`'s layout knobs throw (the dock's Create terrain data sets them for new data).
- Inline (never saved) terrain data does not survive an editor code reload (snapshots carry knobs, not pixels).
- When G6.4 lands, the per-level meshes can become index-only `MeshSurface.Lods` over one vertex buffer.

## Related docs

[Proposal](../proposals/terrain.md) · [Physics](../physics/physics.md) · [Materials & meshes](../rendering/materials-and-meshes.md) ·
[Scene serialization](../assets/scene-serialization.md) · [Testing](../tools/testing.md)
