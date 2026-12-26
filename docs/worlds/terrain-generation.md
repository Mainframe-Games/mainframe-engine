# Terrain generation

A `TerrainRecipe` is a seed, a list of steps and a list of surfaces. `TerrainGenerator` makes ordinary [`TerrainData`](terrain.md) of it: mountains, hills, canyons, dunes and islands with eroded slopes, and rock,
grass, scree and snow where they belong.
Nothing of it runs while the game draws, and what comes out can be sculpted, painted and planted like any other terrain.
([Plan](../proposals/terrain-generation.md), [ADR 0446](../../memory/decisions/0446-land-is-generated-on-the-cpu-with-exact-maths.md), [ADR 0447](../../memory/decisions/0447-water-runs-in-rounds-and-counts-in-integers.md).)

![The alps preset from the air and on foot](../images/terrain-generation/alps.jpg)

Land larger than one terrain, up to 16 km and more, is a [world of tiles](terrain-worlds.md) with the same recipes. The colours and the grass in these pictures are the preview's: a game brings its own textures and plants.

## mfe terrain

The way to work is to change the recipe, look at the picture, and repeat:

```bash
just mfe terrain new Assets/Worlds/alps.mfres --preset alps        # alps, hills, canyon, dunes or island
just mfe terrain render Assets/Worlds/alps.mfres -o /tmp/alps.png  # from the air, on foot, at the water, from above, and the ridge map
just mfe terrain generate Assets/Worlds/alps.mfres                 # writes Assets/Worlds/alps.terrain/
```

- `render` also takes a finished `terrain.mfres`, or the name of a preset. `--seed 7` shows another land of the same kind, and `--views above,ridges` needs no GPU. It shows each surface in its `PreviewColor`, and lets grass grow around the camera on the green ones.
- `generate` prints the time, the lowest and highest point, the shares of flat (under 10°) and steep ground (over 40°), and the *pits*, points lower than all around them. Rain would stand there. [`HydraulicErosion`](#water) leaves none above the sea. The beds of lakes and rivers do not count.
- **Work done by hand is safe.** The terrain remembers what the generator wrote (`TerrainData.GeneratedHash`). When the heights or the paint were changed since, or were never generated, `generate` writes nothing and says so. `--force`
  replaces them. Foliage of a terrain of the same size stays either way, and so do paint and water when the recipe makes none. **Water that you painted is replaced** by a recipe with `RiversAndLakes`, without asking.
- **In the running game**, [edit mode](../tools/edit-mode.md#terrain-recipes) (F9) lists the recipe of a selected terrain, and makes the terrain again while you drag its numbers.
- `new --size 8192`, or any size above 2048, makes a [world of tiles](terrain-worlds.md#make-one). `generate` and `render` know it by themselves.
- `--json` gives the numbers to a script or an agent.

![The hills preset from the air and on foot](../images/terrain-generation/hills.jpg)

## In code

```csharp
var recipe = new TerrainRecipe
{
    Seed = 42,
    Steps =
    [
        new MountainShape { WidthMeters = 1300, HeightMeters = 640 },
        new HillShape { WidthMeters = 340, HeightMeters = 70 },
        new GullyErosion { WidthMeters = 190, Strength = 0.7f },
    ],
};
var data = TerrainGenerator.Create(recipe);             // new, with a range of heights that fits
var report = TerrainGenerator.Generate(recipe, data);   // or over one that is there
```

- `TerrainPresets.Create("alps")` gives a preset to change.
- **Several tiles**: `Generate(recipe, data, origin)` takes the place of the tile's corner in the world of the recipe. Tiles side by side get the same heights along their edge, unless the recipe has `ValleyErosion`, `HydraulicErosion`, `ThermalErosion` or `RiversAndLakes`: those need the whole map, and a [`TerrainWorld`](terrain-worlds.md) gives it to them.
- **Time**: 2049² points of `alps` with its surfaces take about 14 s on four cores of a cloud machine, in Release, and 2.7 s without the water. It runs on the [job workers](../engine/jobs.md) and waits for them, so a game calls it from a loading screen or a thread of its own, and not from
  inside a job. A `CancellationToken` stops it, and the terrain is then as it was.
- **A range of its own**: `Generate` keeps the terrain's `HeightMin` and `HeightMax`. `TerrainGenerationReport.CutOff` counts the points beyond them, and `Lowest` and `Highest` say what would fit.

## Steps

Every step has `Enabled`, `Amount` (how much of its change is kept), `SeedOffset` for another arrangement, and `PatchMeters` with `PatchShare` to work only in patches of the land. They run from first to last.

| Step | What it does |
|---|---|
| `HillShape` | Rolling hills in several sizes |
| `MountainShape` | Ranges with ridges that branch, and valley floors between them (`Valleys`) |
| `CanyonShape` | Winding canyons, cut into what is there |
| `DuneShape` | Dunes across a wind, gentle on one side and steep on the other |
| `HeightmapShape` | A 16-bit grey PNG, for example of a real place |
| `Terraces` | Shelves and steep faces, as in layered rock |
| `IslandShape` | Land within a radius, then a beach at height 0 and the bed of the sea |
| `ShoreShape` | Gentler ground near the height of the sea, so that a gentle coast gets a beach. Last, in a world of tiles too |
| `LevelGround` | A level round or square place at a height you give, for a house or a camp, with a slope around it |
| `GullyErosion` | Gullies and the ridges between them on every slope |
| `ValleyErosion` | Valleys that join and grow on their way to the edge of the map or the sea |
| `HydraulicErosion` | Rain: rivers that wind, small valleys between them, soil laid down as fans and valley floors |
| `RiversAndLakes` | Lakes in wide valleys, and rivers that run into them, to the sea or to the edge |
| `ThermalErosion` | Loose ground slides until it lies no steeper than it can |

A shape is added to the land, or joins it as `Blend` says: `Highest`, `Lowest` or `Replace`.

![The presets canyon, dunes and island](../images/terrain-generation/canyon-dunes-island.jpg)

### Gullies

`GullyErosion` lays stripes that run down the slope, and repeats that with smaller ones that follow the slopes the larger made. That is where the branches come from. The method is Rune Skovbo Johansen's
[Fast and Gorgeous Erosion Filter](https://blog.runevision.com/2026/03/fast-and-gorgeous-erosion-filter.html), written here from the article. The published code has another licence (MPL-2.0), so **do not copy from it**.

It looks at each point alone. So it is fast and tiles fit, but a gully can end halfway down, and valleys do not join into rivers: that takes [water](#water). Put it after the shapes, and before `IslandShape` or `Terraces`,
which would otherwise get gullies on the beach and the shelves.

### Water

`GullyErosion` does not know where water runs. Two steps do:

- **`ValleyErosion`** works out how much land drains through each place, and cuts down faster where that is more and the ground is steeper. It sets the large layout. Put it after the shapes and before the gullies.
- **`HydraulicErosion`** lets drops of rain run down the land. They dig where they are fast and much, and drop their soil where they slow down. It runs on coarse grids first, for the large rivers, and on finer ones after (`Sizes`).
  Put it after the gullies. The method is that of Nicholas McDonald's [SimpleHydrology](https://github.com/weigert/SimpleHydrology).

What to turn first:

| To get | Set |
|---|---|
| Deeper valleys | `Strength` of either, or `Rivers` for the large rivers only |
| Crags, or soft hills | `SteepestSlope` of both, and `Softness` |
| An island | `SeaMeters = 0`, and `HydraulicErosion` after `IslandShape` |
| It faster | A larger `CellMeters`: twice as large takes about a quarter of the time |

- **All land drains.** After `HydraulicErosion` no point above the sea is lower than all around it.
- It writes two maps for the surfaces and for steps after it: `TerrainField.Flow`, the land that drains through each point in square metres, and `TerrainField.Deposit`, the soil laid down in metres.
- **They need the whole map**, so tiles made one by one do not fit each other. `ThermalErosion` reads only its neighbours, and tiles with it fit.

### Rivers and lakes

![A river runs into the lake of the hills preset](../images/terrain-generation/rivers-and-lakes.jpg)

`RiversAndLakes` goes last. It digs up to `Lakes` lakes, `LakeMeters` deep, where valleys are widest, and lays up to `Rivers` rivers along the largest flows. A river starts where `SourceArea` square metres drain through one place.

- **Where you want a lake**: `LakesAt` takes places, X and Z in metres from the corner of the land and Y how deep it is dug. The largest stream within 120 m of the place is dammed there, and the lake lies up the valley from it. These come before the `Lakes` that find their own place.
- **A lake** becomes the [water layer](water.md#ponds) of the terrain, with nothing more to do. It is level, and spills over where a river leaves it.
- **A river** is a `Curve3D` in `TerrainData.Rivers`. It never runs uphill, and it is wider the more land drains into it. Its channel is in the ground already, so give it to a [`River`](water.md#rivers) and do not carve it:

```csharp
foreach (var course in data.Rivers)
    world.Spawn(new LocalTransform(terrainPosition), new River(ResourceHandle.Of(course)));
```

- A [`FoliageType`](terrain.md#foliage) and other objects keep out of the water when the river beds have a layer of their own: `new SurfaceRule { Layer = 3, Flow = new(30_000, 120_000) }`, as in the presets.
- `Create` sets `MaxWaterDepth` to the deepest lake. The water layer has 255 steps, so the ground under a lake of 20 m has steps of 8 cm. `Generate` keeps the terrain's `MaxWaterDepth`, and makes a lake less deep when it is deeper than that.

## Surfaces

`TerrainRecipe.Surfaces` says what lies where. Each `SurfaceRule` covers a splat layer's share of the ground, and is laid over the ones before it:

```csharp
Surfaces =
[
    new() { Layer = 0 },                                                                              // grass, everywhere
    new() { Layer = 1, Amount = 0.45f, PatchMeters = 90, PatchShare = 0.3f },                         // dry patches in it
    new() { Layer = 3, Slope = new(12, 22), SlopeLimit = new(44, 37), BelowCliffs = 1 },              // scree, where stones come down
    new() { Layer = 2, Slope = new(35, 44) },                                                         // rock, on steep ground
    new() { Layer = 4, Height = new(360, 460), SlopeLimit = new(62, 50) },                            // snow, but not on walls
],
```

A condition is a range `(from, to)`: not met at the first number, fully met at the second, and fading between them. With the larger number first it is met *below*. `(0, 0)` is no condition.

| Condition | What it looks at |
|---|---|
| `Slope`, `SlopeLimit` | Steepness in degrees; two of them, for ground between two slopes |
| `Height`, `HeightLimit` | Height in metres |
| `Hollow` | Above 0 in gullies and at the foot of slopes, below 0 on crests |
| `Ridge` | The ridge map of `GullyErosion`: −1 in a gully, 1 on the crest between two |
| `Deposit` | Metres of soil that the water and the slides laid down: fans, valley floors |
| `Flow` | Square metres of land that drain through here: some 50 000 for a brook, a million for a river |
| `BelowCliffs`, `CliffMeters` | Going uphill from here, is there a cliff, and how near |
| `PatchMeters`, `PatchShare` | Only in patches |

- `Ragged` breaks the edge between two surfaces into tongues and islands.
- The presets use six layers, `TerrainPresets.Layers`: grass, earth, rock, scree, snow, sand. A `TerrainSplatMaterial3D` for them has its layers in this order.
- **Plants follow by themselves.** Give a [`FoliageType`](terrain.md#foliage) the layers that it grows on (`LayerMask = 1` for the grass layer), and it keeps off the rock. Scattered objects do the same.
- The weights are the same on every machine and in every tile, like the heights.

## Colour and wet ground

`TerrainRecipe.Ground` is a `GroundLook`: how the colours of the surfaces vary over the land. Without it each layer looks the same everywhere, and from the air it shows. The presets have one.

![Hills without and with a GroundLook](../images/terrain-generation/ground-look.jpg)

| Property | Default | What it does |
|---|---|---|
| `Lush` | (0.5, 0.78, 0.42) | What the colour is multiplied by, at most, where water gathers: valley floors, hollows, banks |
| `Worn` | (1.8, 1.38, 1.2) | The same on crests, spurs and edges |
| `ReachMeters` | 30 | How far from a stream its water shows on flat ground; it shows much less uphill |
| `PatchMeters`, `Patches` | 460, 0.8 | Patches of drier and greener ground that have no other reason, and how much they show |
| `Wetness` | 1 | How wet the ground is within some 7 m of streams and lakes: darker, and a little smoother |

- The generator writes it into the terrain's [ground map](terrain.md#layers-and-files), which `TerrainSplatMaterial3D` draws its layers with. It needs `Surfaces`, and streams only show with a `HydraulicErosion` in the recipe.
- **Say how much each layer takes** with [`TerrainLayer.ColorMap`](terrain.md#terrainsplatmaterial3d): 1 for grass and earth, about 0.3 for rock, 0 for snow, which would turn green.
- On a terrain with water in its steps, the map ends at the edge of the terrain. The tiles of a [`TerrainWorld`](terrain-worlds.md) agree on it across their edges, and the land far away takes its colours too.
- It adds about a sixth to the time that a tile takes (117 to 136 ms on a cloud machine, tiles of 256 m at 1 m).

## A step of your own

Derive from `TerrainShape` (a height for a place), `TerrainChanger` (a new height for a height) or `TerrainStep` (the whole `TerrainField`, with `ForRows` for the workers). A step that reads its neighbours says how far in `Apron`.

## The same land on every machine

A recipe gives the same bytes on macOS, Linux and Windows, with any number of workers. So a game can save the seed instead of the land, and players of one server stand on the same ground. The tests hold one hash per preset, on CI's three systems.

- Only `+ − × ÷`, square roots and `Floor` decide a height, never `MathF.Sin`, `Pow` or `Exp`, which differ between systems. A step of your own has to follow this too.
- **Save `TerrainGenerator.Version` beside the seed.** It grows when a change to the engine makes other land from the same recipe.
