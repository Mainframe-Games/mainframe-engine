# Plan: public compute API (GPU-driven rendering, phase 1)

**Status:** in progress (all steps done 2026-12-03; uncommitted, waiting for the owner)
**Docs:** [GPU-driven rendering proposal](../../docs/design/future/gpu-driven-rendering.md) (accepted 2026-12-03,
phase 1 and its scenarios), [GPU resources](../../docs/design/gpu-resources.md), [Shaders](../../docs/design/shaders.md)
(ADR 0237: surface shaders built ahead by mf-shaders), [Testing](../../docs/design/testing.md),
[ADR 0207](../decisions/0207-skeleton3d-animationplayer-compute-pre-skinning.md) (compute pre-skinning),
[ADR 0285](../decisions/0285-s6-vulkan-1-1-baseline.md) (Vulkan 1.1 baseline, SPIR-V 1.3),
[M11 backend abstraction](../../docs/design/future/rendering-backend-abstraction.md) (bind groups, declared access, push
data ≤ 128 B).
**Started:** 2026-12-03

## Goal

A game writes a Slang compute kernel, builds it with mf-shaders, and runs it every frame through public types:
`ComputeShader`, `GpuStorageBuffer<T>`, `ComputePass` (named bindings with declared access, push data, direct or
indirect dispatch, a GPU profiler zone) added to the render server at `ComputeStage.BeforeShadows` or
`ComputeStage.AfterPrepass`. The engine derives the barriers from the declared access, and `ReadbackAsync` returns
results to the main thread `MaxFramesInFlight` frames later. `MeshSkinner` runs on the same code. Steady-state frames
allocate nothing and validation stays clean.

The spike (`spike/crowd-1m`, commit 2e4a7ab5, internal `ComputeKernel` and `IRenderComputePass`) is the starting
point; nothing from it is merged as is.

## Not in scope

- Phases 2–5 of the proposal (`GpuInstanceSource`, indirect draws, `GpuCulling`, Hi-Z occlusion). Their own plans.
- Storage images, samplers and uniform buffers in compute bindings: storage buffers only (all the proposal needs before
  phase 4; phase 4 adds the storage image it needs).
- Async compute queues; compute in sub-viewports' own stages.
- The solarpunk-colonysim Crowd moving to this API (after phase 2, city plan step 4).
- `docs/milestones.md` and `memory/context/current-state.md` (the owner's rule for this work).
- Pushing, PRs, merging.

## Steps

- [x] 1. **mf-shaders builds compute kernels.** A `.comp.slang` file (one `[shader("compute")]` entry) builds to
  `x.comp.slang.spv`, `x.comp.slang.mflayout.json` and `x.comp.slang.mfspvlock`, next to the source as surface shaders
  do. `ComputeShaderBuild` (next to `SurfaceShaderBuild`) runs slangc with `-reflection-json`; `ComputeShaderLayout`
  reads it: each storage buffer's name, binding and read-only flag (`StructuredBuffer` vs `RWStructuredBuffer`), the
  push block's size, the thread-group size. Same lock rules (source, depfile, `Revision`). `mf-shaders check` reports a
  stale kernel. Verified by: unit tests `ComputeShaderLayoutReadsReflection` (a committed reflection-JSON fixture),
  `ComputeShaderLockDetectsStale`; the render-test host's kernels build and are committed; `just shaders-check` passes.
- [x] 2. **Public types and binding checks.** `ComputeShader` (loads the SPIR-V and layout, checks the lock as
  `Shader.Load` does; the pipeline is created at load, not mid-frame), `GpuStorageBuffer<T>` (over `GpuBuffer`; usage
  flags for storage, vertex, indirect and readback), `.Read()` / `.ReadWrite()` bindings, `ComputePass` (`Kernel`,
  `Bindings`, `Dispatch`, `DispatchIndirect`, `SetPushData<T>`, `Enabled`). Checks: an unknown binding name, a missing
  binding, push data over 128 B or not the kernel's push size, and (Debug builds) a `Read` binding on a slot the kernel
  can write. Verified by: unit tests `ComputePassReadOnlyWriteIsReported`, `ComputePassRejectsUnknownBinding`,
  `ComputePassRejectsOversizedPushData`, `ComputePassReportsMissingBinding`.
- [x] 3. **Stages, recording and barriers.** `RenderServer.AddComputePass(pass, stage)` / `RemoveComputePass`.
  `BeforeShadows` runs after skinning; `AfterPrepass` runs after the main view's prepass, or before its colour pass when
  it has none. Passes run in the order added, each in its own GPU profiler zone (the pass name). Barriers come from the
  declared access: at stage start, an execution barrier against last frame's readers of anything a pass writes; between
  passes, a compute→compute memory barrier when a pass touches a buffer an earlier pass wrote (and an execution
  barrier when it writes one an earlier pass read); at stage end, one barrier from compute writes to vertex input,
  indirect, shader reads and transfer. Descriptor sets per frame slot, rewritten only when a binding changes. Core
  `vkCmdPipelineBarrier` only, no synchronization2 (ADR 0285's baseline). Verified by: render test
  `ComputePassBarrierBetweenPasses` (B doubles what A wrote; read back; validation gate clean, with synchronization
  validation if the host can turn it on); `ProfilerGpuZoneTests` shows the pass name.
- [x] 4. **Readback.** `GpuStorageBuffer<T>.ReadbackAsync(range, callback)`: a copy into this frame slot's staging ring
  after the frame's last compute stage; the callback runs on the main thread once that slot's fence is waited,
  `MaxFramesInFlight` frames later, with a `ReadOnlySpan<T>` valid only inside it. Pending requests in a pooled array.
  Verified by: render test `ComputePassWritesAndReadsBack` (1024 values from a push-data seed, checked in the callback,
  delivered exactly `MaxFramesInFlight` frames later); allocation test `ComputePassesAndReadbackAllocateNothingPerFrame`
  (0 B over 120 frames after warm-up).
- [x] 5. **Disposal.** Removing a pass and disposing its buffers and shader goes through `Deletions` (pipelines, sets,
  pools, buffers keyed by frame number); a pending readback of a disposed buffer is dropped without calling back.
  Verified by: render test `ComputePassDisposeDefersToDeletions` (remove and dispose mid-run while frames are in flight:
  validation clean, the deletion queue holds the handles until their frame retires, no callback after dispose).
  Progress (steps 1–5): `ComputeShaderLayout`, `ComputeShaderBuild` (mf-shaders builds and checks `.comp.slang`);
  `ComputeShader`, `GpuStorageBuffer<T>`, `ComputePass`, `ComputeScheduler` (stages, barriers, readback ring);
  `RenderServer.AddComputePass` / `RemoveComputePass` / `RecordCompute`; `Engine` records `BeforeShadows` after
  skinning; `RenderPrepass` runs `AfterPrepass` and the readback copies. Unit tests 12/12 (`ComputeShaderBuildTests`,
  `ComputePassTests`); render tests 5/5 (`ComputeTests`: readback, chain across stages, 0 B over 120 frames, dispose,
  zones named after their passes). One change from the proposal: a `Read` binding on a writable slot is refused in every
  build, not only Debug (deterministic, and the check runs only when bindings change). Synchronization validation: the
  switch is `VK_LAYER_VALIDATE_SYNC=1` (the layer warns `VK_LAYER_ENABLES` is deprecated), but with the compute→compute
  barrier removed as a negative control it reported nothing on MoltenVK, and the values were still right (MoltenVK
  serialises the dispatches). So neither catches a missing barrier on this Mac: `ComputePassBarrierBetweenPasses`
  checks values and the validation gate, and the barrier rules themselves are reviewed, not proven by a test.
- [x] 6. **`MeshSkinner` on the public path.** The skinner records through `ComputePass` and the same barrier code.
  Its engine kernel (`Skinning/Skin.vk.comp`, built by `Shaders.targets`, no reflection file) gets its layout from an
  internal `ComputeShader` constructor that names the bindings. Verified by: the existing `SkinnedTests` render tests
  pass with their goldens unchanged, and the skinned-crowd allocation test still reads 0 B.
  Result: `MeshSkinner` uses `ComputeShader`/`ComputeKernel` (an internal layout for the `Shaders.targets` kernel) and
  `ComputeBarriers`; it keeps recording its per-instance dispatches. `SkinnedTests` 3/3 with goldens unchanged, the
  skinned-crowd run 0 B.
- [x] 7. **Docs.** `gpu-resources.md` (storage buffers, readback), new `docs/design/compute.md` (the API, stages,
  barrier rules, readback, what is not supported yet), `shaders.md` (building `.comp.slang`), `testing.md` (the new
  tests); the proposal's phase 1 task ticked. Verified by: `bash .agents/mainframe-workflow/scripts/check.sh` passes
  (links, doc rules).
  Result: new `docs/design/compute.md`; rows and links in `gpu-resources.md`, `shaders.md`, `testing.md`,
  `docs/README.md`; the proposal's phase 1 task ticked. `check.sh`: ok.
- [x] 8. **Gates.** `just build`; `dotnet build MainframeEngine.slnx -c Release -warnaserror -p:CompileShaders=false`;
  `just test`; `just test-render`; `just format-check`; `just shaders-check`; `check.sh`. Commit on
  `feature/gpu-driven-rendering` only when the owner asks; no push. Verified by: each command's exit code 0, the output
  noted here.

  Result (2026-12-03, MoltenVK, AC): `just build` ok; Release `-warnaserror` 0 warnings; `just test` 3801 + 1796 + 464
  passed, 0 failed (after adding `ComputeShaderBuild.cs` to `ContentIoAuditTests` and `.comp.slang` / `.spv` to
  `FileExtensionRuleTests.Exempt`, next to the surface-shader build's entries); `just test-render` 257/257; `just
  format-check` ok; `just shaders-check` 168 engine shaders + 22 surface shaders and kernels; `check.sh` ok. A review
  after that run fixed three scheduler gaps (a refused pass never re-checked after a push-data fix; a kernel swapped
  while refused kept the old kernel's sets; a buffer disposed while bound would have hit a null buffer); after the fix
  `ComputeTests` (with a disposed-while-bound check in `compute-dispose`) and `SkinnedTests` 8/8, the compute unit tests,
  format, Release and `check.sh` passed again; the full render suite was not re-run.

## Done when

- `ComputeShader`, `GpuStorageBuffer<T>`, `ComputePass`, `ComputeStage` and `ReadbackAsync` are public, and a kernel in
  a game's `Assets` builds with mf-shaders.
- The five phase 1 scenario tests of the proposal exist and pass on MoltenVK: `ComputePassWritesAndReadsBack`,
  `ComputePassBarrierBetweenPasses`, `ComputePassReadOnlyWriteIsReported`, `ComputePassDisposeDefersToDeletions`, and
  the unchanged `Skinned*` goldens.
- The new allocation test reads 0 B per frame; every render test's validation gate is clean.
- `MeshSkinning.cs` has no Vulkan barrier or pipeline code of its own.
- `compute.md` exists and is linked from `gpu-resources.md`; the gates in step 8 pass.
- `docs/milestones.md` and `memory/context/current-state.md` are unchanged; nothing is pushed.

## Open questions

- `AfterPrepass` runs once per frame for the main view only (proposed). Should sub-viewports get their own? Owner;
  nothing needs it before phase 4.
- Is there a way to turn on Khronos synchronization validation in the render-test host on MoltenVK? Answered in step 3;
  if not, the barrier test relies on the values and the normal validation gate.
