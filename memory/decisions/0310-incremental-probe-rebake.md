# ADR 0310 — Incremental light-probe re-bake: `Invalidate(Aabb)` re-traces the probes near a change on the job workers

- **Date:** 2026-12-20
- **Status:** accepted
- **Docs:** docs/rendering/lighting.md#re-baking-changed-geometry, docs/engine/jobs.md#engine-users

## Context

Walkaway (solarpunk-colonysim#38, engine #311) is a builder: the player paints buildings all the time. A
`LightProbeVolume` bakes once (ADR 0170) and relights only for the sun (ADR 0300), so new towers neither block the sky
nor bounce light, and the streets between them shade as open ground. A full re-bake per building is out: the island's
bake takes seconds, a relightable one records hits for every probe, and the player can place a building a second.

## Research

- **Unreal's volumetric lightmap** is static: a level re-bake in Lightmass, no partial update at run time.
- **Lumen's surface cache** updates per frame under a fixed budget: cards of moved or new meshes are re-captured first,
  the rest refreshed round-robin, and indirect light converges over frames from what is cached.
- **DDGI** (Majercik et al. 2019, RTXGI) re-traces probes every frame under a ray budget, with classification (probes
  inside geometry switched off, relocation) and hysteresis blending; partial updates are just budgeted probe subsets.
- Shared idea: never a global re-bake; a per-frame budget over the probes that a change can affect, converging with
  the surroundings by reading the current probes.

## Decision

- **The hook:** `LightProbeVolume.Invalidate(Aabb region)` and `RebakeProbesPerFrame` (64), `IsRebaking`, the
  `Rebaked` signal. The game says what changed; the engine detects nothing.
- **Which probes:** the region grown by its height (a wall shades the sky down to 45°) plus one spacing (blur and
  trilinear filter) on every side (`RebakeRegion`).
- **How:** regions are taken on the volume's next process (the scene captured on the main thread, the bake scene built
  on a task), then `ProbeRebaker` runs the bake's passes on the work set on the shared job workers (ADR 0293), one batch
  of at most `RebakeProbesPerFrame` probes in flight, never waited for with workers. Visibility uses the full bake's
  per-probe rays; invalid probes are filled from their neighbours (outside the set counts as filled); bounce passes read
  the volume's current probes. Each pass publishes the work set blurred like the bake into the data and the texture's
  texels; the render server uploads whole z slices straight from the texels (no staging array to grow).
- **Relightable volumes** re-record the set's relight hits and swap in a new `ProbeRelightData`; a new relighter
  re-integrates the bounce. The re-bake publishes only their visibility.
- **`BakeHash` is kept:** a re-bake approximates a full bake, so the editor still sees stale data.

## Ruled out

- **A background full re-bake per invalidation:** simple, but seconds per building at Walkaway's scale, and the
  relight data rebuilt for every probe.
- **Change detection in the engine** (hashing instances per region each frame): costs every frame for every game;
  the builder already knows what it placed.
- **The scene build as a job:** one long job holds a shared worker the relight and navigation need each frame.
- **Keeping raw coefficients for static bakes:** a second copy of every coefficient for the first blur edge; the
  double blur at a work set's edge is the accepted shortcut.

## Consequences

- A builder calls `Invalidate` with a building's bounds and sees the street darken within a few frames of work.
- Each invalidated set rebuilds the bake scene (all of it: the scene has no incremental update), on a task.
- The re-baker allocates once per volume (arrays of the probe count) and per work set (trace contexts, relight
  scratch, the swapped relight data); frames in between allocate nothing.
