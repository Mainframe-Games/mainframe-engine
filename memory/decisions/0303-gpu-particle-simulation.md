# ADR 0303 — Particles simulate on the GPU by default; a CPU target only for readback

- **Date:** 2026-12-19
- **Status:** accepted; built in four phases (PRs #315, #319, #322 and phase 4's), the proposal closed into
  docs/rendering/particles-3d.md
- **Docs:** docs/rendering/particles-3d.md (its "Changes from the proposal"), docs/2d/canvas.md#particles,
  memory/plans/2026-12-19-gpu-particles-phase-1.md to memory/plans/2026-12-20-gpu-particles-phase-4.md
- **Supersedes:** the "Simulated on the CPU" bullet of [ADR 0206](0206-gpuparticles3d.md), and the 2D CPU simulation
  of [ADR 0187](0187-particle-life-features.md)

## Context

ADR 0206 simulated `GpuParticles3D` on the CPU because the engine had no compute pipelines. It has them now
(docs/shaders/compute.md). Their only engine user is skinning. Per-particle work on the main thread caps effects at a
few thousand particles. The owner said: "I want GPU particles. I never want that stuff on the CPU." Unreal Niagara
chooses CPU or GPU per emitter, Unity VFX Graph is GPU-only, and Godot 4 is GPU by default with a separate CPU node.
In all three, the CPU option exists so gameplay can read particles back.

## Decision

Accepted by the owner on 2026-12-19, with every one of the proposal's recommended answers:

- **GPU by default.** `GpuParticles3D` simulates, writes instances and sorts in compute kernels, then draws indirect
  (phases 2 and 3 of the proposal).
- **A CPU target per emitter**, Niagara's model. `SimulationTarget` (`Gpu`, `Cpu`) is a property on the same node, not
  a Godot-style `CpuParticles3D` node. A `Cpu` emitter exposes `GetParticles` and simulates under `HeadlessHost`.
- **One specification.** Both targets draw a particle's random values from a stream that depends only on the seed, its
  slot and its cycle. Both read curves and gradients through 256-entry tables. The CPU target is the reference the GPU
  is tested against.
- **The slot model stays** (Godot's): each slot knows its own restart, so the CPU does no spawn bookkeeping.
- **Sorting:** a bitonic sort on the GPU, only for mixed-blend surfaces, for the main camera.
- **2D moves too**, as phase 4, on the same kernels.
- **Budgets on the M5:** 1,000,000 additive particles within 1 ms of GPU time, and 100,000 sorted particles within
  1.5 ms.

## Ruled out

- **A separate `CpuParticles3D` node.** Two APIs and two inspectors, and switching an emitter would mean rebuilding the
  scene.
- **GPU-only, as VFX Graph does.** Gameplay that reads particles, and dedicated servers, would have nothing.
- **Keeping the emitter-wide random stream.** A GPU thread cannot depend on the particles drawn before it.
- **A radix sort over every emitter, as Niagara does.** A bitonic sort per emitter fits the sizes that sort (smoke and
  debris) in a few dispatches, and needs no subgroup operations.

## Consequences

- Random streams change once, in phase 1: the particle goldens are re-recorded then, before any GPU code lands.
- On a `Gpu` emitter, `LiveCount` and `Finished` arrive from a readback, up to `MaxFramesInFlight` frames late.
  `EmitParticle` drops a request when no slot is free.
- Sub-viewports draw the main view's sort order.
- GPU particles make collision, attractors, sub-emitters and trails cheaper to add later; none is part of this.

## Revisit when

- A game needs per-view sorting, or spawn and death events on GPU emitters.
- A target device lacks compute or storage-buffer atomics at the baseline.
