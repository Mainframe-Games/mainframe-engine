---
summary: >-
  CPU MultiMesh instances moved every frame left TAA ghost trails (#300, Sol City's walkers, vehicles and boats): the
  renderer bound a CPU multimesh's own instances as last frame's, so they wrote no motion. MultiMesh.KeepPreviousTransforms
  (opt-in, as Unreal's per-instance previous transforms) keeps last frame's instance buffer and binds it at binding 3.
---

# 2026-12-20: moving MultiMesh instances write their own motion vectors

Branch `fix/multimesh-motion-vectors`. Small fix for #300, no plan.

## What changed

- `MultiMesh.KeepPreviousTransforms` (`[Export]`, default false).
- `MultiMeshGpu.Update` takes the frame being prepared. With the flag, a rebuild in the frame right after the last
  update swaps a pair of buffers: this frame's instances go into the other one, last frame's become
  `PreviousInstances`. A frame without a rebuild, a multimesh not updated in the frame before, or a changed instance
  count binds the instances themselves again (zero velocity, a teleport).
- `MeshRenderer`: CPU multimesh draw items carry `PreviousInstances` like GPU sources do (binding 3 in the prepass).
- Host scene `multimesh-motion`, render tests `MovingMultiMeshInstancesWriteMotionVectors`,
  `MovingMultiMeshInstancesWithoutTheFlagHaveNoVelocity`, `AMultiMeshThatStopsHasNoVelocity` (`GpuInstanceTests`).
- `docs/design/materials-and-meshes.md#multimesh-adr-0151`.

## Why opt-in

Unreal's ISM is opt-in too (`SetHasPerInstancePrevTransforms`); Unity's `RenderMeshInstanced` and Godot keep a
previous transform per instance. Opt-in here because some engine multimeshes rewrite instances that are not the same
object from frame to frame: `Ocean3D` snaps its clipmap patches to a grid, and `TreeScatter` rebuilds its instance
lists. Automatic previous transforms would give them a frame of wrong motion on every rewrite.

## Left open

- No per-instance teleport (Unreal's `bTeleport`): reusing an instance index for an unrelated object (a respawned
  walker) draws one frame of wrong motion. Godot has the same gap open for new and re-shown instances.
- Sol City sets the flag on its walker, vehicle and boat multimeshes after the next engine release.

## State changes

None.
