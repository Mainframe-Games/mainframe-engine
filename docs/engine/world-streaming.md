# World streaming

A large world is kept as square cells, each a [scene of entities](../assets/entity-scenes.md) in a file of its own. The engine loads the cells near the camera or
the player, on workers, and takes them out again when they are far away. See [ADR 0411](../../memory/decisions/0411-a-streamed-world-is-scenes-in-cells.md).

## Make the cells

`StreamedCells.Split` takes a level apart. Run it from a tool of the game, in a project that has the game's components:

```csharp
using var world = new World();
ResourceLoader.Load<EntityScene>("Assets/Scenes/city_whole.mfscene").Spawn(world);
StreamedCells.Split(world, "Assets/Worlds/city.mfres", cellSize: 128f);
EntityScene.FromWorld(world).Save("Assets/Scenes/city.mfscene");
```

It writes `city.mfres` (the size and the list of the cells), a file such as `city.cells/3_-2.mfscene` for each cell that has something in it, `city.cells/far/` with a [stand-in](#far-cells) for each, and `city.cells/shared/` with the meshes and materials
that more than one cell uses. The world keeps what stays in the level, and one new entity with a `StreamedWorld`. Commit the files or make them in the build. An export packs them like every other
file in `Assets/`.

- An entity goes to the cell its topmost parent is in. What is attached to it goes along, and so does what it refers to in an `Entity` field, wherever that is.
- Cameras, suns, sources, and entities without a `LocalTransform` stay in the level, with all that hangs together with them. The parameter `stays` keeps more: what is larger than a cell, or always needed.
- Cells are 128 m wide by default. Cell (0, 0) has the origin of the world in its middle. Height does not count.

**Ground in tiles.** Make a large landscape of several [terrains that share a material](../worlds/terrain.md#tiles-several-terrains-one-material), each as wide as a cell and with its middle in the middle of one: for cells of
128 m, terrains of 128 m with their corners at −64, 64, 192 m and so on. `Split` puts each into its cell, with its layers beside the cell's file, and neighbours join without a seam as they come. Meshes and plants
are built on the worker that reads the cell. A terrain wider than a cell goes with the cell its middle is in, so keep such a one in the level with `stays`.

**Generated ground.** Set `StreamedCells.Land` to a [`TerrainWorld`](../worlds/terrain-worlds.md): the cells are then its tiles, which are made instead of read. `Cells` names those that have a file besides, with what stands on the ground, and `TerrainWorld.Populate` lets the game put things on every tile as it is made.

## Stream them

Give the camera or the player a `StreamingSource`:

```csharp
world.Add(player, new StreamingSource { Radius = 300f, Ahead = 150f });
```

| Distance from the source to the cell's edge | What happens |
|---|---|
| up to `Radius` | The cell must be there. If it is not yet, all of it comes in the first frame it can |
| up to `Radius + Ahead` | It is read, and its entities come in parts |
| up to `Radius + 2 × Ahead` | It stays if it is there |
| beyond | It goes |

`Ahead` is the time to load in metres: at 50 m/s, 150 m are three seconds. There may be several sources; a cell is there if one of them needs it.

The world resource `WorldStreaming` says how it stands: `IsLoaded(position)`, `IsSettled` (every cell within the radius is there), `LoadedCells`, `LoadingCells`, and `EntitiesPerFrame`, 1,000 by
default. A loading screen of `ChangeSceneToFileAsync` waits until it is settled and the stand-ins are there. A game that teleports its player waits by itself:

```csharp
[System]
private static void Land(Res<WorldStreaming> streaming, …)
{
    if (!streaming.Value.IsSettled)
        return; // still falling through nothing
}
```

## Far cells

A cell that is not loaded is drawn as its stand-in, as far as `StreamingSource.Far` (2,000 m by default, 0 for none). It is one entity with one simple mesh, which `Split` makes from the cell's
`MeshInstance`s. It goes in the frame in which all of the cell has come, and is back in the frame in which the cell is told to go, so there is no moment with neither.

- What is closer together than `farDetail` (0.5 m by default) becomes one: the pieces of a wall grow together, and a lamp post is gone. Then the mesh is simplified by as much again.
- Materials without textures go to the colours of the vertices, so that all of them are one draw for a cell. Those with textures keep them, and are a draw each.
- A terrain has a vertex every 4 m or so (at most 128 along a side), coloured by what it is painted with, and an edge that hangs down 4 m to close the gap to the finer one beside it. Water has the colour of its depths.
- Left out: blended materials, shaders of the game, skinned meshes, `MultiMeshInstance`s, trees, forests, the plants and objects of a terrain, and what has a `VisibilityRange` that ends.
- Stand-ins have no physics and cast only into the coarse shadow cascades.
- Give the camera a `Far` that reaches as far as the stand-ins.

Choose `farDetail` by where the stand-ins begin, at `Radius`: half a metre is about 2 pixels at 300 m with a field of view of 60° and 1440 lines. Without the native library `mfmeshopt` the meshes are merged and not simplified.

## Ground to walk on

Give the level [ground in tiles](../navigation/navigation.md#ground-in-tiles) of the size of a cell before it is split: each cell then brings its own, and paths lead from cell to cell. An agent whose target
is where nothing is loaded walks towards it, and on when the next cell has come. Baked ground without a `TileSize` belongs in the level, not in a cell.

## What the player changed

The entities of a cell are despawned with it, and come back as they are in the file. A game that keeps what changed there reads the event `CellStreamed`: with `IsLoaded` false it comes one frame before
the entities go, to save them, and with `IsLoaded` true when all are there, to put the changes back.

An entity that must not go with its cell, such as an enemy that follows the player, is spawned by the game and not in the cell's file.

## How it works

`SceneTree.Tick` calls `WorldStreaming.Advance` before anything else in a frame (profiler: `Streaming`):

1. Cells that were told to go lose up to `EntitiesPerFrame` entities. When all are gone, the file is released a frame later, with the meshes, materials and textures that nothing else uses.
2. Every cell's distance is taken from all sources, and those too far away are told to go.
3. The nearest missing ones are read, two at a time, and up to eight stand-ins besides. A worker parses the file, reads its images, builds its ground with the physics shapes and weight maps, its trees and its rivers, with the objects that the renderer and the physics need for them, and cuts the entities into slices of 256 that do not refer to one another.
4. The slices of the cells that are read come into the world as prefabs, nearest cell first and stand-ins last, up to `EntitiesPerFrame`. While one comes, the renderer spreads new buffers and textures over frames as it does
   behind a loading screen (`SceneLoadPacing`).
   What an entity shows is on the GPU in the frame in which it comes. What is hidden, such as the levels of detail of a tile's ground that are not drawn, follows a few meshes a frame, or when it is shown.

With `--sync-load`, `--fixed-fps` or a recorded input, cells are read on the main thread at once, so that they come in the same frame of every run. Such a run hitches and allocates where a real one does not. `--async-cells` puts them back on the workers, for a benchmark flight at a fixed rate or to count allocations.

## Measured

- 1,024 entities with a mesh come into a world and go again in 0.018 ms, 0 B (`StreamingBenchmarks`, on a cloud machine). The target of #445 is at most 0.5 ms per frame. Physics, transforms and the renderer take
  up the new entities in the same frame, which this does not count.
- A cell of `streamed_city`, 1,136 pieces, has a stand-in of about 3,900 triangles in one draw.
- Ground of 128 m a cell with a height every 0.5 m, passed over at 50 m/s without a renderer on a cloud machine: no cell was missing, and the longest frame took 4.4 ms, which is the physics taking up a tile.
- `streamed_city` in `Examples/Scale`, a city of 3.6 km by 1 km in 90 cells of 200 m, flown over at 50 m/s for a minute without a renderer on the same machine: no cell was missing, and the longest frame after the start took 2.2 ms.
- The same flight on the M5 with everything drawn, three times 68 s at 120 Hz: no cell was missing, and the longest frame took 13.9, 15.5 and 18.4 ms (target of #445: 20 ms). CPU 0.9 ms at p50 and 1.4 ms at p95, GPU 5.8 and
  6.4 ms. Three frames of each flight, at the same places, spent 4 to 15 ms in `Entity meshes extract`, most likely because a table there was copied whole when it was full, and the entities that had gone were looked for on one thread. It grows in
  pages and looks on the workers since; the M5 has not been measured again. The others over 3 ms are the wait for the display.
- A walk over the showcase's land of 8 km in tiles of 512 m, 600 frames in which one tile comes, with `--async-cells` on an M-series Mac: 0.31 MB of managed memory on the main thread, and 4.4 MB before the workers made what the
  trees, rivers, grass and weight maps need. The rest is about 1 kB for every mesh of the ground that goes to the GPU, four hidden ones a frame, the cell itself, and tables that grow when there are more entities than ever before.
- With the camera stopped at a change-over 448 m away, 711 of 3.7 million pixels changed.

```bash
cd Examples/Scale/Scale.Desktop/bin/Release/net11.0
dotnet Scale.Desktop.dll --scene Assets/Scenes/streamed_city.mfscene --max-frames 3600 --report /tmp/city.json --fail-on check
```

The first run writes the cells. `mfe run` and `mfe perf` have a fixed frame time, and so load on the main thread: run the game itself to time this.

## Known limits

- A stand-in is not cross-faded with its cell. Set `Radius` so that what `farDetail` loses is not seen at that distance.
- All cells have one level of stand-ins; there is no coarser one for several cells together.
- Models and scenes inside a level (`SceneInstance`) are written out into the cells by `Split`, and no longer follow their file.
- Entities that are replicated over the network are not covered: keep them out of the cells.

## Testing

`WorldStreamingTests`: what `Split` writes; what is there in the first frame, near, far and in between; workers; parts per frame; references; meshes that go along; events; a change of level; stand-ins, and that a place never has neither; a cell that was told to stop loading and is wanted again; ground in tiles, under a source that walks over it; a damaged
file; a place far from the origin; an exported pack; 0 B. The render test `streamed-land` walks to and fro over a generated land and limits what the tiles that come allocate.
