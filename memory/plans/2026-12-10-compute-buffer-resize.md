# Plan: Grow a GpuStorageBuffer on the GPU (#243)

**Status:** done, see [log](../logs/2026-12-10-compute-buffer-resize.md)
**Docs:** [compute](../../docs/design/compute.md), [GPU resources](../../docs/design/gpu-resources.md), issue
Mainframe-Games/mainframe-engine#243 (the Crowd game, Mainframe-Games/solarpunk-colonysim#2)
**Started:** 2026-12-10

## Goal

A game grows (or shrinks) a `GpuStorageBuffer<T>` with `Resize(count)` and keeps its GPU contents, with no CPU
readback; every `ComputePass` binding and `GpuInstanceSource` that holds the buffer uses the new one the next frame
without rebinding. `CopyTo(dst, srcOffset, dstOffset, count)` copies between storage buffers on the GPU.

## Design

- Both are one new upload-queue operation, `UploadQueue.CopyBuffer(src, srcOffset, dst, dstOffset, size)`: a
  device-to-device `vkCmdCopyBuffer` recorded at the start of the next frame's command buffer, in call order with
  `SetData` uploads, before every compute stage. A memory barrier before it (earlier compute and transfer writes:
  last frame's passes, this batch's uploads) and one after it (to every later reader and writer, transfer included)
  make it safe whatever came before or after. Only frames with a copy pay the two barriers.
- `Resize` creates the new `GpuBuffer`, queues the copy of min(old, new) bytes, and disposes the old one: the deletion
  queue already holds a buffer released between frames for the next frame too, because the upload queue references it
  (`DeletionQueue`'s rule). Mid-frame calls flush like `GpuBuffer.Upload` does (`FlushIfRecording`).
- Nothing caches a stale handle: `ComputeScheduler.Record` reads `buffer.Buffer.Handle` every frame and rewrites a frame
  slot's set when it changed; `MultiMeshGpu.UpdateGpu` takes the source's buffers every frame. So Resize only swaps
  `Buffer` and updates `Size`/`Count`.
- Before the buffer exists, `Resize` only changes the size (pending `SetData` bytes past the new end are cut).
- Shrinking: a queued readback past the new end is dropped; a pass whose indirect arguments no longer fit is skipped
  with an error (`Problems`); a `GpuInstanceSource` whose count index no longer fits draws nothing.
- Option 2 is cheap on top (the same operation plus range checks), so both ship. It runs at frame start, not inside a
  compute stage: that is what double-buffering needs (last frame's list copied to `PreviousInstances` before this
  frame's pass writes the list). The issue's "recorded in the compute stage" is a change from the proposal, written in
  the doc.

## Not in scope

- GPU-side compaction kernels, `Clear`/fill helpers, copies to or from engine-owned buffers.
- A copy at a point inside a compute stage (between two passes).

## Steps

- [x] `UploadQueue.CopyBuffer` (device → device, barriers before and after). Verified by: the render scenes below,
      validation gate clean.
- [x] `GpuStorageBuffer.Resize` / `GpuStorageBuffer<T>.Resize(int)`, `CopyTo`; mutable `Size`/`Count`; the shrink
      guards (readback, indirect args, count index). Verified by: unit tests in `ComputePassTests` (before creation:
      size, count, pending cut, argument checks) and the render scene.
- [x] Render scene `compute-resize` (`ComputeTests.ComputeBufferResizeKeepsContents`): a pass fills a buffer, it grows,
      a `Read` pass and a grown `ReadWrite` output keep working with no rebinding, the readbacks show the old contents
      plus the new tail, and `CopyTo` copies the tail into an unbound buffer. Its `--alloc` run after the resize
      allocates 0 B. Verified by: `just test-render`.
- [x] `gpu-instances --count 4`: the list, previous list and counts grow at frame 5; the count read back, the indirect
      draws, the picks and the mode-0 golden all hold. Verified by: `GpuInstancesSurviveResize` in `just test-render`.
- [x] Docs: `compute.md` (Resize and CopyTo section, Testing, Changes from the proposal), `gpu-resources.md` if the
      upload queue's list of operations is there. Verified by: docs read back, `just workflow-check`.
- [x] Gates (`.agents/workflow.md#gates`), log, PR closing #243. Verified by: each gate's output.

## Done when

- `ComputeBufferResizeKeepsContents`, its allocation test and `GpuInstancesSurviveResize` pass with the validation gate
  clean; every existing render test and golden passes unchanged.
- The new unit tests pass in `just test`.
- `docs/design/compute.md` documents `Resize` and `CopyTo`.
- All gates in `.agents/workflow.md` pass and a PR that closes #243 is open; `publish.yml` was not run.

## Open questions

- None.
