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

## Amendment (2026-12-23): the re-bake keeps its scene (#485)

"Each invalidated set rebuilds the bake scene (all of it)" no longer holds. On a game island the full capture and
rebuild cost 5–9 ms and 12 MB on the main thread and 0.6 s and 308 MB on the task for every `Invalidate`, most of it for
geometry that had not changed (the world-space branch BVH of 715 000 tree capsules alone: 0.4 s, 210 MB). The volume
now keeps a `ProbeBakeSceneBuilder.SceneCache` while it re-bakes: each node's captured input behind a cheap stamp
(transform, resource references and their `Version`s), each mesh and tree proxy behind a content stamp, the branch BVH
while the tree instances are the same, and the whole scene while nothing changed. One changed chunk in that scene: 0.5 ms
and 42 KB on the main thread, 40 ms and 43 MB on the task.

- Reuse, not a region: geometry is never left out of a re-bake's scene (sky rays are long), so the probes are those of
  a full capture, bit for bit.
- The walk still visits every node; only changed nodes are read. A dirty list fed by node notifications was ruled out:
  the walk costs 0.2 ms for 4 200 nodes, and a missed notification would be stale lighting.
- Not followed: texture pixels changed in place under the same `Texture2D` (the bake's hash does not see them either).
- The re-bake's scene has no content hash (nothing reads it; the bake and the stale check build their own).
- The tracer is unchanged. Details and numbers: `docs/rendering/lighting.md`.
