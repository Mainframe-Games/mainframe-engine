# Proposal: Terrain generation with erosion and rivers

**Status:** plan asked for by the owner (2026-12-26), as a part of 2.0. T0 to T4 are built: [Terrain generation](../worlds/terrain-generation.md), [Worlds of tiles](../worlds/terrain-worlds.md).
**Milestone:** [Terrain generation](https://github.com/Mainframe-Games/mainframe-engine/milestone/20), issues [below](#steps).
**Pulled by:** the owner, who wants landscapes like those of [QuadSpinner Gaea](https://quadspinner.com/) in the engine. This is an exception to
[ADR 0290](../../memory/decisions/0290-game-pulled-engine-scope.md).
**Shown in:** the Forest demo of the [showcase repository](https://github.com/Mainframe-Games/mainframe-engine-showcase), rebuilt as [a large world](#the-forest-as-a-large-world).
**Related:** [Terrain](../worlds/terrain.md), [Water](../worlds/water.md), [World streaming](../engine/world-streaming.md), [Jobs](../engine/jobs.md),
[Edit mode](../tools/edit-mode.md).

## Problem

The engine draws, textures, plants, streams and collides terrain, but it cannot make one. The [terrain proposal](terrain.md#non-goals) left
generation out: "Import a 16-bit PNG from another tool instead." So a game either sculpts by hand or adds up noise in code, and noise
looks like noise. Real land has ridges that branch, gullies that join, flat valley floors and fans of rubble, because water made it.

The tools that do this do not fit. Gaea runs on Windows only, and its free edition is for non-commercial use, while the owner works on macOS and
Linux. [Hesiod](https://github.com/otto-link/Hesiod), the closest free one, is GPL-3, so it cannot be part of an MIT engine, and has no finished Mac version.

## Summary

- **Our own generator, in C#, inside the engine.** No new package and no native library.
- **Two kinds of erosion.** A fast *filter* cuts gullies and ridges into any shape, point by point. A slower *simulation* lets water run over the whole map, and so finds real
  valleys, rivers and lakes.
- **It also decides what grows where.** Slope, height, flow, wear and deposits become the painted layers, so rock, scree, grass and river gravel lie where they should.
- **A recipe is a file.** The same recipe and seed give the same land, bit for bit, on every machine. An agent can write one, run it, look at a picture and change it.
- **The result is ordinary `TerrainData`.** Collision, queries, foliage, streaming and hand sculpting work as today, and a frame costs nothing extra.

## Goals

- Mountains, hills, canyons, dunes and coasts that hold up from the air and on foot, at 0.5 to 2 m between vertices.
- One terrain of up to 2048 m, and worlds of many streamed tiles with rivers that cross them without a seam.
- Use from code, from `mfe`, and from edit mode.
- One large world to fly over and walk through, with a coast on the open sea: the new Forest.
- Generation at run time too, for a game that makes a new world for each player.

## Not in it

- Caves, overhangs and arches. A heightmap has one height per place; these stay meshes.
- A node graph like Gaea's. A recipe is a list of steps, which a person can read in a diff and an agent can write. A graph could write the same file later.
- Erosion while playing. The [beach demo](beach-simulation-demo.md) has moving water and sand, for a small area.
- The Faceted profile's look. It gets the shapes, but not the painted layers of T1.

## Design

### The recipe

```csharp
var recipe = new TerrainRecipe
{
    Seed = 7,
    Steps =
    [
        new MountainShape { WidthMeters = 1200, HeightMeters = 420 },
        new HydraulicErosion { Years = 0.6f },
        new GullyErosion { WidthMeters = 90, Strength = 0.5f },
        new ThermalErosion { RestDegrees = 36 },
    ],
    Surfaces = [ /* rules, below */ ],
};
TerrainGenerator.Generate(recipe, data);
```

`TerrainRecipe` is a `Resource` in a `.mfres`, beside the terrain that it made. A step takes the height field and the maps, and changes them:

| Kind | Steps | Works |
| --- | --- | --- |
| Shapes | mountains, hills, plateau, canyon, dunes, island, a heightmap from a file, a curve that raises or lowers | point by point |
| Changers | warp, terraces, curve of heights, blend by a mask | point by point |
| `GullyErosion` | the filter | point by point |
| `ThermalErosion` | loose ground slides until it is as steep as it can stay | on the whole map |
| `HydraulicErosion` | the water simulation | on the whole map |

"Point by point" steps need only the place itself, so any tile can be made alone and meets its neighbours. The others see the whole map. [Worlds of tiles](#worlds-of-many-tiles) build on this difference.

### Gullies: the filter

The method is Rune Skovbo Johansen's, from [Fast and Gorgeous Erosion Filter](https://blog.runevision.com/2026/03/fast-and-gorgeous-erosion-filter.html). It lays stripes
that run down the slope, blends them between cells, and repeats that with smaller ones that follow the larger. The branches come from the repeating. It also gives
a *ridge map*, from creases to crests, which the surface rules use.

**We write it ourselves from the article.** The published code is under MPL-2.0, which would keep a ported file under that licence inside our MIT repository. So nobody opens or copies
that code, or a port of it, for this work. The article is credited in the source and in the notices.

Its known weak spots: a streak can stop halfway down a slope, and it does not know where water would really go. That is what the simulation is for.

### Rivers and valleys: the simulation

The model is [SimpleHydrology](https://github.com/weigert/SimpleHydrology) by Nicholas McDonald (MIT, credited in the notices). Many drops run downhill, pick up soil where they are fast and drop it where they slow
down. Two maps remember how much water passed each place and which way, and pull later drops along. So streams join, and rivers wind across flat ground.

Before the drops, a **valley pass** sets the large layout: it computes how much land drains through every point, and cuts in proportion to that. Without it the drops need far longer to
make a long valley. It follows the well-known stream power law, solved from the river mouth upwards.

A quick test outside the engine (Python, one thread, 1025² points over 4 km) took 9 s for 25 valley passes and 3 s for 450,000 drops, and turned layered noise into clear ridges, gullies and
valley floors. It also cut some pits far too deep, so the engine's version limits how much a drop can move and [checks](#checks) for it.

### The same land on every machine

Land that differs between a Mac and a PC would break saved games and multiplayer. So:

- It runs on the CPU, on the [job system's](../engine/jobs.md) background lane. GPUs round differently, and a game server has none.
- Noise uses integer hashes. The maths uses only operations that IEEE 754 defines exactly (`+ − × ÷ √`), and our own approximations in place of `MathF.Sin`, `Pow` and `Exp`.
- Drops run in blocks that are far enough apart not to touch, in four rounds, so that the number of workers changes nothing.

A game that generates at run time saves the recipe and the seed. `TerrainGenerator.Version` is saved with it, and grows when a change of ours alters the result.

### What grows where

Each step may write maps: `Ridge`, `Flow` (how much water passed), `Wear`, `Deposit`; slope, height and hollows are always there. A `SurfaceRule` turns them into weights of a splat layer:

```csharp
Surfaces =
[
    new() { Layer = 0 },                                              // grass, everywhere
    new() { Layer = 1, Slope = new(38, 50) },                         // rock, on steep ground
    new() { Layer = 2, Deposit = new(0.3f, 0.8f), Slope = new(20, 36) }, // scree, below the cliffs
    new() { Layer = 3, Flow = new(0.6f, 0.9f) },                      // gravel, in stream beds
    new() { Layer = 4, Height = new(300, 340), SlopeMax = 45 },       // snow
],
```

Foliage and objects already follow the splat layers (`FoliageType.LayerMask`), so grass keeps off the rock with nothing more to set. Two maps can be kept in `user.png`, for a game or a material that wants them.

### Rivers and lakes

The simulation knows where the water runs, so it can hand it over:

- **Rivers.** Where the flow is above a limit, its line becomes a `Curve3D` for a [`River`](../worlds/water.md#rivers), which only ever goes down. Width follows the flow. The bed is there already, so `Carve` is only for the banks.
- **Lakes.** A hollow that fills becomes water in the terrain's water layer. That layer has 8 bits up to `MaxWaterDepth`, so a lake of 20 m has steps of 8 cm in its depth. This is fine under water, and is checked at the shore.

### Worlds of many tiles

Water that starts in one tile ends in another, so tiles cannot be simulated alone. Two levels solve it:

1. **One coarse map of the whole world**, for example 8 km at 4 to 8 m. All steps up to and including the simulation run here, once.
2. **Each tile** takes its piece, smoothly enlarged, and adds the point-by-point steps at full detail: gullies, small shapes, surfaces.

The last step in a recipe that needs the whole map marks the change from the first level to the second. Edges are the same function on both sides, so they meet
bit for bit. A tile can be made on a worker while the player walks towards it, and the coarse map is small enough to keep.

### Editing by hand afterwards

Generating writes over the terrain, so it must not eat somebody's work. The terrain remembers what the generator wrote. If the heights or layers were changed since, `mfe` and edit mode stop and say so, and go on only with `--force`.
In a first version there is no merging of the two.

### Tools

```bash
mfe terrain new Assets/Worlds/alps.mfres --preset alps   # a recipe to start from
mfe terrain generate Assets/Worlds/alps.mfres            # writes the layers, prints time and checks
mfe terrain render Assets/Worlds/alps.mfres              # one picture: from above, from the air, on foot, and the maps
```

Presets: `alps`, `hills`, `canyon`, `dunes`, `island`. As elsewhere in `mfe`, `--json` gives the result to an agent. This is the main way to work: change the recipe, look at the picture, repeat.

Edit mode (F9) gets a Terrain panel last (T6): the recipe's steps with sliders, a rough result at a quarter of the detail while a slider moves, then the full one.

### The look

Shape is half of it. `TerrainSplatMaterial3D` already has height blending, hex-tiling and triplanar rock. Two things are missing for large views, and T5 adds them:

- **A colour map over the whole terrain**, from the generator's maps: darker and greener where water gathers, paler where ground is worn. This breaks up the repeats from afar. It is the `MacroColor` map that [Terrain](../worlds/terrain.md#known-gaps-next-waves) lists as missing.
- **Wet and dry.** Stream beds and hollows get a darker, smoother surface from the flow map.

The material has 15 of its images in use, so the colour map goes into a [binding](../rendering/materials-and-meshes.md#binding-budget-adr-0172-0175) that exists, or one is freed. T5 starts with that question.

**Textures still come from outside**: CC0 photo scans, as in the Forest today. The generator decides where each one lies, not what it looks like.

## The Forest as a large world

The owner asked for this on 2026-12-26: the Forest demo, with all it can do today, on a very large map, to fly around in and to walk in first person, with a real beach whose sea
goes to the horizon. It takes the place of the [cove scene](beach-simulation-demo.md) that was planned for the showcase.

**The map.** 8 × 8 km, against a valley of 320 × 320 m today, with coarse mountains around it to look at. That is about a minute and a half from side to side at 90 m/s, and well over an hour at walking pace. The generator does not mind the
size, so it can grow once the frame time is known.

| Where | What it shows |
| --- | --- |
| West, about a quarter | Open sea to the horizon, and a long beach with dunes behind it, a headland and a rocky cove |
| Middle | Forest on rolling hills, meadows, a lake, and a river that runs from the mountains to the beach |
| East and north | Mountains of 700 m or more with cliffs, scree and snow |

**What it is made of:**

- **Ground:** T4's coarse map and streamed tiles, with one recipe for all of it.
- **Sea:** [`Ocean`](../worlds/water.md#open-ocean), which already follows the camera to the horizon. The recipe keeps the sea bed shallow near the beach and the coast nearly straight, so that it reads as a coast and not as a lake.
- **Surf:** near the camera, the simulated water and wet sand of the [beach demo](beach-simulation-demo.md) take over from the ocean. That work first has to move into the engine and lie on any terrain, which the beach work has planned. Until then the ocean's own surf bands run along the whole shore.
- **Trees:** the voxel trees and shadows that the Forest work built. New is their number (the valley has about 2,400): placements come tile by tile from the surface maps, and far hills need a cheaper stand-in.
- **Moving about:** the fly camera and first person, switched with one key, with the ground under the player loaded first.
- **Caves:** a few to explore, one at the beach, one behind the waterfall and a deeper one in the mountains. A heightmap cannot fold over itself, so a cave is a rock mesh behind a hole in the terrain. Holes, in what is drawn, collided and queried, are in the engine ([Holes](../worlds/terrain.md#holes)).
- **Places:** the cabin, the waterfall, the lake, a lookout tower on a peak, an old mine entrance, a jetty with fishing (cast, strike, reel in), a campsite, a ruined shack, standing stones. Their models are made with Blender from scripts.
- **A map on M:** all of the world, drawn from the terrain's own maps, with where the player is and looks, a home icon on the cabin, and an icon for each place and cave, all of them from the start.

**The floor is 60 fps on the RTX 3070 Ti** at 1440p, full screen, and a good look comes before more frames. Each step is timed there. The likely costs are trees far away, shadows on large hills, and tiles that arrive during a fast flight.

**The old valley stays** beside it, as the benchmark that earlier timings refer to, until the owner has accepted the new world.

## Steps

One pull request into `2.0` for each, except where a step says otherwise.

| Step | What | Done when |
| --- | --- | --- |
| **T0** [#676](https://github.com/Mainframe-Games/mainframe-engine/issues/676) | `TerrainRecipe`, the generator on jobs, shapes and changers, `GullyErosion`, `mfe terrain new/generate/render` | The owner has looked at pictures of `alps` and `hills`. The same recipe gives the same bytes on the Mac, Linux and Windows |
| **T1** [#677](https://github.com/Mainframe-Games/mainframe-engine/issues/677) | Maps and `SurfaceRule`s, foliage that follows | Rock, scree, grass and snow lie right in the pictures, without painting |
| **T2** [#678](https://github.com/Mainframe-Games/mainframe-engine/issues/678) | `ThermalErosion`, the valley pass and `HydraulicErosion` | Valleys join down to the edge of the map, no pits, within the budget. The owner has compared it with T0 |
| **T3** [#679](https://github.com/Mainframe-Games/mainframe-engine/issues/679) | Rivers and lakes from the flow | A river runs from the hills to a lake in the picture, and never uphill |
| **T4** [#680](https://github.com/Mainframe-Games/mainframe-engine/issues/680) | Worlds of tiles: the coarse map, tiles from it, on workers and in streamed cells | An 8 km world is flown over without a seam, and without a frame over 20 ms on the M5 |
| **T5** [#681](https://github.com/Mainframe-Games/mainframe-engine/issues/681) | The look: the colour map, wet ground | The owner has compared pictures from the air with T1's |
| **T6** [#682](https://github.com/Mainframe-Games/mainframe-engine/issues/682) | The Terrain panel in edit mode | A recipe is changed in the running game, and kept or reverted like any other edit |
| **T7** [#683](https://github.com/Mainframe-Games/mainframe-engine/issues/683) | The Forest's new world: the map, coast and sea, fly and first person. In the showcase repository | The owner has flown over it and walked in it, at 60 fps or more on the 3070 Ti |
| **T8** [#684](https://github.com/Mainframe-Games/mainframe-engine/issues/684) | Its forests at full size, the simulated surf along the beach, light and finish | The same, with everything on. The owner accepts it as the new Forest |

T0 left out what no preset needed: a warp, a plateau, a curve of heights, a path that raises or lowers, and limits for the checks, which T2 brings where it needs them. T1 has no `Deposit` and `Flow` maps yet, as nothing moves soil or water before T2: scree lies by `BelowCliffs`, and the maps for `user.png` wait too.

T2 as built: the valley pass is `ValleyErosion`. The drops of a round all see the same land and add their changes up as integers, so they run on all workers ([ADR 0447](../../memory/decisions/0447-water-runs-in-rounds-and-counts-in-integers.md)). Pits are the only check with a promise so far; the limits for the others come with the recipes that need them.

T3 as built: no hollow is left after T2, so `RiversAndLakes` digs the lakes itself, where a valley is widest. The rivers are curves in `TerrainData.Rivers`, which a game gives to `River`s.

T5 as built: the colour map and the wet ground are one image, the terrain's ground map. It is a fourth layer of the array that holds the splat maps, so it needs no binding. How green or dry a place is follows from the water that drains near it, the height above that water, and how the land bends ([Colour and wet ground](../worlds/terrain-generation.md#colour-and-wet-ground)).

T6 as built: the inspector of edit mode lists the recipe under the components of the terrain, with no panel of its own ([Terrain recipes](../tools/edit-mode.md#terrain-recipes)). The terrain that the game had is never written into, so a revert is instant. Worlds of tiles are not in it.

T1 and T2 need T0. T3 needs T2. T4 needs T2 for its rivers, T5 needs T1. T7 needs T3 and T4, and T8 needs the beach's water in the engine.
Engine changes that T7 and T8 turn up are pull requests into `2.0`; the showcase itself goes straight to its `main`.

**The release** needs T0 to T5 only. T6 to T8 do not have to hold it: T6 is a convenience, and the showcase is not in the package. The owner can decide otherwise.

## Budgets

Targets on the M5, to be measured in the step that builds it. None is proven.

| | Budget |
| --- | --- |
| Shapes, gullies and surfaces, 2049² points | 2 s |
| The simulation, 1025² points | 10 s |
| A tile of 128 m at 0.5 m from the coarse map, on one worker | 30 ms |
| Per frame, once generated | nothing |

**Stop and ask after T2** if the simulation takes more than 30 s or looks no better than the filter alone. T3 then waits, and T4 goes on with the filter only.

## Scenarios

- Given a recipe and a seed, when it is generated on macOS, Linux and Windows, with 1 worker or 16, then the layers are the same bytes.
- Given two tiles side by side from one world, when both are generated in any order, then their shared edge has the same heights.
- Given a terrain that somebody sculpted after generating, when it is generated again, then nothing is written and the message says what changed.
- Given a recipe with a river, when it is generated, then every point of the river's curve is no higher than the one before, and it ends in a lake, the sea or the edge.
- Given a recipe whose heights go past `HeightMin` or `HeightMax`, when it is generated, then it says so, and names the range that would fit.
- Given a generation that is cancelled, then the terrain is as it was.

## Checks

`mfe terrain generate` prints them, and the tests use them. Each has a limit in the recipe:

- pits: points lower than all around them, that are not in a lake;
- spikes: a height that differs from its neighbours' by more than the slope allows;
- how much of the land drains to the edge or a lake;
- shares of steep and flat ground, and of each surface;
- heights cut off at the range's ends.

Tests: a hash of each preset at 257² points, on CI's three systems; tile edges; worker counts; every scenario above. Two render tests, one from the air and one on foot.

## Risks

- **The simulation needs tuning by eye.** Its settings affect each other. Presets hide them, and the owner judges the pictures in T2.
- **A lot before a release.** 2.0 was nearly ready. This and [DLSS](dlss.md) now decide its date. T0 and T1 are useful alone, so the release can be cut after any step.
- **The large world meets costs nobody has measured**, above all millions of trees. T7 is therefore timed with bare ground first, and the map or the planting shrinks before the frame rate does.
- **Exact results limit speed.** No GPU, and no fused multiply-add. If the budgets fail, a rough GPU version for the preview is the way out, never for the saved result.
- **Memory.** A 2049² map of floats is 17 MB, and the simulation holds about eight. That is fine for a tool, and tight if a game does it while playing.

## Ruled out

- **Gaea, or files from it, as the normal way.** Windows only, paid for commercial use. Importing a heightmap stays possible, as a step.
- **Hesiod and its library HighMap.** Copyleft licences and a large C++ dependency.
- **Porting the published filter.** Its licence, as [above](#gullies-the-filter).
- **Only noise with more layers.** It is what we have, and it has no valleys.
