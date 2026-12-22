# ADR 0323 — World coordinates: 64 m cells owned by the root, and a render origin that moves every kilometre

- **Date:** 2026-12-23
- **Status:** accepted as the design for ECS phases 1 and 2 (#440); nothing is built yet
- **Docs:** docs/proposals/world-coordinates.md, docs/proposals/engine-scaling.md, ADRs 0318 and 0313

## Context

ADR 0318 decided on a cell index plus a float offset and camera-relative rendering, and asked for the design before the
ECS transform components exist. Open were the cell size, whether every entity has its own cell, whether a cell is part of
the archetype, and which origin the GPU sees.

## Decision

- **Cells are 64 m, a constant.** Streaming and grouping use multiples of it.
- **A hierarchy has the cell of its root.** `LocalTransform` and `GlobalTransform` hold floats relative to it, and
  propagation never converts between cells.
- **`WorldCell` is a column in the main world and a grouping key only in the render world.** Crossing a border is a
  12-byte write there, not a structural change.
- **The render origin snaps to 1,024 m steps**, instead of the camera's own cell every frame as the scaling proposal had
  it. Kept GPU state then shifts rarely, and scenes within 1 km of the origin render with today's numbers.
- **Patterns fixed to the world get their phase from the CPU**, computed modulo their period in double precision.
- **2D keeps float positions.**

## Consequences

- Positions are never turned into a world-space `Vector3` without naming the origin; `Node3D.GlobalPosition` does so with
  `World3D.OriginCell`, zero by default.
- Game shaders that use the world position as a pattern coordinate must change when a game uses a large world. That needs
  an upgrade guide entry when it ships.
- ECS chunks need an optional group key, built in phase 1 for the render world.
