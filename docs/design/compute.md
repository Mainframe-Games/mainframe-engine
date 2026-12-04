# Compute

## Purpose

How a game or engine subsystem runs its own compute kernels every frame: a Slang kernel built ahead by mf-shaders, GPU
buffers from the engine's allocator, passes with declared access from which the engine derives the barriers, and
results read back to the main thread. This is phase 1 of [GPU-driven rendering](future/gpu-driven-rendering.md); phase
2 lets draws read buffers these passes write. The types are backend-neutral in shape (named bindings, declared access,
push data ≤ 128 B), so M11's [backend abstraction](future/rendering-backend-abstraction.md) can replace the Vulkan
recording under them without changing their surface.

## From a game

```csharp
var sim = new ComputeShader("Assets/Shaders/Crowd/sim.comp.slang");      // built by mf-shaders
var agents = new GpuStorageBuffer<Agent>(count);                         // device-local, engine-owned memory
agents.SetData(initial);                                                 // through the upload queue
var pass = new ComputePass("Crowd sim")                                  // also the GPU profiler zone's name
{
    Kernel = sim,
    Bindings = { ["agents"] = agents.ReadWrite(), ["fields"] = fields.Read() },
};
pass.Dispatch((uint)(count + 63) / 64);                                  // or DispatchIndirect(args, offset)
pass.SetPushData(new SimParams(dt, count));                              // ≤ 128 B, the kernel's push block size
Tree.Servers.Render!.AddComputePass(pass, ComputeStage.BeforeShadows);

agents.ReadbackAsync(0, 16, data => Log.Info($"first agent at {data[0].Position}"));
```

`Dispatch`, `SetPushData`, `Enabled` and the bindings can change any frame; the next frame uses them. Remove a pass with
`RemoveComputePass`, then dispose its buffers and kernel.

## Key types

| Type | File | Role |
|---|---|---|
| `ComputeShader` | [ComputeShader.cs](../../MainframeEngine/Src/Rendering/Compute/ComputeShader.cs) | A built kernel: its SPIR-V and layout; the pipeline is created when the first pass using it is added |
| `ComputeShaderLayout`, `ComputeBufferSlot` | [ComputeShaderLayout.cs](../../MainframeEngine/Src/Rendering/Shaders/ComputeShaderLayout.cs) | The kernel's storage buffers (name, binding, read-only), push size and thread-group size |
| `ComputeShaderBuild` | [ComputeShaderBuild.cs](../../MainframeEngine/Src/Rendering/Shaders/ComputeShaderBuild.cs) | mf-shaders' compute build and check |
| `GpuStorageBuffer<T>`, `GpuBufferUsage`, `ComputeBinding`, `ComputeAccess`, `ReadbackCallback<T>` | [GpuStorageBuffer.cs](../../MainframeEngine/Src/Rendering/Compute/GpuStorageBuffer.cs) | Buffers for passes; `.Read()` / `.ReadWrite()`; `SetData`; `ReadbackAsync` |
| `ComputePass`, `ComputeBindings`, `ComputeStage` | [ComputePass.cs](../../MainframeEngine/Src/Rendering/Compute/ComputePass.cs) | One dispatch per frame with its bindings, push data and `Problems()` |
| `ComputeScheduler` | [ComputeScheduler.cs](../../MainframeEngine/Src/Rendering/Compute/ComputeScheduler.cs) | internal — the render server's passes per stage, their sets, barriers and the readback ring |
| `ComputeKernel`, `ComputeBarriers` | [ComputeKernel.cs](../../MainframeEngine/Src/Rendering/Compute/ComputeKernel.cs) | internal — a kernel's Vulkan objects, and the barriers (also used by `MeshSkinner`) |

## Writing and building kernels

A kernel is a file named `x.comp.slang` with one `[shader("compute")]` entry, storage buffers in set 0
(`StructuredBuffer<T>` and `ByteAddressBuffer` are read-only slots, their `RW` forms writable) and at most one
`[[vk::push_constant]]` block of up to 128 bytes. Textures, samplers, uniform buffers and other sets are refused at
build time (phase 4 adds the storage image its depth pyramid needs).

mf-shaders builds kernels with the surface shaders ([Shaders → Building](shaders.md#building)): one slangc run per
kernel, with the engine's flags and `-obfuscate`, writes `x.comp.slang.spv`, `x.comp.slang.mflayout.json` (from slangc's
`-reflection-json`, in the engine's format) and `x.comp.slang.mfspvlock` (the kernel and its layout, then every file the
depfile lists). A kernel the engine cannot bind leaves no outputs. `ComputeShader` refuses a kernel with no layout file
and warns when the lock says the SPIR-V is stale. Games build kernels through the same `MainframeShaders` target.

Buffers use the std430 layout: the C# struct must match the kernel's (`[StructLayout(LayoutKind.Sequential)]`, `Vector4`
rather than `Vector3` where the kernel has `float4`).

## Stages

| Stage | When | For |
|---|---|---|
| `BeforeShadows` | after the upload queue and the skinning pass, before the shadow passes | work that draws read (phase 2's instance lists) |
| `AfterPrepass` | after the main view's depth prepass, or where it would be when the frame has none; before the main pass | work that reads this frame's depth (phase 4's depth pyramid) |

`Engine` records `BeforeShadows` right after `RenderServer.SkinMeshes`; `RenderServer.RenderPrepass` records
`AfterPrepass`, then the frame's readback copies. Passes run in the order they were added, each in a GPU profiler zone
named after the pass. A pass whose setup has problems is refused by `AddComputePass` (an exception listing them) or,
after a later change, skipped with an error in the log until it is fixed.

## Barriers

The engine derives them from the declared access; all are core `vkCmdPipelineBarrier` global memory barriers (ADR
0285's baseline, no synchronization2), one call each, no allocation:

- **Stage start:** everything earlier (last frame's draws and copies, this frame's uploads and earlier stages) is done
  with the buffers, and its writes are visible to compute.
- **Between passes:** a pass that reads or writes a buffer an earlier pass of the stage wrote gets a compute → compute
  memory barrier; one that writes a buffer an earlier pass only read gets an execution barrier. Indirect arguments an
  earlier pass wrote get a barrier to the indirect-read stage.
- **Stage end:** if any pass wrote, its writes are made visible to vertex input, indirect reads, shaders, uniforms and
  copies.

A buffer bound `Read` to a slot the kernel declares writable is refused (`ComputePass.Problems`), since the engine would
not order other passes after its writes. A read-only slot may be bound `ReadWrite`: that only costs a barrier.

## Readback

`ReadbackAsync(start, count, callback)` queues a copy that is recorded after the frame's last compute stage into that
frame slot's staging buffer (host-visible, grown when needed). When the slot comes round again, its fence has been
waited, and the callback runs on the main thread before that frame's `BeforeShadows` passes:
`IVulkanContext.MaxFramesInFlight` frames after the request. The span is valid only during the call. A readback of a
buffer disposed in the meantime is dropped. Pass a cached delegate and nothing is allocated once the arrays are warm.

## Disposal

`GpuStorageBuffer`, `ComputeShader` and a removed pass's descriptor pool go through the deletion queue, so disposing
them while frames in flight still use them is safe. A buffer disposed while its pass is still added makes the pass
skip (with an error in the log) until it is bound to a live buffer. The render server disposes its passes' sets with it; buffers and
kernels belong to the game.

## Testing

- Unit: `ComputeShaderBuildTests` (the layout from a reflection fixture, refused bindings; with slangc, the build, its
  lock and the stale check), `ComputePassTests` (the setup checks).
- Render (`ComputeTests`, scenes in `Scenes/ComputeScenes.cs`): `ComputePassWritesAndReadsBack`,
  `ComputePassBarrierBetweenPasses` (three passes over two stages), `ComputePassesAndReadbackAllocateNothingPerFrame`,
  `EachComputePassIsAGpuZoneNamedAfterIt`, `ComputePassDisposeDefersToDeletions`; and `SkinnedTests`, unchanged, for
  `MeshSkinner` on the shared kernel code.

## Known issues

- On MoltenVK neither a test nor synchronization validation (`VK_LAYER_VALIDATE_SYNC=1`) caught a deliberately
  removed compute → compute barrier: MoltenVK serialises the dispatches, and the layer reported nothing. The barrier
  rules above are reviewed rather than proven by a test.
- One dispatch per pass. `MeshSkinner`, which dispatches once per skinned instance, uses the internal kernel and barrier
  code directly.
- `AfterPrepass` runs once per frame for the main view, not per sub-viewport.

## Changes from the proposal

- A `Read` binding on a writable slot is refused in every build, not only in Debug: the check runs only when bindings
  change, and the behaviour should not differ between builds.
- `GpuBufferUsage` has `Storage`, `Vertex` and `Indirect`; every storage buffer can be copied from and to, so there is
  no readback flag.

## Related docs

[GPU-driven rendering](future/gpu-driven-rendering.md) · [GPU resources](gpu-resources.md) · [Shaders](shaders.md) ·
[Profiler](profiler.md) · [Testing](testing.md)
