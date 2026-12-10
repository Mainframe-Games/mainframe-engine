---
summary: >-
  GpuStorageBuffer<T>.Resize keeps a buffer's contents on the GPU (a device copy in the upload queue, the old buffer
  through the deletion queue) and CopyTo copies between storage buffers; bound passes and instance sources follow (#243).
---

# 2026-12-10: Grow a GpuStorageBuffer on the GPU

Branch `feature/compute-buffer-resize`. Plan: [Grow a GpuStorageBuffer](../plans/2026-12-10-compute-buffer-resize.md).
Issue #243, from the Crowd game (Mainframe-Games/solarpunk-colonysim#2).

## What changed

- `GpuStorageBuffer<T>.Resize(int count)`: a new Vulkan buffer, a GPU copy of min(old, new) bytes, the old buffer
  released through the deletion queue; `Count` and `Size` change at once. Before the buffer exists only the size
  changes (pending `SetData` bytes past the end are cut).
- `GpuStorageBuffer<T>.CopyTo(destination, sourceStart, destinationStart, count)`: a GPU copy between storage buffers
  (no overlap within one); a destination no pass binds is created on the source's device. 0 B.
- `UploadQueue.CopyBuffer`: the device-to-device copy both use, recorded at frame start in call order with uploads,
  between two global memory barriers.
- Shrink guards: readbacks past the new end are dropped, a pass whose indirect arguments no longer fit is skipped
  (`ComputePass.Problems`), a `GpuInstanceSource` whose count index no longer fits draws nothing.
- Tests: `ComputePassTests` (3 new), render scene `compute-resize` (`ComputeBufferResizeKeepsContents`,
  `ComputeFramesAfterAResizeAllocateNothing`), `gpu-instances --count 4` (`GpuInstancesSurviveResize`, against the
  mode-0 golden).
- Docs: `compute.md` (Resize and copy, Readback, GPU instance sources, Testing, Changes from the proposal),
  `gpu-resources.md` (device copies in the upload queue).

## Decisions

- Both of the issue's options: `CopyTo` is the same upload-queue operation as `Resize` plus range checks.
- Copies run at frame start, not inside a compute stage: that orders them with `SetData` and is where double-buffering
  needs them (last frame's list into `PreviousInstances` before the pass writes this frame's).
- No handle cache needed rewriting: `ComputeScheduler.Record` already reads each buffer's handle every frame and
  rewrites a frame slot's set when it changed, and `MultiMeshGpu.UpdateGpu` takes a source's buffers every frame.
- The old buffer needs no special retirement: `DeletionQueue` already holds an object released between frames for the
  next frame, which records the copy. A call while a frame records flushes the copy (`FlushIfRecording`), like
  `GpuBuffer.Upload`.
- Resize also shrinks (min of the sizes), with the three guards above, rather than refusing a smaller count.

## Dead ends

- None.

## Verified

- `just build`, the Release `-warnaserror` build, `just test` (3982 passed), `just test-render` (256 passed, the 3 new
  ones included, validation and allocation gates clean), `just format-check`, `just shaders-check`,
  `just workflow-check`.
- Mutation check: with the copy removed from `Resize`, `ComputeBufferResizeKeepsContents` failed ("value 0 is 0,
  expected 5") and `GpuInstancesSurviveResize` failed (the pick of a drawn box hit the floor).

## Not verified

- Lavapipe: CI runs the new render tests there; locally only MoltenVK.
- A resize while a frame records (documented: the copy then runs before that frame's passes).

## State changes

None.

## Next

- The Crowd game can grow its agent buffers once the engine is released and bumped there.
