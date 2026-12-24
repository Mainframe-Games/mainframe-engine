# Proposal: World coordinates (a cell plus an offset, and a render origin)

**Status:** designed (2026-12-23, [ADR 0323](../../memory/decisions/0323-world-coordinates.md)); built in ECS phases 1 and 2.
**Issue:** [#440](https://github.com/Mainframe-Games/mainframe-engine/issues/440) (scaling step S2).
**Related:** [Engine scaling](engine-scaling.md#4-world-streaming-on-cells), [ECS migration](ecs-migration.md),
[Moving 3D physics to Jolt](jolt-physics.md).

## Problem

Positions are world-space floats. A float steps by 0.06 mm at 1 km, 1 mm at 10 km and 4 mm at 50 km, and a view matrix
multiplies those steps into visible jitter. ADR 0318 decided that worlds can be any size through a cell index plus a
float offset. This page fixes the types, who owns the cell, and what the GPU sees, before the ECS transform components
are written.

## The coordinate

```csharp
public struct WorldCell { public int X, Y, Z; }                              // 12 B, 64 m cells
public struct WorldPosition { public WorldCell Cell; public Vector3 Offset; } // 24 B, a value for APIs, not a component
```

- **A cell is 64 m on every axis, a constant.** A power of two makes `cell * 64` exact in a float for any difference that
  matters, and a constant keeps it out of every formula, file and packet. Streaming, grouping and network interest may use
  a multiple of it, set per project.
- **Offsets are centred:** a normalised offset is in [-32, 32). Every cell is then the same distance from its content, and
  the world's origin is in the middle of cell (0, 0, 0).
- `a - b` on two `WorldPosition`s is a `Vector3`: the cells are subtracted as integers first, so two things close to each
  other have an exact difference anywhere in the world. `position + Vector3` normalises. There is no conversion to a bare
  world `Vector3`, only `RelativeTo(WorldCell origin)`, so nobody loses precision without naming an origin.

## Components

| Component | Size | Content |
| --- | --- | --- |
| `LocalTransform` | 40 B | Translation, rotation, scale. For a root, relative to its own cell; for a child, to its parent |
| `WorldCell` | 12 B | The cell of the entity's root |
| `GlobalTransform` | 48 B | 3×4 matrix, relative to that same cell |

- **A hierarchy has one cell, its root's.** Propagation copies the cell down and never converts between cells, so it stays
  a plain matrix product. A child far from its root has an offset beyond 32 m, which is fine: a 1 km ship still has
  0.06 mm steps.
- **Only roots are normalised**, by the propagation at the end of `PostUpdate`, over chunks whose `LocalTransform` changed. A
  root moves to the next cell once its offset passes 40 m, not 32 m, so standing on a border does not flip it every frame.
- **`WorldCell` is an ordinary column in the main world.** Crossing a border writes 12 bytes. Making it part of the
  archetype would move the whole row, every component of it, each time something walks 64 m.
- **2D has no cells.** `Node2D` positions stay floats in pixels.

## The render world groups by cell

Culling wants tight chunk bounds, so render chunks, unlike main-world ones, hold entities of one cell only.

**Built** ([Areas](../rendering/render-world.md#areas), #441), with a key of two axes, blocks of 8 × 8 cells that split when they fill
up, and bounds in world coordinates: the render world's floats have the range of the scene tree's, so a cell of its own per chunk
waits until transforms come from the main world.

- The render world's archetypes gain an optional **group key** (an `int3`): a row goes to a chunk with its key. `Extract`
  moves a row when its entity's cell changed. A render row is small and most of them never move.
- Each render chunk keeps its cell and its bounds relative to that cell. Culling tests the bounds, then the rows.
- Sparse worlds would fill 16 KB chunks badly, one prop per cell. Render chunks are therefore grouped by a **block of
  cells** when a cell holds few entities. How coarse is a tuning question for phase 1, measured with the 100k culling
  benchmark, and it does not touch the main world.
- An entity larger than a block (terrain, ocean, a sky dome) goes to a group of its own that is always tested by row.

## The render origin

The GPU gets floats relative to a **render origin**, a cell chosen per frame for all views.

- **The origin snaps to 1,024 m steps and moves rarely.** It stays until the main camera is more than 1,024 m away on an
  axis, then becomes the multiple of 1,024 m nearest to the camera. The scaling proposal used the camera's own cell, every
  frame. That would rewrite the origin every 64 m and invalidate everything the GPU keeps between frames, to go from
  0.06 mm steps to 0.004 mm, which nobody can see.
- **As built, it moves along X and Z only** ([Render origin](../rendering/render-origin.md)): fog, clouds and water keep comparing
  absolute heights, so no parameter of theirs has to follow it.
- **Within 1 km of the world's origin nothing changes.** The render origin is then zero and all numbers are the ones of
  today, so 1.x scenes and goldens stay identical.
- **One addition per chunk, not per entity.** Everything in a chunk shares a cell, so `(cell - origin) * 64` is one vector
  the instance writer adds to each translation.
- **The GPU scene stores cell-relative instances** (G21c phases 3 and 4). Each instance names a slot in a small table of
  cell translations, and the CPU rewrites that table when the origin moves. The instances themselves are not touched.

### What must shift when the origin moves

Everything the GPU or the renderer keeps in render space from one frame to the next. On the frame the origin moves by
`d`:

| Kept state | What happens |
| --- | --- |
| Previous view-projection and previous transforms (TAA, motion vectors) | Expressed in the new origin before use, so velocities are unchanged |
| World-space GPU particles (`GpuParticle` positions) | The simulate kernel subtracts `d` once, from a push constant |
| Light probes, reflection probes, the terrain macro rectangle | Stored as cell plus offset; the frame data is written relative to the origin each frame |
| Light clusters, picking, decals | Rebuilt every frame from relative data |
| Cached shadow maps, staggered cascades included | Drawn again, for now: once per kilometre. Their matrices could be re-expressed in the new origin, since the texels stay valid |

`frame.cameraPosition` becomes camera position relative to the origin. Shaders that only subtract positions (lighting,
fog along a ray, distances) need no change.

### Patterns fixed to the world

Some shaders use a position as a pattern coordinate: foliage wind, ocean waves, clouds, hex tiling, water noise, world-space
UVs and the analytic grid. With a moving origin the pattern would jump.

- **The shaders work out the phase** from the origin in the frame block ([render origin](../rendering/render-origin.md#patterns)).
  The plan was for the CPU to do it, but the periods belong to materials, and splitting the product keeps it exact in floats.
- **A noise without a period** gets the position in the world back, which is good to 4 mm at 50 km: too little to see in noise
  that spans metres.
- **Heights stay absolute.** Fog, clouds and water level compare Y with a world height, so the CPU subtracts the origin's Y
  from those parameters.
- **Game shaders and compute passes** keep places in the world and need no change
  ([details](../rendering/render-origin.md#a-games-own-shaders)). The plan was to hand them relative positions, with a helper for
  patterns and an `MF2xxx` entry; the engine converts at the border instead, since only its own maths needs the precision.

## Physics, files, network and the node API

- **Physics:** each space has an origin cell of its own. Poses convert with `(cell - spaceOrigin) * 64 + offset`. The space
  re-centres when its focus is more than 4 km away, as ADR 0313 plans (built with 2 km, [ADR 0412](../../memory/decisions/0412-physics-counts-from-where-the-player-is.md)). It is separate from the render origin because a
  server has no camera, and a space can follow a region.
- **Scene files (format 3):** positions are relative to the file's root, as now. A streamed cell's file is spawned at its
  cell, so files never hold cells. An entity saved outside its file's cell keeps a plain offset.
- **Saves and network:** the cell as three integers plus the offset. Offsets are bounded, so snapshots quantise them (16
  bits per axis over 80 m is 1.2 mm).
- **`Node3D` facades:** `GlobalPosition` stays a `Vector3`, relative to `World3D.OriginCell`, which is zero unless a game
  sets it. A game that stays within a few kilometres never sees a cell. `GlobalWorldPosition` returns the exact value.
- **Audio:** listener and emitters are subtracted as `WorldPosition`s, so distances and panning are exact.

## Order

1. **ECS phase 1:** `WorldCell`, `WorldPosition`, the group key in render chunks, and the render origin in extraction. All
   entities come from nodes and are in cell 0 of their world, so output is unchanged.
2. **ECS phase 2:** the transform components above, root normalisation, `GlobalWorldPosition`, and bulk prefab spawning. Measured on
   the M5: 100,000 entities spawned and removed in 0.7 ms (one copy) to 1.2 ms (100,000 copies of one), 0 B.
3. **With phase 2, one PR each:** the kept GPU state and the pattern phases. The 50 km render test gates the end.
4. Physics origins with Jolt; cell files, saves and snapshots with streaming.

## Scenarios

- Given two positions 1 cm apart, 10,000 km from the origin, when they are subtracted, then the difference is within 4 µm of
  1 cm. Test: `DifferencesAreExactFarFromTheOrigin`.
- Given a root that walks back and forth over a cell border by 1 m, when it crosses 100 times, then its cell changes at most
  once. Test: `StandingOnACellBorderDoesNotFlipTheCell`.
- Given a mesh scene 50 km from the origin with the camera 2 m away, when it renders, then its golden equals the same scene
  at the origin. Test: `CameraRelativeRenderingIsPreciseFarFromOrigin`.
- Given a camera flying through a change of the render origin with TAA, wind, waves, clouds and GPU particles on, when the
  frames before and after are compared with a run whose origin never moves, then they match within the golden tolerance.
  Test: `MovingTheRenderOriginChangesNothing`.
- Given 100k static entities, when the render origin moves, then the frame allocates 0 B and writes no per-instance data in
  the GPU scene. Test: `MovingTheRenderOriginKeepsTheGpuScene`.

## Alternatives

- **Double-precision positions.** Simplest to reason about, but it halves SIMD width in every transform system and the GPU
  needs a float origin anyway. Shader doubles are not available through MoltenVK.
- **Shifting the whole world when the player moves far.** Works for one player. It writes every transform in one frame,
  breaks positions that scripts stored, and a server with players far apart has no single origin.
- **A cell per entity, children included.** Then propagation converts between cells at every level, for precision that no
  model needs.

## Risks

- A shader that uses an absolute position and is missed shows only when the origin moves. The second render scenario above
  runs with the origin forced to move, over the Demo scenes.
- Grouping by cell can leave render chunks nearly empty. The culling benchmark in phase 1 includes a sparse world.
