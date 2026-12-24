# Proposal: GPU-driven rendering (public compute, GPU instances, GPU culling, occlusion)

**Status:** accepted (owner, 2026-12-03; open questions keep their proposed answers: `GpuCulling` off by default, two-phase occlusion later, placement still the owner's)
**Milestone:** proposed as G21c in [Speed and image quality](speed-and-image-quality.md#g21c-gpu-driven-scene-about-6-weeks) (owner places it). It is built on Vulkan now in M11's vocabulary, so M11's port changes no caller.

## Problem

Games that draw very large instance counts have two problems: the CPU cannot cull them, and nothing hides what is
behind a wall.

The evidence is the solarpunk-colonysim crowd spike (its ADR 0001, 2026-12-03, MacBook Pro M5, 3024 × 1898). It ran
1M simulated citizens and a 4 × 4 km city of 454k static piece instances at 44–46 fps. Two engine limits set that
number:

1. **Culling stops at the node.** A `MultiMeshInstance3D` is culled as a whole by its bounds, so every instance of a
   visible chunk draws. Seen from the street, the city costs 24.3 ms against 9.0 ms from the whole-map view. The
   buildings beside the camera hide almost everything, yet everything within the 750 m far switch still goes through
   the prepass, the main pass and the shadow passes. The engine has no occlusion culling.
2. **GPU-written instances are internal.** The spike moved the crowd's sim and cull to compute and drew it with one
   indirect draw per LOD, through four internal additions:
   - `ComputeKernel`;
   - `RenderServer.AddComputePass` and `IRenderComputePass`;
   - `MultiMesh.GpuSource`;
   - `MeshRenderer.DrawOwn`.

   They are local to `spike/crowd-1m`, reached through `InternalsVisibleTo`, and record raw Vulkan, which M11 removes.

Who needs this:
- games with crowds, cities, foliage or debris;
- engine subsystems with their own GPU work: froxel fog (waits on compute, ADR 0171) and GPU particles (ADR 0206 is CPU).

## Goals

1. **A public compute API** in M11's vocabulary:
   - kernels from Slang `*.comp.slang`;
   - storage buffers;
   - bind groups with layouts declared up front;
   - push data of at most 128 B;
   - passes that **declare** what they read and write, with barriers derived by the engine (no raw barriers in game
     code);
   - GPU profiler zones;
   - asynchronous readback.
2. **GPU instance sources:** a `MultiMesh` whose instances and draw count a compute pass writes. It draws with indirect
   draws in the colour, prepass, shadow and object-id passes. Motion vectors stay correct for TAA.
3. **GPU culling for ordinary `MultiMeshInstance3D`s (opt-in):**
   - the engine uploads the instances once;
   - each frame a kernel culls them per instance against the frustum and the visibility range, and picks the LOD;
   - the kept instances go into one compacted list per LOD and draw with indirect draws;
   - each shadow pass gets its own frustum cull.
4. **Occlusion culling** for the main view: a hierarchical depth pyramid (Hi-Z) built from the depth prepass. The cull
   kernel tests each instance's bounds against it.
5. Vulkan 1.0 features only, as ADR 0285 requires:
   - one `vkCmdDrawIndexedIndirect` per LOD and surface, drawCount 1, firstInstance 0;
   - no `multiDrawIndirect`, `drawIndirectCount` or `samplerFilterMinmax`;
   - the depth reduction is done in a compute shader.

   Everything stays allocation-free per frame, validation-clean and MoltenVK-safe.

## Non-goals

- A render graph (M11 non-goal), mesh shaders, meshlets, virtual geometry.
- Occlusion culling of shadow passes (the shadow frustum stays the only cull there) and of non-instanced meshes in this
  proposal (they can opt in later through a one-instance source).
- GPU culling of skinned meshes, Spine, particles, decals, UI.
- The game-side `CrowdServer` (agent data, tiers, gameplay): it belongs to the game, on top of this API.
- D3D12/WebGPU backends: M11. This proposal only keeps their shape.

## Design

### From a caller's view

**Compute.** A game or subsystem owns a `ComputePass` and adds it to the render server:

```csharp
var sim = new ComputeShader("Assets/Shaders/Crowd/sim.comp.slang");      // a resource; reflection gives its bind group
var agents = new GpuStorageBuffer<Agent>(count, GpuBufferUsage.Storage); // engine-owned memory (Allocator, Deletions)
var pass = new ComputePass("Crowd sim")                                   // the GPU profiler zone's name
{
    Kernel = sim,
    Bindings = { ["agents"] = agents.ReadWrite(), ["fields"] = fields.Read() },  // declared access → barriers
};
pass.Dispatch(groupsX: (count + 63) / 64);                               // or DispatchIndirect(args)
pass.SetPushData(in simParams);                                          // ≤ 128 B, a blittable struct
Tree.Servers.Render.AddComputePass(pass, ComputeStage.BeforeShadows);    // the spike's SkinMeshes point
```

- **Stages:**
  - `BeforeShadows`: the spike's point; after uploads and skinning.
  - `AfterPrepass`: depth is readable; the Hi-Z stage sits here.
- **Barriers.** Passes run in the order added. Each binding's declared access lets the engine derive the barrier from
  every earlier writer to the later readers, including vertex input, indirect args, draws and readback. Writing a
  buffer that is bound `Read` is a validation error in Debug builds.
- **Readback:** `agents.ReadbackAsync(range, callback)` copies into a frame-slot staging ring and calls back on the
  main thread `MaxFramesInFlight` frames later, with a span that is valid only inside the callback. It is 0 B per call
  once warm.

**GPU instances.** A `MultiMesh` gets `GpuInstances` (public, not serialized):

```csharp
multimesh.GpuInstances = new GpuInstanceSource
{
    Instances = visibleLod1,      // GpuStorageBuffer<MeshInstanceData>, written by the game's pass
    DrawArgs = args, ArgsOffset = 1 * DrawArgs.Size,  // the pass writes instanceCount; the renderer the rest
    Bounds = worldBounds,         // CPU frustum/shadow culling of the whole source
    PreviousInstances = null,     // optional: last frame's transforms, for motion vectors (else no velocity)
};
```

- `DrawArgs` is an engine type over one indirect-args buffer with a slot per LOD.
- The renderer draws the source in every pass the node's flags allow.
- Instance data is the existing `MeshInstanceData`, 84 B.

**Engine GPU culling.** One property on any `MultiMeshInstance3D`, with nothing else to change:

```csharp
chunk.GpuCulling = GpuCullingMode.FrustumAndOcclusion;   // Off (default) | Frustum | FrustumAndOcclusion
```

- **Upload.** The engine uploads the instances once, or again when they change. Each instance's world bounding
  sphere comes from the mesh bounds and its transform.
- **Per-frame kernel.** For each instance it runs, in order:
  1. the frustum test;
  2. the visibility range (begin/end, per instance, with Godot's distance to the bounds centre);
  3. the LOD pick (the same `LodSelection` thresholds the CPU uses);
  4. the occlusion test (below);
  5. an append to the LOD's compacted list.
- **Shadows.** Each shadow pass gets its own frustum and visibility cull into its own lists. Shadow passes are planned
  on the CPU (`ShadowPlanner`), so the kernel is told the pass frustums before it runs.
- **Bookkeeping.** A frame's culls for every node with GPU culling are batched into one dispatch per stage: instances
  from all nodes are concatenated, with a per-node offset table.

**Occlusion.**
- **Building the pyramid.** After the depth prepass, a compute pass reduces the prepass depth to a max-depth
  (farthest) pyramid with 5–10 mips, at half resolution and above. It is an `R32F` storage image in the frame slot.
- **Testing.** The cull kernel tests an instance's projected bounding rectangle against **last frame's** pyramid. The
  bounds are reprojected through last frame's view-projection. The test uses the mip whose texels cover the rectangle
  in at most 2 × 2 samples: if the instance's nearest depth is farther than every sample, the instance is culled.
- **Disocclusion.** Objects that become visible this frame appear one frame late. The engine hides this in two ways:
  - **Cuts:** after a camera cut, a teleport, a resize or the first frame, occlusion is off for that frame (only the
    frustum test runs).
  - **Margin:** the test uses a conservative margin (the bounding sphere, not the box).
- **Two-phase occlusion** removes the one-frame lag: draw last frame's visible set, build the pyramid, test the rest,
  draw the newly visible. It is listed as phase 5 and is optional if the one-frame lag is acceptable on the render
  tests and in the city.

### What the spike already proves

- One indirect draw per LOD from a compute-written list works on MoltenVK in the colour, prepass, object-id and shadow
  draws.
- Measured cost: 1M agents culled in 0.25 ms, with 160k–305k drawn.
- The GPU cull matches a CPU reference cull within 1 instance per frame, at frustum-plane rounding.
- `MeshSkinner` already runs on the generalised kernel, with its goldens unchanged.

### Mapping to M11

| This proposal | M11 (`rendering-backend-abstraction.md`) |
|---|---|
| `ComputePass` bindings + declared access | bind groups + "a pass declares the resources it reads and writes; the backend derives barriers" |
| `SetPushData` ≤ 128 B | `SetPushData`, ≤ 128 B |
| `ComputeShader` from Slang | one Slang source, SPIR-V now, DXIL/WGSL with their backends |
| Kernel pipelines created at load | the pipeline manifest (pre-warm, no mid-frame creation) |

M11 replaces the Vulkan recording under these types; their public surface does not change.

## Scenarios

Phase 1 (compute):

- Given a `ComputePass` that writes 1024 values with a push-data seed, when the frame renders, then
  `ReadbackAsync` delivers the expected values `MaxFramesInFlight` frames later on the main thread.
  Test: `ComputePassWritesAndReadsBack`.
- Given two passes where B reads what A writes, when both are added, then B sees A's values and validation reports no
  hazard. Test: `ComputePassBarrierBetweenPasses` (render test, validation gate).
- Given a pass binding a buffer `Read`, when its kernel writes it, then a Debug build reports the misuse.
  Test: `ComputePassReadOnlyWriteIsReported`.
- Given a running pass, when it is removed and its buffers disposed, then nothing is freed while a frame in flight
  still uses it. Test: `ComputePassDisposeDefersToDeletions`.
- Given skinned meshes, when they render through `MeshSkinner` on the public kernel, then the `skinned-*` goldens are
  unchanged. Test: existing `Skinned*` render tests.

Phase 2 (GPU instance sources):

- Given a `MultiMesh` with `GpuInstances` whose pass writes 3 of 10 instances, when it renders, then exactly those 3
  draw in the colour pass, the prepass, the object-id pass and the shadow pass. Test: `GpuInstancesDrawWrittenCount`
  (render test, golden).
- Given `PreviousInstances` set and instances moving, when TAA is on, then the velocity buffer shows their motion.
  Test: `GpuInstancesWriteMotionVectors`. Without it, they show zero velocity:
  `GpuInstancesWithoutPreviousHaveNoVelocity`.
- Given a source with `Bounds` outside the camera frustum, when the frame renders, then no indirect draw is recorded for
  it. Test: `GpuInstancesCulledByBounds`.

Phase 3 (GPU frustum culling):

- Given a `MultiMeshInstance3D` with 10,000 instances in a grid and `GpuCulling = Frustum`, when the camera sees a
  corner, then the visible count equals a CPU reference cull of the same instances.
  Test: `GpuCullingMatchesCpuReference` (the spike's check, ±1 at plane boundaries).
- Given instances with `VisibilityRangeEnd` 100, when they are 150 m away, then none draw.
  Test: `GpuCullingHonoursVisibilityRange`.
- Given a mesh with LODs, when instances sit at increasing distances, then each draws at the same level as the CPU path.
  Test: `GpuCullingPicksSameLodAsCpu` (golden equal to the CPU path's).
- Given `GpuCulling = Frustum` and a sun with 4 cascades, when shadows render, then each cascade draws only the
  instances inside its frustum, and the shadow golden equals the CPU path's. Test: `GpuCullingShadowCascades`.
- Given `GpuCulling = Off`, when anything renders, then output and draw counts are unchanged from today.
  Test: all existing render tests.

Phase 4 (occlusion):

- Given a wall in front of 1,000 instances, when the camera has looked at the wall for 2 frames, then none of the
  hidden instances draw. Test: `OcclusionCullsHiddenInstances` (visible count = 0 behind the wall).
- Given the same scene, when the wall is removed, then the instances appear by the next frame and the golden matches the
  no-occlusion render. Test: `OcclusionRevealsWithinOneFrame`.
- Given a camera cut, when the first frame after it renders, then occlusion is skipped and nothing visible is missing.
  Test: `OcclusionSkippedOnCut`.
- Given instances partly visible past an edge, when the camera pans, then no visible instance is culled.
  Test: `OcclusionNoFalseCulls` (golden equal to `GpuCulling = Frustum` across a 30-frame pan).

Phase 5 (two-phase occlusion, optional):

- Given a fast turn revealing occluded instances, when the frame renders, then they draw in that frame, not the next.
  Test: `TwoPhaseOcclusionNoLag`.

## Testing

- **Render tests:**
  - goldens per driver (`moltenvk`, `lavapipe`) for every scenario above that names a golden;
  - the validation gate (no warnings);
  - the allocation gate (0 B per frame with compute passes, readback and GPU culling on).
- **Benchmarks:**
  - a `GpuCulling` benchmark scene in `Tests/MainframeEngine.Benchmarks` (a 300k-instance grid, frustum-only vs off);
  - the colonysim Crowd bench as the end-to-end measure: city-only and 1M B, street / mid / map segments.

  Targets for the street segment: the city-only street p95 drops from 25.2 ms, and no segment gets slower.
- **Gates:** `.agents/workflow.md`'s list, plus `just shaders-check` for the new kernels.

## Human checklist

- [ ] No visible popping when walking down a street with occlusion on (one-frame lag) at 60 fps on the M5.
- [ ] Fast camera turns at street level: no missing buildings longer than a frame.
- [ ] TAA ghosting on moving GPU instances looks the same as on CPU-instanced ones.

## Task list

- [x] Phase 1 ([Compute](../shaders/compute.md)): public `ComputeShader`, `GpuStorageBuffer<T>`, `ComputePass` (declared access, derived barriers, push
  data, zones), `ComputeStage`, `ReadbackAsync`; `MeshSkinner` on it; docs `gpu-resources.md`, new `compute.md`.
- [x] Phase 2 ([Compute → GPU instance sources](../shaders/compute.md#gpu-instance-sources)): public `GpuInstanceSource`
  (a count buffer instead of `DrawArgs`), `MultiMesh.GpuInstances`, `MeshInstanceData`; indirect draws in
  colour/prepass/shadow/object-id; `PreviousInstances` motion vectors; docs `compute.md`, `materials-and-meshes.md`.
- [ ] Phase 3: `GpuCulling` on `MultiMeshInstance3D`: upload, batched cull kernel, per-LOD compaction, visibility
  ranges, per-shadow-pass frustums; docs `rendering-features.md`.
- [x] Phase 4 ([GPU scene → Occlusion](../rendering/gpu-scene.md#occlusion), on the GPU scene): Hi-Z pyramid in `AfterPrepass`, last-frame reprojection, occlusion test, cut handling.
- [ ] Phase 5 (optional): two-phase occlusion.

Rough sizes for one engineer: phase 1, 1–2 weeks; phase 2, about 1 week; phase 3, 1–2 weeks; phase 4, 1–2 weeks;
phase 5, about 1 week.

## Open questions

- **Placement:** a G-row of its own, or the first rows of M11? Owner.
- **Two-phase occlusion now, or only if the one-frame lag shows?** The proposal says later. Owner, after phase 4's
  human check.
- **`GpuCulling` default:** off everywhere (proposed), or on for `MultiMeshInstance3D`s above some instance count?
  Owner.
- **Shadow occlusion** (cull casters hidden from the light by a light-space pyramid): out of scope here. It is worth a
  follow-up if shadows stay a top cost after the ADR 0167 settings. Owner.

## Related

- [Rendering backend abstraction (M11)](rendering-backend-abstraction.md) · [Rendering features](../rendering/rendering-features.md) ·
  [Shadow system](../rendering/shadow-system.md) · [GPU resources](../rendering/gpu-resources.md) · [Post-processing](../rendering/post-processing.md)
- ADRs 0073 (per-pass caster culling), 0167 (staggered cascades, coarse casters), 0171 (froxels wait for compute), 0206
  (CPU particles), 0207 (compute pre-skinning), 0245 (mesh LODs), 0285 (Vulkan 1.0 features).
- solarpunk-colonysim ADR 0001 and its spike plan (`memory/plans/2026-12-03-crowd-1m-spike.md`); spike code on that
  repo's `engine/` submodule branch `spike/crowd-1m` (commit 2e4a7ab5).
