# ADR 0316 — Streamed worlds, frustum culling and occlusion culling are 2.0 scope

- **Date:** 2026-12-21
- **Status:** accepted
- **Docs:** docs/design/future/engine-scaling.md, docs/design/future/gpu-driven-rendering.md,
  docs/design/future/ecs-migration.md (PR #355), docs/design/future/jolt-physics.md (PR #399, ADR 0313)

## Context

The owner wants 2.0 to scale to large, complex games. Asked how big the largest world would be, the owner answered
that big worlds are streamed in chunks and never rendered whole, and that streaming, frustum culling and occlusion
culling must be in the engine as part of 2.0. Today a scene loads whole (asynchronously, ADR 0183), every visual is
frustum-culled one node at a time on the CPU, there is no occlusion culling, and positions are world-space floats
(about 1 mm of precision at 10 km).

## Decision

- **World streaming in cells is 2.0 scope.** A world is a grid of cells loaded around streaming sources by background
  jobs and merged under a per-frame budget, with HLOD proxies for unloaded cells.
- **Frustum culling at scale is 2.0 scope**: by cell and chunk bounds on the CPU, then per instance on the GPU over
  every static mesh (G21c phase 3, widened from `MultiMeshInstance3D`).
- **Occlusion culling is 2.0 scope**: Hi-Z from the depth prepass (G21c phase 4).
- **Worlds can be any size.** Positions are a cell index plus a float offset, rendering is camera-relative, and physics
  stays single precision with origin rebase, as ADR 0313 already says. The roughly 8 km limit applies to one physics
  simulation, not to the map.

## Not decided here

The order of work, Jobs v2, the pipelined frame, moving bulk prefab spawning into ECS phase 2, the networking stance
and the M5 targets are proposed in `engine-scaling.md` and still open.

## Consequences

- The ECS transform components carry a cell plus an offset, so this has to be designed in ECS phase 0 and built in
  phase 2.
- G21c phases 3 and 4 are no longer optional follow-ups: they are 2.0 work, built on the ECS render world.
- Double-precision physics waits for a game whose server simulates bodies more than about 8 km apart at once.
