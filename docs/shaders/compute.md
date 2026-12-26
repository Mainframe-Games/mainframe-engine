# Compute

## Purpose

How a game or engine subsystem runs its own compute kernels every frame: a Slang kernel built ahead by mf-shaders, GPU
buffers from the engine's allocator, passes with declared access from which the engine derives the barriers, and
results read back to the main thread; [textures](#textures) that kernels write and surface shaders read; and draws whose instances and count those passes write ([GPU instance
sources](#gpu-instance-sources)). These are phases 1 and 2 of [GPU-driven rendering](../proposals/gpu-driven-rendering.md). The types are backend-neutral in shape (named bindings, declared access,
push data ≤ 128 B), so M11's [backend abstraction](../proposals/rendering-backend-abstraction.md) can replace the Vulkan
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
| `ComputeShaderLayout`, `ComputeBufferSlot`, `ComputeTextureSlot` | [ComputeShaderLayout.cs](../../MainframeEngine/Src/Rendering/Shaders/ComputeShaderLayout.cs) | The kernel's storage buffers (name, binding, read-only), written textures (name, binding, format), push size and thread-group size |
| `ComputeShaderBuild` | [ComputeShaderBuild.cs](../../MainframeEngine/Src/Rendering/Shaders/ComputeShaderBuild.cs) | mf-shaders' compute build and check |
| `GpuStorageBuffer<T>`, `GpuBufferUsage`, `ComputeBinding`, `ComputeAccess`, `ReadbackCallback<T>` | [GpuStorageBuffer.cs](../../MainframeEngine/Src/Rendering/Compute/GpuStorageBuffer.cs) | Buffers for passes; `.Read()` / `.ReadWrite()`; `SetData`; `ReadbackAsync`; `Resize`; `CopyTo` |
| `ComputeTexture`, `ComputeTextureFormat` | [ComputeTexture.cs](../../MainframeEngine/Src/Rendering/Compute/ComputeTexture.cs) | An image passes write (`.ReadWrite()`) and materials sample (`.Texture`) |
| `ComputePass`, `ComputeBindings`, `ComputeStage` | [ComputePass.cs](../../MainframeEngine/Src/Rendering/Compute/ComputePass.cs) | One dispatch per frame with its bindings, push data and `Problems()` |
| `ComputeScheduler` | [ComputeScheduler.cs](../../MainframeEngine/Src/Rendering/Compute/ComputeScheduler.cs) | internal — the render server's passes per stage, their sets, barriers and the readback ring |
| `ComputeKernel`, `ComputeBarriers` | [ComputeKernel.cs](../../MainframeEngine/Src/Rendering/Compute/ComputeKernel.cs) | internal — a kernel's Vulkan objects, and the barriers (also used by `MeshSkinner`) |
| `GpuInstanceSource`, `MultiMesh.GpuInstances`, `MeshInstanceData` | [GpuInstanceSource.cs](../../MainframeEngine/Src/Rendering/Compute/GpuInstanceSource.cs), [MeshVertex.cs](../../MainframeEngine/Src/Rendering/Meshes/MeshVertex.cs) | A list of instances and a count a pass writes, drawn by a `MultiMesh` |
| `MultiMeshGpu` (GPU sources), `MeshRenderer.RecordIndirectArgs` | [MultiMeshGpu.cs](../../MainframeEngine/Src/Rendering/Meshes/MultiMeshGpu.cs), [MeshRenderer.cs](../../MainframeEngine/Src/Rendering/Meshes/MeshRenderer.cs) | internal — a source's indirect commands, and their per-frame count copies |

## Writing and building kernels

A kernel is a file named `x.comp.slang` with one `[shader("compute")]` entry, storage buffers in set 0
(`StructuredBuffer<T>` and `ByteAddressBuffer` are read-only slots, their `RW` forms writable), [textures it writes](#textures) and
at most one `[[vk::push_constant]]` block of up to 128 bytes. Sampled textures, samplers, uniform buffers and other sets are
refused at build time.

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
| `BeforeShadows` | after the upload queue, the skinning pass and the GPU particle simulation, before the shadow passes | work that draws read (phase 2's instance lists) |
| `AfterPrepass` | after the main view's depth prepass, or where it would be when the frame has none; before the main pass | work that reads this frame's depth (phase 4's depth pyramid) |

`Engine` records `BeforeShadows` right after `RenderServer.SkinMeshes` and `RenderServer.SimulateParticles` (the
engine's own particle kernels, recorded directly on `ComputeKernel` like skinning: [Particles → GPU
simulation](../rendering/particles-3d.md#gpu-simulation)); `RenderServer.RenderPrepass` records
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

## Textures

What a kernel computes for each point of a surface, such as the height of simulated water, a map of heat or painted snow, goes to
the shader that draws it in a `ComputeTexture` ([ADR 0439](../../memory/decisions/0439-kernels-write-textures.md)):

```csharp
var surface = new ComputeTexture(512, 512);                              // Rgba16Float
var publish = new ComputePass("Water publish")
{
    Kernel = publishKernel,
    Bindings = { ["water"] = water.Read(), ["surface"] = surface.ReadWrite() },
};
sea.SetShaderParameter("surface", surface.Texture);                      // an ordinary Sampler2D in the surface shader
```

```hlsl
[[vk::image_format("rgba16f")]] RWTexture2D<float4> surface;             // in the kernel; without the format mf-shaders refuses it
```

- **Contents:** 0 until a pass writes them, then what was written last: a frame without a write shows the last one. The kernel may read its own texture.
- **When:** a texture written in `BeforeShadows` is this frame's in every later pass, `vertex()` included. One written in
  `AfterPrepass` is new to the main pass only, so a mesh displaced by it would not match its own prepass.
- **`vertex()`** samples with `SampleLevel`, as there is no level of detail to derive. There are no mipmaps.
- **Bounds** are the mesh's, not the displaced ones: a flat plane is culled as a flat plane.
- **Precision:** a half float steps by 2 mm between 2 and 4 and by 4 mm up to 8. Keep state in buffers and publish what is drawn.
- **Layouts:** the image rests in `SHADER_READ_ONLY_OPTIMAL`. The scheduler moves it to `GENERAL` before the first pass of a stage that
  writes it and back at the end of the stage. Between passes the rules for buffers apply.
- **Format:** `RGBA16F` can be written and filtered on every Vulkan device. Another format is another value of `ComputeTextureFormat`.

`Examples/Beach` is a game that uses it.

## Readback

`ReadbackAsync(start, count, callback)` queues a copy that is recorded after the frame's last compute stage into that
frame slot's staging buffer (host-visible, grown when needed). When the slot comes round again, its fence has been
waited, and the callback runs on the main thread before that frame's `BeforeShadows` passes:
`IVulkanContext.MaxFramesInFlight` frames after the request. The span is valid only during the call. A readback of a
buffer disposed in the meantime, or shrunk past the range by `Resize`, is dropped. Pass a cached delegate and nothing is
allocated once the arrays are warm.

## Resize and copy

State that lives only on the GPU (agents a pass writes every frame) grows without a CPU round trip:

```csharp
agents.Resize(population * 2);                         // keeps the first min(old, new) elements on the GPU
agents.SetData(newcomers, start: population);          // after the copy: same frame, call order
sim.Dispatch((uint)(population * 2 + 63) / 64);        // the pass's bindings stay as they are
visible.CopyTo(previous, 0, 0, visible.Count);         // last frame's list, before this frame's pass writes it
```

- **`Resize(count)`** creates a new Vulkan buffer, queues a GPU copy of min(old, new) bytes and releases the old buffer
  through the deletion queue. `Count` and `Size` change at once. Every `ComputePass` binding, indirect argument and
  `GpuInstanceSource` holds the `GpuStorageBuffer` object, not its handle: the scheduler reads the handle every frame
  and rewrites a frame slot's descriptor set when it changed, and the renderer takes a source's buffers every frame, so
  nothing is rebound. Elements past the old count are undefined until written. Before the buffer exists only the size
  changes (pending `SetData` bytes past the new end are cut).
- **`CopyTo(destination, sourceStart, destinationStart, count)`** copies between two buffers of the same element type
  (or within one, without overlap). The source must exist (bound to an added pass); a destination no pass binds is
  created on the same device. It allocates nothing, so it can run every frame.
- **When:** both go into the upload queue as a device copy (`UploadQueue.CopyBuffer`, [GPU
  resources](../rendering/gpu-resources.md#upload-queue)), recorded at the start of the next frame's command buffer in call order with
  `SetData`, before the skinning pass and every compute stage. A barrier before it makes last frame's pass writes and
  earlier uploads visible; one after it orders every later reader and writer. Call them from game logic: called while a
  frame records, the copy is submitted at once (`FlushIfRecording`) and so runs before that frame's passes.
- **Frees:** an object released between frames is held for the next frame too (`DeletionQueue`), which records the
  copy; so the old buffer outlives every frame in flight and the copy.
- **Shrinking:** a queued readback past the new end is dropped (its callback never runs); a pass whose indirect
  arguments no longer fit is skipped with an error (`Problems`); a `GpuInstanceSource` whose count index no longer fits
  draws nothing.

## GPU instance sources

A pass can write the instances a `MultiMesh` draws (phase 2). The engine draws them in the colour pass, the depth
prepass, the object-id pass and every shadow pass, with one `vkCmdDrawIndexedIndirect` per surface (drawCount 1,
firstInstance 0: ADR 0285's baseline, no `multiDrawIndirect` or `drawIndirectCount`).

```csharp
var all = new GpuStorageBuffer<Agent>(count);                                          // the game's own data
var visible = new GpuStorageBuffer<MeshInstanceData>(cap, GpuBufferUsage.Vertex);      // the list the cull appends to
var counts = new GpuStorageBuffer<uint>(1);                                            // its append counter
var cull = new ComputePass("Crowd cull")
{
    Kernel = cullKernel,
    Bindings = { ["agents"] = all.Read(), ["visible"] = visible.ReadWrite(), ["counts"] = counts.ReadWrite() },
};
render.AddComputePass(clearCounts, ComputeStage.BeforeShadows);                        // counts[0] = 0 each frame
render.AddComputePass(cull, ComputeStage.BeforeShadows);
multimesh.GpuInstances = new GpuInstanceSource(visible, counts, countIndex: 0)
{
    Bounds = cityBounds,          // world: the CPU culls the whole source with it (camera and shadow frustums)
    Lod = 1,                      // the mesh level it draws; one source (and MultiMesh) per level
    PreviousInstances = last,     // optional: last frame's instances at the same indices, for motion vectors
};
```

- **The list** is `MeshInstanceData` (84 bytes, 21 words: the world matrix, the object id, `INSTANCE_CUSTOM` as four
  halves, `INSTANCE_ID`, the decal mask). Bind it in the kernel as `RWStructuredBuffer<uint>` and write 21 words per
  instance: std430 would pad a struct holding a `float4x4` to 96 bytes. Instances are in world space (the entity's
  transform does not apply; more than 1 km out the engine draws a copy relative to its
  [render origin](../rendering/render-origin.md)); write the entity's `ObjectId` for picking. The list must be created with
  `GpuBufferUsage.Vertex`.
- **The count** is element `countIndex` of a `GpuStorageBuffer<uint>`, any layout (several levels' counters in one
  buffer, or a counter inside a larger record). The kernel owns it: reset it each frame before appending (a clear pass,
  or keep last frame's), and keep it at most the list's length: nothing clamps it.
- **When:** write the list and the count in `BeforeShadows`. Right after that stage, `MeshRenderer.RecordIndirectArgs`
  writes each surface's command (its index range at the source's `Lod`, with `vkCmdUpdateBuffer`, only when it changed)
  and copies the count into each command's `instanceCount` (`vkCmdCopyBuffer`, 4 bytes per surface). The commands
  belong to the entity, so a mesh with several surfaces draws each one, and the game never writes index ranges.
- **Barriers:** before the copies, the counts' writers (compute, uploads) and last frame's indirect reads and copies;
  after them, transfer → indirect reads. The list's own writes reach the vertex input through the stage's end barrier.
- **Culling and levels:** the source's `Bounds` replace the multimesh's bounds (and the component's own) for the
  frustum, shadow-caster and visibility-range tests; `Bounds` left empty draws nothing. The level is the source's, not
  picked by distance (the kernel picks levels by appending to one source per level).
- **Motion vectors:** the prepass binds `PreviousInstances` at binding 3; without it, the list itself (zero velocity).
- **Buffers** belong to the caller; the renderer creates them on its device if no pass has. A disposed list or count
  buffer draws nothing. Setting `GpuInstances` back to null draws the transforms again.
- **Statistics:** `MeshDrawStats.IndirectDrawCalls` counts the indirect draws of every pass (also counted in that pass's
  draws). Their instances are unknown to the CPU, so they are not in `MultiMeshInstances` or `Triangles`.
- Probes do not bake GPU instances (`ProbeBakeScene` reads the transforms).
- **Growing:** `Resize` the list, the counts or `PreviousInstances` any frame ([Resize and copy](#resize-and-copy)); the
  source keeps drawing them. `CopyTo` fills `PreviousInstances` from last frame's list without a copy kernel.

## Disposal

`GpuStorageBuffer`, `ComputeTexture`, `ComputeShader` and a removed pass's descriptor pool go through the deletion queue, so disposing
them while frames in flight still use them is safe. A buffer or texture disposed while its pass is still added makes the pass
skip (with an error in the log) until it is bound to a live one. The render server disposes its passes' sets with it; buffers, textures and
kernels belong to the game, which has to dispose them before the renderer goes. A class that owns them can be an `IServer`: registered with
`tree.Servers`, it is disposed before the render server (`Water` in `Examples/Beach`).

## Testing

- Unit: `ComputeShaderBuildTests` (the layout from a reflection fixture, refused bindings; with slangc, the build, its
  lock and the stale check), `ComputePassTests` (the setup checks; `Resize` before creation, `CopyTo`'s ranges, shrunk
  indirect arguments).
- Unit: `GpuInstanceSourceTests` (vertex lists, the count index, the level, the 84-byte `MeshInstanceData`).
- Render (`GpuInstanceTests`, scene `gpu-instances` in `Scenes/GpuInstanceScenes.cs`): `GpuInstancesDrawWrittenCount`
  (a pass appends 3 of 10 boxes: the golden shows those 3 and their shadows; the count read back is 3; the colour,
  prepass and shadow passes draw indirect; a pick of a drawn box is the entity, of an empty slot the floor),
  `GpuInstancesWriteMotionVectors`, `GpuInstancesWithoutPreviousHaveNoVelocity` (the velocity view),
  `GpuInstancesCulledByBounds` (no indirect draw), `GpuInstancesAllocateNothingPerFrame`, `GpuInstancesSurviveResize`
  (`--count 4`: every buffer, the uploaded-once slots included, grows in frame 5; the mode-0 golden, count and picks
  hold).
- Render (`ComputeTests`, scenes in `Scenes/ComputeScenes.cs`): `ComputePassWritesAndReadsBack`,
  `ComputePassBarrierBetweenPasses` (three passes over two stages), `ComputePassesAndReadbackAllocateNothingPerFrame`,
  `EachComputePassIsAGpuZoneNamedAfterIt`, `ComputePassDisposeDefersToDeletions`, `ComputeBufferResizeKeepsContents`
  (`compute-resize`: a filled buffer and a pass's output grow with no rebinding, the old values and the new tail read
  back, `CopyTo` into an unbound buffer), `ComputeFramesAfterAResizeAllocateNothing`; the `compute-texture` scenes (a kernel writes a texture that displaces and colours a plane: goldens
  of the cleared and the written texture, with TAA, 0 B, disposed while sampled); and `SkinnedTests`, unchanged, for
  `MeshSkinner` on the shared kernel code.

## Known issues

- On MoltenVK neither a test nor synchronization validation (`VK_LAYER_VALIDATE_SYNC=1`) caught a deliberately
  removed compute → compute barrier: MoltenVK serialises the dispatches, and the layer reported nothing. The barrier
  rules above are reviewed rather than proven by a test.
- One dispatch per pass. `MeshSkinner`, which dispatches once per skinned instance, uses the internal kernel and barrier
  code directly.
- `AfterPrepass` runs once per frame for the main view, not per sub-viewport.

## Changes from the proposal

Resize and copy (#243, from the Crowd game):

- Both options shipped: `CopyTo` is the same upload-queue copy as `Resize` plus range checks.
- `CopyTo` runs at the start of the frame, not inside a compute stage: that is where double-buffering needs it (before
  the pass writes the list), and it orders with `SetData`. A copy between two passes is not offered.

Phase 2:

- No `DrawArgs` type: the count is an element of any `GpuStorageBuffer<uint>`, and the engine owns the indirect
  commands (one per surface, per entity) and copies the count into them. Meshes with several surfaces draw right, and the
  kernel needs no knowledge of index ranges.
- `GpuInstanceSource.Lod` pins the level (the proposal had one source per LOD slot of a shared argument buffer).
- `MeshDrawStats.IndirectDrawCalls` is new; the scenario tests' names are the proposal's.

Phase 1:

- A `Read` binding on a writable slot is refused in every build, not only in Debug: the check runs only when bindings
  change, and the behaviour should not differ between builds.
- `GpuBufferUsage` has `Storage`, `Vertex` and `Indirect`; every storage buffer can be copied from and to, so there is
  no readback flag.

## Related docs

[GPU-driven rendering](../proposals/gpu-driven-rendering.md) · [GPU resources](../rendering/gpu-resources.md) · [Shaders](shaders.md) ·
[Profiler](../tools/profiler.md) · [Testing](../tools/testing.md)
