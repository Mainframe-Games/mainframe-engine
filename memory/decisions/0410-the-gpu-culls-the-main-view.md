# ADR 0410 — The GPU culls the main view

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/rendering/gpu-scene.md, docs/proposals/engine-scaling.md

## Context

Culling, sorting out levels of detail and writing the instances on the CPU's workers grows with the number of instances in view. Phase S4 of the scaling proposal (#442) wants a million static meshes, and
Hi-Z occlusion (S6) needs the instances on the GPU.

## Decision

- **The render world stays the truth, and the GPU has a copy of its rows** in tables, updated chunk by chunk through the ECS change ticks. A changed chunk is copied as a whole: rows have no ticks of their own.
- **The CPU still culls chunks.** It is one test for up to 600 instances, it keeps the compute passes to what may be in view, and it names the sets whose materials and pipelines must be ready.
- **One indirect draw per draw and level of detail of a set**, each its own `vkCmdDrawIndexedIndirect` with a count of instances that may be 0. Vulkan's guaranteed minimum has neither
  `multiDrawIndirect` nor `drawIndirectCount` (ADR 0285), and the number of draws does not grow with that of instances.
- **Draws of a set that pick the same levels share their instances.** On the M5, writing 84 bytes per instance drawn took 1.9 of the 2.5 ms that 1M instances cost at first.
- **Count, add up, write**, in three compute passes, so that the instance buffer holds what is in view and not every bucket's worst case.
- **All shadow passes of a frame are culled in one go**, as further views with their own frustum, light and buckets: a dispatch per pass would need a barrier each. Their buffers exist only after the last
  pass is listed, so `ShadowSystem` has a step between culling and the first render pass.
- **Texture requests are read back.** The cull pass keeps the least distance per set, and the CPU has it about three frames later. Asking per chunk on the CPU instead would
  request the finest level for everything in the chunk the camera is in, because a chunk is not small in space.
- **`drawIndirectFirstInstance` is optional.** Devices without it, and everything the tables do not describe (fading, facing the camera, blended, asked every frame), stay on the CPU's path in the same draw list.
- **Off by default** (`RenderServer.GpuCulling`) until it has been measured on the M5.

## Consequences

- The CPU does not know how many instances were drawn; statistics count what the GPU tested.
- Instances have no fixed order within a bucket.
- Each view that the GPU culls has its own buffers. Only the main view and its shadow passes do so far.
- The kernels repeat `LodSelection`, the frustum test and the decal test. `GpuSceneCullMatchesCpuReference` holds them against the CPU's.
