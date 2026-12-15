# Proposal: Probe bounce that follows the day/night cycle, and terrain-following over any heightfield

**Status:** draft · **Milestone:** none yet (game-pulled, [ADR 0290](../../../memory/decisions/0290-game-pulled-engine-scope.md);
the state sync adds a row if this is accepted) · **Issue:**
[#261](https://github.com/Mainframe-Games/mainframe-engine/issues/261) (from Walkaway,
`Mainframe-Games/solarpunk-colonysim#16`) · **Builds on:** [Lighting → Light probes](../lighting.md#light-probes)
([ADR 0170](../../../memory/decisions/0170-light-probe-volume.md)),
[Lighting → Day/night cycle](../lighting.md#daynight-cycle) ([ADR 0292](../../../memory/decisions/0292-day-night-cycle.md)),
[Jobs](../jobs.md) ([ADR 0293](../../../memory/decisions/0293-job-system.md))

## Problem

`LightProbeVolume` bakes sky visibility and bounce light for one sun. Its remarks say so ("A bake is for one sun
direction; moving the sun far … makes it stale"), and ADR 0292 tells scenes with a `DayNightCycle` not to use probes.
A game with a moving sun therefore has no bounce light at all. Walkaway (a 2880 m island generated per seed, a day of
10 minutes) lights its shade with sky ambient and SSAO only: the lee of a cliff and the floor under a canopy are lit as
if open to the whole sky, and nothing picks up the green of the forest or the warm sand.

Re-baking on every sun step is not an option. The Forest's bake (133 128 probes) is 47 M rays in 59–82 s on every
core (ADR 0170), and Walkaway's cycle steps the sun every 0.42 s (0.25° at 0.6°/s).

A second, smaller gap: `ProbeLayout.TerrainFollowing` follows only a `Terrain3D`. A game whose ground is a generated
`MeshInstance3D` gets flat layers at the node's height, so a 3 km island needs a `Box` layout whose probes are mostly
in the air.

### What the issue gets right, and what it does not

Checked against the code at `10888194`:

- **Right:** a bake is for one sun (`ProbeBakeSceneBuilder.Visit` takes the first directional light;
  `ProbeBakeScene.SunDirection` is fixed at build). `DayNightCycle.SunStepDegrees` exists (0.25° by default) and only
  moves the lights on a step. The bake is CPU-only, so relighting on the CPU works on MoltenVK. Terrain-following needs a
  `Terrain3D`: `LightProbeVolume.FollowedTerrain()` returns only a `Terrain3D`, and `ProbeBakeScene.GroundAt` reads only
  the terrain proxy. Without a terrain, every column's ground is `grid.Origin.Y` (`ProbeBaker.GroundHeights`), with no
  warning.
- **Not quite right: "re-integrate only the direct sun term … sky visibility stays as baked".** The visibility slab
  (slab 0) is geometry only and does stay as baked. The bounce slabs are another matter. In
  `ProbeBaker.SurfaceRadiance` a hit's radiance is albedo × (sun × N·L × sun transmittance **+ sky irradiance × the
  nearest probe's visibility + the nearest probe's bounce from the previous pass**). Over a day the physical sky
  changes colour and energy, and the cycle scales `WorldEnvironment.AmbientEnergy` (which `SkyFrom` multiplies in).
  So the sky-lit share of the bounce is as wrong at 17:00 as the sun-lit share. The relight must re-integrate each
  stored hit's whole radiance: sun, sky and previous bounce. Once the sun's shadow is a lookup this costs the same as
  the sun term alone.
- **Not workable: "shadow from the existing cascades".** Cascades are camera-centred (`DirectionalLight` default
  `MaxShadowDistance` 100 m), GPU-only and re-rendered on each step. Most of a probe volume's hits lie outside them,
  and reading them on the CPU needs a readback. A coarse height-field shadow misses trees and props, which are what the
  issue's canopy case needs. The proposal precomputes the sun's visibility at each hit along the cycle's sun path
  instead (see [Design](#design)).
- **Too slow at Walkaway's scale: per-step relighting.** A step every 0.42 s is faster than any useful relight.
  The relight is a continuous sweep that always uses the newest step, and the bounce trails the sun by at most one
  sweep (about 2–3 s, under 2° of sun at Walkaway's speed).
- **Stale doc found on the way:** `lighting.md` (Known issues, Day/night cycle) and the `BakeWhenStale` log line say a
  stale bake "renders without probes". It does not. `World3D` picks any visible volume whose `RenderData` has data, and
  a stale bake keeps its data until the new one is applied. Only a missing bake renders without probes. The ship PR
  corrects the doc.
- **Hash detail the issue does not mention:** `ProbeBakeSceneBuilder.Fingerprint` hashes the sun direction, its
  radiance and the sky. Under a running cycle, every committed bake turns stale as soon as the sun moves. A relightable
  bake must leave the time of day out of its hash.

## Goals

- A probe volume's bounce light follows a `DayNightCycle` through a whole day with no full re-bake (issue AC 1).
- The relight runs on the job workers with a fixed probe budget per frame, a bounded cost, and 0 B of managed
  allocation per frame (AC 2).
- Terrain-following layout can follow any heightfield given as a height function, with no `Terrain3D` (AC 3). This is
  phase 1, and it ships on its own.
- The probe design page documents it, and a test checks that noon and 17:00 differ and that each matches a fresh bake
  within a tolerance (AC 4).

## Non-goals

- **The moon's bounce.** At night the bounce is what the CPU sky model gives (close to zero). The moon and the
  physical sky's night glow are not in the CPU sky (`SkyFrom` has no night term), so night shade stays sky ambient + AO.
- **A sun that moves freely** (game code rotating a `DirectionalLight3D` with no cycle). The sun's visibility is
  precomputed along the cycle's path. A volume with `Relight` and no cycle warns and stays static.
- **Seasons in the same bake.** A change of `Latitude`, `DayOfYear` or `NorthDegrees` moves the path, so the bake goes
  stale and `BakeWhenStale` re-bakes it in the background. See the open questions.
- **Dynamic occluders, moved static geometry, several volumes, rotated volumes.** Unchanged from ADR 0170.
- **Saving the relight data.** It lives in memory, made by a bake at load (`BakeWhenStale`), as Walkaway's generated
  island needs anyway. A committed `.mfprobes` without it is re-baked in the background when `Relight` is on. Writing
  it to `.mfprobes` (format 2) is an open question.
- **A GPU relight** (compute). It is ruled out for now; see [Ruled out](#ruled-out).
- **Shader changes.** The GPU volume keeps its layout (five slabs, RGBA16F). Only the texels of the three bounce slabs
  change. No `.spv` churn and no goldens move for scenes without `Relight`.

## Design

### Phase 1: a height function for terrain-following layout

From a game:

```csharp
var volume = new LightProbeVolume
{
    Layout = ProbeLayout.TerrainFollowing,
    Size = new Vector3(2880f, 0f, 2880f),
    ProbeSpacing = new Vector3(16f, 0f, 16f),
    LayerHeights = [0.5f, 2f, 5f, 10f, 20f, 40f],
    GroundHeight = island.HeightAt, // (worldX, worldZ) → worldY; a heightmap is one lambda over it
    BakeWhenStale = true,
};
```

- `LightProbeVolume.GroundHeight`: `Func<float, float, float>?`, code only (not `[Export]`: a delegate cannot be
  serialised). Precedence: `GroundHeight`, then `Terrain` (or the first `Terrain3D`), then the origin's height (today's
  behaviour).
- The function is sampled **on the main thread**, once per column, in `CaptureInputs()` and `CurrentBakeHash()`
  (Walkaway at 16 m: 181² = 32 761 calls). The bake then gets a `float[] ground`, and the game's function never runs on
  a worker. `ProbeBaker.Bake` takes that array in place of `GroundHeights(grid, scene)`.
- `ProbeBaker.Hash` appends the ground array when it came from a function, so a new seed's island makes the bake stale.
- `TerrainFollowing` with no height function and no terrain logs one warning. Today those columns are silently flat.
- The shaders need nothing: slab 4 already carries the ground height per column, whatever its source.

Phase 1 also fixes the secondary acceptance criterion with no other phase, so it can ship first.

### Phase 2: what a relightable bake keeps

`LightProbeVolume.Relight` (`[Export] bool`, default false) and `RelightRays` (`[Export(Range = "8,64,1")] int`,
default 32). With `Relight` on, a bake also records the inputs it needs to relight later, in an internal
`ProbeRelightData` hung off `LightProbeData` (memory only):

1. **Ray hits.** For each valid probe, `RelightRays` of the last bounce pass's rays (the bake already traces them). The
   ray directions are not stored: they come back from `(Seed, probe, pass, ray)` exactly as the bake made them
   (`RandomRotation` + `FibonacciDirection`). Per probe there is a `ulong` mask (which rays hit something) and a start
   index into a flat hit array. Per hit, 8 bytes:

   | Bytes | Field |
   |---|---|
   | 2 | distance `t` (Half) |
   | 2 | normal, octahedral, 8 + 8 bits |
   | 3 | albedo, sRGB-encoded 8-bit RGB (8-bit linear would crush dark albedos) |
   | 1 | kind (surface or leaf), leaf transmission (4 bits) |

2. **Sun visibility along the cycle's path.** The sun moves on a known curve: `SolarPosition.SunDirection(hours,
   Latitude, DayOfYear, NorthDegrees)`. The bake takes `K = 16` key hours spread evenly between sunrise and sunset
   (elevation above 0°) for the cycle's latitude, day and north. At each hit it traces the sun's transmittance at every
   key: 0 behind a solid, else the canopy's e^−τ (`ProbeBakeScene.SunTransmittance(point, direction, ctx)`, a new
   overload of today's fixed-direction one). Each value is quantised to 4 bits, so 8 bytes per hit. At run time the
   visibility at the step's hour is the linear blend of the two keys around it, and 0 outside the keys (the sun is
   down).
3. **Dilation.** For each invalid probe, a 6-bit mask of the neighbours `Dilate` averaged.
4. **The path.** The cycle's latitude, day of year, north and the key hours. These go into the bake hash, and the sun
   direction, sun radiance and sky come out of it (`ProbeBakeSceneBuilder.Fingerprint(excludeLighting: true)`), so a
   relightable bake stays current all day.

The bake needs the cycle: `LightProbeVolume.DayNightCycle` (`[Export] NodePath`; empty means the first `DayNightCycle`
under the scene root, found once when the volume is ready).

**Memory per probe** (`RelightRays` = 32; outdoors about 60 % of rays hit something):

| What | Bytes per probe |
|---|---|
| Hits: 19 × (8 hit + 8 sun keys) | ≈ 310 |
| Mask + start index | 12 |
| Relight working set: two raw bounce buffers (2 × 12 float) + packed halves for upload (12 × 2) | 120 |
| **Total** | **≈ 440** |

The Forest (133 128 probes) comes to ≈ 59 MB of CPU memory, and Walkaway at 16 m with six layers (196 566 probes) to
≈ 87 MB. Walkaway at 8 m (≈ 782 000 probes) would be ≈ 345 MB, which is too much: the design page will recommend
16 m spacing outdoors. GPU memory does not change.

**Extra bake time:** K shadow traces per stored hit. That is 16 × 19 ≈ 300 rays per probe, or 40 M rays for the Forest
on top of its 47 M, so a relightable bake takes about twice as long. Walkaway's bake runs in the background at load
(`BakeWhenStale`), and the world renders without probes until it finishes, as today.

### Phase 3: the relight at run time

`ProbeRelighter` (internal, owned by the volume while `Relight` is on and its data has a `ProbeRelightData`):

- **The step.** In `OnProcess` the volume compares `DayNightCycle.SunSteps` with the last value it saw (an integer
  compare, 0 B). On a new step it snapshots the sun (the step's hour, direction, and the `Sun` light's
  `LinearColor × Intensity`, which is what the bake reads) and schedules a one-chunk job that rebuilds the sky's SH from
  the environment (`ProbeBakeSceneBuilder.SkyFrom`, whose `ShL2Rgb.Project` call is made allocation-free with a static
  delegate and a state struct). The cycle gains one read-only property, `StepTimeOfDay` (the hour of the last step),
  because the key lookup needs the hour rather than the direction.
- **The sweep.** The relight walks the grid in z slices. Each frame it schedules
  `ceil(RelightProbesPerFrame / (CountX · CountY))` slices as one job (`Jobs.Schedule` with a cached `IJobChunk`, one
  chunk per z row), and completes it in the next frame's `OnProcess`. `RelightProbesPerFrame` is
  `[Export(Range = "64,65536,1")]`, default 1024: one Forest slice (129 × 8 = 1 032 probes) per frame. Each sweep
  uses the newest snapshot. A step during a sweep is picked up by the next slice, and nothing is queued. When there has
  been no step since a sweep began and `Bounces` sweeps have run since the last step, the relight goes idle (0 work).
- **A probe's relight** is the bake's bounce integral over its stored hits, reading only the previous sweep's raw
  buffer (double-buffered, so chunks never race and the result does not depend on the worker count):

  ```text
  for each stored hit i of probe p:
      d   = bake's ray direction (Seed, p, Bounces, ray)
      x   = p + d · tᵢ ,  n = nᵢ
      sun = sunRadiance · max(n·L, 0) · lerp(sunKeys[k], sunKeys[k+1], f)       (leaves: front cos, or −cos · transmission)
      ind = sky.Irradiance(n) · vis(nearest probe of x) + bounce_prev(nearest probe of x, n)
      Lᵢ  = albedoᵢ · (sun + ind)                                                (leaves: + ind(−n) · transmission)
      bounce_next[p] += Lᵢ · Y₁(d)                                               (SH L1 RGB, × 4π / RelightRays)
  ```

  Invalid probes take the mean of their recorded neighbours from the previous sweep (one sweep behind, so dilation
  chains settle over a few sweeps). Since every sweep reads the previous one, the relight converges to every bounce,
  where the bake stops at `Bounces`. The higher bounces scale with albedo⁴ and lie within the test tolerance.
- **Publishing a slice.** Slice z is published once slice z + 1 is done: the bake's [1 2 1] blur along x and y within
  the slice and along z over z − 1 … z + 1 (separable, so the order does not matter). Its blurred bounce goes into
  `LightProbeData`'s CPU coefficients (internal `WriteBounce`, no `EmitChanged`), so `Sample` and the probe overlay
  show the relit values. Its packed halves go into the `Texture3D`'s CPU texels (no version bump, so no full
  re-upload). Then the render server uploads that region.
- **Upload.** `Texture3DGpu.UploadRegion(z0, z1)` copies the bounce slabs of those z slices: offset `(0, CountY, z0)`,
  extent `(CountX, 3 · CountY, z1 − z0)`, one `VkBufferImageCopy`. It goes through a new
  `UploadQueue.UploadImageRegion(GpuImage, offset, extent, data, oldLayout: ShaderReadOnlyOptimal)`, which records a
  ShaderReadOnly → TransferDst → ShaderReadOnly barrier pair from the ring. A Forest slice is 129 × 24 × 8 B = 24.8 KB
  per frame. No new image and no descriptor rewrite (`Generation` does not move). The render server calls it from
  `PrepareFrame`, before `BeginFrame` records the uploads.

**Frame budget (estimates; phase 3's benchmark sets the real numbers):**

| | Forest (133 k probes) | Walkaway at 16 m (197 k) |
|---|---|---|
| Work per hit (sun keys, sky L2 eval, nearest-probe L1 eval, SH accumulate) | ≈ 150–250 ns | same |
| Per frame at 1024 probes (≈ 19 hits each) | ≈ 3–5 ms of worker time (≈ 0.4–0.6 ms of wall time on 9 workers) | same |
| Main thread per frame | the `Complete` (normally already done), the publish blur (≈ 1 k probes × 12 × 3 taps), a 25 KB copy into the ring | same |
| One sweep | 129 frames ≈ 2.2 s at 60 fps | 181 frames ≈ 3 s |
| Bounce lag behind the sun at Walkaway's 0.6°/s | ≤ 1.3° | ≤ 1.8° |
| A step's sky SH (worker, once per step) | ≈ 1 ms | same |

### Ruled out

- **Re-tracing the sun's shadow per hit on each sweep** (exact, no table). The Forest bake traces ≈ 0.8 M rays/s on
  every core, and one sweep would need ≈ 2.5 M sun rays through the canopy, about 3 s of every core. That is far over
  a per-frame budget. It does stay the fallback if the path table proves too coarse.
- **The shadow cascades.** Camera-centred (100 m by default), GPU-only, and re-rendered on the same step, so they cover
  a fraction of the hits and need a readback.
- **A height-field horizon map.** Cheap and free of the cycle's path, but it sees no trees or props, and the canopy
  is half of the issue.
- **Visibility on fixed hemisphere directions** (no dependence on the path). Survives seasons, but 16 directions over a
  hemisphere are about 35° apart, where 16 keys along the path are about an hour (at most 15° of sun) apart. It is
  the answer if seasons turn out to matter (open question 1).
- **Per-probe precomputed sun transfer** (SH per key, no hits). 12 halves × 16 keys = 384 B per probe for the sun term
  alone, and the sky and multi-bounce terms still need the hits.
- **A GPU compute relight.** Faster per hit, but it needs the hit table in VRAM (≈ 60–90 MB), new shaders and their
  `.spv`, and a second implementation of the bake's integral, which the CPU bake shares as code. It becomes worth it
  if the CPU numbers miss the budget, or once M11 lands.

## Scenarios

### Phase 1: the height function

- Given a `TerrainFollowing` volume with `GroundHeight = (x, z) => 0.1f * x + 3f` and no `Terrain3D`, when it bakes,
  then `Data.Ground` holds the function's value at every column and each probe stands at ground + `LayerHeights[y]`.
  Test: `AGroundHeightFunctionPlacesTerrainFollowingColumns`.
- Given a `Terrain3D` in the scene and a `GroundHeight`, when the volume bakes, then the columns follow the function.
  Test: `TheGroundHeightFunctionWinsOverATerrain`.
- Given a current bake made with a `GroundHeight`, when the function changes to other heights, then `IsBakeCurrent()`
  is false. Test: `ChangingTheGroundHeightMakesTheBakeStale`.
- Given a `GroundHeight` that records its calling thread, when `BakeInBackground()` runs to the end, then every call
  was on the main thread. Test: `TheGroundHeightIsSampledOnTheMainThread`.
- Given a `TerrainFollowing` volume with no terrain and no height function, when it bakes, then it logs one warning and
  bakes flat layers at its own height (as today). Test: `TerrainFollowingWithoutGroundWarnsOnce`.
- Given a `Box` volume with a `GroundHeight`, when it bakes, then the function is never called and the result equals a
  bake without it. Test: `ABoxLayoutIgnoresTheGroundHeight`.

### Phase 2: the relightable bake

- Given a volume with `Relight` off, when it bakes, then its data has no relight section and its hash is today's (sun
  and sky included). Test: `WithoutRelightTheBakeIsUnchanged`.
- Given a relightable bake at 12:00, when the cycle's `TimeOfDay` changes to 17:00, then `IsBakeCurrent()` stays true.
  Test: `TheTimeOfDayIsNotPartOfARelightableHash`.
- Given a relightable bake, when the cycle's `Latitude` (or `DayOfYear`, or `NorthDegrees`) changes, then
  `IsBakeCurrent()` is false, and with `BakeWhenStale` the volume re-bakes in the background. Test:
  `ANewSunPathMakesARelightableBakeStale`.
- Given a floor half in a wall's shadow at 16:00, when the bake records the path table, then a hit in the shadow reads
  0 at the 16:00 key and a hit in the open reads 1 (± one 4-bit step). Test: `ThePathTableSeesTheWallsShadow`.
- Given a canopy of known optical depth over a hit, when the path table is recorded, then each key holds e^−τ along
  that key's sun direction, within the quantisation. Test: `ThePathTableHoldsTheCanopysTransmittance`.
- Given `Relight` on and no `DayNightCycle` in the scene, when the volume is ready, then it logs one warning, bakes as
  a static volume and never relights. Test: `RelightWithoutACycleWarnsAndStaysStatic`.

### Phase 3: the relight

The analytic scene for these: a 64 × 64 m sunlit floor (albedo 0.5), a 6 m wall (white) along x and a red wall
along z, a 9 × 3 × 9 box volume at 2 m, `Bounces` 3, `RelightRays` 32, a physical sky, a cycle at latitude 40, day
172.

- Given a relightable bake at 12:00, when the cycle steps to 17:00 and the relight has run `Bounces` sweeps, then at
  every valid probe the L1 irradiance up, down and towards each wall matches a fresh bake at 17:00: the mean within
  5 % and the RMS of the per-probe differences within 12 % of the mean. Test: `RelightAtFivePmMatchesAFreshBakeAtFivePm`.
- Given the same scene, when the relight has settled at 12:00 and again at 17:00, then the mean bounce differs by
  more than 25 %, and the share of red in the bounce towards the red wall is larger at 17:00 (the low sun lights the
  red wall's face). Test: `TheBounceAtNoonAndAtFivePmDiffers`.
- Given a relightable volume settled at noon, when the cycle steps to 23:00 (the sun down), then the bounce has no sun
  term: it equals a relight with the sun's radiance forced to zero. Test: `AtNightTheBounceHasNoSunTerm`.
- Given a sweep in progress, when the cycle steps twice before the sweep ends, then the remaining slices use the second
  step's sun and nothing is queued for the first. Test: `AStepDuringASweepUsesTheNewestSun`.
- Given a cycle with `DayLengthSeconds = 0`, when the relight has run `Bounces` sweeps after the last step, then it
  schedules no more jobs. Test: `AStillSunStopsRelighting`.
- Given `RelightProbesPerFrame = 1024` and a grid of 129 × 8 × 129, when one sweep runs, then it takes 129 frames and no
  frame relights more than one slice. Test: `ASweepRelightsTheBudgetPerFrame`.
- Given the same relight run with 0, 1 and 7 job workers, then the coefficients are bit-for-bit equal. Test:
  `RelightIsDeterministicAcrossWorkerCounts`.
- Given a relit slice, when it is published, then `LightProbeData.Sample` at a probe returns the relit bounce, and
  `ToTexture()`'s texels hold the same halves. Test: `APublishedSliceReachesSampleAndTheTexels`.
- Given `Relight` off (default) and a running cycle, when the sun steps, then the probe data does not change. Test:
  `WithoutRelightASunStepChangesNothing`.

## Testing

- **Unit tests** (`Tests/MainframeEngine.Tests/Lighting/LightProbeTests.cs`, a new `ProbeRelightTests.cs`): the
  scenarios above. They run the relighter on a private `JobScheduler` (as the job tests do) and step the cycle with
  `TimeOfDay` + `Apply()`, with no GPU.
- **Render test** `probes-relight` (`ProbesScene` grows a relight mode): the analytic scene relit from noon to 17:00,
  then a golden of the shade beside the wall (moltenvk + lavapipe). A self-check that the shade's R/B at 17:00 is over
  noon's. The **allocation gate** (`--count`, 0 B) with the cycle stepping every frame and the sweep running. The
  **validation gate** covers the new region upload (barriers, layouts).
- **Benchmark** `ProbeRelightBenchmarks.RelightSlice` (one 1 032-probe slice of a canned hit table: ns per probe,
  0 B) joins `baseline.json`. `just bench-allocations` then keeps it allocation-free in CI.
- **Forest measurement** (showcase, by hand): `Relight` on the Forest's volume, with the bake time, the
  `ProbeRelightData` bytes and the sweep's worker ms and frame p50/p99 from `forest-bench` with a running cycle, against
  the estimates above. This sets `RelightProbesPerFrame`'s default.
- Existing goldens do not move: `Relight` is off by default and the shaders do not change.

## Human checklist

- [ ] Walkaway with phase 1: probes hug the island (Show Light Probes) and the 16 m spacing looks right at ground level.
- [ ] Walkaway with phases 2–3 over a full day: the shade under the canopy goes green-dark at noon and warm at dusk,
      the lee of the cliffs darkens, and no bounce "pops" on a step.
- [ ] No visible seam between relit and not-yet-relit slices at the default budget (a sweep crosses the view in ≈ 2 s).
- [ ] Bake time at load and the memory use are acceptable on the owner's machine and on a min-spec PC.

## Task list

- [ ] **Phase 1, the height function** (one PR, shippable alone): `LightProbeVolume.GroundHeight`; sampling in
      `CaptureInputs`/`CurrentBakeHash`; a `ground` parameter on `ProbeBaker.Bake`; the ground in `ProbeBaker.Hash`; the
      warning; tests; [Lighting → Light probes](../lighting.md#light-probes) (exports table, a Walkaway-shaped
      example).
- [ ] **Phase 2, the relightable bake:** `Relight`, `RelightRays`, `DayNightCycle` (path) on the volume;
      `ProbeRelightData` (hit records, path keys, dilation masks); recording in the last bounce pass;
      `ProbeBakeScene.SunTransmittance(point, direction, ctx)`; `Fingerprint(excludeLighting)` and the path in the hash;
      `DayNightCycle.StepTimeOfDay`; tests.
- [ ] **Phase 3, the relight:** `ProbeRelighter` (sweep, double buffer, publish with blur, idle); an allocation-free
      `SkyFrom` (`ShL2Rgb.Project` with a state struct); `LightProbeData.WriteBounce`; `Texture3DGpu.UploadRegion` and
      `UploadQueue.UploadImageRegion`; the render server's call in `PrepareFrame`; profiler marker `Probes: relight`;
      `RelightProbesPerFrame`; the render test, gates and benchmark; the Forest measurement; docs (lighting.md's probes
      and day/night sections drop "No light probes"; the stale-bake doc fix); ADR 0300 records the approach, and
      ADR 0292's "Ruled out" entry about probes points to it.

## Open questions

1. **Does Walkaway change `DayOfYear` or `Latitude` while playing** (seasons)? With the path table, a new path means a
   background re-bake. If seasons change every few in-game days, visibility on fixed hemisphere directions (coarser,
   path-free) is the better table. Owner.
2. **Is 16 m spacing, six layers, enough for Walkaway's island** (≈ 87 MB of relight data, a bake at load roughly
   twice today's)? Or is the memory too much, and should `RelightRays` default to 24? Owner, after phase 1 shows the
   layout.
3. **Should phase 1 also take a `MeshInstance3D` as `Terrain`** (ground found by casting down onto that one mesh), so
   an editor-built scene needs no code? The delegate covers Walkaway. Owner.
4. **Save the relight data in `.mfprobes`** (format 2, ≈ +59 MB in LFS for the Forest), so a committed bake can
   relight without baking at load? Not needed for Walkaway, which bakes per seed. Owner.
5. **Moon bounce at night:** accept no bounce at night, or add the moon as a second, dimmer sun on the same table (its
   path is the sun's 12 h later, so the keys are shared but the hours shift)? Owner, after seeing nights in phase 3.
6. **The default budget:** 1024 probes per frame, about a 2–3 s sweep. Is ≤ 2° of lag fine, or should the budget
   scale with `DayLengthSeconds` (a faster day gets a bigger budget)? Decided by the Forest measurement, then the owner.

## Related

- [#261](https://github.com/Mainframe-Games/mainframe-engine/issues/261), `Mainframe-Games/solarpunk-colonysim#16`
- [Lighting → Light probes](../lighting.md#light-probes), [Lighting → Day/night cycle](../lighting.md#daynight-cycle),
  [Jobs](../jobs.md), [Shadow system](../shadow-system.md)
- [ADR 0170](../../../memory/decisions/0170-light-probe-volume.md) (the bake),
  [ADR 0275](../../../memory/decisions/0275-indirect-light-view-and-probe-overlay.md) (overlay),
  [ADR 0292](../../../memory/decisions/0292-day-night-cycle.md) (the cycle; it ruled out re-baking probes),
  [ADR 0293](../../../memory/decisions/0293-job-system.md) (jobs)
- Code: `MainframeEngine/Src/Lighting/Probes/` (`LightProbeVolume`, `ProbeBaker`, `ProbeBakeScene`, `LightProbeData`),
  `MainframeEngine/Src/Scene/Nodes3D/DayNightCycle.cs`, `MainframeEngine/Src/Lighting/SolarPosition.cs`,
  `MainframeEngine/Src/Rendering/Resources/Texture3D.cs`, `MainframeEngine/Src/Rendering/Vulkan/Memory/UploadQueue.cs`
