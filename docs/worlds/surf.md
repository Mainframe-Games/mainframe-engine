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

`Examples/Beach/Assets/Scenes/island.mfscene` has one on a [generated](terrain-generation.md) island in an ocean.

## In an ocean

An `Ocean` within half a metre of the level of a `Surf` drives it and draws it, when its material has a `WaveHeight` and `RefractionEnabled` (the default material has both). The entity's rotation no longer matters then.

- **Waves.** The ocean's own 12 waves, at the time it is drawn at, are what the water is steered to in a band of 9 m along all four sides. A wave keeps to 0.4 of the depth there, so it does not break before it is in. The wind turns them as it
  turns the ocean's.
- **Look.** There is no second mesh and no hole. `share.comp` packs the simulated cells into a buffer, and the ocean's shaders read height, slope, foam and flow from it over the square, blended in over the outer 6 m (`include/surf_patch.slang`).
  Colour, ripples, reflections and refraction are the ocean's, so there is nothing to match along a seam; only the simulated foam has a pattern of its own, bubbles and streaks that can cover the water whole. Dry cells are not drawn.
- **Steep water.** At a beach the ocean bends the view of the bed only as far as the water is deep, does not mirror ripples that face away, and lets light through the front of a wave.
- **One a world.** An ocean draws the first visible `Surf` in it.
- **The bed** under the sea must reach far enough down that it fades out before the terrain ends, or its edge shows as a line.

## Not yet

These are the next steps of the [plan](../proposals/beach-simulation-demo.md#water-in-the-engine-b5):

- It does not follow the camera, so it covers one beach and not a coast.
- The ground of a terrain does not get wet, and `WaterQueries` does not know this water.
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
`island` runs the component on a terrain in an ocean. `StepClockTests` and `SurfTests` need no GPU.

## Related

- [Water](water.md): rivers, ponds and the open `Ocean`
- [Compute passes](../shaders/compute.md)
