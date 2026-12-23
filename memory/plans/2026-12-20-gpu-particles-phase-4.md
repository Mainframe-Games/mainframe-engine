# Plan: GPU particles, phase 4 — 2D on the GPU kernels

**Status:** in progress
**Docs:** [GPU particles proposal](../../docs/rendering/particles-3d.md#changes-from-the-proposal) (shipped by this phase, its content moved there; "2D (phase 4)", the
phase 4 scenarios and tasks, "At ship"), [3D particles](../../docs/rendering/particles-3d.md),
[2D canvas → Particles](../../docs/2d/canvas.md#particles), [Compute](../../docs/shaders/compute.md),
[ADR 0303](../decisions/0303-gpu-particle-simulation.md), [ADR 0187](../decisions/0187-particle-life-features.md)
**Started:** 2026-12-20
**Follows:** [phase 3](2026-12-20-gpu-particles-phase-3.md) (PR #322)

## Goal

`GpuParticles2D` simulates on the same compute kernels as `GpuParticles3D`, and the canvas draws it with one indirect
instanced draw. Nothing per particle runs on the CPU.

- **One specification, planar.** The 2D emitter runs `ParticleSimulation3D`'s specification in the XY plane: the
  `Planar` setting on the CPU and the `kPushPlanar` flag in the kernel. With it:
  - z is 0 for the start position, the velocity, the gravity and the turbulence flow;
  - `Sphere` is a uniform disc and `SphereSurface` a circle, as the 2D emitter draws them today;
  - the spread is one angle in the plane around the direction (Godot's 2D spread);
  - gravity is read as authored, in pixels with Y down.

  Each attribute still draws the same random numbers in the same order as 3D, so the streams stay aligned.
- **`SimulationTarget`** on `GpuParticles2D`: `Gpu` by default, `Cpu` as the opt-in, with `GetParticles`. `LiveCount`
  and `Finished` behave as in 3D: exact on `Cpu`, read back `MaxFramesInFlight` frames late on `Gpu`. A `Gpu` emitter is
  inert without a render server.
- **One emitter driver.** The clock, the fixed-step accumulator, `Preprocess`, `Restart`, the one-shot end and the GPU
  runs move out of `GpuParticles3D` into an internal `ParticleEmitterDriver`, which both nodes use.
- **Canvas draw.** A GPU emitter records one canvas command that points at its `ParticleGpuEmitter`. The frame turns it
  into a particle batch. `VulkanCanvasRenderer` draws that batch with a new vertex stage,
  `Canvas/CanvasParticle.vk.vert`: six vertices per instance from `SV_VulkanVertexID`, and the instances from binding 1.
  It uses the default canvas fragment stage, with the canvas modulate, the item modulate and the 2D lights as today, and
  one `vkCmdDrawIndirect`.
- **Draw order.** Today's 2D draws in slot order. A GPU emitter keeps that order through the phase 3 sort, with `Index`
  keys. An emitter whose `CanvasItemMaterial` adds needs no order, so it does not sort.

## Not in scope

- New 2D exports beyond `SimulationTarget`: Godot's `fixed_fps`, `interpolate`, `speed_scale`, `randomness`, `seed`,
  `draw_order` and `emit_particle` on the 2D node. The driver runs 2D with steps of at most 1/30 s and no
  interpolation, as today, with the seed today's 2D emitter uses.
- Canvas culling of the simulation. An off-screen 2D emitter still simulates and writes its instances, which is cheap
  at 2D sizes. The draw is culled by `VisibilityRect`, which is now the item's bounds, as in Godot.
- A `ShaderMaterial`'s `vertex()` function and its varyings on GPU particles. A shader with no varyings uses its own
  fragment stage. A shader with varyings draws with the default fragment stage, and the docs say so.

## Decisions taken in this plan

- **Spread in 2D.** The spread is Godot's 2D one, not the 3D cone with z zeroed. The angle is
  atan2(direction.y, direction.x) + (2r − 1) × spread. The 3D spread's second random number is drawn and unused, so
  later channels keep their place.
- **Disc and circle, not a projected sphere.** Godot projects its 3D sphere onto the plane. Today's 2D emitter samples
  a disc, and a projected sphere bunches particles at the centre. So 2D keeps the disc: the angle is the second random
  number, and the radius is √(third) × radius.
- **Colour stays linear.** The 3D instance kernel writes the colour in linear light. Today's 2D emitter tints with the
  linearised colour too (`GpuParticles2DTests` checks it), so the canvas draws the instance colour as it is.
- **The canvas push block grows from 112 to 128 bytes**, still within Vulkan's minimum. The last 16 bytes are the item
  modulate, which only the particle vertex stage reads. `lights.y` carries the particle flags: `DisableZ`, `AlignY`,
  and local coordinates.
- **Index-order keys for 2D.** A canvas emitter has no camera, so its sort view is fixed: `DrawOrder` `Index`. It is
  always visible to the simulator.
- **The 2D seed** is today's `Amount × 7919 + 1`, so a 2D emitter stays deterministic without a seed export.

## Steps

- [x] 1. **Planar specification (CPU).** Add `Planar` to `ParticleEmitterSettings`. `ParticleSimulation3D` gets the
  planar shape, spread and turbulence, and `GravityOf` uses the authored gravity with z = 0. Verified by: new unit tests
  in `ParticleSimulation3DTests`: planar particles keep z = 0, start inside the disc or on the circle, and leave within
  the spread of the direction's angle.
- [x] 2. **Emitter driver.** Move the 3D node's clock, accumulator, preprocess, restart, one-shot, CPU steps and GPU
  runs into `Scene/Particles/ParticleEmitterDriver.cs`. `GpuParticles3D` keeps its API and behaviour. Verified by: the
  existing particle unit tests, and `just test-render-filter Particle`.
- [x] 3. **Kernel.** `include/particles.slang`: `kPushPlanar`. `ParticleSimulate.vk.comp`: the planar shape, spread,
  velocity and turbulence, matching step 1. Run `just shaders`. Verified by: `just shaders-check`, and the render test
  of step 7.
- [x] 4. **Simulator.** `ParticleGpuEmitter.Canvas` (always visible, an `Index` view) and its canvas flags.
  `ParticleSimulator` handles canvas emitters. Verified by: the render tests of step 7.
- [x] 5. **`GpuParticles2D`.**
  - `SimulationTarget`, `GetParticles` and `LiveCount` on the driver.
  - The `Cpu` target draws CPU quads from `ParticleSimulation3D`, as today.
  - The `Gpu` target queues its emitter and records one particle command with `VisibilityRect` as its bounds.
  - GPU state is released when the node leaves the tree.

  Verified by: `GpuParticles2DTests` on the `Cpu` target. The tests move from exact `System.Random` values to the
  shared specification.
- [x] 6. **Canvas.**
  - `CanvasDrawCommand.Particles` and `CanvasDrawList.AddParticles`.
  - `CanvasBatch.Particles`, which never merges with another batch.
  - `VulkanCanvasRenderer`: particle pipelines per blend mode (and per shader), the 128-byte push, the instance
    binding and `vkCmdDrawIndirect`.
  - `CanvasParticle.vk.vert.slang`.

  Verified by: the unit test that a GPU emitter's draw list holds one particle command and no vertices, and step 7.
- [x] 7. **Render tests** (`ParticleTests`; scenes in `ParticleGpuScenes.cs` or a 2D sibling, each self-checking):
  - `Gpu2DSimulationMatchesCpuReference`: a `Gpu` and a `Cpu` 2D emitter with the same settings. The captured slots
    match within the tolerance of the 3D match test.
  - `Gpu2DParticlesDrawIndirect`: a `Gpu` 2D emitter. The canvas records one indirect draw (a counter on the
    renderer), and its draw list has no vertices.
  - `particles-2d`: a new golden of 2D emitters on the GPU (mixed and additive, local and world coordinates, under a
    `CanvasModulate` and a light). Recorded on moltenvk and inspected. Its lavapipe golden is taken from CI.
  - The 2D scenes allocate 0 B per frame and are validation-clean.

  Verified by: `just test-render-filter Particle`.
- [x] 8. **Docs.**
  - Ship the proposal (`.agents/workflow.md` `move`): its content goes into `docs/rendering/particles-3d.md` and
    `canvas.md#particles` with a "Changes from the proposal" section, links are repointed, and the proposal file goes.
  - An ADR superseding 0206's simulation decision. Check first whether ADR 0303 already covers it; if it does, ADR 0303
    is updated and 0206 is marked superseded.
  - `AGENTS.md`'s particles line, `docs/shaders/compute.md` if it lists particle users, the docs-site landing page and
    the README.
  - The milestone tick goes in the log's State changes.

  Verified by: `just workflow-check`, `just docs-build`.
- [ ] 9. **Gates and ship** through `mf-ship`. Run every gate in `.agents/workflow.md`, push once, and open the PR with
  Auto-fix on. Verified by: every gate's output is read.

## Done when

- [x] A `GpuParticles2D` with the default target simulates on the GPU, and its canvas draw issues one indirect draw
  with no CPU-built quads (`Gpu2DParticlesDrawIndirect`).
- [ ] `Gpu2DSimulationMatchesCpuReference` passes on moltenvk, and on lavapipe in CI.
- [x] `SimulationTarget = Cpu` on a 2D emitter simulates headless, and `GetParticles` returns its particles with z = 0.
- [ ] `particles-2d` has goldens for both drivers. The 3D particle goldens and tests hold.
- [x] The 2D particle scenes allocate 0 B per frame and are validation-clean.
- [x] The proposal is moved into the design docs, with its milestone tick in the PR's State changes (workflow 2: no log file).
- [ ] All the gates in `.agents/workflow.md` pass locally, and a PR is open with Auto-fix on.

## Open questions

- None for the owner. The proposal's open questions are answered. The scope cuts above are listed in the PR's Not done.
