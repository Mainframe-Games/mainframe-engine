# Terrain generation

A `TerrainRecipe` is a seed, a list of steps and a list of surfaces. `TerrainGenerator` makes ordinary [`TerrainData`](terrain.md) of it: mountains, hills, canyons, dunes and islands with eroded slopes, and rock,
grass, scree and snow where they belong.
Nothing of it runs while the game draws, and what comes out can be sculpted, painted and planted like any other terrain.
([Plan](../proposals/terrain-generation.md), [ADR 0446](../../memory/decisions/0446-land-is-generated-on-the-cpu-with-exact-maths.md).)

![The alps preset from the air and on foot](../images/terrain-generation/alps.jpg)

Water that carves valleys, rivers and worlds of many tiles are [planned](../proposals/terrain-generation.md#steps). The colours and the grass in these pictures are the preview's: a game brings its own textures and plants.

## mfe terrain

The way to work is to change the recipe, look at the picture, and repeat:

```bash
just mfe terrain new Assets/Worlds/alps.mfres --preset alps        # alps, hills, canyon, dunes or island
just mfe terrain render Assets/Worlds/alps.mfres -o /tmp/alps.png  # from the air, on foot, from above, and the ridge map
just mfe terrain generate Assets/Worlds/alps.mfres                 # writes Assets/Worlds/alps.terrain/
```

- `render` also takes a finished `terrain.mfres`, or the name of a preset. `--seed 7` shows another land of the same kind, and `--views above,ridges` needs no GPU. It shows each surface in its `PreviewColor`, and lets grass grow around the camera on the green ones.
- `generate` prints the time, the lowest and highest point, the shares of flat (under 10°) and steep ground (over 40°), and the *pits*, points lower than all around them. Rain would stand there: they go when the water simulation comes.
- **Work done by hand is safe.** The terrain remembers what the generator wrote (`TerrainData.GeneratedHash`). When the heights or the paint were changed since, or were never generated, `generate` writes nothing and says so. `--force`
  replaces them. Foliage and water of a terrain of the same size stay either way, and so does the paint when the recipe has no surfaces.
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
- **Several tiles**: `Generate(recipe, data, origin)` takes the place of the tile's corner in the world of the recipe. Tiles side by side get the same heights along their edge.
- **Time**: 2049² points of `alps` with its surfaces take 2.7 s on four cores of a cloud machine, in Release. It runs on the [job workers](../engine/jobs.md) and waits for them, so a game calls it from a loading screen or a thread of its own, and not from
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
| `GullyErosion` | Gullies and the ridges between them on every slope |

A shape is added to the land, or joins it as `Blend` says: `Highest`, `Lowest` or `Replace`.

![The presets canyon, dunes and island](../images/terrain-generation/canyon-dunes-island.jpg)

### Gullies

`GullyErosion` lays stripes that run down the slope, and repeats that with smaller ones that follow the slopes the larger made. That is where the branches come from. The method is Rune Skovbo Johansen's
[Fast and Gorgeous Erosion Filter](https://blog.runevision.com/2026/03/fast-and-gorgeous-erosion-filter.html), written here from the article. The published code has another licence (MPL-2.0), so **do not copy from it**.

It looks at each point alone. So it is fast and tiles fit, but it does not know where water would run: a gully can end halfway down, and valleys do not join into rivers. Put it after the shapes, and before `IslandShape` or `Terraces`,
which would otherwise get gullies on the beach and the shelves.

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
| `BelowCliffs`, `CliffMeters` | Going uphill from here, is there a cliff, and how near |
| `PatchMeters`, `PatchShare` | Only in patches |

- `Ragged` breaks the edge between two surfaces into tongues and islands.
- The presets use six layers, `TerrainPresets.Layers`: grass, earth, rock, scree, snow, sand. A `TerrainSplatMaterial3D` for them has its layers in this order.
- **Plants follow by themselves.** Give a [`FoliageType`](terrain.md#foliage) the layers that it grows on (`LayerMask = 1` for the grass layer), and it keeps off the rock. Scattered objects do the same.
- The weights are the same on every machine and in every tile, like the heights.

## A step of your own

Derive from `TerrainShape` (a height for a place), `TerrainChanger` (a new height for a height) or `TerrainStep` (the whole `TerrainField`, with `ForRows` for the workers). A step that reads its neighbours says how far in `Apron`.

## The same land on every machine

A recipe gives the same bytes on macOS, Linux and Windows, with any number of workers. So a game can save the seed instead of the land, and players of one server stand on the same ground. The tests hold one hash per preset, on CI's three systems.

- Only `+ − × ÷`, square roots and `Floor` decide a height, never `MathF.Sin`, `Pow` or `Exp`, which differ between systems. A step of your own has to follow this too.
- **Save `TerrainGenerator.Version` beside the seed.** It grows when a change to the engine makes other land from the same recipe.
