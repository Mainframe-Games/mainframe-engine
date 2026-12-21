# Plan: GPU particles, phase 2 — compute simulation and indirect draws

**Status:** in progress
**Docs:** [GPU particles proposal](../../docs/rendering/particles-3d.md#changes-from-the-proposal) (shipped; accepted 2026-12-19; phase 2 of its task
list: "GPU buffers per emitter", "Passes per frame", "`ParticleProcessMaterial` on the GPU", "Platforms", the phase 2
scenarios), [3D particles](../../docs/rendering/particles-3d.md), [Compute](../../docs/shaders/compute.md),
[ADR 0303](../decisions/0303-gpu-particle-simulation.md), [ADR 0207](../decisions/0207-skeleton3d-animationplayer-compute-pre-skinning.md)
**Started:** 2026-12-20
**Follows:** [phase 1](2026-12-19-gpu-particles-phase-1.md) (PR #315)

## Goal

A `SimulationTarget.Gpu` emitter simulates on the GPU and draws through indirect draws. Nothing per particle runs on
the CPU for it: no step, no instance write, no upload.

- **`ParticleSimulator`**, built like `MeshSkinner` and owned by `ParticleRenderer`. `RenderServer.SimulateParticles()`
  runs it right after `SkinMeshes()`, before the `BeforeShadows` compute stage. It records every GPU emitter's
  dispatches phase by phase, with one barrier per phase across all emitters.
- **Kernels** (Slang, `Assets/Shaders/Particles/`):
  - `ParticleSimulate.vk.comp`, one thread per slot. It loops this frame's fixed steps in the kernel. Long runs, such as
    `Preprocess`, are split into chunks of at most 256 steps.
  - `ParticleInstances.vk.comp`, one thread per slot. Live slots append their `ParticleInstance` through an atomic
    counter.
- **Draw arguments.** The draw count is copied into each surface's `VkDrawIndexedIndirectCommand.instanceCount`, then
  `ParticleRenderer` issues one `vkCmdDrawIndexedIndirect` per surface (drawCount 1) over the emitter's instance buffer.
- **Counts.** One shared counter buffer holds every emitter's live and draw counts. It is read back once per frame.
  `LiveCount` and `Finished` on `Gpu` come from it, `MaxFramesInFlight` frames late.
- **One specification.** For the same seed and settings, the GPU's slots match the CPU target's (phase 1's
  specification) within 1e-3 relative.

## Not in scope

These are phases 3 and 4:

- the GPU sort and scatter;
- GPU `EmitParticle` and the dead list, with the emit kernel;
- `particles-sorted-smoke`, the budgets and `particles-million`;
- flipping the default;
- `GpuParticles2D`.

## Decisions taken in this plan

- **Mixed emitters stay on the CPU until phase 3.** Phase 1 already made `Gpu` the default, so the proposal's "default
  stays `Cpu` until phase 3" cannot hold as written. Its reason was that mixed (alpha-blended) surfaces must not draw
  unsorted. So in phase 2, a `Gpu` emitter whose draw pass has a mixed surface keeps the CPU simulation and the sorted
  CPU instance write, as in phase 1. Every other `Gpu` emitter simulates on the GPU: additive, opaque and cutout
  surfaces, whose order does not matter. If a material change moves an emitter between the two paths, it restarts.
  Phase 3 removes the fallback once the sort lands.
- **`EmitParticle` on a GPU-simulated emitter is dropped** until phase 3's emit kernel, with one warning per emitter.
  No game or showcase calls it today.
- **Culling in every view, not only the main one.** The proposal culls against the main view. Here an emitter's
  instances are written when its `VisibilityAabb` meets the frustum of any camera that renders its world this frame:
  the root viewport's or a rendering sub-viewport's. `PrepareFrame` records those (world, frustum) pairs. The editor
  draws its scene in a sub-viewport, so main-view-only culling would hide particles there. A culled emitter still
  simulates.
- **The clock is 32-bit on the GPU.** The CPU keeps the emitter clock in `double`, as the CPU target does, and pushes
  each run's start time as a `float`. The kernel compares schedule starts in `float`. A start that falls exactly on a
  step boundary can then emit one step apart from the CPU target. The match test uses settings with no such ties.
  Precision stays below a step for about a day of emitter time.
- **State is 80 bytes per slot** (5 × `float4`), as the proposal says. The colour is packed as RGBA16F. `life < 0`
  marks a dead slot, and `life = 0` means "until the slot restarts", as on the CPU. The manual flag waits for phase 3.
- **Constants and tables per frame slot.** An emitter's material constants and its three 256-entry tables sit in one
  host-visible buffer per frame slot. They are rewritten only when the constants or `ParticleCurveTables.Version`
  changed, so no upload-queue copy is needed. Per-run values (step count and length, clock, gravity, the emitter
  matrix, the schedule inputs, flags) ride in the 112-byte push block.
- **Restart, a new `Amount` and schedule changes cost no upload.** Each is a push flag:
  - **clear** kills every slot. It is used by `Restart` and by buffers created for a new `Amount`; on the CPU, new
    arrays are dead slots too.
  - **reconfigure** recomputes each slot's next start from the current clock, as the CPU's `Configure` does.
  Pending flags stay on the emitter until a dispatch consumes them, so a skipped frame loses steps but not a restart.

## Steps

- [x] 1. **Shared kernel code.** `Assets/Shaders/include/particles.slang`: the PCG stream and `Hash`/`Hash01`, the
  value noise and flow, the emission shapes, the spread, the hue rotation, table sampling, sRGB → linear, the state,
  schedule, params and push structs. Verified by: `just shaders` compiles and `spirv-val` passes.
- [x] 2. **`ParticleSimulate.vk.comp.slang`.** Per slot:
  1. Apply clear and reconfigure.
  2. For each of *n* steps at `base + (s + 1) × dt`, follow `ParticleSimulation3D.Step`: a due start emits (or kills a
     slot that is not emitting), and a live particle advances.
  3. On the last chunk, `atomicAdd` the live count.

  Verified by: `GpuSimulationMatchesCpuReference` (step 9).
- [x] 3. **`ParticleInstances.vk.comp.slang`.** Per live slot: interpolate, sample the scale and colour tables at
  age / life, convert the colour to linear, and append through the draw counter. This is
  `ParticleInstances.Write` without the sort. Verified by: the goldens hold (step 10).
- [x] 4. **`ParticleSimulator`** (`Src/Rendering/Particles/ParticleSimulator.cs`) and **`ParticleGpuEmitter`**:
  - **Per emitter:** state, schedule and instance buffers (device-local; instances also `VertexBufferBit`), an
    indirect-arguments buffer (20 B per surface), params buffers and descriptor sets per frame slot, and a counter
    index.
  - **Shared:** the counter buffer, which doubles when it runs out, and a readback buffer per frame slot.
  - **`Dispatch(cb)`**, under a "Particles" GPU zone:
    1. Deliver this slot's readback.
    2. Barrier, then fill the counters with zero and update the arguments.
    3. Barrier, then the simulate rounds, one compute → compute barrier between rounds.
    4. Barrier, then the instance writes.
    5. Barrier, then copy each count into its arguments and the counters into the readback buffer.
    6. One barrier for indirect, vertex and host reads.
  - **Allocations:** 0 B in steady frames.

  Verified by: the allocation gate (step 9) and the validation gate on every particle render test.
- [x] 5. **`ParticleRenderer`:**
  - owns the simulator;
  - `Prepare` creates or resizes an emitter's GPU state when it takes the GPU path;
  - `Draw` for a GPU emitter binds its instance buffer and issues one `vkCmdDrawIndexedIndirect` per surface, only when
    this frame wrote its instances;
  - adds `IndirectDrawsThisFrame` for tests.

  `RenderServer.PrepareFrame` hands the simulator the frame's (world, frustum) pairs. `RenderServer.SimulateParticles()`
  is new, and `Engine` calls it after `SkinMeshes()`. Verified by: `GpuParticlesDrawIndirect`.
- [x] 6. **`GpuParticles3D`:**
  - Decides the path each frame. GPU when `SimulationTarget` is `Gpu`, a particle renderer exists and no surface mixes.
    A change of path restarts the emitter.
  - On the GPU path, `Advance` turns the frame into runs (count, dt, start clock) in place of `Step` calls: preprocess
    and frame runs with the same accumulator, cap and interpolation rules.
  - Tracks the schedule inputs to raise reconfigure, and amount changes to raise clear.
  - `LiveCount` reads the readback. A one-shot finishes when a readback of a frame whose clock had passed every slot's
    first start reads 0: then `Emitting` turns false and `Finished` fires, from `OnProcess`.
  - Never sizes the CPU arrays on the GPU path.

  `ParticleCurveTables.Version` is new. Verified by: `GpuOneShotFinishesFromReadback`, `GpuRestartClearsOnTheGpu`.
- [x] 7. **Test hooks** (internal): `ParticleSimulator.CaptureState(emitter, callback)` copies an emitter's state and
  schedule buffers into a readback buffer and decodes them into `Particle3D`s two frames later. It is for render-test
  scenes only. Verified by: used by step 9's scenes.
- [x] 8. **Shaders.** Run `just shaders`, then commit the two `.spv` files, `include/particles.slang` and
  `shaders.lock`. Verified by: `just shaders-check`.
- [x] 9. **Render tests**, in `ParticleTests` with scenes in `RenderTests.Host/Scenes/ParticleGpuScenes.cs`. Each
  scene self-checks through `Fail`.
  - `GpuSimulationMatchesCpuReference`: a `Gpu` and a `Cpu` emitter with the same settings and seed. They have
    turbulence, damping, linear acceleration, spin, lifetime and hue randomness, a ring shape, an initial ramp and
    `LocalCoords` off. After 90 fixed steps, every slot's position, velocity, age, life and colour read back from the
    GPU match the CPU's within 1e-3 relative (1e-3 absolute near zero).
  - `GpuParticlesDrawIndirect`: a 1,000-particle additive emitter. One indirect draw per surface, and
    `InstancesThisFrame` is 0.
  - `CulledGpuEmitterKeepsSimulating`: a `VisibilityAabb` behind the camera means no instance write and no draw. When
    the emitter turns into view, its read-back live count shows it kept simulating.
  - `GpuEmitterResizesOnAmountChange`: `Amount` goes from 1,000 to 4,000. The live count reaches the new amount's
    share, and later frames allocate nothing.
  - `GpuPreprocessMatchesCpu`: `Preprocess` 20 s at 30 fps; the captured state matches the CPU's after 600 steps.
  - `GpuOneShotFinishesFromReadback`: `Finished` fires within `MaxFramesInFlight` frames of the read-back count
    reaching 0, and `Emitting` is false.
  - `GpuRestartClearsOnTheGpu`: after `Restart`, the next capture holds only the new cycle's particles.
  - The existing particle gates: `particles-stress` 0 B with its emitters on the GPU, validation clean.

  Verified by: `just test-render-filter Particle`.

  As built: one scene class, `ParticleGpuScene`, five scenes (`particles-gpu-match`, `-preprocess`, `-draw`, `-resize`,
  `-oneshot`). The draw scene covers the indirect draw and the culled emitter (its read-back live count stays above 0
  while no view sees it); the one-shot scene covers `Finished` and `Restart`. The match emitters step at `FixedFps` 60, so
  the preprocess compares 1,200 steps. The capture hook is `ParticleSimulator.Capture`. On moltenvk: 77 of 97 slots
  alive after 90 steps and 72 after the preprocess, none differing.
- [x] 10. **Goldens.** `particles-campfire` and `particles-rain` must hold within the golden tolerance: their additive
  flames, embers and rain now simulate on the GPU, and the smoke stays on the CPU. Re-record only if they fail, with the
  diff inspected and explained. lavapipe from this branch's CI run if needed. Verified by: `just test-render` on the
  Mac; `ci-success` on the PR.
- [x] 11. **Unit tests.** Run `GpuParticles3DTests` and the specification tests. They are unchanged: the CPU path and
  `SimulateWithoutRenderer` still apply. Add a unit test for the run builder: step counts, the 0.25 s cap, preprocess
  and `FixedFps` 0 remainders match what the CPU path steps. Verified by: `just test`.

  As built: `ParticleSimulatorTests` checks the C# twins' sizes against the kernel layouts (the push block is 112 B) and
  the run queue's limits. The step counts are not unit-tested: `RunGpuSteps` needs a live GPU emitter, and the match
  render tests compare the stepped state itself.
- [x] 12. **Docs.** In `docs/rendering/particles-3d.md`:
  - the GPU path: buffers, passes, barriers, the mixed fallback, culling, the readback delay, `EmitParticle` dropped;
  - the node table's `SimulationTarget`, `LiveCount`, `Finished` and `EmitParticle` rows;
  - the new tests.

  Also `docs/shaders/compute.md` (the second engine compute user), the `AGENTS.md` particles line, and the frame order in
  `AGENTS.md`. Verified by: `just workflow-check`, `just docs-build`.
- [ ] 13. **Gates and ship** through `mf-ship`:
  - `just build`;
  - the Release build with `-warnaserror -p:CompileShaders=false`;
  - `just test`, `just test-render`, `just format-check`, `just shaders-check`, `just workflow-check`.

  Then one push and the PR, with Auto-fix on. Verified by: every gate's output is read.

## Done when

- [ ] A `Gpu` emitter without mixed surfaces runs no `ParticleSimulation3D.Step` and no `ParticleInstances.Write`.
  `ParticleRenderer.InstancesThisFrame` is 0 in `particles-gpu-indirect`.
- [ ] `GpuSimulationMatchesCpuReference` and `GpuPreprocessMatchesCpu` pass on moltenvk, and on lavapipe in CI.
- [ ] Every phase 2 scenario of the proposal has a passing render test.
- [ ] `particles-stress` allocates 0 B per frame and every particle render test is validation-clean.
- [ ] `particles-campfire` and `particles-rain` hold their goldens, or are re-recorded with the diff inspected.
- [ ] `docs/rendering/particles-3d.md` describes the GPU path, and `just shaders-check` is clean.
- [ ] All the gates above pass locally, and a PR is open with Auto-fix on.

## Open questions

- None for the owner. The mixed-surface fallback and the dropped `EmitParticle` are interim choices, listed in the
  PR's Not done.
