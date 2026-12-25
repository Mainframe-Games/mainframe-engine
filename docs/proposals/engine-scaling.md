# Proposal: Scaling the engine beyond the ECS (jobs, GPU scene, spatial index, streaming, pipelined frame)

**Status:** proposed (2026-12-21). Accepted so far: world streaming in cells, frustum culling and occlusion culling are
2.0 scope, and worlds of any size use cell plus offset coordinates ([ADR
0318](../../memory/decisions/0318-streamed-worlds-and-culling-in-2-0.md)). The other decisions in [Risks, decisions
and open questions](#risks-decisions-and-open-questions) are open.
**Built:** S1 to S3 with the ECS, S8 ([What is near a place](../engine/nearby-entities.md)).
**Milestone:** "Scaling: streaming, culling and the frame" on GitHub, one issue per step (S0–S10).
**Pulled by:** the owner's direction for 2.0 (large, complex games at maximum performance, in C#, in engine-owned code)
and the Crowd game's 1M citizens ([#242](https://github.com/Mainframe-Games/mainframe-engine/issues/242)).
**Related:** [ECS migration](ecs-migration.md), [Moving 3D physics
to Jolt](jolt-physics.md), [Jobs](../engine/jobs.md),
[Compute](../shaders/compute.md), [GPU-driven rendering](gpu-driven-rendering.md), [Speed and image
quality](speed-and-image-quality.md), [Texture streaming](../proposals/texture-streaming.md), [Networking](../networking/networking.md).

## Problem

The ECS migration fixes how per-entity data is stored. A large game still does not run fast on it alone: the job system
cannot express a frame of systems, every ordinary mesh is culled one node at a time on the CPU, nothing hides what is
behind a wall, a world loads whole or not at all, positions lose precision a few kilometres from the origin, and the
simulation cannot overlap rendering. The solarpunk-colonysim spike measured the cost: its city takes 24.3 ms from the
street against 9.0 ms from above ([GPU-driven rendering](gpu-driven-rendering.md)). Each of these has to be designed
with the ECS, not after it, because two of them change the ECS's own components.

## Summary and recommendation

Keep the ECS as the spine and build five systems around it, in one order of work that runs beside the ECS phases. Three
of the five are mostly missing today.

| Area | State today | Biggest gap |
| --- | --- | --- |
| Job and task graph | `Jobs`: shared 0 B workers, chunked parallel-for, one dependency per job | No fan-in, no priorities, no system scheduler; Jitter2 runs a second pool until Jolt replaces it |
| GPU-driven rendering (G21c) | Phases 1 and 2 shipped: public compute, `GpuInstanceSource`, indirect draws | No GPU culling, no Hi-Z occlusion; ordinary meshes are culled one node at a time on the CPU |
| Spatial partitioning | Local structures only (the physics tree, avoidance hash grid, curve grid, terrain DDA) | No engine spatial index; render culling is a linear walk of every visual |
| World streaming | Async scene loads, additive `InstantiateSceneAsync`, texture streaming, tiled terrains | No cells, no streaming sources, no HLOD, no camera-relative rendering |
| Double-buffered state | Physics interpolation keeps previous and current poses; 2 GPU frames in flight | Rendering reads live node state on the main thread, so simulation and render prep cannot overlap |
| Networking | Server-authoritative delta snapshots, 0 B, 30 Hz | No interest management; an actor model is not recommended |

1. **Jobs v2** (fan-in, priorities, a static system graph), as part of ECS phase 0, because the ECS scheduler is built
   on it.
2. **World coordinates decided before ECS phase 2** freezes the transform components: a cell index plus a float offset,
   with camera-relative rendering.
3. **The GPU scene** (G21c phases 3 and 4, widened from `MultiMeshInstance3D` to every static mesh), fed by ECS phase
   1's render world.
4. **A spatial index** in two parts: chunks grouped by world cell for culling, and a per-frame hash grid for queries.
5. **A pipelined frame** (G21e): extract, then overlap the next simulation with render prep and parallel command
   recording.
6. **World streaming** on cells, once prefabs can be spawned in bulk.

None of this needs a new dependency. Everything is engine-owned C#, Slang and Vulkan.

## Firm 2.0 scope: streaming and culling

The owner set this on 2026-12-21: big worlds are streamed in chunks, never rendered whole, and frustum and occlusion
culling are part of 2.0. Of the six pieces this needs, two exist in part and four must be built.

| 2.0 item | Exists today | Must be built for 2.0 |
| --- | --- | --- |
| World streaming in chunks (cells) | Async and additive scene loads on a worker (`ChangeSceneToFileAsync`, `InstantiateSceneAsync`), image prefetch, a per-frame GPU creation budget (`SceneLoadPacing`), texture streaming, tiled terrains | Cell grid and cell files in packs, streaming sources with load radius and hysteresis, background build into a staging world, budgeted merge and unload, tiled navigation, streamed terrain tiles |
| Far-distance stand-ins (HLOD) | Mesh LODs, `MeshSimplifier`, tree impostors | Per-cell proxy meshes baked at export, drawn for unloaded cells |
| Large-world coordinates | Nothing: positions are world-space floats | `WorldCell` plus float offset, camera-relative rendering, physics origin rebase (shared with the Jolt plan) |
| CPU frustum culling | Yes, per node, linear over every visual in `MeshRenderer.Prepare`; shadow casters per pass | Cull by cell and chunk bounds first, so cost follows what is near, not world size |
| GPU frustum culling | Indirect draws from compute-written instances (G21c phases 1 and 2) | Per-instance GPU cull and LOD pick over a persistent instance table of every static mesh (G21c phase 3, widened) |
| Occlusion culling | None | Hi-Z from the prepass with last-frame reprojection (G21c phase 4); two-phase occlusion if the one-frame lag shows on the street view |

Streaming lands after ECS phase 2 because cells need bulk prefab spawning and cell coordinates in the transform
components.

### World size

Worlds can be any size, because only the cells near the player are loaded and simulated. Positions are stored as a cell
plus a float offset, and the GPU sees camera-relative coordinates, so rendering precision is the same 20 km or 200 km
out. Physics stays single precision and rebases its origin when the player moves a few km, which is the default in the
Jolt proposal (ADR 0313).

The 8 km line in both proposals is about one physics simulation, not the map. Double precision (the Jolt proposal's
fallback build) is needed only if one server must simulate bodies more than about 8 km apart at the same time, such as a
multiplayer server with players at opposite ends of the map. One physics space per active region is the alternative.
That decision waits until a game has that case.

## Audit: what exists today

The audit read `main` at `fe3f357` (2026-12-21) and the M5 baseline recorded on 2026-12-15
(`Tests/MainframeEngine.Benchmarks/baseline.json`, macOS Arm64, 10 cores).

### Jobs and task graph

- `Src/Jobs/` is 675 lines: static `Jobs.Schedule`/`Run`/`CompleteAll`, `JobHandle` (slot plus generation), `IJobChunk`
  with a thread index. Dedicated workers, `ProcessorCount − 1` by default, 0 B per schedule and complete ([ADR
  0293](../../memory/decisions/0293-job-system.md)).
- One `dependsOn` per job. There is no way to wait on two jobs at once, no job priority, and no notion of a frame graph
  or of systems.
- Engine users: texture compression, texture streaming reads, navigation's async queries, light probe relight and
  re-bake. Render prep (`MeshRenderer.Prepare`), transform propagation and `SceneTree` processing do not use it.
- Jitter2 keeps its own worker pool for the 3D physics step, so two pools compete for 10 cores
  ([Jobs](../engine/jobs.md#engine-users)). The Jolt proposal runs Jolt's jobs on the engine's workers, which removes the
  second pool.
- Measured: a 1M-float parallel-for takes 246 µs on one thread and 107 µs with all workers, 2.3× on 10 cores. A trivial
  body is memory-bound, so this says little about compute-heavy systems, but it is the only scaling number on record.
- [Jobs](../engine/jobs.md) listed a known issue, since gone: BenchmarkDotNet stops on the .NET 11 SDK for every benchmark. The
  baseline exists, but whether the suite runs today needs checking before any target below can be gated.

### GPU-driven rendering (G21c)

- Accepted 2026-12-03. Phase 1 (public `ComputeShader`, `GpuStorageBuffer<T>`, `ComputePass` with declared access and
  derived barriers, `ReadbackAsync`) and phase 2 (`GpuInstanceSource` on `MultiMesh`, indirect draws in colour, prepass,
  shadow and object-id passes, motion vectors) are done ([Compute](../shaders/compute.md)).
- Phase 3 (per-instance GPU frustum culling, LOD pick, per-shadow-pass culls), phase 4 (Hi-Z occlusion) and phase 5
  (two-phase occlusion) are not started. No `GpuCulling` or Hi-Z culling code exists. *(Since then, S4 has built the
  [GPU scene](../rendering/gpu-scene.md) for static meshes.)*
- Every non-instanced mesh is still culled on the CPU in `MeshRenderer.Prepare`: a loop over `World3D.GeometryList`
  that, per node, checks visibility, syncs GPU state, picks a LOD and tests the frustum.
- G21b (render graph and bindless) is unstarted. ADR 0285 limits indirect draws to `drawCount` 1, so a GPU scene costs
  one indirect draw per mesh, surface and LOD bucket.

### Spatial partitioning

There is no shared spatial index. Each subsystem has its own:

| Where | Structure |
| --- | --- |
| 3D physics | Jitter2's `DynamicTree` (broadphase, queries, sweeps); Jolt's broadphase after the move |
| Avoidance (`AvoidanceSimulation2D`) | Uniform hash grid, 32-unit cells |
| Curves (`CurveBaker`) | Uniform closest-point grid, up to 65,536 cells |
| Terrain | 2D DDA over chunks, per-chunk min and max |
| Light probe baking | Cell grid and leaf grid, bake time only |
| Render culling, decals, lights | None: linear walks of `GeometryList`, `DecalList` and the light lists |
| Navigation 3D | DotRecast navmesh, not tiled (built since: [ground in tiles](../navigation/navigation.md#ground-in-tiles)) |

### World streaming

- `SceneTree.ChangeSceneToFileAsync` and `InstantiateSceneAsync` (ADR 0183) load and instantiate a scene on a worker
  thread, decode images ahead, and add it at the start of a tick. The second one is additive, which is the seed of cell
  streaming.
- `SceneLoadPacing` (ADR 0238) spreads GPU resource creation over frames with a per-frame budget.
- Texture streaming (ADR 0302) keeps mip residency under a budget, including packs and terrain layer arrays.
- Terrains can tile and stitch borders. `CollisionMode.NearBodies` is a stub that builds every chunk.
- Missing: a cell grid, streaming sources, load and unload by distance, HLOD proxies for far cells, mesh streaming, and
  any floating origin or camera-relative rendering. A float at 10 km has about 1 mm of precision, and about 4 mm at 50
  km.

### Double-buffered state

- Physics interpolation (ADR 0024) keeps the previous and current physics pose per body and writes the blended pose into
  the node, so the tree is always the render pose.
- `MotionHistory` and `PreviousInstances` keep last frame's transforms for motion vectors.
- The GPU has 2 frames in flight (`IVulkanContext.MaxFramesInFlight`), with per-frame-slot buffers.
- The CPU frame is strictly serial on the main thread: `Tree.Tick`, then `RenderServer.PrepareFrame` reads live node
  fields, then recording. There is no extraction step and no render-side copy, so the next simulation cannot start until
  recording ends. G21e (a parallel frame) is planned but unstarted.

### Networking

- Server-authoritative replication (M5): generated `[Replicated]` delta snapshots, 30 Hz tick, interpolation and bounded
  extrapolation, `[Rpc]`, ENet, loopback, Steam relay. 0 B in steady state. 1,000 changed nodes cost 11 µs to capture,
  16 µs to encode and 25 µs to decode.
- Known limits: no prediction or lag compensation, no quantization, and interest management is "everything to everyone" (since built by cell: [Only what is near](../networking/replication-of-entities.md#only-what-is-near)).
  `MessageBus` is single-threaded.

## Designs for the gaps

### 1. Jobs v2: a task graph the ECS can schedule onto

The ECS scheduler needs fan-in, priorities and a graph built once per schedule. Today's `Jobs` has none of the three, so
they land in ECS phase 0.

- **Fan-in.** `JobHandle.Combine(a, b, …)` returns a handle that finishes when all inputs do; a job keeps one
  `dependsOn`, which may be a combined handle. Stored in the existing slot table, 0 B. Today's API keeps working
  unchanged.
- **Two lanes.** `Frame` jobs (systems, culling, recording) and `Background` jobs (streaming decode, cell builds, nav
  tile bakes). A worker always takes the oldest ready `Frame` job first; `Background` work runs only when no frame work
  is ready, and a background body yields between chunks. This replaces today's rule that long work runs on its own
  threads.
- **A static graph per schedule.** The ECS generator emits each system's access set. At startup the scheduler turns a
  schedule into a fixed graph: systems that write the same component are ordered, the rest run side by side. Each frame
  replays the graph with no allocation and no lock beyond the existing slot claim.
- **Sized for the M5.** The 10-core M5 MacBook Pro has 4 performance and 6 efficiency cores. Chunks are claimed
  dynamically (already true), so slow cores take fewer chunks. Targets are set with all workers and with 3 workers, so a
  game is not tuned to cores it will not always get.
- **One pool.** Until Jolt replaces it, Jitter2's step uses its own threads; the ECS phase 0 spike measures capping them
  against running the step as one `Frame` job. Jolt's jobs run on these workers (ADR 0313), which ends the problem.
- **Profiler.** The graph shows as one lane per worker (already) plus the system name per zone, so a slow system is
  visible without new tooling.

### 2. The GPU scene: G21c widened to every static mesh

G21c phases 3 and 4 as accepted cull only `MultiMeshInstance3D`s. With an ECS render world every static mesh can go
through the same path, so the plan is one persistent GPU scene, not a per-node opt-in.

- **Persistent instance table.** One `GpuStorageBuffer<MeshInstanceData>` (84 B per instance) for all static and
  slow-moving mesh entities, plus a bounds and LOD table. ECS phase 1's `Extract` writes only chunks whose change tick
  moved, as a list of dirty ranges copied at frame start.
- **Buckets.** Instances are grouped by mesh, surface, material and LOD. Because ADR 0285 allows one indirect draw per
  command, each bucket is one indirect draw; the cull kernel appends survivors into per-bucket lists. Thousands of
  distinct meshes would mean thousands of draws, which G21b's bindless tables and merged vertex buffers fix later.
- **Cull kernel.** G21c phase 3 as written (frustum, visibility range, LOD by the same `LodSelection` thresholds,
  per-shadow-pass frustums), run once over the whole table.
- **Occlusion.** G21c phase 4: Hi-Z from the prepass depth, last frame's pyramid with reprojection, occlusion off on
  cuts. The city's street view (25.2 ms p95 city-only) is the acceptance scene.
- **What stays on the CPU.** Skinned meshes (already compute-skinned), Spine, particles, decals, UI and anything with a
  custom per-object draw. These keep CPU culling, which the spatial index below makes cheaper.
- **Not now.** Meshlets, virtual geometry and virtual shadow maps, for the reasons in [Speed and image
  quality](speed-and-image-quality.md#not-now) (MoltenVK has no 64-bit atomics).

### 3. A spatial index in two parts

One tree for everything is the wrong shape: static worlds want a coarse, stable grouping for culling, and moving agents
want a cheap structure rebuilt every frame. So there are two.

- **World cells as ECS grouping.** Every entity with a position carries a `WorldCell` value (an `int3` cell coordinate,
  64 m by default). Render chunks are split by cell, so a chunk's bounds are tight. CPU culling then tests a few
  thousand chunk bounds, not every entity, and the GPU scene culls only the instances of visible cells. Streaming loads
  and unloads by the same cells.
- **A per-frame hash grid for queries.** Moving entities are binned into a uniform hash grid each fixed step with a
  parallel counting sort (one job per chunk, a prefix sum, one scatter). It answers radius, box and nearest-k queries
  for AI perception, avoidance, area triggers, audio and network interest. `AvoidanceSimulation2D`'s grid and
  `CurveBaker`'s grid are the existing patterns; the new grid generalises them to 3D and makes them shared.
- **Physics keeps its own.** Raycasts, sweeps and contacts stay in the physics library's tree. The engine does not
  duplicate collision queries.
- **Lights and decals.** Light clusters already bin on the CPU (ADR 0306). With cells they read only the lights of
  visible cells, so a city's thousands of street lights cost what the visible few cost.

### 4. World streaming on cells

Built: [World streaming](../engine/world-streaming.md), ADR 0411. Navigation in tiles is S9.

A streamed world is a grid of cells, each a prefab in the pack, loaded around streaming sources by background jobs and
merged in bounded steps.

- **Coordinates first.** Positions are `WorldCell` plus a float offset inside the cell. The camera's cell is the render
  origin each frame: extraction subtracts it, so everything the GPU sees is camera-relative and precise at any distance.
  ([World coordinates](world-coordinates.md) refines this: the origin moves in 1,024 m steps, not every frame.)
  Physics stays single precision and re-centres its space when the player crosses a rebase threshold (a few km), the
  default in the Jolt proposal. This must be fixed before ECS phase 2 freezes `LocalTransform` and `GlobalTransform`.
- **Cells on disk.** A cell is a `.mfscene` format 3 prefab (from the ECS proposal) pre-sorted by archetype, with its
  own terrain tile, nav tile and collision. `mf-export` packs them so one read gets one cell.
- **Loading.** A `StreamingSource` (camera, player, a scripted look-ahead) requests cells within a radius with
  hysteresis. A `Background` job reads and decodes into a staging world; the main thread merges a staged cell with a
  command buffer under a per-frame budget (the ECS target is 100k entities from a prefab in ≤ 2 ms, so a 10k-entity cell
  fits a 0.5 ms budget). GPU uploads go through `Uploads` under `SceneLoadPacing`'s budget, which already exists.
- **Far cells.** Each cell has an HLOD proxy built at export: a merged mesh simplified with `MeshSimplifier` and, for
  vegetation, the impostors trees already bake. Unloaded cells draw their proxy, so the horizon does not pop.
- **Per subsystem.** Terrain streams tiles (tiling already exists); navigation needs tiled DotRecast meshes (DotRecast
  supports tiles; not built yet); texture streaming already handles residency.

### 5. A pipelined frame (G21e) on the render world

**Built** for 2.0, off by default ([Pipelined frame](../rendering/pipelined-frame.md), [ADR 0437](../../memory/decisions/0437-a-frame-is-recorded-beside-the-next-update.md)). It differs from the plan below in the latency: the wait goes before the
input instead of a late camera update. And one thread records: on the M5 the city leaves 0.15 ms of recording that is not already done by jobs.

Today the main thread runs the tick, then render prep, then recording. The ECS render world turns this into a pipeline:
frame N's extracted data is rendered while frame N+1 simulates.

- **Extract is the only sync point.** After `PostUpdate`, the `Extract` schedule copies changed render data into the
  render world. Simulation never reads the render world and render jobs never read the main world, so neither waits on
  the other.
- **Double buffering where it pays.** The render world is double-buffered by frame slot; the main world is not. Gameplay
  that needs "read last tick, write next tick" (crowds, cellular simulations) uses explicit ping-pong components, not a
  global copy.
- **Parallel recording.** Culling, sorting and command recording run as `Frame` jobs: one Vulkan command pool per worker
  per frame slot, secondary command buffers per pass section, one submit from a dedicated render lane.
- **Latency.** Pipelining adds one frame of input latency. A late update re-reads input and rewrites the camera matrix
  just before the view's uniform buffer is written, so aiming feels unchanged.
- **Determinism.** The scheduler's fixed order makes the simulation identical across worker counts (already a scenario
  in the ECS proposal), which rollback networking needs.

### 6. Networking: no actor model; replication on change ticks and cells

An actor model (each entity owns its state and processes a message mailbox) suits distributed servers, not a
frame-stepped, cache-friendly simulation. It would undo what the ECS buys. Keep server-authoritative snapshots and
change two things:

- **Change ticks replace node dirty flags** for capture (ECS phase 6, as the ECS proposal says), so capture is a chunk
  scan.
- **Interest management by cell.** Each client receives entities in its cells and their neighbours, using the hash grid
  and `WorldCell`. This is what lets snapshot size stay under `MaxSnapshotBytes` in a large world.

Actor-style message passing stays where it fits: between servers and services (sessions, matchmaking, shards), if a game
ever needs them.

## How each piece fits the ECS phases

Every piece attaches to one ECS phase, and two of them change the ECS plan itself: world coordinates must be in the
transform components, and bulk prefab spawning must arrive before phase 6.

| Piece | ECS phase it joins | What it needs from the ECS | What it changes in the ECS plan |
| --- | --- | --- | --- |
| Jobs v2 (fan-in, lanes, static graph) | Phase 0 (core) | Access sets from the `[System]` generator | Phase 0 grows by about a week |
| `WorldCell` and camera-relative rendering | Phase 0 design, built in phase 2 (transforms) | `LocalTransform`, `GlobalTransform` | `GlobalTransform` carries a cell plus a float offset, not a bare world float |
| Cell-grouped render chunks | Phase 1 (render extraction) | Chunk splitting by a shared value | Phase 1 adds per-chunk bounds and a `WorldCell` split |
| GPU scene (G21c phases 3 and 4, widened) | After phase 1 | Render world chunks and change ticks | None; phase 1's render chunks become its instance source, as the ECS proposal already intends |
| Per-frame hash grid | Phase 4 (crowds) | Jobs v2, positions in chunks | Avoidance and perception move onto it instead of keeping private grids |
| Pipelined frame (G21e) | After phases 1 and 2 | `Extract` as the only sync point | Render systems must never read main-world components; an analyzer enforces it |
| World streaming | After phase 2, with bulk prefab spawn | Prefabs pre-sorted by archetype, `Commands`, a staging world | Bulk prefab spawning moves from phase 6 into phase 2 |
| Network interest and change-tick capture | Phase 6 (gameplay API) | Change ticks, `WorldCell`, the hash grid | None beyond what the ECS proposal lists |

## Order of work and M5 targets

Start by making the benchmarks trustworthy, then build the ECS core with Jobs v2, and put the GPU scene directly on ECS
phase 1. Streaming comes after transforms carry world cells and prefabs spawn in bulk.

```mermaid
flowchart TB
    S0["S0 Measure first<br/>benchmarks run, scale scene"] --> E0
    subgraph ECS["ECS migration"]
        E0["Phase 0: core"] --> E1["Phase 1: render extraction"] --> E2["Phase 2: transforms"]
        E2 --> E34["Phases 3 and 4: animation, crowds"] --> E5["Phase 5: physics edge"] --> E6["Phase 6: gameplay API"]
    end
    subgraph Scaling["Scaling work (this proposal)"]
        S1["S1 Jobs v2"] --> S4["S4 GPU scene (G21c phase 3)"] --> S5["S5 Pipelined frame (G21e)"]
        S5 --> S6["S6 Hi-Z occlusion (G21c phase 4)"] --> S7["S7 Streaming v1"] --> S8["S8 Shared hash grid"]
        S8 --> S9["S9 Physics rebase, tiled navigation"] --> S10["S10 Network interest by cell"]
    end
    E0 --> S1
    E1 --> S4
    E2 --> S5
    E34 --> S8
    E5 --> S9
    E6 --> S10
```

S2 (world coordinates) and S3 (cell-grouped render chunks) are built inside ECS phases 2 and 1.

| Step | Work | Joins | Estimate |
| --- | --- | --- | --- |
| S0 | Confirm BenchmarkDotNet runs on the .NET 11 SDK; add the scale scene: the colonysim city (454k static instances) plus 100k moving entities, headless for CPU numbers and on the M5 for frame times | Before ECS phase 0 | 1 week |
| S1 | Jobs v2: fan-in, lanes, the static system graph | ECS phase 0 | 1 week inside phase 0 |
| S2 | World coordinates: `WorldCell` plus offset, camera-relative extraction; bulk prefab spawn pulled forward | ECS phase 2 | inside phase 2 |
| S3 | Cell-grouped render chunks with bounds; CPU culling by chunk bounds first | ECS phase 1 | inside phase 1 |
| S4 | GPU scene: persistent instance table from render chunks, one cull dispatch, per-bucket indirect draws (G21c phase 3, widened) | After ECS phase 1 | 2–3 weeks |
| S5 | Done: pipelined frame (G21e): a frame is recorded beside the next simulation | After ECS phases 1 and 2 | 3–4 weeks |
| S6 | Hi-Z occlusion (G21c phase 4), accepted on the city's street view | After S4 | 1–2 weeks |
| S7 | Streaming v1: cells in packs, streaming sources, staging world, budgeted merge, HLOD proxies at export, terrain tiles | After S2 | 4–6 weeks |
| S8 | Shared hash grid; avoidance and perception on it | ECS phases 3 and 4 | 1–2 weeks |
| S9 | Physics origin rebase and tiled navigation | ECS phase 5, Jolt J5 | 2–3 weeks |
| S10 | Network interest by cell and change-tick capture | ECS phase 6 | 2 weeks |

Later, when a game needs them: G21b bindless (fewer draws for many distinct meshes), two-phase occlusion, shadow-pass
occlusion. Durations are one agent lane each, including tests and docs, and are estimates.

### Proposed targets on the M5

All per frame, 0 B allocated, on the M5 MacBook Pro (MoltenVK, 10 cores). They are proposals to confirm in S0, alongside
the ECS proposal's own table.

| Workload | Today | Target |
| --- | --- | --- |
| Job graph replay, 40 systems, empty bodies | n/a | ≤ 30 µs main-thread overhead |
| Compute-bound parallel-for, all workers vs one | 2.3× (memory-bound 1M-float case) | ≥ 5× |
| CPU cull of 100k static mesh entities in cells | 10k draw-list build and sort: 155 µs | 100k in ≤ 150 µs (chunk bounds first) |
| GPU cull of 1M instances (frustum, LOD, Hi-Z) | spike: 0.25 ms for 1M agents, frustum only | ≤ 0.4 ms GPU; S4 reached 0.77 ms, accepted ([ADR 0410](../../memory/decisions/0410-the-gpu-culls-the-main-view.md)) |
| City street view, city only, p95 frame | 25.2 ms | ≤ 12 ms |
| Hash grid rebuild, 100k moving entities | n/a | ≤ 0.5 ms on all cores |
| 1,000 radius queries on the grid | n/a | ≤ 0.2 ms |
| Main-thread CPU, 100k-entity world | serial tick plus prep plus recording | ≤ 6 ms, simulation overlapped with render prep |
| Streamed cell merge (10k entities) | n/a | ≤ 0.5 ms per frame, spread over frames |
| Moving at 50 m/s through a streamed world | n/a | no frame over 20 ms, no missing cells within the load radius |
| Precision 50 km from the origin | about 4 mm float steps | no visible jitter in a render test at that offset |
| Snapshot per client, 10k networked entities | everything to everyone | ≤ 1,200 B by cell interest |

## Scenarios

- Given three jobs where C depends on A and B through `JobHandle.Combine`, when they are scheduled, then no chunk of C
  starts before both finish, and scheduling and completing allocate 0 B. Test: `CombinedHandlesWaitForEveryInput`.
- Given a `Background` job with 1,000 chunks in flight, when a `Frame` job is scheduled, then the frame job's chunks are
  claimed before any further background chunk. Test: `FrameJobsRunBeforeBackgroundJobs`.
- Given 100k static mesh entities spread over 1,600 cells, when the camera sees 40 cells, then CPU culling tests chunk
  bounds first, the draw list equals a per-entity reference cull, and it builds in ≤ 150 µs on the M5. Benchmark:
  `CellCullBenchmarks.Cull100k`.
- Given 1M static instances in the GPU scene, when the cull kernel runs, then the visible count equals a CPU reference
  cull within 1 instance per frustum plane and the kernel takes ≤ 0.4 ms of GPU time on the M5 (0.77 ms accepted, ADR
  0410). Test: `GpuSceneCullMatchesCpuReference`.
- Given a wall in front of 1,000 instances, when the camera has looked at the wall for 2 frames, then none of the hidden
  instances draw. Test: `OcclusionCullsHiddenInstances` (G21c phase 4's scenario, on the GPU scene).
- Given a mesh entity 50 km from the origin with the camera 2 m away, when the frame renders, then its golden equals the
  same scene at the origin. Test: `CameraRelativeRenderingIsPreciseFarFromOrigin`.
- Given a streamed world and a source moving at 50 m/s for 60 s, when the run ends, then every cell within the load
  radius was loaded before the source entered it, no frame exceeded 20 ms on the M5, and steady-state frames allocated 0
  B. Test: `StreamingKeepsUpAt50MetresPerSecond`.
- Given an unloaded cell inside the far distance, when the frame renders, then its HLOD proxy draws, and when the cell
  loads, the proxy stops drawing in the same frame. Test: `HlodProxySwapsWithItsCell`.
- Given 600 frames with simulation overlapped with render prep, when run with 0, 1 and 9 workers, then the world state
  is identical and the render goldens match the serial frame. Test: `PipelinedFrameMatchesSerialFrame`.
- Given a server with 10k networked entities and a client in one cell, when snapshots are sent for 10 s, then the client
  receives only entities in its cell and the neighbours, and no snapshot exceeds 1,200 B. Test:
  `InterestByCellBoundsSnapshots`.

## Risks, decisions and open questions

The biggest risk is the same as the ECS proposal's: too many half-built systems at once. The order above keeps one big
change in flight per lane, and each step has a benchmark gate.

| Risk | Mitigation |
| --- | --- |
| Benchmarks do not run on .NET 11, so no gate can be enforced | S0 fixes or replaces the harness before any target is used |
| Two thread pools (ours and Jitter2's) fight for 10 cores until Jolt lands | Measured in the ECS phase 0 spike; cap Jitter2 or run its step as one job |
| One indirect draw per bucket limits a GPU scene with many distinct meshes | Fine for instanced worlds; G21b bindless is the fix when a game hits it |
| Pipelining adds a frame of input latency | Late camera update before the view uniforms are written |
| Rebasing physics far from the origin causes a hitch | Rebase only past a few km, during a quiet frame, measured in the streaming tests |
| Streaming cells need export-time HLOD baking, which slows exports | Bake per cell, cache by content hash as `TextureCache` does |

**Decided by the owner (2026-12-21, ADR 0318)**

- [x] World streaming in cells, frustum culling and occlusion culling are 2.0 scope.
- [x] Worlds can be any size: cell plus offset coordinates, camera-relative rendering, single-precision physics with
      origin rebase.

**Decisions for the owner**

- [ ] Approve the order of work, including Jobs v2 inside ECS phase 0.
- [ ] Approve widening G21c from `MultiMeshInstance3D` to every static mesh, on the render world.
- [ ] Approve moving bulk prefab spawning from ECS phase 6 to phase 2, so streaming can start earlier.
- [ ] Confirm no actor model for the simulation; interest management by cell instead.
- [x] The M5 targets are confirmed (Brogan, 2026-12-26).

**Open questions**

- Will any game need one server to simulate players more than about 8 km apart at once? Only then is double-precision
  physics or one physics space per region needed ([World size](#world-size)).
- Should streaming also cover 2D (tile maps), or 3D only?
- Is multiplayer in the next big game, and does it need rollback? That decides how strict determinism has to be in Jobs
  v2.

**Nothing here has to land before 1.3.** The node API, `Jobs.Schedule` and scene files keep working through the facades
the ECS proposal describes, so this proposal adds no `[Obsolete]` markers to 1.3.

### Sources

- Engine sources at `fe3f357`: `Src/Jobs/`, `Rendering/Meshes/MeshRenderer.cs` (`Prepare`), `Servers/RenderServer.cs`,
  `Scene/SceneTree.Loading.cs`, `Navigation/Avoidance/AvoidanceSimulation2D.cs`, `Physics/3D/PhysicsSpace3D.cs`,
  `Tests/MainframeEngine.Benchmarks/baseline.json` (2026-12-15).
- ADRs [0024](../../memory/decisions/0024-physics-interpolation-on-node-transforms.md),
  [0183](../../memory/decisions/0183-async-scene-loading-and-loading-screen.md),
  [0238](../../memory/decisions/0238-editor-async-loading.md),
  [0285](../../memory/decisions/0285-s6-vulkan-1-1-baseline.md),
  [0293](../../memory/decisions/0293-job-system.md), 0302 (texture streaming), 0306 (light clusters), [0313](../../memory/decisions/0313-jolt-for-3d-physics.md) (Jolt).
- The [ECS migration proposal](ecs-migration.md) and the [Jolt proposal](jolt-physics.md).
