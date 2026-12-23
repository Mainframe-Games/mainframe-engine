# ADR 0346 — Large collision shapes are made on the workers when their body enters

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/physics/physics.md#jolt

## Context

Issue #394 wants the Forest's terrain collision (524k triangles) in under 0.5 s and off the main thread; Jitter2 takes 2.1 s in the first step after the
terrain enters. Jolt makes shapes on any thread. It also has a height field, where the engine has used triangles for `HeightMapShape3D`.

## Decision

- **Any large concave shape, not only terrain.** `PhysicsSpace3D` tells the backend about concave shapes as soon as their body is marked for a rebuild
  (`PhysicsBackend3D.BuildAhead`), and `JoltShapes` starts a background job for one of 256 triangles or heights and more. An imported level gains the same.
- **`JoltShapes.Get` takes the result** and waits for the rest of it, so the first step and any query see the ground, as before. A change to the
  resource drops the job's result.
- **The job reads the resource's arrays, without a copy.** `Terrain3D` rewrites its faces in place, so it waits for the job first.
- **`HeightMapShape3D` is a height field on Jolt**, turned a quarter around since Jolt splits cells along the other diagonal, and padded to a square with
  "no ground" samples up to 4:1. Other maps stay meshes.

## Alternatives

- **Terrain chunks as height fields.** The Realistic terrain splits its cells in a checkerboard, which a height field cannot; collision would no longer be the
  drawn surface.
- **Bodies that join the world later, when their shape is ready.** Things would fall through ground that is still being made.
- **Making the shapes in `Terrain3D.BuildNow` on the loading thread.** Saves the wait of a scene loaded in the background, but only for terrain, and that
  wait is now short.

## Consequences

- In the cloud (4 threads) the terrain takes 72 ms from entering to the end of the first step, 994 ms on Jitter2.
- An error in the data is reported as before: the job keeps quiet and the shape is made again on the main thread.
