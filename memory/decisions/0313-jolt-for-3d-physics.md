# ADR 0313 — 3D physics moves from Jitter2 to Jolt, through an engine-owned shim

- **Date:** 2026-12-21
- **Status:** accepted
- **Docs:** docs/design/future/jolt-physics.md, docs/design/future/ecs-migration.md (phase 5), docs/design/physics.md,
  docs/design/physics-joints.md, docs/design/natives.md

## Context

The owner wants 2.0 to scale to large, complex games: thousands of moving bodies, crowds of characters, many active
ragdolls for hit reactions, and streamed worlds. 3D physics is Jitter2 2.15.1 (pure C#). It runs its own worker pool
beside the engine's `Jobs`, has no height field, character controller or ragdoll stack of its own, and needs engine
workarounds (`SphereContactFilter`, PD springs, engine-written 6-DOF and pose-drive constraints, muted EPA warnings).
The owner prefers owning code over third-party packages, and 2.0 already changes physics behaviour slightly (ECS bodies
and bulk sync), so a solver change costs games no extra upgrade.

## Decision

- **3D physics moves to Jolt Physics** (MIT, C++), as a submodule in `Native/Jolt` at a pinned release tag.
- **An engine-owned C ABI, `mfjolt`**, built and shipped like `mfmeshopt` and `mfrmlui`: bulk calls (targets, poses,
  rays, events for N bodies per call), blittable structs, `[LibraryImport]`, nothing on the managed heap per step.
  Layer filters and contact listeners are C++ in the shim; no managed code runs inside a step. Jolt's jobs run on the
  engine's `Jobs` workers through one `[UnmanagedCallersOnly]` function pointer.
- **The node API stays.** Bodies, shapes, areas, joints, ragdolls, `MoveAndSlide` and `PhysicsDirectSpaceState3D` keep
  their members; only `PhysicsSpace3D` and the code under it change. Every Jolt call stays in `Src/Physics`.
- **Phases J0–J5**, built behind a Debug-only `physics.3d.backend` switch; the default flips and Jitter2 is deleted in
  ECS phase 5.
- **J0 is a comparison, not a gate**: Jitter2 and Jolt on the M5, side by side, shown to the owner. A missed target
  becomes tuning work.
- **Single precision with origin shifting.** Worlds of any size stream through cell plus offset coordinates; the roughly
  8 km limit applies per physics simulation. Double precision waits for a multiplayer server that needs it.
- **2D stays on Box2D.NET** in 2.0.
- **G1g.3 ships on Jitter2 in 1.3**, with tests that assert outcomes, not exact poses, so they port to Jolt unchanged.

## Ruled out

- **JoltPhysicsSharp** (NuGet, over joltc): one managed object and one call per native object, managed callbacks on
  worker threads, its own thread pool and fixed build flags. Fastest to start, but it owns none of the things the ECS
  physics edge needs.
- **joltc as a submodule with our own C# declarations**: still a per-object API; bulk sync would be a fork of it.
- **Staying on Jitter2 and tuning it**: no height field, character controller, ragdoll stack, cross-platform determinism
  or double precision, and a second thread pool.
- **A go/no-go benchmark gate**: the owner wants Jolt regardless and asked to see the comparison instead.

## Consequences

- One native library more to build per platform (`natives.yml`, universal macOS dylib) and to debug; one NuGet
  package fewer (Jitter2).
- Games keep their code but retune: solvers settle, bounce and drive differently. The `physics` and `physics-joints`
  render goldens are re-recorded once, in J5. The 2.0 upgrade check compares physics-driven values with tolerances.
- `project.mfproj` 3D physics settings migrate (`solverIterations`, `relaxationIterations` to Jolt steps;
  `multiThreaded`, `deterministic` removed).
- The engine-written Jitter2 constraints (`SixDof*`, `SoftRow`, probably `PoseDrive`), `SphereContactFilter` and
  `JitterLogMute` are deleted in J5.
