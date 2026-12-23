# Plan: GPU particles, phase 1 — one specification and the CPU target

**Status:** in progress
**Docs:** [GPU particles proposal](../../docs/rendering/particles-3d.md#changes-from-the-proposal) (shipped; accepted 2026-12-19; phase 1 of its task
list), [3D particles](../../docs/rendering/particles-3d.md), [ADR 0206](../decisions/0206-gpuparticles3d.md)
**Started:** 2026-12-19

## Goal

The 3D particle simulation follows a specification a compute kernel can follow too. Phase 2 can then test its GPU
results against the CPU's.

- **Randomness per particle.** Every random value a particle draws depends only on the seed, its slot and its
  cycle, not on what other particles drew before it. The random generator is 32-bit, with no 64-bit integers, which
  GPUs at the Vulkan 1.1 baseline do not all have.
- **Baked curves.** `ScaleCurve`, `ColorRamp` and `ColorInitialRamp` are read through 256-entry tables.
- **A target per emitter.** `GpuParticles3D` has `SimulationTarget`, which defaults to `Gpu`. `Cpu` emitters simulate
  under `HeadlessHost` and expose `GetParticles`.
- **Goldens.** The two particle goldens are re-recorded for the new random streams.

Until phase 2, a `Gpu` emitter still runs the CPU simulation. It differs from a `Cpu` emitter in two ways only:
`GetParticles` throws, and it stays inert under `HeadlessHost`. Nothing about drawing changes.

## Not in scope

- Compute kernels, GPU buffers, indirect draws, sorting on the GPU, and `LiveCount` or `Finished` from a readback.
  These are phases 2 and 3.
- `GpuParticles2D`, which is phase 4. Its `System.Random` stream and its tests stay as they are.
- New `ParticleProcessMaterial` members.

## Decisions taken in this plan

- **One stream per particle, not one hash per attribute.** The proposal says "each value is `hash(seed, slot, cycle,
  channel)`". This plan seeds one 32-bit PCG stream (PCG-RXS-M-XS 32/32) per emission from
  `Hash(seed, slot, cycle)`. The existing sampling code then draws from it in the same order it does today. The result is
  the same property, with less code changed: values depend only on (seed, slot, cycle). A kernel can run the same
  stream in 32-bit integers.
- **Manual particles.** An `EmitParticle` particle is keyed by (seed, slot, the emitter's manual-emission counter with
  its top bit set). It never shares a stream with a scheduled cycle.
- **Rebuilding the tables.** `Curve` and `Gradient` have no change tracking: their exports are arrays that can be
  edited in place. A table is rebuilt when a content hash of its resource changes. The hash covers the offsets, the
  values or colours, and the interpolation mode. It costs a few dozen floats per emitter per frame and allocates nothing.
- **Table sampling.** Entry *i* holds the resource sampled at *i* / 255, and is read with linear interpolation between
  entries. Godot's `CurveTexture` and `GradientTexture1D` default to 256 wide.

## Steps

- [x] 1. **ADR 0303** records the owner's acceptance through `mf-decide`: GPU simulation by default, a CPU target as
  opt-in for readback, one specification, and 2D in scope. It supersedes ADR 0206's "simulated on the CPU" bullet.
  Verified by: `just workflow-check`.
- [x] 2. **`ParticleRandom` becomes a 32-bit per-particle stream.** `ParticleRandom.ForParticle(seed, slot, cycle)`
  gives the PCG-RXS-M-XS 32/32 stream. `Hash` and `Hash01` stay, since the schedule and the noise use them.
  `ParticleSimulation3D.Emit` takes the slot and its cycle and makes its own stream, and the emitter-wide `_random`
  field goes away. A failing test comes first: `ParticlesDependOnlyOnSeedSlotAndCycle`. In it, two `Cpu` emitters share
  a seed; one gets an extra `EmitParticle` between steps; afterwards every scheduled slot of both is equal, field by
  field. Verified by: that test, plus a test that the stream is uniform and repeatable
  (`ParticleRandomStreamIsUniformAndRepeatable`, a chi-square over 16 buckets).
- [x] 3. **Manual-emission key.** `EmitManual` draws from `ForParticle(seed, slot, 0x8000_0000 | manualCount++)`.
  `Restart` resets the counter. Verified by: `ManualEmissionsDrawTheirOwnStream` (two `EmitParticle` calls into the
  same slot give different particles; a restart repeats them).
- [x] 4. **Curve tables.** A new `ParticleCurveTables` (internal, in `Src/Scene/Particles/`) holds 256 floats for the
  scale curve and 256 `Vector4`s for each gradient. It has `Sample` methods (linear between entries, clamped). Its
  `Refresh(material)` rebuilds only the tables whose content hash changed, and allocates only on the first build. The
  emitter owns one. `Emit` reads the initial ramp through it; `ParticleInstances.Write` reads the scale curve and the
  colour ramp through it. Verified by: `BakedCurvesMatchTheResource` (each table within 1/255 of `Curve.Sample` or
  `Gradient.Sample` at 1,000 offsets, for linear and constant gradients), `CurveTablesRebuildOnInPlaceEdit` (writing
  `Values[1]` in place changes the next frame's table), and `CurveTablesAllocateNothingOnceBuilt`. The existing
  instance-write test that asserts a curve value at age 0.5 moves to a 1/255 tolerance.
- [x] 5. **`SimulationTarget`.** Add `public enum ParticleSimulationTarget { Gpu, Cpu }` and
  `[Export] public ParticleSimulationTarget SimulationTarget { get; set; } = ParticleSimulationTarget.Gpu;`. Changing
  it on a running emitter restarts it, through the same path as `Restart`. `IsActive` becomes
  `SimulateWithoutRenderer || SimulationTarget == Cpu || Tree?.Servers.Render is not null`. Verified by:
  `SimulationTargetDefaultsToGpuAndRoundTrips` (a new node is `Gpu`; a scene saved with `Cpu` loads `Cpu`; an
  existing `.mfscene` without the member loads `Gpu`) and `CpuTargetSimulatesHeadlessGpuTargetStaysInert` (under
  `HeadlessHost`, a `Cpu` emitter has live particles after 30 frames, and a `Gpu` one has none and allocated no arrays).
- [x] 6. **`GetParticles`.** Add `public readonly record struct ParticleState(Vector3 Position, Vector3 Velocity,
  float Age, float Life, Vector4 Color)` and `public int GetParticles(Span<ParticleState> destination)`.
  - Fields: the world-space position (moved through the emitter's matrix with `LocalCoords`) and velocity; `Life` is
    the particle's own life, or `Lifetime`; `Color` is the start colour × the colour ramp at age / life, straight sRGB
    as authored.
  - It returns the number written, up to the span's length, in slot order, live particles only.
  - It throws `InvalidOperationException` on a `Gpu` emitter, with a message naming `SimulationTarget.Cpu`. It
    allocates nothing.

  Verified by: `GetParticlesReturnsLiveParticlesInWorldSpace`, `GetParticlesNeedsTheCpuTarget` and an allocation
  assert in the first.
- [x] 7. **Existing tests.** Run `GpuParticles3DTests`. Re-derive any exact value that came from the old stream, and
  keep every behavioural assertion: bounds, uniformity, the spread cone, the schedule, determinism, one-shot,
  turbulence and the rest. Run `ParticleBenchmarks` once to check the step cost has not grown by more than 10 %, since
  a stream is now built per emission. (Done: A/B against origin/main on the same busy machine: `SimulateStep` 64 µs vs
  85 µs, `WriteInstancesSorted` 260 µs vs 449 µs, 0 B both; the load fell during the branch run, so no gain is claimed.) Verified by: `just test` is green, and the benchmark numbers are noted in the PR.
- [x] 8. **Goldens.** (moltenvk re-recorded and inspected 2026-12-19: same look; the campfire's 24 embers lean right by
  chance, and `PerParticleStreamsLeaveNoBiasAcrossSlots` shows no bias over 10,000 particles. lavapipe taken from CI run 50479304249 on 2026-12-20 and inspected: same look.)
  1. `just test-render-filter Particle` with the display awake: `particles-campfire` and `particles-rain` fail on the
     new streams.
  2. `just golden-update` for those two on moltenvk. Inspect the PNGs: the same look, with different particles.
  3. The lavapipe pair comes from this branch's CI run (`just goldens-from-ci <run-id>`) after the single push.

  Verified by: `just test-render` is green on the Mac, and CI's lavapipe render tests are green after the CI goldens
  are committed.
- [x] 9. **Demo.** Run `Demo.Tests`. Re-take the particles screenshot only if `just demo-screenshots` shows a visible
  change worth updating. Verified by: Demo tests are green.
- [x] 10. **Docs.**
  - `docs/rendering/particles-3d.md`: a `SimulationTarget` row in the node table; `GetParticles`; headless behaviour per
    target; *Random numbers* rewritten for per-particle streams; curves through 256-entry tables; the new tests.
  - `AGENTS.md`'s particles line: `ParticleCurveTables`, `ParticleSimulationTarget`.
  - The proposal stays as accepted. Its task-list tick for phase 1 goes in at ship.

  Verified by: `just workflow-check` and `just docs-build`.
- [x] 11. **Gates and ship** through `mf-ship`: `just build`, the Release build with `-warnaserror
  -p:CompileShaders=false`, `just test`, `just test-render`, `just format-check`, `just shaders-check` (no shader
  changes expected) and `just workflow-check`. Then one push, the CI goldens, and the PR with its State changes. No
  milestone row changes in this PR (the state sync adds the row). Verified by: every gate's output is read, and CI's
  `ci-success` is green.

## Done when

- [x] `ParticleSimulation3D` has no emitter-wide random stream. `ParticlesDependOnlyOnSeedSlotAndCycle` passes.
- [x] Neither `ParticleSimulation3D` nor `ParticleInstances` calls `Curve.Sample` or `Gradient.Sample` per particle:
  `grep -n "\.Sample(" MainframeEngine/Src/Scene/Particles MainframeEngine/Src/Rendering/Particles` lists only
  `ParticleCurveTables`.
- [x] `GpuParticles3D.SimulationTarget` exists, defaults to `Gpu`, and round-trips through a scene.
- [x] Under `HeadlessHost`, a `Cpu` emitter simulates and a `Gpu` emitter allocates nothing.
- [x] `GetParticles` works on `Cpu` and throws on `Gpu`, and allocates nothing.
- [x] The `particles-campfire` and `particles-rain` goldens are re-recorded on moltenvk and lavapipe, and inspected.
- [ ] All the gates above pass locally, and `ci-success` is green on the PR.

## Open questions

- None open. The owner accepted the proposal's recommendations on 2026-12-19.
