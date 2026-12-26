# Worlds of tiles

A `TerrainWorld` is generated land that is far larger than one [terrain](terrain.md), 8 km by default. Its rivers and valleys run through all of it. Only the tiles near the camera are there in full detail, made
while the game runs, and the rest is drawn simply, as far as you can see.
([ADR 0452](../../memory/decisions/0452-tiles-are-made-in-play-from-a-coarse-map.md), [ADR 0453](../../memory/decisions/0453-the-game-puts-things-on-a-tile-as-it-is-made.md), [plan](../proposals/terrain-generation.md).)

![8 km of the alps preset: from the air, on foot and from above](../images/terrain-worlds/alps.jpg)

The colours and the grass are the preview's: a game brings its own textures and plants.

## Make one

```bash
just mfe terrain new Assets/Worlds/alps.mfres --preset alps --size 8192   # above 2048 m it is a world of tiles
just mfe terrain generate Assets/Worlds/alps.mfres                        # makes the coarse map, in Assets/Worlds/alps.map/
just mfe terrain render Assets/Worlds/alps.mfres -o /tmp/alps.png         # shows it, tiles and all
```

Commit the file and its `.map` folder, 13 MB for 8 km: a game that ships them starts at once. Without the map the game makes it the first time it is asked for, which takes a minute or more, and logs a warning.
After a change to the recipe run `generate` again. Until then the old map is used, with a warning.

In code it is `TerrainPresets.CreateWorld("alps", 8192)`, or a `TerrainWorld` with a [`TerrainRecipe`](terrain-generation.md) of your own, then `MakeMap()`, `ResourceSaver.Save(land, path)` and `SaveMap()`.

## Show it

The tiles are the cells of a [streamed world](../engine/world-streaming.md):

```csharp
var land = ResourceLoader.Load<TerrainWorld>("Assets/Worlds/alps.mfres");
land.Material = ground; // one TerrainSplatMaterial3D for all tiles, its layers in the order of the recipe's surfaces
world.Spawn(new StreamedWorld(ResourceHandle.Of(new StreamedCells { Land = land })));
world.Add(camera, new StreamingSource { Radius = 700f, Ahead = 300f, Far = 9000f });
```

- Give the camera a `CameraView.Far` as large as the source's `Far`.
- `WorldStreaming.IsSettled` says when the ground around the source is there. Wait for it before you set a player down.
- `Material`, `WaterMaterial` and `FoliageTypes` are used by every tile. Plants keep to their surfaces by themselves ([surfaces](terrain-generation.md#surfaces)):
  `land.FoliageTypes = GrassMesh.Meadow(1, green)` is a [meadow](terrain.md#foliage) on the first layer. They are placed on workers as the camera comes near, up to a little beyond their `CullDistance`, and are gone again behind it.
- `Holes` are the mouths of caves: [holes](terrain.md#holes) with places in the world.
- **What stands on the land** is [put there by the game](#put-something-on-it) as the tiles are made, or goes into cell files as in any streamed world. `StreamedCells.Cells` then names the cells that have a file, and the ground comes before what the file has.
- `HeightAt(x, z)` and `WaterLevelAt(x, z)` answer everywhere, also where no tile is loaded, from the coarse map: without the small shapes that the tiles add, so up to a few metres off. `Terrains.TryGetHeight` is exact, on tiles that are there.
- Tile (0, 0) has the origin of the world in its middle. Places far away count from their own [`WorldCell`](../engine/ecs.md), so nothing shakes there.

## Put something on it

A forest over 60 km² is too much for files, and need not be in any: like the ground it can be worked out where the camera is. `Populate` is called for every tile and for every stand-in, on a worker, before
it comes into the world:

```csharp
var land = ResourceLoader.Load<TerrainWorld>("Assets/Worlds/alps.mfres"); // before the scene: the cells use the same one
land.Populate = tile =>
{
    var trees = new List<TreePlacement>();
    // … for each place of a grid that is fixed to the world (tile.X + x, tile.Z + z), with random numbers made from it:
    if (tile.LayerAt(Forest, x, z) > chance && tile.NormalAt(x, z).Y > 0.8f && tile.WaterDepthAt(x, z) == 0f && !tile.IsHole(x, z))
        trees.Add(new TreePlacement(new Vector3(x, tile.HeightAt(x, z) - 0.1f, z), yaw, scale, species));
    var stand = tile.Own(new TreePlacements(species, CollectionsMarshal.AsSpan(trees)));
    tile.World.Add(tile.Spawn(LocalTransform.Identity), new Forest(ResourceHandle.Of(stand)) { ImpostorDistance = tile.IsFar ? 1f : 85f, Collision = !tile.IsFar });
};
```

- `TerrainTile` answers for the ground (height, normal, layers, water, holes) in metres from the corner of the tile. What is spawned with `Spawn`, or into its `World`, comes and goes with the tile.
- **The same tile has to get the same things each time.** Take random numbers from the place in the world, not from a running generator, and what crosses an edge fits too.
- **A stand-in** (`IsFar`) is on screen while its tile is not, up to `StreamingSource.Far`. Give it what is seen from there, for example every second tree of the tile as an impostor, with a `MaxDistance`, and
  nothing solid. It is hidden in the frame in which the tile has come.
- `Own` lets a resource go with the tile. Share the species of trees, meshes and materials between the tiles and do not own them.
- `TerrainLayer.FarColor` is the colour of a layer on the stand-ins, for the floor of a forest that is green from afar.

## Sizes

| Property | Default | |
|---|---|---|
| `SizeMeters` | 8192 | All of the land, a whole number of tiles |
| `TileMeters` | 256 | A tile, which is a cell too |
| `Recipe.VertexSpacing` | 1 | Between two points of a tile. The recipe's own size does not count |
| `MapSpacing` | 4 | Between two points of the coarse map, at most 4097 a side. Half as much takes four times as long |
| `FarSpacing` | 8 | Between two points of the stand-ins |

## Which step runs where

The steps of the recipe up to the last one that needs the whole land run once, on the coarse map: `ValleyErosion`, `HydraulicErosion`, `ThermalErosion` and `RiversAndLakes` (`TerrainStep.NeedsWholeMap`), and all before them.
**The steps after it run for each tile, in full detail.** So put what is smaller than the map can show at the end:

```csharp
new RiversAndLakes { … },                              // the last that needs the whole land
new GullyErosion { WidthMeters = 34, Strength = 0.4f }, // on every tile
new HillShape { WidthMeters = 26, HeightMeters = 0.7f },
```

The channels of the rivers are cut into the tiles after these steps, because a river is often narrower than the space between two points of the map. Surfaces are laid on the tiles too.

A step of your own that looks further than its `Apron` returns true for `NeedsWholeMap`.

## How it works

| Type | Role |
|---|---|
| [`TerrainWorld`](../../MainframeEngine/Src/Scene/Terrain/Worlds/TerrainWorld.cs) | The resource: sizes, `MakeMap`, heights anywhere |
| [`TerrainWorld.Tiles.cs`](../../MainframeEngine/Src/Scene/Terrain/Worlds/TerrainWorld.Tiles.cs) | A tile: the map between its points, the steps after it, the rivers, the lakes, the surfaces |
| [`TerrainWorld.Far.cs`](../../MainframeEngine/Src/Scene/Terrain/Worlds/TerrainWorld.Far.cs) | A stand-in: one mesh with up to four levels, colours at the vertices, water, and an edge that hangs down |
| [`TerrainWorldMap`](../../MainframeEngine/Src/Scene/Terrain/Worlds/TerrainWorldMap.cs) | The coarse map and its files: `height.png` and `water.png`, 16 bits, and `soil.png` |
| [`RiverTrench`](../../MainframeEngine/Src/Scene/Terrain/Generation/RiverTrench.cs) | A river's channel, cut from its curve |
| [`StreamedCell`](../../MainframeEngine/Src/Ecs/Streaming/StreamedCell.cs) | Makes tiles and stand-ins on workers, with their meshes and physics shapes |

- **Tiles meet bit for bit.** Every point is worked out from its place in the whole land and never from its place in the tile, and a tile is made with as much around it as its steps look at. Heights, water and surfaces on an edge are therefore the same from both sides. The material's
  noise is fixed to the world, and [neighbours](terrain.md#tiles-several-terrains-one-material) shade their edge alike.
- **A river is a piece in every tile** it crosses. The pieces share their end point and its direction.
- **Tiles are made on their own two threads**, each from start to end. They do not use the [job workers](../engine/jobs.md), because frames wait for those.

## Measured

On a cloud machine with four cores, in Release:

- The map of 8 km of `alps` takes 78 s, with 58 rivers. 4 km of `hills` take 25 s.
- `land.mfscene` in `Examples/Scale` flies over those alps at 100 m/s, without a renderer. No tile came too late. After the first six seconds no frame took over 14 ms, and 99 of 100 were below 3.5 ms.
- Not measured yet: the same flight with everything drawn, on the M5.

```bash
dotnet build Examples/Scale/Scale.Desktop -c Release
cd Examples/Scale/Scale.Desktop/bin/Release/net11.0
dotnet Scale.Desktop.dll --scene Assets/Scenes/land.mfscene --max-frames 4200 --report /tmp/land.json --fail-on check
```

The first run makes the map. `mfe run` has a fixed frame time and so makes the tiles on the main thread: run the game itself to time this.

## Known limits

- A tile cannot be sculpted or painted: it is made again when the camera comes back.
- All tiles have one material and one recipe. Surfaces that differ from region to region come from the rules, by height for example.
- A stand-in changes to its tile at once, without a fade. Set the source's `Radius` so that it happens far enough away.
- Between the points of the map a valley floor is smooth. What makes it rough are the steps after the map.
- There is no [walkable ground](../navigation/navigation.md) for the tiles by themselves.

## Testing

`WorldStreamingTests.Land`: the tiles are the ground of the cells, and leave nothing behind; edges, water and rivers across tiles; the same tiles from the files of the map; stand-ins; physics shapes made ahead; sizes that do not fit. `MfeTerrainTests`: `new` and `generate` for a world.
