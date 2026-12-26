# Surf: simulated water on a shore

A `Surf` is a square of water that is simulated on the GPU where the sea meets a [`Terrain`](terrain.md). Waves come in from one side, grow steep and break on the shallows, run up the beach, drain back and leave foam.
The water goes around what stands in it, because the ground under it is the terrain's own. It needs no code in the game.
([ADR 0449](../../memory/decisions/0449-surf-is-simulated-on-the-terrain.md), [plan](../proposals/beach-simulation-demo.md#water-in-the-engine-b5).)

```csharp
world.Spawn(new LocalTransform(new Vector3(93f, seaLevel, 77f)) { Rotation = towardsLand }, new Surf { Size = 64f, Cells = 512, WaveHeight = 0.6f });
```

- **Place.** The entity is the middle of the square and its Y the level of the still sea. Its **-X points out to sea**: turn it about Y to fit the coast, but do not tilt or scale it. Put the middle on the waterline, with
  water at least half a metre deep along the side of -X.
- **Ground.** The heights of the terrain are read once, when the water starts. An edit to the terrain does not reach the water yet. Where there is no terrain, the ground is 10 m below the sea.
- **An [ocean](water.md#open-ocean) around it.** With an `Ocean` at the same level, waves come from there: see [In an ocean](#in-an-ocean).
- **Water that is there.** `Res<Surfs>.Value.Of(entity)` gives its `SurfWater`, or null: before the terrain is there, and without a GPU.
- **A change** of anything but `Visible` starts the water anew. A pause of the game holds it.

| Field | Meaning | Default |
|---|---|---|
| `Size` | Metres along each side | 64 |
| `Cells` | Cells along each side | 512 |
| `StepsPerTick` | Steps in a 60th of a second: 4 for cells of 12.5 cm, 2 for 25 cm. Too few, and the water becomes unstable | 4 |
| `WaveHeight` | Metres the highest waves stand above the still sea. An ocean's waves have their own height | 0.6 |
| `Roughness` | Manning's roughness of the ground, s/m^(1/3) | 0.02 |
| `DryTime` | Seconds until ground that a wave has reached is dry | 45 |
| `FollowCamera` | In an ocean, has the square go with the camera | false |

`Examples/Beach/Assets/Scenes/island.mfscene` has one on a [generated](terrain-generation.md) island in an ocean.

## In an ocean

An `Ocean` within half a metre of the level of a `Surf` drives it and draws it, when its material has a `WaveHeight` and `RefractionEnabled` (the default material has both). The entity's rotation no longer matters then.

- **Waves.** The ocean's own 12 waves, at the time it is drawn at, are what the water is steered to in a band of 9 m along all four sides. A wave keeps to 0.4 of the depth there, so it does not break before it is in. The wind turns them as it
  turns the ocean's.
- **Look.** There is no second mesh and no hole. `share.comp` packs the simulated cells into a buffer, and the ocean's shaders read height, slope, foam and flow from it over the square, blended in over the outer 6 m (`include/surf_cells.slang`).
  Colour, ripples, reflections and refraction are the ocean's, so there is nothing to match along a seam; only the simulated foam has a pattern of its own, bubbles and streaks that can cover the water whole. Dry cells are not drawn.
- **Shallows.** Seen from low down, a straight line through the water passes over a bed that falls away, and the green of the shallows ended in a line. So the ocean knows how deep it is: inside the square from the simulation, and around it from the
  terrain's heights, 512 m across at every 4 m, which are read again a few rows a frame when the camera has gone 80 m. It looks up the bed where still water shows it on the screen. Where the dry beach or something that floats stands in front of that place, or a far wave has the lookup pass over the bed into the dark behind it, it takes the sand nearest below that for the bed.
- **Steep water.** At a beach the ocean bends the view of the bed only as far as the water is deep, does not mirror ripples that face away, and lets light through the front of a wave.
- **Upscalers.** For [DLSS](../rendering/post-processing.md#dlss) the simulated water has its own depth and motion (`WaterSceneDepth`): its foam came from upstream, and its surface rose or fell by as much as the water ran together or apart.
- **One a world.** An ocean draws the first visible `Surf` in it. For a coast, have it follow the camera.
- **The bed** under the sea must reach far enough down that it fades out before the terrain ends, or its edge shows as a line.

## Wet sand

Ground of a [`TerrainSplatMaterial3D`](terrain.md) gets wet where its layer has a `Porosity`: 1 is sand, 0 (the default) looks the same wet and dry.

```csharp
new TerrainLayer { Name = "Sand", Porosity = 1f, ... }
```

- **Inside the square** a wave leaves the sand dark and with a film of water that mirrors the sky for a few seconds. It dries over `DryTime`, unevenly and in patches. The simulation's wetness is in the buffer that the ocean reads, so it costs no texture.
- **Outside it**, up to about half a metre above the sea looks wet, for the coast goes on.
- It needs an `Ocean` around the `Surf`. Close above the sea the sand is always damp.

## Tracks

The sand around the camera keeps tracks: a dent with a rim, up to 12 cm deep, in ground with a `Porosity`. A wave that runs over them washes them out, the faster it flows the sooner; dry sand slides back into a steep dent, damp sand holds.

```csharp
static void Tread(Res<Surfs> surfs, ...) => surfs.Value.Press(heel, toe, radius: 0.045f); // in every frame in which the foot is down
```

- **`Res<Surfs>.Value.Press(from, to, radius)`** has a round body press the sand in this frame. Its depth is how far it is below the ground of the terrain, so let a foot sink in by a few centimetres. 64 bodies count.
- **What floats** ([`Floating3D`](water.md#floating)) does it by itself where it touches the ground in the water.
- **Where.** The tracks are 2048 × 2048 cells of 1.6 cm (`tracks.comp`, `SurfTracks`), 32 m around the camera; those that fall behind are gone. They need an `Ocean` around the `Surf`, and are there where the water rests too, up a dune.
- **They are light, not shape:** the terrain's mesh stays as it is, and collisions know nothing of them.
- They take 34 MB and their time on the GPU from the first body on, and nothing before.

`Examples/Beach/Assets/Scenes/footprints.mfscene` has somebody walk along the shore ahead of the camera.

## Along a coast

With `FollowCamera` one `Surf` does for a coast of any length. It needs an ocean; its entity then gives the sea level and the directions of the sides, and may stand anywhere.

```csharp
world.Spawn(new LocalTransform(new Vector3(0f, seaLevel, 0f)), new Surf { Size = 96f, StepsPerTick = 3, FollowCamera = true });
```

- **Moves.** The square moves in steps of a 32nd of its side. `shift.comp` hands each cell the water and wetness of the cell that was at its place in the world and `settle.comp` puts them back, so the water stays where it is.
  New cells begin with the ocean's waves, in the band where those are mixed in anyway.
- **Ground.** The terrain is read again for the new cells only. Ground a kernel changed goes back to the terrain's when the square moves.
  When a tile of a [streamed land](terrain-worlds.md) comes or goes under the square, all of it is read again and the water begins anew.
- **Other water.** Only the ocean takes the shape of the surf. A lake or a river above the sea keeps its own.
- **Rest.** Without ground between 6 m below and 1.5 m above the sea in the square, no kernel runs and the ocean draws the sea alone.
- **Place.** `Res<Surfs>.Value.TryGetPlace(entity, out var place)` says where the cells are now, for passes of a game.
- A jump of the camera by more than the square reads all of the ground in that frame.

`Examples/Beach/Assets/Scenes/coast.mfscene` walks along the shore of the island.

## What systems know of it

[`WaterQueries`](water.md#water-queries) answer with the simulated water inside the square: its height, depth and flow, blended into the ocean's over the outer 6 m, and dry where the sand is dry. The first question has the GPU send the water back, 128 × 128 places
of it (`report.comp`), and two seconds after the last one it stops. An answer is a frame or two old. Without a GPU, and in the first frames, it is the ocean's.

## What floats in it

A [`Floating3D`](water.md#floating) rides the simulated waves, strands and is lifted again. The water gives way to it (`press.comp`): a column rises by as much as the body in it takes up, is dragged along, and foams where the two move past each other fast. No water is made or
lost by it. Up to 32 bodies at a time, those that are in water; without any the kernel does not run.

`Examples/Beach/Assets/Scenes/driftwood.mfscene` drops tree trunks into the surf.

## Not yet

These are the next steps of the [plan](../proposals/beach-simulation-demo.md#water-in-the-engine-b5):

- Past the sides of the square the ocean's waves do not know the depth, so a trough can bare the sand in the shallows. A larger `Size` moves that further away.
- Without an ocean, waves are the same for all surfs of a world: two with different `WaveHeight` draw their open sea with the waves of one of them.

## `SurfWater` in code

`SurfWater` is the simulation without a terrain: a game gives it the ground by cell and adds passes of its own to it. `Examples/Beach` does that, with logs that float, sand that the waves carry and footprints.

```csharp
var water = new SurfWater(render, new SurfSettings { WaveHeight = 0.7f }, ground);
water.AddBeforeSteps(pressAside);           // a kernel that changes water.State
render.AddComputePass(probe, ComputeStage.BeforeShadows); // one that reads it, after the steps
// every frame:
water.Advance(delta);
```

| Member | What it is |
|---|---|
| `State` | By cell: depth, speed through the edges towards x + 1 and z + 1, foam |
| `Bed` | By cell: the height of the ground. A kernel may change it |
| `Wetness` | By cell: 1 under water, then falling to 0 within `DryTime` |
| `Surface` | For shaders: height of the surface, depth, slope along x and z |
| `Drift` | For shaders: foam, flow along x and z, and how wet the ground is, with a rounded edge |
| `Material` | The look of the water, for a mesh in the axes of the patch with UVs from 0 to 1. UVs below 0 along x show the open sea |

A kernel of a game reads the cells with `import mainframe.shallow_water;`.

## How it works

- **Water:** the shallow water equations on a staggered grid, `flow.comp` and `depth.comp` in turn, `StepsPerTick` times in a 60th of a second. No water is made or lost apart from the side of the sea, where 9 m of it are steered to the waves out
  there, and a little that soaks into the ground.
- **Look:** `publish.comp` evens out the shoreline inside the cells and dries the ground, and `drift.comp` rounds the edge of what is wet. `surf.slang` draws it all.
- Its shaders are in `MainframeEngine/Assets/Surf`, built like those of a game: `just canvas-shaders MainframeEngine/Assets/Surf`.
- 512 × 512 cells take about 0.8 ms of the GPU on an M5 and 0.2 ms on an RTX 3070 Ti. Drawing them full-screen takes more than that.

## Tests

The scenarios of `Examples/Beach` check the water against numbers: still water stays still, a closed basin keeps its water, a breaking dam is no faster than theory, ten minutes stay finite, and waves run up the sand and drain back.
`island` runs the component on a terrain in an ocean, and `coast` walks 80 m along its shore and compares the water of each place before and after a move, and with what `WaterQueries` say. `driftwood` drops trunks and checks that they splash and float. `SurfRenderTests` reads the tracks back. `StepClockTests`, `SurfTests`, `BuoyancyTests` and `FloatersTests` need no GPU.

## Related

- [Water](water.md): rivers, ponds and the open `Ocean`
- [Compute passes](../shaders/compute.md)
