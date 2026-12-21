# ADR 0300 — Probe bounce that follows the day/night cycle: recorded hits, the sun's visibility along the cycle's path, an amortised relight on the job workers

- **Date:** 2026-12-15
- **Status:** accepted
- **Docs:** docs/rendering/lighting.md#relighting-with-the-daynight-cycle,
  docs/rendering/lighting.md#terrain-following-over-any-heightfield

## Context

Walkaway (solarpunk-colonysim#16, engine #261) has a day of 10 minutes on a 2 880 m island generated per seed, and no
bounce light: a `LightProbeVolume` is baked for one sun (ADR 0170), ADR 0292 told scenes with a `DayNightCycle` not to
use probes, and the bake hash included the sun, so a running cycle made every bake stale at once. Re-baking is not an
option (the Forest's 133 k probes take a minute; the cycle steps every 0.42 s). The island is a generated mesh, not a
`Terrain3D`, so terrain-following layout could not follow it either. The bounce is not only the sun's share: each hit's
radiance is sun + sky × visibility + the previous bounce, and the physical sky and the ambient energy change over the
day too.

## Decision

- **A height function for terrain-following layout:** `LightProbeVolume.GroundHeight` (`Func<float, float, float>`,
  code only) wins over a terrain; it is sampled on the main thread per column and hashed. A terrain-following volume
  with no ground source warns once.
- **A relightable bake** (`Relight`, `RelightRays` 32, `DayNightCycle` path) keeps, in memory: per valid probe
  `RelightRays` recorded hits of a pass of their own (8 B each: distance, octahedral normal, sRGB albedo, leaf kind and
  transmission), and per hit the sun's transmittance at 16 key hours along the cycle's sunrise-to-sunset path (4 bits
  each), the dilation masks and the unblurred coefficients. The hash drops the sun and the sky and adds the path, so
  the bake stays current all day and a new latitude, day or north re-bakes.
- **The relight** (`ProbeRelighter`) re-integrates each stored hit's whole radiance (sun from the key table blended at
  the step's hour, the sky's SH rebuilt on a worker per step, the nearest probe's visibility and previous-sweep
  bounce) as a continuous sweep of z slices: `RelightProbesPerFrame` (1024, one Forest slice) per frame as one job on
  the shared workers (ADR 0293), double-buffered (bit-for-bit the same on any worker count), published with the bake's
  blur into the CPU data and a region upload of the bounce slabs. It always uses the newest step and goes idle once
  the bounce has settled (≥ `Bounces` sweeps, the last changing it by ≤ 0.5 %).
- **Defaults from the open questions:** seasons re-bake in the background (the path table stays); 16 m spacing
  outdoors and `RelightRays` 32; no `MeshInstance3D` as `Terrain` (the delegate covers it); relight data not saved in
  `.mfprobes`; no moon bounce; a fixed per-frame budget (no scaling with `DayLengthSeconds`).

## Ruled out

- **Re-tracing the sun's shadow per hit each sweep:** ≈ 2.5 M sun rays through the canopy per Forest sweep, seconds of
  every core. The fallback if the 16-key table proves too coarse.
- **The shadow cascades:** camera-centred (100 m), GPU-only, re-rendered on the same step; most hits lie outside.
- **A height-field horizon map:** sees no trees or props, and the canopy is half the issue.
- **Visibility on fixed hemisphere directions:** survives seasons, but 16 directions are ≈ 35° apart against ≈ 15°
  between path keys. The answer if seasons change often (Walkaway does not change them while playing).
- **Per-probe precomputed sun transfer (SH per key):** 384 B per probe for the sun alone; the sky and multi-bounce still
  need the hits.
- **A GPU compute relight:** the hit table in VRAM, new shaders, and a second copy of the bake's integral. Worth it if
  the CPU numbers miss a game's budget, or with M11.
- **Relighting on each step:** a step every 0.42 s is faster than any useful relight; the sweep trails the sun by one
  sweep instead.

## Consequences

- A volume's bounce follows a `DayNightCycle` all day without a re-bake; scenes without `Relight` are unchanged (same
  hash, same goldens, no shader change).
- At the Forest's scale (M5): a relightable bake takes ≈ 2 × a static one, the relight data is ≈ 70 MB plus a 16 MB
  working set, a frame's slice is 3–5 ms of worker time (≈ 1–2 ms wall on 9 workers, overlapping the frame) and
  under 0.1 ms on the main thread, and a sweep takes 2.1 s at 60 fps. Large worlds need 16 m spacing to stay near
  100 MB.
- The relight converges to every bounce, where a bake stops at `Bounces`: a relit volume is slightly brighter in
  bright, enclosed places than its own bake.
- Night bounce is near zero (the CPU sky has no moon or night glow); night shade stays sky ambient and AO.
- The relight data is rebuilt at load: a committed bake without it is re-baked in the background when `Relight` is on.

## Revisit when

- A game changes the season while playing (fixed hemisphere directions, or a background re-bake budget).
- A game needs probes and a moving sun without a cycle, or the memory at its spacing is too much (`.mfprobes` format 2,
  fewer rays, or a GPU relight).
- Nights need bounce (the moon as a second sun on the same table, 12 h later).
