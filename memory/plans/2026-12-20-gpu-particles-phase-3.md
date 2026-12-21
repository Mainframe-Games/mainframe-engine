# Plan: GPU particles, phase 3 — sorting, manual emission, GPU by default

**Status:** in progress
**Docs:** [GPU particles proposal](../../docs/rendering/particles-3d.md#changes-from-the-proposal) (shipped; accepted 2026-12-19; phase 3 of its task
list: "Sorting", "Passes per frame", the phase 3 scenarios), [3D particles](../../docs/rendering/particles-3d.md),
[Compute](../../docs/shaders/compute.md), [ADR 0303](../decisions/0303-gpu-particle-simulation.md)
**Started:** 2026-12-20
**Follows:** [phase 2](2026-12-20-gpu-particles-phase-2.md) (PR #319)

## Goal

Every `SimulationTarget.Gpu` emitter simulates and draws on the GPU, mixed (alpha-blended) ones included. `Cpu` is an
opt-in for emitters gameplay reads.

- **Sort keys.** For an emitter with a mixed surface, the instance kernel writes one (key, slot) pair per slot instead
  of appending. Dead slots and the padding get the largest key. Live slots count the draw count through the same
  atomic as before.
- **Bitonic sort** (`ParticleSort.vk.comp`). It uses shared memory only, with no subgroup operations:
  - a local pass sorts blocks of 1,024 pairs with 128 threads (8 KB of shared memory);
  - global passes run while the stride is 1,024 or more;
  - a local merge pass finishes each merge size once the stride fits in a block.
- **Scatter.** Thread *i* writes the instance of the slot in sorted entry *i*, for every entry with a live key, into
  `instances[i]`. The draw arguments are unchanged: the draw count is the live count.
- **Main camera.** Keys use the camera of the first view that renders the emitter's world. That is the root viewport's
  camera when it sees that world, and the editor's scene sub-viewport otherwise. Other views draw in that order.
- **`EmitParticle` on the GPU.** The node queues requests. After the frame's simulate pass, the simulate kernel's last
  chunk appends dead slots to a free list. Then an emit dispatch, in the same kernel in manual mode, gives request *r*
  the slot `free[r]` when *r* < the free count, or drops it. Manual particles keep their slot while it is not emitting,
  as on the CPU. That flag is the schedule cycle's top bit.
- **GPU by default.** The phase 2 fallback goes: a mixed `Gpu` emitter no longer simulates on the CPU.

## Not in scope

- `GpuParticles2D` (phase 4).
- Sorting per view, and sorting non-mixed surfaces (the proposal's rule: their blending commutes or they write depth).
- The engine release and the showcase bump that the proposal's phase 3 lists. They come after this PR merges, through
  `publish.yml` and a showcase PR.
- The `ParticleRecordCost` benchmark and re-recording `baseline.json`. Both need the quiet M5, so they are a human
  check.

## Decisions taken in this plan

- **The `Lifetime` keys follow the CPU target, not the proposal's table.** The CPU sorts by the life left in seconds:
  `Lifetime` puts the least left first, and `ReverseLifetime` the most left first. The proposal's age / life gives a
  different order when lifetime randomness is on. The CPU target is the reference, so the GPU uses seconds left.
  `ViewDepth` is −dot(world − camera, forward), ascending, as on the CPU.
- **Float keys go through the usual order-preserving map**: the bits flipped, so ascending uint order is ascending
  float order. They are then clamped below `0xFFFFFFFF`, which marks dead slots.
- **The padded capacity is at least 1,024.** A sorted emitter of 8 particles sorts one block: one local dispatch. The
  key buffer costs 8 KB per sorted emitter.
- **The camera goes in the params buffer, not the push block.** The 112-byte push block has 16 bytes free, and the
  camera position and forward need 32. A 32-byte view block follows the tables in each per-frame-slot params buffer.
  It is written every frame, for sorted emitters only, into mapped memory.
- **Manual emission random streams** are `(seed, slot, 0x80000000 | key)`, as on the CPU. The key is a per-emitter
  request counter. The slot comes from the GPU, so a manual particle's values differ from the CPU target's. Only the
  replaced attributes (position, scale, velocity, colour) are compared.
- **Requests queued before `Restart` in the same frame are dropped**, as the CPU's `Restart` kills manual particles
  emitted before it.
- **The idle check waits for a readback that includes the last emission.** A stopped emitter with manual particles
  would otherwise go idle on a stale count of 0 and freeze them.

## Steps

- [x] 1. **Kernels.**
  - `include/particles.slang`: the view block, the counters (live, drawn, free), the manual flag, and the push flags
    `kPushSortKeys`, `kPushScatter`, `kPushCollectFree` and `kPushManual`.
  - `ParticleInstances.vk.comp`: an append, key or scatter mode (binding 4: the keys).
  - `ParticleSimulate.vk.comp`: the manual flag in the schedule, free-slot collection on the last chunk, and the
    manual emit mode (bindings 4 free, 5 requests).
  - `ParticleSort.vk.comp`: new, with its own push block (count, k, j, mode).

  Verified by: `just shaders` compiles and `spirv-val` passes.
- [x] 2. **`ParticleSimulator`**:
  - Per emitter, per need: a key buffer when it sorts, a free list and request buffers per frame slot.
  - `Dispatch` phases:
    1. simulate;
    2. emit, after a barrier;
    3. instances or keys;
    4. sort rounds across every sorted emitter, one barrier per round;
    5. scatter;
    6. copies.
  - `LastSorted` and `LastSortDispatches` for tests. A GPU profiler zone "Particles sort".
  - 0 B per steady frame.

  Verified by: the allocation and validation gates (step 6).
- [x] 3. **`GpuParticles3D` and `ParticleRenderer`.**
  - The mixed fallback is removed.
  - The view block is written from the sort camera.
  - `EmitParticle` queues on the GPU path (`ParticleEmitRequest`, grows only past its capacity).
  - The idle check covers emission.
  - The class and member docs no longer say "until phase 3".

  Verified by: the render tests of step 6.
- [x] 4. **Test hook.** `ParticleSimulator.CaptureInstances(emitter, callback)` copies the drawn instances, through
  the draw count, `MaxFramesInFlight` frames later. Verified by: used by step 6's scenes.
- [x] 5. **Shaders.** Run `just shaders`, then commit the `.spv` files and `shaders.lock`. Verified by:
  `just shaders-check`.
- [x] 6. **Render tests** (`ParticleTests`; scenes in `ParticleGpuScenes.cs`, each self-checking through `Fail`):
  - `GpuSortOrdersByViewDepth`: a mixed `ViewDepth` emitter. The captured instances are far to near for the main
    camera, and their count equals the read-back live count.
  - `GpuSortFollowsDrawOrder`: `Lifetime`, `ReverseLifetime` and `Index` each follow their key. This also covers more
    than one block: one emitter has 3,000 slots, padded to 4,096.
  - `CommutativeSurfacesSkipTheSort`: an additive `ViewDepth` emitter records no sort dispatch.
  - `GpuEmitParticleTakesFreeSlots`: a stopped emitter with free slots gets three `EmitParticle` calls in one frame.
    Three instances appear at the given positions with the given velocities. When every slot is live, a request is
    dropped.
  - `particles-sorted-smoke`: a new golden of overlapping mixed particles, recorded on moltenvk and taken from CI for
    lavapipe.
  - `particles-million`: 1,000,000 additive particles in one emitter. It logs the GPU zone times and allocates 0 B per
    frame.
  - The existing gates hold: `particles-stress` allocates 0 B with every emitter on the GPU (its smoke and rain now
    sort), and every particle scene is validation-clean.

  Verified by: `just test-render-filter Particle`.

  As built: one `particles-gpu-sort` scene covers both sort scenarios (4 mixed emitters sorted in 9 passes, none out of
  order; the additive one adds no pass). `particles-gpu-emit` shows the 3 hand-emitted particles, and the full emitter
  still draws its own 4. `particles-million` measured 2.19 ms of GPU time per frame on the M5 (1.08 ms simulate, 1.11 ms
  instances), over the 1 ms budget. The cost is memory traffic: about 0.3 GB a frame through the 80-byte state. Frames
  with no step due now skip the state writes, which took it down from 2.65 ms.
- [x] 7. **Goldens.** `particles-campfire` (its smoke) and `particles-rain` now draw from the GPU. They should hold
  within tolerance. If they do not, re-record them, inspect the diffs, take the lavapipe frames from this branch's CI
  run, and replace the changed goldens from the run's artifact. Verified by: `just test-render` on the Mac, and
  `ci-success` on the PR.

  As built: `particles-campfire` and `particles-rain` hold their moltenvk goldens, with smoke and rain now sorted on the
  GPU. `particles-sorted-smoke` was recorded on moltenvk and inspected. Its lavapipe golden comes from CI.
- [x] 8. **Unit tests.** `ParticleSimulatorTests`: the C# twins' sizes match the kernels, and the sort's pass count is
  L(L + 3) / 2 + 1 for padded sizes from 1,024 to 1,048,576. A pure helper lists the (k, j, mode) passes. Verified
  by: `just test`.
- [x] 9. **Docs.**
  - `docs/rendering/particles-3d.md`: sorting, manual emission and the default, and the new tests.
  - `docs/shaders/compute.md`, if it lists the particle phases.
  - In the proposal's task list, phase 3 as built.
  - The `AGENTS.md` particles line.

  Verified by: `just workflow-check`, `just docs-build`.
- [ ] 10. **Gates and ship** through `mf-ship`. Run every gate in `.agents/workflow.md`, then push once and open the PR
  with Auto-fix on. Verified by: every gate's output is read.

## Done when

- [ ] A `Gpu` emitter with a mixed surface simulates on the GPU (`SimulatesOnGpu`), and `InstancesThisFrame` is 0 in
  `particles-stress`.
- [ ] `GpuSortOrdersByViewDepth`, `GpuSortFollowsDrawOrder`, `CommutativeSurfacesSkipTheSort` and
  `GpuEmitParticleTakesFreeSlots` pass on moltenvk, and on lavapipe in CI.
- [ ] `particles-stress` and `particles-million` allocate 0 B per frame, and every particle render test is
  validation-clean.
- [ ] `particles-sorted-smoke` has goldens for both drivers. `particles-campfire` and `particles-rain` hold their
  goldens, or are re-recorded with the diff inspected.
- [ ] `particles-million`'s logged GPU times are compared with the 1 ms budget, and the result is reported in the PR
  as measured on this Mac.
- [ ] All the gates in `.agents/workflow.md` pass locally, and a PR is open with Auto-fix on.

## Open questions

- None for the owner. The proposal's open questions are answered. The `Lifetime` key deviation and the "first view of
  the world" camera are listed in the PR.
