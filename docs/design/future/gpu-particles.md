# Proposal: GPU particle simulation (compute), with an opt-in CPU target

**Status:** accepted (owner, 2026-12-19: approved as written, every open question answered with its recommendation)
**Milestone:** none yet (a G6 follow-up; a row is added at the state sync after acceptance)

## Problem

`GpuParticles3D` is GPU in name only. [ADR 0206](../../../memory/decisions/0206-gpuparticles3d.md) simulates every particle
on the CPU (`ParticleSimulation3D`), then writes, sorts and uploads 48-byte instances per view (`ParticleInstances.Write`).
That was the right call when the engine had no compute pipelines. It now has them ([Compute](../compute.md): kernels,
storage buffers, barriers, readback, indirect draws), and their only engine user is skinning.

The CPU cost grows with the particle count, on the main thread, every frame: issue #120's 8,000 particles cost about
0.45 ms (0.1 ms step + 0.35 ms sorted write) on an M5, plus the upload. A 100,000-particle storm, or 1,000,000 sparks,
is out of reach. The owner wants particles on the GPU, as the other engines do, with the CPU only where gameplay must
read particles back. `GpuParticles2D` is CPU-simulated too.

## How other engines split the work

**Unreal Niagara** chooses per emitter: *Sim Target* is `CPUSim` (the VectorVM) or `GPUComputeSim`.

- **GPU emitters** keep particle data in GPU buffers. A spawn and update compute pass runs per tick, and survivors are
  written compacted through an atomic instance count. `FNiagaraGPUInstanceCountManager` owns the count buffer and turns
  the counts into the draw-indirect arguments (5 × uint32 each). Persistent IDs come from a free-ID table (`GPUFreeIDs`).
- **Sorting.** Translucent sprites and meshes are sorted on the GPU (the GPU sort manager, a radix sort) and culled
  there too.
- **Bounds.** The CPU never sees GPU particle positions, so GPU emitters must have fixed bounds (an editor validation
  rule, `UNiagaraValidationRule_FixedGPUBounds`).
- **Readback.** Data comes back to the CPU only asynchronously (`FNiagaraGpuReadbackManager`), a frame or more late.
  The synchronous readback blocks the CPU and is for tools and debugging. Events that gameplay reacts to, such as death
  or collision events driving a sound or a decal, and exact per-particle data are reasons to pick `CPUSim`. Epic's
  scalability guidance is GPU for large counts and CPU for small counts or gameplay coupling.

**Unity VFX Graph** is GPU-only. Each system has a fixed *capacity*. A CPU spawner context decides only how many to
spawn; Initialize, Update and Output are compute and draw on the GPU, with dead particles going back to a dead list.
Sorting, compute culling and frustum culling all turn on *indirect draw*: only live particles are drawn, as opposed to
"outputting all particles and culling dead ones in the vertex shader". Unity warns that with sorting off and indirect
draw on, a non-commutative blend flickers, because the compacted order changes each frame. Unity's CPU option is the
legacy Shuriken `ParticleSystem`, a separate component.

**Godot 4** has `GPUParticles3D` on compute by default, and a separate `CPUParticles3D` node (with an editor "convert"
action) for hardware without compute or for CPU access. Each emitter has a fixed pool of `amount` slots. Every slot is
simulated in place and knows its own restart time, so there is no spawn counter or dead list. A copy pass writes the
instance buffer, sorts it with a bitonic sort for `DRAW_ORDER_VIEW_DEPTH`, and collapses inactive slots. The `finished`
signal can come "with a delay", because the CPU learns the state late.

**What we take from them:**

- Niagara's per-emitter target: GPU by default, CPU opt-in, for readback.
- Godot's slot model, which our schedule already is: no CPU spawn bookkeeping.
- VFX Graph's indirect draw of live particles only.
- Godot's bitonic sort, because it fits one emitter's capacity in a few dispatches. A radix sort pays off over all
  emitters at once, which we don't need.
- Every engine's rule that GPU particles need authored bounds and get late, asynchronous answers.

## Goals

- **GPU by default.** `GpuParticles3D` simulates on the GPU through compute kernels. Nothing per particle runs on the
  CPU: no step, no instance write, no sort and no upload.
- **CPU on request.** `SimulationTarget = Cpu` keeps a CPU simulation for emitters whose particles gameplay reads. It
  gets a public read API, and it simulates under `HeadlessHost`, so a dedicated server sees the same particles.
- **One specification.** Both targets produce the same particles for the same seed, within float tolerance. The CPU
  target is the reference the GPU is tested against.
- **Every `ParticleProcessMaterial` feature 3D uses today** runs on the GPU, with the same draw orders,
  billboard modes, materials, fog, glow and TAA reactive mask.
- **Scale.** 1,000,000 additive particles in one emitter, and 100,000 sorted blended particles, within the budgets under
  [Testing](#testing).
- **Engine rules.** 0 B per frame, no validation warnings, Vulkan 1.1 baseline ([ADR 0285](../../../memory/decisions/0285-s6-vulkan-1-1-baseline.md):
  no `drawIndirectCount`, no `multiDrawIndirect`, no subgroup operations required), Slang kernels with refreshed `.spv`
  and `shaders.lock`, MoltenVK and lavapipe goldens.
- **2D too** (phase 4): `GpuParticles2D` on the same kernels.

## Non-goals

- New particle features: collision (Niagara's depth-buffer collision is the natural follow-up), attractors,
  sub-emitters, trails, flipbooks, shadows, motion vectors, particle lights. GPU simulation makes each of them cheaper
  to add later; none is in this work.
- A node graph or custom particle shaders (VFX Graph or Niagara modules, Godot's `particles` shader type).
- A Godot-style `CpuParticles3D` node with its own property set. The CPU target is a property on the same node.
- Sorting per view. Sorting runs for the main camera; sub-viewports draw in that order (see [Sorting](#sorting)).
- Exact reproduction of today's random streams. Goldens are re-recorded once, in phase 1.

## Design

### From a caller's view

```csharp
var rain = new GpuParticles3D
{
    Amount = 200_000,
    Lifetime = 1.2f,
    ProcessMaterial = rainMaterial,
    VisibilityAabb = new Aabb(new(-40, -2, -40), new(40, 30, 40)), // GPU emitters cull by this box only
};                                                                // SimulationTarget defaults to Gpu

var sparks = new GpuParticles3D { Amount = 64, ProcessMaterial = sparkMaterial, OneShot = true,
                                  SimulationTarget = ParticleSimulationTarget.Cpu };   // gameplay reads these
Span<ParticleState> live = stackalloc ParticleState[64];
var n = sparks.GetParticles(live);   // CPU target only: position, velocity, age, life, colour, this frame
```

- **`SimulationTarget`** (`ParticleSimulationTarget`: `Gpu`, `Cpu`; default `Gpu`). It is a new export, so every
  existing `.mfscene` and `.mfres` loads as `Gpu`. Changing it at run time restarts the emitter.
- **`GetParticles(Span<ParticleState>)`** returns the live particles, in world space, for a `Cpu` emitter. It throws on
  a `Gpu` emitter, whose particles the CPU never has. This is the readback API, and the reason the CPU target exists.
- **`LiveCount`** is exact on `Cpu`. On `Gpu` it is the count read back asynchronously, `MaxFramesInFlight` frames late
  (Niagara and Godot both document the delay).
- **`Finished`** fires on `Gpu` when a read-back count is 0 after a one-shot cycle, up to `MaxFramesInFlight` frames
  after the last particle died (Godot's documented delay). On `Cpu` it is exact, as today.
- **`EmitParticle`** works on both targets. On `Gpu` the request is queued and emitted in the next simulation pass, into
  a free slot. With no free slot it is dropped (Godot's GPU behaviour). The CPU target keeps today's "else the oldest".
- **Headless.** `Gpu` emitters stay inert under `HeadlessHost`, as today. `Cpu` emitters simulate there, because
  gameplay reads them.

### One specification for both targets (phase 1)

Today the CPU simulation draws its random numbers from one sequential PCG32 stream per emitter, so a particle's values
depend on every particle drawn before it. A GPU thread cannot do that. Both targets move to **stateless per-particle
randomness**: each value is `hash(seed, slot, cycle, channel)`. This is the same PCG hash the schedule already uses
(`ParticleRandom.Hash01`), with one channel per attribute (emission point, spread, speed, acceleration, angle, scale,
damping, spin, turbulence influence, initial ramp, hue, life). The CPU and the kernel share:

- the schedule (unchanged: it is already per slot and per cycle);
- the emission shapes, the spread, the gravity mapping, the step order (gravity, acceleration, damping, turbulence,
  spin, position) and the hue rotation;
- the value noise for turbulence, which is arithmetic only, so the kernel needs no texture;
- **baked curves:** `ScaleCurve`, `ColorRamp` and `ColorInitialRamp` are sampled into 256-entry tables when the material
  changes (Godot bakes its `CurveTexture` and `GradientTexture1D` at 256 too). Both targets read the same tables, linearly
  interpolated.

This changes today's CPU results once, so phase 1 re-records the `particles-campfire` and `particles-rain` goldens before
any GPU code lands. That way the GPU phase's goldens can be compared with the CPU's.

### GPU buffers per emitter

All are `GpuStorageBuffer`s from the engine's allocator. Each is created at `Amount` and replaced when `Amount` changes,
like the CPU arrays today. Nothing grows mid-run.

| Buffer | Per slot | Contents |
|---|---|---|
| `state` | 80 B (5 × `float4`) | position + age; velocity + life (≤ 0: dead); previous position + angle; previous angle, scale, accel, damping; spin, turbulence influence, start colour (packed RGBA16F, 2 words) |
| `schedule` | 8 B | next start (float), cycle (uint), with the manual flag in the cycle's top bit |
| `instances` | 48 B | the existing `ParticleInstance` (position + scale, velocity + angle, linear colour), `GpuBufferUsage.Vertex` |
| `sortKeys` | 8 B, padded to a power of two | key (uint), slot (uint); only for emitters that sort |
| `counters` | 16 B per emitter | live count, draw count, emit-request count, free count |
| `free` | 4 B | slots that died this step (the dead list), for `EmitParticle` |
| `emitter` | about 1 KB | the material's constants and its three 256-entry tables, uploaded through `SetData` only when the material's version changes |

Per-frame values (step count and length, emitter time, interpolation fraction, the emitter's world matrix, the main
camera's position and forward) ride in the 128-byte push block, or in a per-frame-slot ring when they don't fit, as
`ParticleInstanceRing` does today. 1,000,000 particles in one emitter cost about 150 MB of GPU memory.

### Passes per frame

`ParticleSimulator` (internal, one per render server) is modelled on `MeshSkinner`. It records many dispatches with the
internal `ComputeKernel` and `ComputeBarriers` code, not one `ComputePass` per emitter. It runs right after
`RenderServer.SkinMeshes()`, before the `BeforeShadows` compute stage, so game compute passes can read particles. It
records every emitter's dispatches phase by phase, with **one barrier between phases, not one per emitter**:

1. **Simulate** (`ParticleSimulate.vk.comp`, one thread per slot, 64 per group). The CPU accumulates `FixedFps` time as
   today and pushes this frame's step count *n* (0 when no step is due) and the step length. The thread runs its slot's
   *n* steps in a loop: due starts emit (the schedule), live particles integrate, and expired ones die and append their
   slot to `free`. `Preprocess` runs as extra dispatches in the emitter's first frame, at most 256 steps each, so one
   dispatch never runs long enough to trip a GPU timeout.
2. **Emit** (`ParticleEmit.vk.comp`, only when `EmitParticle` queued requests). Request *r* takes `free[r]` if
   *r* < the free count.
3. **Write instances** (`ParticleInstances.vk.comp`, one thread per slot), only for emitters inside the main view's
   frustum (`VisibilityAabb`, on the CPU as today). A live slot interpolates, samples the scale and colour tables at
   age / life, and either:
   - **appends** its instance through the draw-count atomic (additive, opaque and cutout surfaces, where order does not
     matter); or
   - **writes a sort key** for its slot (mixed surfaces). Dead slots write the largest key.
4. **Sort** (mixed surfaces only; see [Sorting](#sorting)), then **scatter**: thread *i* copies the slot named by sorted
   entry *i* into `instances[i]`. The live count is the draw count, so the dead keys at the end are never drawn.
5. **Draw arguments.** One `vkCmdCopyBuffer` of 4 bytes per draw-pass surface copies the draw count into that surface's
   `VkDrawIndexedIndirectCommand.instanceCount`. This is `GpuInstanceSource`'s pattern ([Compute → GPU instance
   sources](../compute.md#gpu-instance-sources)), followed by a transfer → indirect-read barrier.
6. **Readback.** The live counts of all emitters sit in one shared buffer, read back once per frame (`ReadbackAsync`
   with a cached delegate) for `LiveCount` and `Finished`.

`ParticleRenderer.Draw` keeps its pipelines, materials, vertex shader and frame placement. It swaps
`vkCmdDrawIndexed(count, …)` from the CPU ring for one `vkCmdDrawIndexedIndirect` per surface (drawCount 1) over the
emitter's `instances`. `Particle.vk.vert` does not change, because the instance layout does not change. A `Cpu` emitter
still writes through `ParticleInstanceRing` and draws as today.

**Barriers** follow [Compute → Barriers](../compute.md#barriers): the stage-start barrier covers last frame's draws
reading `instances`. Phases 1 to 4 are compute → compute. Phase 5 is compute → transfer → indirect read. The end makes
`instances` visible to vertex input. One `instances` buffer per emitter is enough: queue order and these barriers keep
frame N+1's writes behind frame N's draws, as for `GpuInstanceSource`. Each phase is a GPU profiler zone ("Particles
simulate", "Particles sort", …).

### Sorting

The GPU path keeps today's rule: **only mixed surfaces sort**. Additive, opaque and cutout surfaces draw compacted, in
whatever order the atomics produced. That is safe because their blending is commutative, or because they write depth.
A mixed surface sorts by its `DrawOrder`:

| `DrawOrder` | Key (uint, ascending) |
|---|---|
| `ViewDepth` | the view depth's float bits, flipped so the farthest particle comes first |
| `Lifetime` | age / life, highest first (oldest first) |
| `ReverseLifetime` | age / life, lowest first |
| `Index` | the slot |

`Index` sorts too, because Unity's caveat applies: a compacted, unsorted mixed draw flickers from frame to frame.

The sort is a **bitonic sort** over the emitter's padded capacity (Godot's choice), with no subgroup operations:

- A local pass sorts runs of 1,024 key–slot pairs (8 KB) in shared memory, with 128 threads. That fits Vulkan's
  guaranteed minimums of 16 KB of shared memory and 128 invocations per group.
- Then, for each larger merge size, global passes over device memory finish in shared memory once the stride fits.

For capacity *N*, with *L* = log₂(N / 1024), that is *L*(*L* + 3) / 2 + 1 dispatches: 28 for 65,536 and 66 for
1,048,576. Sorted emitters are expected to be smoke and debris at a few thousand particles, which is one or a few
dispatches. Keys are written for the **main camera**, with the position and forward known at `PrepareFrame`.
Sub-viewports and the probe bake draw the main view's order. Sorting again per view would mean compute between views'
render passes, and is left out (see Non-goals).

### `ParticleProcessMaterial` on the GPU

Every member 3D uses today maps one to one:

| Member | Mapping |
|---|---|
| Emission shapes, `Direction`, `Spread`, `Flatness`, speeds, gravity (and the 2D → 3D default), linear accel, damping, angle, spin, scale range, `LifetimeRandomness`, hue variation, `Color` | Constants in `emitter`; per-particle values from the channel hashes |
| `ScaleCurve`, `ColorRamp`, `ColorInitialRamp` | 256-entry tables in `emitter` |
| Turbulence (all members) | The same value noise, computed in the kernel |
| `ParticleFlagAlignY`, `ParticleFlagDisableZ` | Unchanged: push flags read by the vertex shader |

Emitter members map the same way: `Amount` sets the buffer sizes. `AmountRatio`, `Lifetime`, `OneShot`,
`Explosiveness`, `Randomness` and the seed are schedule inputs. `FixedFps` and `Interpolate` set the step count and the
fraction. `SpeedScale` scales the step. `LocalCoords` passes the emitter matrix. `Restart` sets an epoch: the next
simulate pass clears every slot, so `Restart` uploads nothing.

**What the CPU target keeps:** the whole of today's feature set, on the same specification, plus `GetParticles`,
exact `LiveCount` and `Finished`, the oldest-slot fallback for `EmitParticle`, and simulation under `HeadlessHost`. It
costs what it costs today, so it is for small emitters that gameplay reads.

### 2D (phase 4)

`GpuParticles2D` shares `ParticleProcessMaterial` but has its own CPU simulation, with its own `System.Random` stream and
exact-value tests (ADR 0187), and the canvas draws it as one batch of CPU-built quads. Phase 4 moves it to the same
kernels:

- Simulate in 3D with z = 0 and the 2D gravity read as authored, in pixels with Y down. The 2D-ignored members are
  zeroed, which the kernel already handles.
- Draw through a new instanced canvas pipeline: one indirect draw per emitter, texture centred on each particle, the
  canvas modulate and the lights as today.
- Add the same `SimulationTarget` property.

Its tests move from exact `System.Random` values to the shared specification, and the 2D particle goldens are
re-recorded.

### Platforms

- **MoltenVK:** compute, storage-buffer atomics and indirect draws are already used by skinning and GPU instances. The
  known gap applies: MoltenVK serialises dispatches, so a missing barrier is not caught there
  ([Compute → Known issues](../compute.md#known-issues)). The lavapipe run in CI and a synchronization-validation run
  (`VK_LAYER_VALIDATE_SYNC=1`) on the render tests cover the barriers.
- **lavapipe:** goldens recorded from CI (`just goldens-from-ci`).
- **Geometry and tessellation shaders** are not used, here or anywhere in the engine.

## Scenarios

### Phase 1: one specification, CPU target

- Given an emitter with a fixed seed, when the scene loads, then `SimulationTarget` is `Gpu` unless the scene sets
  `Cpu`. Test: `SimulationTargetDefaultsToGpuAndRoundTrips`.
- Given two `Cpu` emitters with the same seed, when one also emits from another emitter in between, then their particles
  are identical (no shared stream). Test: `ParticlesDependOnlyOnSeedSlotAndCycle`.
- Given a `Cpu` emitter with a `ScaleCurve` and a `ColorRamp`, when particles are drawn, then the instance values match
  the curve sampled through its 256-entry table, within 1/255. Test: `BakedCurvesMatchTheResource`.
- Given a `Cpu` emitter under `HeadlessHost`, when the tree ticks, then particles simulate and `GetParticles` returns
  them. Given a `Gpu` emitter there, nothing is allocated. Test: `CpuTargetSimulatesHeadlessGpuTargetStaysInert`.
- Given a `Gpu` emitter, when `GetParticles` is called, then it throws `InvalidOperationException`, naming the CPU
  target. Test: `GetParticlesNeedsTheCpuTarget`.
- Every existing `GpuParticles3DTests` scenario still holds on the CPU target, apart from exact values that came from
  the old stream, which are re-derived.

### Phase 2: GPU simulation and indirect draw

- Given a `Gpu` emitter and a `Cpu` emitter with the same settings and seed, when both run 90 fixed steps, then every
  slot's position, velocity, age and colour read back from the GPU match the CPU's within 1e-3 relative. Test:
  `GpuSimulationMatchesCpuReference` (render).
- Given a `Gpu` emitter of 1,000 additive particles, when a frame draws, then each draw-pass surface issues one
  indirect draw, and no particle instance is written on the CPU (`ParticleRenderer.InstancesThisFrame` is 0). Test:
  `GpuParticlesDrawIndirect`.
- Given a `Gpu` emitter whose `VisibilityAabb` is behind the camera, when a frame draws, then it records no instance
  write or draw, and it is still simulated (it resumes where the schedule says when visible again). Test:
  `CulledGpuEmitterKeepsSimulating`.
- Given a running `Gpu` emitter, when `Amount` changes from 1,000 to 4,000, then its buffers are replaced the next
  frame, the emitter restarts and draws, and later frames allocate nothing. Test: `GpuEmitterResizesOnAmountChange`.
- Given a `Gpu` emitter with `Preprocess` 20 s at `FixedFps` 30 (600 steps), when it starts, then it draws in its first
  frame in the state the CPU target reaches after 600 steps. Test: `GpuPreprocessMatchesCpu`.
- Given a `Gpu` one-shot emitter, when its cycle ends, then `Finished` fires within `MaxFramesInFlight` frames of the
  read-back count reaching 0, and `Emitting` is false. Test: `GpuOneShotFinishesFromReadback`.
- Given a `Gpu` emitter, when `Restart` is called, then the next frame draws only the new cycle's particles, and nothing
  is uploaded or allocated. Test: `GpuRestartClearsOnTheGpu`.

### Phase 3: sorting, manual emission, GPU by default

- Given a mixed `Gpu` emitter with `DrawOrder.ViewDepth`, when the frame draws, then the instances read back are in
  far-to-near order for the main camera, and the live count equals the draw count. Test: `GpuSortOrdersByViewDepth`.
- Given the same emitter with `Lifetime`, `ReverseLifetime` and `Index`, then the read-back order follows each key.
  Test: `GpuSortFollowsDrawOrder`.
- Given an additive `Gpu` emitter with `DrawOrder.ViewDepth`, when the frame draws, then no sort pass is recorded.
  Test: `CommutativeSurfacesSkipTheSort`.
- Given a `Gpu` emitter with free slots, when `EmitParticle` is called three times in one frame, then three particles
  with the given positions and velocities appear in the next frame's read-back. Given no free slot, the request is
  dropped. Test: `GpuEmitParticleTakesFreeSlots`.
- Given the Demo, Forest and Neon scenes (all emitters now `Gpu`), when they run, then they validate clean and allocate
  nothing per frame. Tests: the existing render gates and showcase smoke runs.

### Phase 4: 2D

- Given a `GpuParticles2D` on `Gpu`, when it runs beside the same emitter on `Cpu`, then the read-back positions match
  within tolerance. Test: `Gpu2DSimulationMatchesCpuReference`.
- Given a 2D emitter on `Gpu`, when the canvas draws, then it issues one indirect instanced draw and builds no quads on
  the CPU. Test: `Gpu2DParticlesDrawIndirect`.

## Testing

- **Goldens.** `particles-campfire` and `particles-rain` are re-recorded in phase 1 (new streams, CPU), then must hold
  in phase 2 with the GPU target within the golden tolerance. Re-recording them for the GPU is a fallback only, with
  the diff inspected. New golden: `particles-sorted-smoke` (overlapping mixed particles, so a wrong order shows), on
  both drivers. The `moltenvk` set is recorded on the Mac, `lavapipe` from CI.
- **Gates.** 0 B per frame with GPU emitters (`particles-stress` and a new `particles-million`). Validation clean on
  both drivers. One run of the particle render tests under synchronization validation.
- **Budgets** (Apple M5, Release, GPU time from the profiler zones; owner to confirm the numbers):
  - 1,000,000 additive particles: simulate + write ≤ 1.0 ms of GPU time.
  - 100,000 sorted mixed particles: simulate + sort + write ≤ 1.5 ms.
  - The CPU cost of a GPU emitter is independent of its `Amount` (it records the same dispatches at 100 and 1,000,000).
    The benchmark `ParticleRecordCost` checks this.
- **Benchmarks.** `ParticleBenchmarks` keeps the CPU target's numbers. `particles-million` reports GPU zone times in the
  render-test log. The baseline is re-recorded on the quiet M5.
- **Shaders.** Kernels under `Assets/Shaders/Particles/*.vk.comp.slang`, built by `build/Shaders.targets` with their
  layout stated in C# like `Skin.vk.comp`. `just shaders`, commit the `.spv` and `shaders.lock`, `just shaders-check`.

## Human checklist

- [ ] Campfire, rain and Forest and Neon particles look the same as before on the Mac (the streams changed; the look
  should not).
- [ ] Sorted smoke shows no popping or flicker while the camera orbits.
- [ ] A 1,000,000-particle emitter in the Demo holds the frame rate on the M5 and on the RTX 3060.
- [ ] `Finished` arriving a frame or two late is acceptable for one-shot effects in Crash Site Defense.

## Task list

Rough agent time per phase is given in brackets.

- [x] **Phase 1, one specification** (about half a day). Stateless channel hashes in `ParticleSimulation3D`, 256-entry
  curve and gradient tables, `SimulationTarget` and `ParticleSimulationTarget`, `GetParticles` and `ParticleState`, the
  CPU target simulating headless, the tests above, the two goldens re-recorded.
- [x] **Phase 2, GPU simulation** (2 to 3 days). `ParticleSimulator` after `SkinMeshes`, the simulate, instance-write
  and draw-argument steps with their kernels and buffers, `Preprocess` chunks, indirect draws in `ParticleRenderer`, the
  shared count readback for `LiveCount` and `Finished`. The default stays `Cpu` until phase 3, so mixed emitters don't
  draw unsorted in between.
  As built (plan `memory/plans/2026-12-20-gpu-particles-phase-2.md`): phase 1 had already made `Gpu` the default, so
  instead a `Gpu` emitter with a mixed surface keeps simulating on the CPU until phase 3 sorts; `EmitParticle` on a
  GPU-simulated emitter is dropped with a warning until the emit kernel. See
  [3D particles → GPU simulation](../particles-3d.md#gpu-simulation).
- [x] **Phase 3, sorting and the default** (about 2 days). The bitonic sort and scatter, the emit kernel and free list,
  `particles-sorted-smoke`, the budgets, the default flipped to `Gpu`, and an engine release. Then a showcase bump and
  a check of Forest and Neon there.
  As built (plan `memory/plans/2026-12-20-gpu-particles-phase-3.md`): the mixed fallback is gone, so every `Gpu` emitter
  simulates on the GPU. `Lifetime` keys are the life left in seconds, as the CPU target sorts, not age / life. Emission
  reuses the simulate kernel in a manual mode rather than a separate `ParticleEmit` kernel. The sort camera is the first
  view of the emitter's world. The engine release and the showcase bump follow the merge. See
  [3D particles → GPU simulation](../particles-3d.md#gpu-simulation).
- [ ] **Phase 4, 2D** (1 to 2 days, if the owner keeps it in scope). The 2D emitter on the kernels and a canvas
  instanced pipeline.
- [ ] At ship: `docs/design/particles-3d.md` and `canvas.md#particles` rewritten from this proposal, an ADR superseding
  0206's simulation decision, `AGENTS.md`'s particles line, and the landing page and README feature text.

## Open questions

For the owner. Each gives a recommendation first.

1. **Where the CPU option lives.** Recommended: a `SimulationTarget` property on `GpuParticles3D`, as Niagara does. The
   alternative is a separate `CpuParticles3D` node, as Godot does. One node keeps one API and one inspector, and lets an
   emitter switch without rebuilding the scene. The cost is a node named "Gpu" that can run on the CPU.
2. **Is `GetParticles` the readback API you want?** Recommended: yes, a plain copy of live particles for `Cpu` emitters
   only. Spawn and death events, and asynchronous GPU readback of particle data (Niagara's capture), wait until a game
   asks for them.
3. **2D in scope?** Recommended: yes, as phase 4, since you said particles should not run on the CPU. It changes 2D
   random streams and goldens once. The alternative is a separate proposal later.
4. **Budgets.** Are 1 ms for 1,000,000 additive particles and 1.5 ms for 100,000 sorted ones on the M5 the right bars?
5. **Sorting for the main camera only.** Recommended: accept it for now. A split-screen or a sub-viewport looking at
   the same smoke from the other side would show the main view's order.

## Related

- [ADR 0206](../../../memory/decisions/0206-gpuparticles3d.md): today's CPU simulation and renderer.
- [ADR 0187](../../../memory/decisions/0187-particle-life-features.md): 2D particle life features.
- [ADR 0207](../../../memory/decisions/0207-skeleton3d-animationplayer-compute-pre-skinning.md): compute pre-skinning,
  the pattern `ParticleSimulator` follows.
- [ADR 0285](../../../memory/decisions/0285-s6-vulkan-1-1-baseline.md): the Vulkan 1.1 baseline.
- [3D particles](../particles-3d.md), [Compute](../compute.md), [2D canvas → Particles](../canvas.md#particles),
  [GPU-driven rendering](gpu-driven-rendering.md) (which lists GPU particles as a subsystem with its own GPU work).
- Unreal Niagara: [GPU instance count manager](https://dev.epicgames.com/documentation/unreal-engine/API/Plugins/Niagara/FNiagaraGPUInstanceCountManager),
  [fixed GPU bounds rule](https://dev.epicgames.com/documentation/unreal-engine/API/Plugins/NiagaraEditor/UNiagaraValidationRule_FixedGPUB-),
  [GPU readback manager](https://dev.epicgames.com/documentation/unreal-engine/API/Plugins/Niagara/FNiagaraGpuReadbackManager),
  [scalability and best practices](https://dev.epicgames.com/documentation/unreal-engine/scalability-and-best-practices-for-niagara).
- Unity VFX Graph: [output settings (sorting, indirect draw, culling)](https://docs.unity3d.com/Packages/com.unity.visualeffectgraph@17.0/manual/Context-OutputSharedSettings.html),
  [project settings (capacity)](https://docs.unity3d.com/Packages/com.unity.visualeffectgraph@17.0/manual/VisualEffectProjectSettings.html).
- Godot 4: [GPUParticles in Godot 4.0](https://godotengine.org/article/improvements-gpuparticles-godot-40),
  [`GPUParticles3D`](https://docs.godotengine.org/en/4.3/classes/class_gpuparticles3d.html).
