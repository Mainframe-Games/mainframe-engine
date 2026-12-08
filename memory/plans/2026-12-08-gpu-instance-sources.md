# Plan: GPU instance sources (GPU-driven rendering, phase 2)

**Status:** done (2026-12-08; engine PR open)
**Docs:** [GPU-driven rendering proposal](../../docs/design/future/gpu-driven-rendering.md) (phase 2 and its scenarios),
[Compute](../../docs/design/compute.md) (phase 1), [Materials and meshes](../../docs/design/materials-and-meshes.md),
[ADR 0285](../decisions/0285-s6-vulkan-1-1-baseline.md) (no `drawIndirectFirstInstance`, no `multiDrawIndirect`).
**Started:** 2026-12-08

## Goal

A game's compute pass writes a list of `MeshInstanceData` and an instance count; a `MultiMesh` whose `GpuInstances`
names them draws exactly that many instances, with one `vkCmdDrawIndexedIndirect` per surface, in the colour pass, the
depth prepass, the object-id pass and the shadow passes. Optional last-frame instances give TAA its motion vectors. No
`InternalsVisibleTo`: the solarpunk-colonysim Crowd moves off `spike/crowd-1m` onto this.

The spike (`spike/crowd-1m` commit 5878ad6c: `MultiMeshGpuSource`, `MeshRenderer.DrawOwn`) is the starting point.

## Design

- `GpuInstanceSource(instances, counts, countIndex)`: `Instances` is a `GpuStorageBuffer<MeshInstanceData>` with
  `GpuBufferUsage.Vertex`; the draw count is `counts[countIndex]` of a `GpuStorageBuffer<uint>`, so a kernel's append
  counter (any layout) is the count. `Bounds` (world, for the CPU frustum and shadow cull of the whole source), `Lod`
  (the mesh level every surface draws at; one source per level), `PreviousInstances` (same layout and indices, last
  frame's transforms; null = zero velocity).
- The engine owns the indirect commands (one per surface) per node: their index ranges are written with
  `vkCmdUpdateBuffer` when they change, and every frame, after the `BeforeShadows` compute stage, the count is copied
  into each command's `instanceCount` (`vkCmdCopyBuffer`, 4 bytes). So meshes with several surfaces draw right and the
  game never writes index ranges. Changes from the proposal: no `DrawArgs` type, a count buffer instead.
- Instances are world space: the node transform does not apply; the kernel writes the node's `ObjectId` for picking.
- `MeshInstanceData` becomes public (84 B, the existing layout).

## Steps

- [x] 1. Public types: `MeshInstanceData`, `GpuInstanceSource`, `MultiMesh.GpuInstances`. Unit tests for the
  constructor and setter checks.
- [x] 2. Renderer: `MultiMeshGpu` takes a source (realises its buffers, owns the commands), `MeshRenderer` draws
  indirect in the prepass (binding 3 = previous instances), the colour and object-id lists and the shadow runs;
  `RenderServer.RecordCompute(BeforeShadows)` records the argument copies; `MeshDrawStats.IndirectDrawCalls`.
- [x] 3. Render tests (scenes in `Scenes/GpuInstanceScenes.cs`): `GpuInstancesDrawWrittenCount` (golden; 3 of 10
  drawn; prepass, object-id and shadow draws counted; a pick hits a drawn instance), `GpuInstancesWriteMotionVectors`
  and `GpuInstancesWithoutPreviousHaveNoVelocity` (moving pixels in the velocity view), `GpuInstancesCulledByBounds` (no indirect
  draw), `GpuInstancesAllocateNothingPerFrame`.
- [x] 4. Docs: `compute.md` (phase 2 section), `materials-and-meshes.md`, `testing.md`, the proposal's phase 2 ticked.
- [x] 5. Gates (`.agents/workflow.md`), then the engine PR.
  Result (MoltenVK, Apple M5): `just build`, Release `-warnaserror` 0 warnings, `just format-check`, `just shaders-check`,
  `check.sh` ok; unit tests 3965 passed; `GpuInstanceTests` 5/5 and `ComputeTests` 5/5 on MoltenVK and on lavapipe
  (Docker, `build/linux/run.sh render`), goldens recorded for both and inspected. Also found: `MultiMeshInstance3D`
  dropped a multimesh with no CPU instances before the renderer saw it; a GPU source now keeps its mesh.

## Not in scope

- Phases 3–5 (engine GPU culling, Hi-Z occlusion).
- `docs/milestones.md`, `memory/context/current-state.md` (state sync).
- The Crowd port (the game repo, after the PR merges).
