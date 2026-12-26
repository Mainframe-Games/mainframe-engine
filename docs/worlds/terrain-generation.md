# Terrain generation

A `TerrainRecipe` is a seed and a list of steps. `TerrainGenerator` makes ordinary [`TerrainData`](terrain.md) of it: mountains, hills, canyons, dunes and islands with eroded slopes.
Nothing of it runs while the game draws, and what comes out can be sculpted, painted and planted like any other terrain.
([Plan](../proposals/terrain-generation.md), [ADR 0446](../../memory/decisions/0446-land-is-generated-on-the-cpu-with-exact-maths.md).)

![The alps preset from the air and on foot](../images/terrain-generation/alps.jpg)

It makes shapes only so far. Surfaces by slope and height, water that carves valleys, rivers and worlds of many tiles are [planned](../proposals/terrain-generation.md#steps). The colours in these pictures are those
of the preview.

## mfe terrain

The way to work is to change the recipe, look at the picture, and repeat:

```bash
just mfe terrain new Assets/Worlds/alps.mfres --preset alps        # alps, hills, canyon, dunes or island
just mfe terrain render Assets/Worlds/alps.mfres -o /tmp/alps.png  # from the air, on foot, from above, and the ridge map
just mfe terrain generate Assets/Worlds/alps.mfres                 # writes Assets/Worlds/alps.terrain/
```

- `render` also takes a finished `terrain.mfres`, or the name of a preset. `--seed 7` shows another land of the same kind, and `--views above,ridges` needs no GPU. Its colours follow slope and height for the picture alone.
- `generate` prints the time, the lowest and highest point, the shares of flat (under 10°) and steep ground (over 40°), and the *pits*, points lower than all around them. Rain would stand there: they go when the water simulation comes.
- **Work done by hand is safe.** The terrain remembers what the generator wrote (`TerrainData.GeneratedHash`). When the heights were changed since, or were never generated, `generate` writes nothing and says so. `--force`
  replaces them. Paint, foliage and water of a terrain of the same size stay either way.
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
- **Time**: 2049² points of `alps` take 2 s on four cores of a cloud machine, in Release. It runs on the [job workers](../engine/jobs.md) and waits for them, so a game calls it from a loading screen or a thread of its own, and not from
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

### A step of your own

Derive from `TerrainShape` (a height for a place), `TerrainChanger` (a new height for a height) or `TerrainStep` (the whole `TerrainField`, with `ForRows` for the workers). A step that reads its neighbours says how far in `Apron`.

## The same land on every machine

A recipe gives the same bytes on macOS, Linux and Windows, with any number of workers. So a game can save the seed instead of the land, and players of one server stand on the same ground. The tests hold one hash per preset, on CI's three systems.

- Only `+ − × ÷`, square roots and `Floor` decide a height, never `MathF.Sin`, `Pow` or `Exp`, which differ between systems. A step of your own has to follow this too.
- **Save `TerrainGenerator.Version` beside the seed.** It grows when a change to the engine makes other land from the same recipe.
