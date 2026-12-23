# Proposal: Move 3D physics from Jitter2 to Jolt

**Status:** accepted (2026-12-21). The owner made the five decisions in
[Risks, decisions and open questions](#risks-decisions-and-open-questions) and the world-size decision;
[ADR 0313](../../memory/decisions/0313-jolt-for-3d-physics.md) records them.
**Milestone:** "Jolt: 3D physics" on GitHub, one issue per phase (J0–J5).
**Pulled by:** the owner's direction for 2.0 (large, complex games) and the ECS migration's physics edge (phase 5).
**Related:** [Physics](../physics/physics.md), [Physics joints and ragdolls](../physics/physics-joints.md), [Jobs](../engine/jobs.md),
[Native libraries](../export/natives.md), [ECS migration](ecs-migration.md), [Procedural animation](procedural-animation.md).

## Problem

2.0 is meant for large, complex games: thousands of moving bodies, crowds of characters, many active ragdolls for hit
reactions, and streamed worlds. 3D physics is Jitter2, a pure C# library. It runs its own worker pool beside the
engine's `Jobs`, has no height field, character controller or ragdoll stack of its own, is reproducible only on one
machine and build, and needs engine-written workarounds (sphere contacts, PD springs, 6-DOF and pose-drive
constraints). Each of those is a limit a large game hits, and 2.0 already changes physics behaviour slightly (ECS
bodies and bulk sync), so it is the one release where changing the solver costs games no extra upgrade.

## Summary and recommendation

Replace Jitter2 with Jolt Physics for 3D in 2.0, through an engine-owned native shim (`mfjolt`) and not a third-party C# wrapper, and flip the default inside ECS phase 5. Box2D.NET stays for 2D. The move is decided; J0 benchmarks Jitter2 against Jolt on the M5 so the gains are measured and visible, and any target Jolt misses becomes tuning work, not a reason to stop.

- **Why now.** 2.0 already breaks physics behaviour slightly (ECS bodies, bulk sync), so it is the one release where a solver change costs no extra upgrade pain. Jolt brings multi-core scaling, a real ragdoll and character stack, height fields, cross-platform determinism and double precision, which large games need and Jitter2 lacks.
- **Why a shim.** The engine already owns five native shims built the same way (`mfrmlui`, `mfsvg`, `mfmeshopt`, `mfbcn`, ENet). An own C ABI can be bulk-first (sync N bodies in one call), 0 B on the managed side, NativeAOT-clean and on the engine’s own job workers. A general wrapper is per-object and owns none of that.
- **What it costs.** About 10–13 agent-weeks in six phases (J0–J5). The Godot-style node API stays as it is; games change only tuning numbers.
- **What it does not touch.** Navigation, the `PhysicsDirectSpaceState3D` query API, `CharacterBody3D.MoveAndSlide` semantics, scene files, and G1g.3, which ships on Jitter2 in 1.3 as planned.

## Audit: 3D physics today

The audit read `main` at `fe3f357` (2026-12-21), `docs/physics/physics.md`, `physics-joints.md`, `jobs.md`, `natives.md` and the M5 baseline in `Tests/MainframeEngine.Benchmarks/baseline.json`. Every Jitter2 call already sits inside `Src/Physics`, so the swap is contained.

| Area | Today | What a swap must keep |
| --- | --- | --- |
| Library | Jitter2 2.15.1, pure C#, MIT, pinned exactly (API changes between minors) | One library behind `PhysicsSpace3D` |
| Code size | `Src/Physics/3D` + `Ragdoll`: 8,636 lines; 208 physics tests (2D and 3D); 5 test files name Jitter2 | The node API and the tests as acceptance tests |
| Bodies | Static, rigid (dynamic/kinematic, freeze modes), character, area; one Jitter2 `World` per `World3D` | Godot semantics, layer OR rule (ADR 0021), areas detect areas (ADR 0198) |
| Shapes | Box, sphere, capsule, cylinder, convex, concave; height map is a triangle mesh; no compound type (several shapes per body) | Same resources, scale baked in |
| Workarounds | `SphereContactFilter` (ADR 0134), PD springs for hinge/slider/distance, `JitterLogMute` for EPA warnings, 1 cm allowed penetration, few-mm sweeps (1 cm `SafeMargin`) | These go away or become settings |
| Joints | Six Jitter2 joint types plus engine-written constraints: `SixDofLinear/Angular` + drives (ADR 0234), `PoseDrive` (ADR 0235) | Limits, motors, springs, breaking, debug draw |
| Ragdolls | `Ragdoll3D` (parts, drives, partial simulation, ADR 0311), `PhysicalBone3D`/`PhysicalBoneSimulator3D`, active ragdolls need 2 substeps | The API G1g.3 builds on |
| Character | Engine-owned `MoveAndSlide` on Jitter2 EPA, `SweepCast`, recovery, snap, settle, platforms (ADR 0128) | Godot’s semantics; no step climbing yet |
| Threads | Jitter2’s own process-wide pool when `MultiThreaded`; competes with the engine’s `Jobs` workers (jobs.md) | One pool |
| Terrain | One static trimesh body per chunk from LOD 0 triangles; Forest’s 524k triangles cost about 2.1 s in the first step | Rays agree with `Terrain3D.Raycast` |
| Navigation | Never calls Jitter2: bakes go through `PhysicsDirectSpaceState3D`; `ProceduralLocomotion3D` ray-casts the same way | Unchanged query API |
| Determinism | Island solver on one thread, same machine and build only (ADR 0020); render goldens `physics`, `physics-joints` rely on it | A deterministic test mode |
| M5 numbers | 1k awake boxes step 0.28 ms, 0 B; 10k raycasts 1.0 ms; 50 rigid ragdolls (500 joints) 0.6 ms, one thread | The baseline the gate compares against |

2D is Box2D.NET 3.1.654 (pure C#, single-threaded, about 350 B allocated per step inside the library, ADR 0023). It is out of scope here: no 2D game needs more today, and Box2D v3’s C library could follow the same shim pattern later if one does.

## Why Jolt, and what it does not fix

Jolt is the strongest open 3D physics engine for games: MIT, C++17, shipped in Horizon Forbidden West and Death Stranding 2, and the default 3D physics for new Godot projects since Godot 4.6. Godot’s own integration maps the same node model this engine copies, which de-risks the semantics.

| Need for large games | Jitter2 today | Jolt |
| --- | --- | --- |
| Many bodies on many cores | Own pool, scales modestly; managed code | Built for multi-core: parallel broadphase, islands split for large piles, background body adds; job system is pluggable |
| Active ragdolls, hit reactions | Engine-written `PoseDrive`, 2 substeps | `Ragdoll` with skeleton mapping, motors driven to a pose, soft and hard keying, constraint priorities (5.5) |
| Characters | Engine-written `MoveAndSlide`, no step climbing | `CharacterVirtual` with stair walking, slopes, moving ground, character-vs-character |
| Terrain | Trimesh per chunk, 2.1 s to build Forest’s | `HeightFieldShape` and a fast `MeshShape` build, shapes created on any thread |
| Large worlds | Float only | Optional double precision (`JPH_DOUBLE_PRECISION`) |
| Networking, replays | Reproducible on one machine and build | Deterministic across Windows, Linux and macOS with the same build; state save and restore for rollback |
| Later features | None | Vehicles, soft bodies, buoyancy, mutable compounds, sensors |

**What it does not fix.** Render culling, transforms and the frame pipeline are the bigger costs in a large scene (the scaling doc). Physics today is small next to them: 0.28 ms for 1k boxes. Jolt pays off once a game has thousands of moving bodies, dozens of active ragdolls, crowds of characters, or a world past a few kilometres. It also adds a native library to debug, and every behaviour changes a little, so games retune.

## Bindings: an own shim, not a wrapper

Jolt is C++ with no C API, so something has to sit between it and C#. Three options; the own shim wins on every axis that matters for this engine except time to first step.

|  | JoltPhysicsSharp (NuGet) | joltc as a submodule, own C# | Own shim `mfjolt` |
| --- | --- | --- | --- |
| What it is | amerkoleci’s C# wrapper over his joltc C API; 2.30.0 (2026-11-29), net10/net11, MIT, about 158k downloads; natives in `JoltPhysics.Native` 1.4.0 | The same C API, built by our `natives.yml`, with our own `[LibraryImport]` declarations | A C ABI written for the engine (like `mfrmlui`, `mfmeshopt`) over Jolt as a submodule |
| Call shape | One managed object per body, shape, constraint; one call per property | One call per property | Bulk: sync N bodies, cast N rays, drain events, one call each |
| Managed allocation | Wrapper objects per native object; per-call behaviour of queries and callbacks unverified | Ours to control | 0 B per step by design (blittable spans) |
| Threads | Jolt’s own thread pool | Jolt’s own pool unless we add one | Jolt jobs on the engine’s `Jobs` workers |
| Layer filter, contact listener | Managed callbacks from worker threads | Managed callbacks | C++ in the shim; no managed code inside the step |
| Build flags (double precision, determinism, asserts) | Fixed by the package | Ours | Ours |
| NativeAOT, trimming | Not stated on the package; needs checking | Ours | Ours, same rules as the other shims |
| Jolt upgrades | Wait for two upstreams | Wait for joltc | Ours, at our pace |
| New dependency | Two NuGet packages | A submodule | A submodule (Jolt itself) |
| Effort to first step | Days | 1–2 weeks | 1–2 weeks for the J0 subset; about 4k lines of C++ and C# when complete |

**Recommendation: `mfjolt`.** It is the same choice the engine made for RmlUi, meshoptimizer and bc7enc, it removes a NuGet package (Jitter2) without adding one, and the bulk ABI is what ECS phase 5 needs anyway (“no per-entity managed calls in hot loops”). JoltPhysicsSharp and joltc stay useful as references for how to wrap each Jolt type.

## The mfjolt shim

`Native/Jolt` follows `docs/export/natives.md`: Jolt as a submodule at a release tag, `include/mfjolt.h` as the ABI contract, `shim/` in C++, export lists, `tests/mfjolt_smoke`, `natives.lock` provenance, binaries in `MainframeEngine/runtimes/<rid>/native`. The managed side is `Src/Physics/3D/Jolt/` with `[LibraryImport("mfjolt")]`, `mfjolt_abi_version()` checked at load, and nothing outside `Src/Physics` calls it.

**ABI rules**

- Handles are `uint` body ids (Jolt’s `BodyID`) and opaque pointers for worlds, shapes and constraints. No C++ type crosses the boundary.
- Every struct is blittable and sized in the header; spans are pointer plus count. No strings except the debug name and log callback.
- A position type `mf_real3` is `float` today; a double-precision build is a rebuild, not a new ABI.
- Errors are return codes; Jolt asserts are on in the Debug native build only.

**One fixed step**

1. `mfjolt_set_targets(world, ids, poses, velocities, n)`: kinematic targets, user moves and teleports, one call.
2. `mfjolt_set_body_params(world, changes, n)`: mass, damping, gravity factor, layers, motion type, only for bodies that changed.
3. `mfjolt_set_drive_targets(world, drives, n)`: ragdoll and joint motor targets.
4. `mfjolt_step(world, dt, substeps)`: Jolt’s `PhysicsSystem::Update` on the engine’s job system.
5. `mfjolt_read_poses(world, ids, out_poses, n)` for active bodies only (Jolt’s active body list), and `mfjolt_drain_events(world, buffer)` for contacts, sensor overlaps and sleep changes.

The engine keeps its overlap diffing, signal order and main-thread dispatch (ADR 0022); only where the raw contacts come from changes.

**As built in J0** ([ADR 0341](../../memory/decisions/0341-mfjolt-native-shim.md)): the next two paragraphs differ from this plan. The object layer is
the number of a (layer, mask) pair in a table, and the engine's workers stay in the library for a whole step, so no job crosses the boundary.

**Layers.** Jolt 5.7 widened `ObjectLayer` to 64 bits, so each body’s layer and mask fit in it (`layer | mask << 32`). A C++ `ObjectLayerPairFilter` applies the Godot OR rule and the area rules, and a small broadphase layer table keeps static, moving and sensor bodies in separate trees. No managed callback runs inside the step. Exclusion groups (ragdoll parts, joints with collision off) become Jolt `GroupFilterTable`s.

**Contacts.** The shim’s `ContactListener` runs on worker threads and writes into per-thread fixed buffers that the drain call merges. A full buffer drops events and counts them, like `DebugLines.DroppedLines`.

**Threads.** The shim implements Jolt’s `JobSystemWithBarrier`. Each Jolt job is handed to the engine’s `Jobs` workers through one unmanaged function pointer (`[UnmanagedCallersOnly]`), and the worker calls back into `mfjolt_run_job`. That gives one pool, the profiler’s per-worker lanes, and the scaling doc’s `Frame` lane. Jolt jobs are coarse (tens per step), so one native-managed-native hop per job is cheap. J0 measures it against Jolt’s own `JobSystemThreadPool`; if the hop costs more than 5% on the M5, the shim keeps Jolt’s pool and caps `Jobs.WorkerCount` while it steps.

**Memory.** Jolt’s `TempAllocatorImpl` (one block per world, sized from settings) and its own allocator hooks; nothing on the managed heap per step. Native memory in use is a profiler counter (`EngineCounters`).

## Feature map

Every feature the engine exposes has a Jolt home. Most get simpler; three need care (marked).

| Engine feature | On Jolt | Change for games |
| --- | --- | --- |
| Static, rigid, kinematic bodies, freeze modes | `EMotionType` Static, Dynamic, Kinematic; `SetMotionType` keeps contacts and constraints | None |
| Several `CollisionShape3D` children | `StaticCompoundShape` (rebuilt on change), `MutableCompoundShape` for bodies whose shapes move | None |
| Box, sphere, capsule, cylinder, convex | Native shapes; convex via `ConvexHullShape`; scale via `ScaledShape`, offsets via `RotatedTranslatedShape` | None |
| `ConcavePolygonShape3D`, terrain chunks | `MeshShape`, built on a background job when a terrain chunk enters | Faster load |
| `HeightMapShape3D` | `HeightFieldShape` (finally a real height field) | Less memory |
| `Area3D` (care) | Sensor bodies (`SetIsSensor`); kinematic sensors also detect static bodies via `SetCollideKinematicVsNonDynamic`. Areas detecting areas stay the engine’s own pass if sensors cannot pair with sensors | None; J2 checks ADR 0198 holds |
| Layers and masks | 64-bit `ObjectLayer` plus the C++ pair filter (above) | None |
| `RayCast`, `ShapeCast`, `IntersectShape`, `IntersectPoint` | `NarrowPhaseQuery` cast ray, cast shape, collide shape, collide point; a batched `mfjolt_cast_rays` for many | None; sub-millimetre sweeps |
| Pin, hinge, slider, cone-twist, distance, weld | `PointConstraint`, `HingeConstraint`, `SliderConstraint`, `SwingTwistConstraint`, `DistanceConstraint`, `FixedConstraint`; springs and motors are native, so the engine’s PD springs go | Spring feel retuned |
| `Generic6DofJoint3D` (care) | `SixDOFConstraint` with per-axis limits, motors and springs; the engine’s `SixDof*` constraints (ADR 0234) are deleted | Limits within a degree of today; tests say how close |
| Breaking | `GetTotalLambda*` read after the step | None |
| `CharacterBody3D.MoveAndSlide` (care) | Kept as the engine’s algorithm, rewritten on Jolt’s `CastShape` and `CollideShape` with penetration depth, as Godot keeps `move_and_slide` on its Jolt module’s motion tests. `SafeMargin` default can drop from 1 cm to 1 mm | Resting height 9 mm lower; tests updated |
| Stair climbing, crowds of characters | New opt-in `CharacterBody3D.Controller = Virtual` backed by `CharacterVirtual` and `CharacterVsCharacterCollisionSimple`, after J3 | New feature |
| Interpolation, signals, disabled nodes, removal rules | Unchanged engine code over the new raw data | None |
| Debug draw | The engine draws shapes from resources as today; Jolt’s `DebugRenderer` is not compiled in | None |
| Settings | `SolverIterations` → velocity steps, `RelaxationIterations` → position steps, `MultiThreaded` and `Deterministic` go (Jolt is always deterministic), `SubstepCount` → collision steps | `mfe upgrade` rewrites `project.mfproj` |

Removed with Jitter2: `SphereContactFilter`, `JitterLogMute`, `JitterMath`, the PD spring code, `Constraints/SixDof*`, `SoftRow`, and probably `PoseDrive` (next section).

## Ragdolls and G1g.3 hit reactions

G1g.3 ships in 1.3 on Jitter2, as planned; nothing here delays it. The Jolt work keeps its API and turns its tests into the acceptance bar for the new backend.

- **API stays.** `Ragdoll3D` (parts, `StartSimulation(parts)`, `DriveStrength`, `HoldStrength`, `ApplyImpulse`), `PhysicalBone3D`, `PhysicalBoneSimulator3D` (`Influence`, drives, holds, `GetDriveErrorDegrees`, `GetHoldError`) and ADR 0311’s node-write targets keep their members and defaults.
- **Drives move into Jolt.** A local drive becomes a `SwingTwistConstraint` (or `SixDOFConstraint` for hinged knees) with motors in position mode, `MotorSettings` frequency and damping from the same `DriveFrequency`, `DriveDampingRatio`, `DriveMaxTorque`. A hold becomes a `SixDOFConstraint` to the world whose position motors chase a target moved each step, or Jolt’s soft keying (`Ragdoll::DriveToPoseUsingMotors` plus velocity targets). J4 picks whichever matches today’s tests; `PoseDrive` is deleted if either does.
- **Skeleton ragdolls** can use Jolt’s own `Ragdoll`/`RagdollSettings` with `SkeletonMapper` for `PhysicalBoneSimulator3D`, which adds `CalculateConstraintPriorities` (5.5) so a spine solves before the hands. `Ragdoll3D` (box-limbed node rigs like MOTH’s robots) stays as bodies plus constraints.
- **Substeps.** Active ragdolls need 2 substeps on Jitter2. On Jolt ragdoll bodies get more solver steps of their own (`mNumVelocityStepsOverride`, `mNumPositionStepsOverride`) instead of substepping the whole world, which is cheaper with many ragdolls in view.
- **Tests written to port.** G1g.3’s scenarios should assert outcomes (“a 400 N·s shove fells it and `Fallen` fires”, “a knee hit drops it onto that leg and it recovers within 1.5 s”), not exact poses, so they run unchanged on both backends. That is the one ask of G1g.3 from this doc.
- **Budget.** Today 50 rigid ragdolls (500 joints) step in 0.6 ms on one thread. The comparison below targets 200 active ragdolls in 2 ms with all workers, which is what crowd fights in a large game need.

## Platforms: macOS, NativeAOT, CI

Nothing new in kind: `mfjolt` ships exactly like `mfmeshopt`.

- **macOS (the target).** One universal `libmfjolt.dylib` (arm64 + x86_64) in `osx-arm64` and `osx-x64`, built by `natives.yml` with `-arch arm64 -arch x86_64`. The arm64 slice uses NEON; the x86_64 slice is built for SSE4.2 without AVX2 so any Intel Mac runs it. Jolt is CPU-only here: its 5.6 GPU compute interface (Metal, Vulkan) is not compiled in, so MoltenVK is not involved.
- **Windows and Linux.** `win-x64` with MSVC, `linux-x64` (and `linux-arm64` where the other shims ship it) with Clang. x64 slices target AVX2 only if J0 shows a gain and the release notes accept dropping pre-2013 CPUs; the default is SSE4.2.
- **Determinism across platforms.** Built with `JPH_CROSS_PLATFORM_DETERMINISTIC` and identical flags on every platform, so the same inputs give the same results on Mac, Windows and Linux. J0 measures its cost; if it is above 10%, it becomes a project setting for networked games only, which means a second binary.
- **NativeAOT.** `[LibraryImport]` with blittable types and `[UnmanagedCallersOnly]` function pointers is AOT- and trim-clean, which the engine’s `.editorconfig` enforces as errors. The NativeAOT export loads the dylib beside the executable like the other shims; static linking (`DirectPInvoke` plus `NativeLibrary`) is a later option, not needed for 2.0.
- **Sizes.** Jolt adds roughly 2–4 MB per platform to the package (to be measured in J0), next to `mfrmlui`’s FreeType and RmlUi.
- **CI.** `natives.yml` builds and runs `mfjolt_smoke` per platform; `ci.yml`’s three OS jobs run the physics unit tests on the committed binaries; lavapipe render tests cover the physics goldens. Debug builds of the shim (asserts on) are a local option, as for the other shims.
- **Licences.** Jolt is MIT; its `LICENSE` goes in `Native/Jolt/NOTICE.md` and the package’s third-party notices.

## Plan: J0 to J5 alongside the ECS phases

The default flips in ECS phase 5, as asked, but the backend is built earlier behind `PhysicsSpace3D`, so phase 5 is a switch and a bulk-sync rewrite, not a new physics engine on top of a new ECS. Until J5, a Debug-only project setting `physics.3d.backend: "jitter" | "jolt"` picks the backend, so both run the same tests side by side.

| Phase | Runs alongside | Delivers | Exit gate | Size (agent-weeks) |
| --- | --- | --- | --- | --- |
| J0 Spike and comparison | ECS phase 0 (it shares the Jobs v2 pool measurement) | `Native/Jolt` submodule, minimal `mfjolt` (world, box/sphere/mesh bodies, step, rays, poses), job system on `Jobs`, the scale benchmarks on both backends | The M5 comparison below, shown to the owner | 2 |
| J1 Bodies and queries | ECS phases 1–2 | Every shape, body type, freeze mode, layers, sensors, all queries, interpolation, signals; backend switch | All `Physics3DTests` pass on Jolt, except listed tolerance changes | 2–3 |
| J2 Areas, terrain, character | ECS phases 2–3 | Areas (incl. area-area, ADR 0198), terrain `MeshShape` on jobs, `HeightFieldShape`, `MoveAndSlide` on Jolt queries | Character tests and terrain rays pass; Forest terrain builds in under 0.5 s | 2 |
| J3 Joints | ECS phase 3 | Six joint types, `Generic6DofJoint3D` on `SixDOFConstraint`, native springs and motors, breaking | `Joints3DTests`, `SixDofConstraintTests` pass with stated tolerances | 1–2 |
| J4 Ragdolls | ECS phase 3–4, after G1g.3 has shipped in 1.3 | `Ragdoll3D` and `PhysicalBoneSimulator3D` drives on Jolt motors or `Ragdoll`; G1g.3 reaction tests | G1g.3’s outcome tests pass on Jolt; 200 active ragdolls target | 2 |
| J5 Flip and remove | ECS phase 5 (physics edge) | Bulk sync from components through `mfjolt_set_targets`/`read_poses`; Jolt default; Jitter2 package and its code deleted; goldens re-recorded and reviewed; docs and ADR | Comparison re-run on the M5; Demo and showcase play-checked | 1–2 |

Total about 10–13 agent-weeks, spread so no phase blocks an ECS phase. J0’s comparison does not stop the move: a scale case where Jolt trails Jitter2 becomes a tuning item for J1–J5.

## Benchmark comparison on the M5

J0 runs both backends through the same `PhysicsSpace3D` code on the owner’s M5 MacBook Pro, Release, with all job workers and again with 3 workers (the scaling doc’s rule, because 6 of the 10 cores are efficiency cores). Jitter2 runs with its pool and single-threaded; the better of the two is the baseline.

| Benchmark | Jitter2 today | Jolt target |
| --- | --- | --- |
| `Step1kRigidBodies3D` (1k awake boxes) | 0.28 ms, 0 B | ≤ 0.28 ms (no slower: the P/Invoke edge must not cost at small scale) |
| `Raycast10k3D`, batched call | 1.0 ms, 0 B | ≤ 0.5 ms |
| New `Step10kPile3D` (10k mixed shapes falling on a mesh) | measure in J0 | ≥ 2× faster than Jitter2 |
| New `Step100kStatic5kDynamic3D` (a city: 100k static, 5k moving) | measure in J0 | ≥ 2× faster; static bodies cost nothing per step |
| `JointBenchmarks` 50 ragdolls / new 200 active ragdolls | 0.6 ms (50, one thread) | 200 active ragdolls ≤ 2 ms |
| New `MoveAndSlide1kCharacters3D` | measure in J0 | ≥ 1.5× faster |
| Forest terrain collision build (524k triangles) | about 2.1 s first step | ≤ 0.5 s, off the main thread |
| Managed allocation per step, every case | 0 B | 0 B |
| Determinism: 600 steps, 0, 1 and 9 workers, then Mac vs Linux CI | same machine and build only | Identical state hashes in all runs |

**A comparison, not a gate (owner, 2026-12-21).** The move to Jolt is decided. J0 runs every case above on both backends and publishes the numbers side by side for the owner: a table and a chart per case, all workers and 3 workers, plus a short screen recording of the 10k pile and 200 ragdolls on each. A target Jolt misses becomes a tuning item for J1–J5, not a reason to stay on Jitter2. The comparison is re-run at J5 before the default flips. Per the scaling doc, the BenchmarkDotNet harness may not run on the .NET 11 SDK; J0 uses whatever harness the scaling plan’s first step fixes or replaces, and records the numbers in `baseline.json` from the M5 only.

## Fit with the ECS, scaling and upgrade docs

Jolt changes four lines in the other three docs; nothing in them blocks it.

| Doc | What it says today | Change with Jolt |
| --- | --- | --- |
| [ECS migration](ecs-migration.md) | Non-goal: “Replacing Jitter2, Box2D.NET…”; phase 5 syncs into Jitter2; a `Managed<T>` side table holds “a Jitter2 body” | Non-goal narrowed to 2D; phase 5 syncs into Jolt through `mfjolt` (body ids are plain `uint`s in a component, so no managed side table for physics) |
| Scaling (proposal, not yet in the repo) | Jobs v2 measures “Jitter2’s pool against ours”; physics re-centres by moving bodies past a rebase threshold; physics keeps its own spatial tree | J0 runs Jolt’s jobs on the shared pool; decided: single precision with origin shifting, about 8 km per physics simulation, worlds of any size through cells; double precision only when a multiplayer server needs it; Jolt’s broadphase remains the physics index |
| Upgrade path (proposal, not yet in the repo) | `mfe upgrade --verify` expects a 1.x game to behave the same on 2.0 | Physics-driven values cannot match bit for bit across solvers. Verify compares them with tolerances and outcomes (stack stands, character arrives, ragdoll falls), and the guide gets an MF2xxx entry: “3D physics is Jolt; retune these settings” |
| Upgrade path, file formats | `project.mfproj` migrations | A settings migration: iterations to Jolt steps, `multiThreaded` and `deterministic` removed with a warning; scenes and shape resources unchanged |

The ECS doc’s open question on rollback determinism gets a better answer with Jolt: cross-platform determinism and state save and restore exist, so rollback becomes a game choice, not an engine rewrite.

## Scenarios

- Given 10,000 mixed shapes falling onto a triangle mesh, when one fixed step runs on the M5 with all workers, then
  both backends report their step time side by side and the Jolt step allocates 0 B. Benchmark:
  `PhysicsBenchmarks.Step10kPile3D`.
- Given two bodies whose layers and masks overlap one way only, when they touch, then they collide on Jolt as on
  Jitter2 (the OR rule, ADR 0021). Test: the existing layer tests in `Physics3DTests`, run on both backends.
- Given a `CharacterBody3D` walking up a 30° slope and stopping, when `MoveAndSlide` runs on Jolt, then it neither
  slides down nor launches, as today. Test: the existing `MoveAndSlide` tests, run on both backends.
- Given an active ragdoll standing on its drives, when a 400 N·s shove hits its chest, then it falls into a passive
  ragdoll and `Fallen` fires on both backends. Test: G1g.3's outcome tests.
- Given the same scene and inputs, when 600 steps run with 0, 1 and 9 workers on macOS and on Linux CI, then the final
  state hashes are identical. Test: `JoltIsDeterministicAcrossWorkersAndPlatforms`.
- Given a game published with NativeAOT, when it runs headless for 600 frames with 3D bodies, then the build has no
  trim or AOT warnings and `mfjolt` loads. CI: the template's NativeAOT smoke.
- Given a 1.x `project.mfproj` with `solverIterations` and `multiThreaded`, when `mfe upgrade` runs, then the 3D
  physics settings are rewritten to Jolt's and the removed ones are reported.

## Risks, decisions and open questions

The biggest risk is that games feel different: every solver settles, bounces and drives a little differently, so MOTH’s ragdolls and any tuned joint need a retune pass. The backend switch, outcome-based tests and the play-check in J5 contain it.

| Risk | Mitigation |
| --- | --- |
| A native crash is harder to debug than a C# exception | Debug shim build with Jolt asserts; argument checks in the shim before Jolt’s asserts (as `mfmeshopt` does); crash reports already symbolicate native frames (G15) |
| Gains smaller than expected on the M5 | J0’s comparison shows it before port work; the shim’s bulk calls and job hop are the first things tuned |
| Native-to-managed job hop costs more than it saves | Fallback to Jolt’s own pool with `Jobs.WorkerCount` capped during the step |
| Godot semantics drift (layer OR rule, area-area, freeze keeping contacts) | Existing 208 physics tests run on both backends from J1; Godot’s Jolt module as a reference for each rule |
| Jolt API changes between minors (5.7 removed a setting) | Pinned submodule tag; upgrades are their own PRs with the full gate |
| Two backends live for months | Debug-only switch, removed in J5; `AGENTS.md` names the default at each phase |
| Render goldens change | `physics` and `physics-joints` goldens re-recorded once in J5 and reviewed; the ECS rule “goldens identical” is waived for those two scenes only |

**Decisions (all made by the owner, 2026-12-21)**

- [x] Jolt for 3D in 2.0, with J0 as a Jitter2-vs-Jolt comparison on the M5 (not a gate): approved.
- [x] An own shim (`mfjolt`) over JoltPhysicsSharp: approved.
- [x] The default lands in ECS phase 5, with J0–J4 built earlier behind a Debug-only switch: approved.
- [x] Box2D.NET stays for 2D in 2.0: approved.
- [x] G1g.3 writes outcome-based tests (no other change to it): approved.

**Open questions**

- **Decided (owner, 2026-12-21): world size.** Streamed worlds of any size use cell plus offset coordinates. `mfjolt` stays single precision with origin shifting, so the roughly 8 km limit applies to each physics simulation, not to the world. Double precision waits until a multiplayer server needs one simulation larger than that.
- Does any game need networked rollback soon? If yes, cross-platform determinism stays on regardless of its cost.
- Should `CharacterBody3D` gain the `CharacterVirtual` mode (stairs, crowds) in 2.0, or only when a game asks (ADR 0290)?
- Do vehicles or soft bodies matter to a planned game? Jolt has both; nothing here exposes them until one does.

**Next step.** J0 starts alongside ECS phase 0. Each phase is a GitHub issue under the "Jolt: 3D physics" milestone, linking this doc.

## Sources

Fetched 2026-12-21 unless noted.

- [Jolt Physics README](https://cdn.jsdelivr.net/gh/jrouwe/joltphysics@master/README.md): features, platforms, licence, shipped titles
- [Jolt release notes](https://raw.githubusercontent.com/jrouwe/JoltPhysics/master/Docs/ReleaseNotes.md): 5.5 constraint priorities, 5.6 GPU compute and shared-library option, 5.7 64-bit `ObjectLayer` and always-on determinism
- [Jolt performance test](https://raw.githubusercontent.com/jrouwe/JoltPhysics/master/Docs/PerformanceTest.md): the ragdoll and pile scenes the J0 benchmarks borrow
- [JoltPhysicsSharp on NuGet](https://packages.nuget.org/packages/JoltPhysicsSharp/): 2.30.0, net10/net11, MIT, via joltc
- [JoltPhysics.Native on NuGet](https://www.nuget.org/packages/JoltPhysics.Native/): 1.4.0, the joltc binaries
- [Godot 4.6 release](https://godotengine.org/releases/4.6/): Jolt as the default for new 3D projects
- Engine sources at `fe3f357`: `docs/physics/physics.md`, `physics-joints.md`, `jobs.md`, `natives.md`, `future/procedural-animation.md`, `Src/Physics/`, `Tests/MainframeEngine.Benchmarks/baseline.json` (M5, 2026-12-15); the [ECS proposal](ecs-migration.md)
