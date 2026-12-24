# Proposal: Move the engine to a data-oriented ECS

**Status:** built on the `2.0` branch: phases 0 to 7 are done, and the engine has no nodes. Proposed 2026-12-21. The owner asked for the direction; the decisions in
[Risks, open questions and decisions](#risks-open-questions-and-decisions) are still open.
**Milestone:** none yet; the owner places it once the direction is approved.
**Pulled by:** the owner's next, larger games, and the Crowd game's 1M citizens
([#242](https://github.com/Mainframe-Games/mainframe-engine/issues/242)).
**Related:** [Scene tree](../engine/scene-graph-and-nodes.md), [Jobs](../engine/jobs.md),
[Scene serialization](../assets/scene-serialization.md), [GPU-driven rendering](gpu-driven-rendering.md),
[Procedural animation](procedural-animation.md), [Editor phase-out](editor-phase-out.md).

## Problem

The owner's next games are large and complex, and the node tree caps how far they scale. Every object is a heap class
reached through pointers, so the per-frame loops (process callbacks, transform propagation, culling, animation) miss the
cache and run on one thread. Games already work around it: the solarpunk-colonysim crowd spike kept its 1M citizens
outside the tree ([GPU-driven rendering](gpu-driven-rendering.md)), and the Crowd game ran its own worker pool before
[ADR 0293](../../memory/decisions/0293-job-system.md). Each workaround is a second pattern per game, which agents
then have to learn again.

## Summary and recommendation

Move the engine to an archetype ECS written in-house (`MainframeEngine.Ecs`), in C#, on the existing `Jobs` workers and source generator, and migrate one subsystem at a time behind node facades until the node tree can be deleted. Start with render extraction and culling, then transforms, then animation and procedural locomotion, because those are the per-entity hot loops that big worlds multiply.

- **Why ECS:** today every object is a heap class (`Node3D` alone carries ~210 bytes of transform state plus `Node`'s tree fields), and the hot loops walk `List<VisualInstance3D>` and `List<Node>` of pointers. An archetype ECS stores the same data in contiguous 16 KB chunks, so a loop touches only the columns it reads, runs on every core without locks, and vectorises.
- **Why in-house, not a library:** the engine already owns the hard parts a library would duplicate: a 0-byte job system (ADR 0293), a Roslyn generator, trim and NativeAOT diagnostics as errors, and 0-byte allocation gates. Arch brings its own job scheduler and five dependencies; Friflo is the strongest library and is the benchmark to beat. A two-week spike decides it on numbers (phase 0).
- **Why incremental:** the engine is ~211k lines across 793 files, with ~31k lines in `Scene/`. A big-bang rewrite would stall every game for months. Each phase ships on `main`, keeps the render goldens byte-identical, and has a benchmark gate.
- **End state:** a Bevy-like model: entities, plain `struct` components, systems in explicit schedules, scenes as entity prefabs, no `Node` class. Game code is systems and components only, one pattern everywhere, which suits agent-written code.

The editor's Game mode is frozen and slated for deletion (ADR 0291), so authoring does not have to round-trip through a scene editor: code-built scenes, `mfe` and the VS Code preview are the authoring path.

## Goals, non-goals and performance targets

**Goals**

- 10x the entity counts the engine handles today at the same frame cost, measured on the M5 MacBook Pro (MoltenVK, 10 cores), which sets every target.
- Contiguous, cache-friendly storage for everything touched per frame; no per-object heap allocation for game objects.
- Every per-frame system parallel by default on `Jobs`, with explicit read/write access so the scheduler can run disjoint systems side by side.
- One way to write gameplay: components are data, systems are static functions over queries. Generated code, no reflection, NativeAOT clean.
- Keep the 0-byte per-frame gate, the validation gate and the render goldens through every phase.

**Non-goals**

- Leaving C#. Rust or C++ cores are out of scope.
- Replacing Jitter2, Box2D.NET, DotRecast, RmlUi or SoundFlow. They keep their own memory; the ECS syncs with them at the edges.
- Hand-authoring comfort over consistency. Agents write the code, so fewer patterns beat friendlier ones.
- GPU-driven rendering. It is the accepted G21c proposal ([gpu-driven-rendering.md](gpu-driven-rendering.md)); phase 1's render chunks are shaped to be its instance source.

**Proposed targets on the M5 (to confirm in phase 0)**

The 2026-12-15 baseline (`Tests/MainframeEngine.Benchmarks/baseline.json`, macOS Arm64, 10 cores) is the starting point. Targets are per frame, 0 B allocated.

| Workload | Today (M5 baseline) | Target after migration |
| --- | --- | --- |
| Raw iteration, 2 components | n/a | 1M entities in ≤ 0.6 ms single-threaded, ≤ 0.15 ms on all cores |
| Process tick | 10k nodes in 54 µs | 100k entities with a per-frame system in ≤ 100 µs |
| Transform propagation | 10k dirty subtree in 94 µs | 100k dirty in ≤ 250 µs on all cores |
| Draw list build and sort (opaque) | 10k in 155 µs | 100k culled and sorted in ≤ 600 µs on all cores |
| Instance write | 10k in 51 µs | 100k in ≤ 150 µs, straight from chunks to the mapped buffer |
| Animation evaluate | 1k in 67 µs | 10k in ≤ 200 µs on all cores |
| Procedural locomotion | `not in baseline.json yet` | 1,000 characters in ≤ 1 ms on all cores |
| Structural change | n/a | 100k entities created from a prefab in ≤ 2 ms via a command buffer |

The frame budget is 16.6 ms at 60 fps. The simulation and extraction side of the frame (everything before command recording) should fit in 4 ms of main-thread time for a 100k-entity world, leaving the rest for rendering and the GPU. The 1M-citizen Crowd game ([#242](https://github.com/Mainframe-Games/mainframe-engine/issues/242)) is the stress case.

## Where the engine is today

The engine is a Godot-style tree of heap objects, already tuned hard: most hot paths allocate 0 B and several subsystems keep their real data in server-side arrays. That second fact is what makes an incremental migration possible.

| Area | Today | What it costs at scale |
| --- | --- | --- |
| Objects | `Node` subclasses (`Scene/Node.cs` 835 lines, `Node3D` 383), ~86 engine files declare node types | One heap object per thing, plus children lists, names, groups, signals; pointer chasing in every loop |
| Frame loop | `SceneTree.Tick` walks `NodeList` snapshots and calls virtual `OnProcess` / `OnPhysicsProcess` per node | A virtual call and a cache miss per node; single-threaded by construction |
| Transforms | Cached, dirty-flagged `Transform3D` and `Matrix4x4` per `Node3D`, propagated down the tree | ~210 B per node scattered on the heap; propagation follows pointers |
| Rendering | `World3D.VisualList` (`List<VisualInstance3D>`) walked in `RenderServer.PrepareFrame`, then `MeshRenderer` builds sorted draw lists | Culling reads one object per visual; draw-list build is already 0 B and batched |
| Jobs | `Jobs.Schedule` with chunks, handles, one dependency (ADR 0293); used by texture compression, navigation queries and games | Ready-made scheduler for ECS systems |
| Generator | `MainframeEngine.Generators` registers node and resource types, `[Export]` codecs, replication | Ready-made place to generate component registration and queries |
| Physics, navigation, audio, UI | Live in their libraries or servers (Jitter2, Box2D.NET, DotRecast, SoundFlow, RmlUi) with nodes as front-ends | Only the sync code at the node edge changes |
| Authoring | `.mfscene` JSON of nodes and `[Export]` properties; Demo scenes written from code; editor Game mode frozen | Scene format needs a new version and a converter |

The servers already split "editable state on the node" from "real data in the server". The migration generalises that split: components become the only state, and systems replace both the node callbacks and most server loops.

## Target architecture

One `World` per scene world holds every entity in archetype chunks; systems are generated, statically scheduled functions over queries; servers become systems plus the native libraries they wrap.

**Storage**

- **Entity** = a 64-bit handle (32-bit index, 32-bit generation). Stale handles fail a generation check instead of dangling.
- **Archetype** = one set of component types. Its entities live in **chunks** of 16 KB (tunable; Apple's M-series L1 is 128 KB per P-core) with one column per component, struct-of-arrays. A query walks chunks and hands systems `Span<T>` columns.
- **Components** are `unmanaged` structs. Asset references are handles (`MeshHandle`, `MaterialHandle`, `AnimationHandle`) into server tables, never object references, so chunks stay blittable and copyable straight into GPU buffers.
- **Managed escape hatch**: a `Managed<T>` side table for the rare class-typed state (an RmlUi document, a Jitter2 body). Indexed by entity, outside the chunks, flagged by an analyzer outside `Src/Physics`, `Src/UI` and `Src/Audio`.
- **Tags** (zero-size components) for flags like `Visible`, `CastsShadows`, `Static`. Changing a tag moves an entity between archetypes, so frequently flipped state uses a `bool` or bitmask column instead.
- **Change detection**: one change tick per column per chunk, Bevy-style. Systems can skip chunks whose `LocalTransform` did not change since they last ran. Replication, transform propagation and render extraction all need this.
- **Hierarchy**: a `Parent` component, and a depth-sorted index derived from it that is rebuilt only when the hierarchy changes. Transforms propagate over that index, in parallel by runs of subtrees ([Transforms in the ECS](../engine/transforms.md), ADR 0328; first planned as a `Children` component and one parallel pass per level).

**Systems and schedules**

- A system is a static method with `[System]`; its parameters declare access (`in` = read, `ref` = write, `Res<T>` = a resource, `Commands` = deferred structural changes). The generator emits the query, the chunk loop, the job body and the access set. No reflection, no lambdas that capture.
- Schedules mirror today's frame order: `FixedUpdate` (physics tick, 60 Hz), `Update`, `PostUpdate` (transform propagation), `Extract` (copy render data into render-world chunks), then the existing render passes.
- The scheduler builds a dependency graph from access sets at startup and runs disjoint systems in parallel on `Jobs`. Order between systems that touch the same data is explicit (`[After(typeof(…))]`) and deterministic, which networking rollback needs.
- Structural changes (spawn, despawn, add or remove a component) go through per-thread `Commands` buffers applied at sync points, so iteration never sees a chunk move.

```csharp
public struct Velocity { public Vector3 Value; }

public static partial class MovementSystems
{
    [System(Schedule.FixedUpdate)]
    static void Integrate(ref LocalTransform t, in Velocity v, Res<FixedTime> time) =>
        t.Position += v.Value * time.Value.Delta;
}
```

The generator turns that into a chunk loop over `Span<LocalTransform>` and `ReadOnlySpan<Velocity>`, split across workers by chunk, with the access set `{write LocalTransform, read Velocity}`.

**Render world**

Rendering keeps its own small world, as in Bevy: the `Extract` schedule copies `GlobalTransform`, bounds, mesh and material handles and LOD state for changed entities into render chunks. Culling, LOD selection and draw-list building run over render chunks in parallel, and instance data is written from chunk columns into the mapped per-frame-slot buffer. The simulation for frame N+1 can then overlap command recording for frame N.

## C# ECS options compared

Build in-house, with Friflo as the reference to beat and the fallback if the spike shows we cannot match it. Arch is fast but would bring a second job scheduler and five dependencies into an engine that pins every package.

| Option | Licence, version | Iteration speed | Fit with this engine | Verdict |
| --- | --- | --- | --- | --- |
| **In-house** (`MainframeEngine.Ecs`) | Ours | Should match the best libraries for linear chunk loops; SIMD and layout are ours to tune | Uses `Jobs`, our generator, our analyzers, our 0-B and AOT gates; chunk columns can be copied straight to GPU buffers; change ticks designed for extraction and replication | **Recommended** |
| [Friflo.Engine.ECS](https://friflo.gitbook.io/friflo.engine.ecs/package/release-notes) | MIT, 3.3.2 | Fastest in its own benchmark: 100k entities with 2 components updated in 57.6 µs single-threaded, 11.0 µs with SIMD (Mac Mini M2, 2024) | NativeAOT since 2.0, hierarchies, relations, JSON, command buffers, `ComponentIndex`, parallel queries. Own threading model; managed-heavy API surface in places | **Reference and fallback** |
| [Arch](https://www.nuget.org/packages/arch) | Apache-2.0, 3.2.0 (2026-12-04) | 62.1 µs single-threaded, 49.6 µs multi-threaded in the same benchmark | "AOT friendly"; depends on Arch.LowLevel, Collections.Pooled (preview), CommunityToolkit.HighPerformance, ObjectPool and ZeroAllocJobScheduler; hierarchies and systems live in extension packages | Not chosen: dependencies and a second scheduler |
| fennecs | MIT | 52–70 µs in the same benchmark | Smaller community; relations-first design | Not chosen |
| Flecs.NET | MIT, wraps the C library flecs | 64–103 µs in the same benchmark | Richest feature set (relations, queries, pipelines) but a native core and interop on every call | Not chosen: native dependency, interop cost |
| DefaultEcs, Leopotam, Svelto | MIT | 126–163 µs in the same benchmark | Older designs | Not chosen |

Benchmark figures are from Friflo's own run of Doraku's suite ([doraku-benchmark.md](https://raw.githubusercontent.com/friflo/Friflo.Engine.ECS/main/docs/doraku-benchmark.md), 2024-05-29, Mac Mini M2), so they favour Friflo and predate Arch 3.x. Phase 0 reruns them on the M5.

**Why in-house wins here**

- The engine bans unplanned dependencies and pins every version; an ECS becomes the most depended-on code in the engine, so owning it avoids being stuck on a library's release cadence.
- One worker pool: ADR 0293 already chose dedicated, 0-B workers and per-worker allocation totals. A library scheduler would mean two pools fighting for 10 cores.
- The generator already exists and the analyzers already make trim and AOT diagnostics errors; queries and registration slot into it.
- The core is small. A chunked archetype store, queries, command buffers and change ticks is roughly 4–6k lines; the schedules and generator roughly as much again. That is less than one of the engine's larger subsystems.

**What would flip the decision**: if the phase 0 spike cannot get within 20% of Friflo on the M5 for iteration and structural changes after two weeks, adopt Friflo, wrapped behind the same `[System]` generator so game code does not change.

## Migration order

Migrate the hottest loops first and the public API last: render extraction and culling go first because they are invisible to games, transforms second because every later system reads them, and the node tree is deleted only when nothing uses it.

During the migration each node that has moved becomes a **facade**: it owns an entity and its properties read and write components. Game code and scenes keep working, and the old node tests keep passing against the facade. Every phase ships as its own PR stack with an ADR, keeps the goldens identical, and must hit its benchmark gate on the M5.

```mermaid
flowchart LR
    P0["Phase 0: core<br/>World, chunks, queries<br/>Gate: spike vs Friflo"] --> P1["Phase 1: render<br/>Extraction, culling"]
    P1 --> P2["Phase 2: transforms<br/>Parallel propagation"]
    P2 --> P3["Phase 3: animation<br/>Poses, gait, IK"]
    P3 --> P4["Phase 4: crowds<br/>Nav, avoidance, paths"]
    P4 --> P5["Phase 5: physics<br/>Bulk sync to Jitter2, Box2D.NET"]
    P5 --> P6["Phase 6: gameplay<br/>Systems, prefabs, converter"]
    P6 --> P7["Phase 7: no tree<br/>Node, SceneTree gone"]
```

Phase 0 is the one decision gate; every later phase ships on `main` with the goldens unchanged.

1. **Phase 0: core and spike (about 3 weeks).** `World`, entities, archetypes, chunks, queries, `Commands`, change ticks, the `[System]` generator, schedules on `Jobs`. Port Doraku's benchmark cases and run them against Friflo and Arch on the M5. Exit gate: within 20% of Friflo on iteration and creation, 0 B per frame, NativeAOT template smoke green. Decision point: in-house or Friflo.
2. **Phase 1: render extraction and culling.** `VisualInstance3D` registers a render entity instead of joining `World3D.VisualList`. Frustum culling, LOD selection, shadow-caster culling, decal and light-cluster assignment run as parallel systems over render chunks; `MeshRenderer` writes instances from chunk columns. Exit gate: `MeshDrawListBenchmarks` at 100k ≤ 600 µs, goldens identical.
3. **Phase 2: transforms.** `LocalTransform`, `GlobalTransform`, `Parent`; depth-sorted parallel propagation ([Transforms in the ECS](../engine/transforms.md)). `Node3D` and `Node2D` keep their API as facades over these components. Physics interpolation writes `GlobalTransform` directly. Exit gate: 100k dirty propagation ≤ 250 µs.
4. **Phase 3: animation and locomotion.** `AnimationPlayer` state, skeleton poses, `ProceduralLocomotion3D` foot and gait state (`GaitCore` is already structs), two-bone IK, ragdoll drive targets. Pose evaluation and gait solving run per character in parallel; skinning stays on the GPU. Built so far: poses of `AnimationPlayer`s together on all cores ([ADR 0332](../../memory/decisions/0332-skeleton-poses-together.md)); playback and pose become components in phase 6, when entities without nodes can show a skinned mesh; and walkers solved and written to their skeletons on all cores ([ADR 0333](../../memory/decisions/0333-walkers-write-skeletons-on-workers.md)), their gait state likewise a component in phase 6; and two-bone IK solved with the poses ([ADR 0334](../../memory/decisions/0334-ik-with-the-poses-ragdoll-drives-with-jolt.md)). Ragdoll drive targets move with the bodies in phase 5. This is where the reactive-animation goal gets its headroom: 1,000 walking characters in ≤ 1 ms.
5. **Phase 4: crowd systems.** Navigation agents and avoidance (`Orca2D` already works on arrays), path followers, CPU particles, timers, audio emitters, lights, decals, probes. Mostly moving existing array code behind queries. Built so far: avoidance on all cores, with entities and nodes in one crowd ([ADR 0335](../../memory/decisions/0335-avoidance-on-workers-entities-in-the-same-crowd.md)), path followers as entities ([ADR 0336](../../memory/decisions/0336-path-followers-and-resource-handles.md)), and path finding for entities in 2D and 3D ([ADR 0337](../../memory/decisions/0337-path-finding-for-entities-in-the-navigation-step.md)), timers and audio emitters ([ADR 0338](../../memory/decisions/0338-audio-emitters-and-countdowns.md)), 3D particles on both targets ([ADR 0339](../../memory/decisions/0339-particles-of-entities.md)), and lights, decals and probes ([ADR 0340](../../memory/decisions/0340-lights-decals-and-probes-of-entities.md)).
6. **Phase 5: physics edge.** Body, shape and character components; a sync system pushes kinematic targets into Jitter2 and Box2D.NET and reads poses back into `GlobalTransform` in bulk. The physics libraries keep their own memory. Built: bodies, shapes and characters, in 3D on Jolt ([ADR 0348](../../memory/decisions/0348-bodies-of-entities.md)) and in 2D on Box2D ([ADR 0349](../../memory/decisions/0349-2d-bodies-of-entities.md)).
7. **Phase 6: gameplay API.** Public `[System]` and component authoring for games, scenes as prefabs (`.mfscene` v-next), the converter, the template, Demo ported to systems. Networking replication moves to change ticks. Started: entities draw meshes without nodes (ADR 0350); a camera component, an environment and input as resources, and `GameHost.Run` with a setup (ADR 0351); events between systems (ADR 0352), and contacts and triggers as events (ADR 0353); the `mfgame` template and the recipes on systems; `.mfscene` files of entities, as levels and prefabs (ADR 0354); `mfe scene upgrade` for the node types that have components; every Demo scene on systems; entities replicated by change ticks (ADR 0393); the Entities panel in the dev overlay and entities on the editor link.
8. **Phase 7: remove the tree.** UI layers, 2D canvas nodes and the remaining nodes become components; `Node`, `SceneTree` process lists, groups and signals are deleted; the facades go. Signals become events (a component or an event queue resource). First everything that exists only as a node gets a counterpart, in this order:
   1. Terrain with foliage, ponds and objects: built ([ADR 0394](../../memory/decisions/0394-the-ground-is-neither-node-nor-entity.md)).
   2. Water (`River3D` and its carving, `Ocean3D`, `SprayCards3D`): built ([ADR 0395](../../memory/decisions/0395-water-of-entities.md)).
   3. Trees (`Tree3D`, `TreeLod3D`, `TreeScatter`): built ([ADR 0396](../../memory/decisions/0396-trees-of-entities.md)).
   4. Baking light probes from a world instead of from a node: built ([ADR 0397](../../memory/decisions/0397-light-probes-baked-from-entities.md)).
   5. The smaller nodes: built ([ADR 0398](../../memory/decisions/0398-the-smaller-nodes-as-entities.md)), and `SubViewport` ([ADR 0399](../../memory/decisions/0399-views-of-entities.md)).
   6. Animation: built. Value, method and audio tracks for `Animator` ([ADR 0400](../../memory/decisions/0400-clips-set-fields-of-components.md)); authoring (`PoseBaker` and the rest of `mfe anim`) on the bones of a `Rig` instead of a `Skeleton3D` ([ADR 0401](../../memory/decisions/0401-clips-are-made-on-bones.md)).
   7. Models are read into parts, which entities are made from without nodes: built ([ADR 0402](../../memory/decisions/0402-models-are-read-into-parts.md)).

   Then the nodes leave the engine. `mfe scene upgrade` has to go on reading the scenes of 1.x games, and most render tests are scenes built of nodes, so they do not vanish; they become data:

   8. `MainframeEngine.Upgrade`, a library beside `mfe` that no game references: the 1.x node types with their properties and defaults and no behaviour, the reader of scenes in formats 1 and 2, and `NodeSceneConverter`: built ([ADR 0403](../../memory/decisions/0403-nodes-of-1x-are-data.md)).
   9. The render tests convert the scenes that they build; those with behaviour in a node get a system. Done, but for `render-extraction`, which holds the culling of the render world against asking every node, and goes with the nodes. The unit tests of a node go with it where its component has the same test, and are ported where not.
   10. The tree runs worlds, schedules and servers without a node: viewports, input, UI, the editor link, replication and the recorder take entities alone: done.
   11. `Node` and all that derives from it, signals, groups, `Tween` on nodes, `PackedScene` and the node side of the generator are deleted: done. `SceneTree` keeps its name: it is what ticks the world.

Phases 1, 2 and 3 can overlap once phase 0 lands, since extraction only needs `GlobalTransform` to exist as a component, which the facade can provide before propagation moves.

## Scenes, authoring, serialization and the editor

Scenes become prefabs: flat lists of entities with component values, written from code or by `mfe`, loaded by a generated codec per component with no reflection.

- **`.mfscene` format 3** ([built](../assets/entity-scenes.md), ADR 0354): `{ entities: [{ id, parent?, components: { "LocalTransform": {…}, "MeshRef": {…} } }] }`. Local ids inside the file, remapped to runtime entities on spawn. Asset references stay content paths, resolved to handles through `ContentFiles` on load.
- **Prefabs** replace `PackedScene.Instantiate()`: a prefab is pre-sorted by archetype, so spawning 10k copies is a bulk chunk copy plus a handle remap, through `Commands`.
- **Bundles**: today's node types map to component bundles (`MeshInstance3D` = `LocalTransform` + `GlobalTransform` + `MeshRef` + `MaterialRef` + `RenderBounds` + `Visible`). The generator emits each bundle and the converter uses the same table.
- **Converter**: `mfe scene upgrade` reads format 2 node scenes and writes format 3, using the bundle table, so the Demo and showcase scenes upgrade mechanically. Unknown game node types fail loudly with the type named. Built for the types that have components ([Scenes of entities](../assets/entity-scenes.md#from-nodes)).
  Run on the Demo, it names what entities still lack before the Demo can be ported and the node tree deleted ([2D](../2d/sprites-of-entities.md) and [UI on the screen and in the world](../ui/ui-of-entities.md) are built):
  the smaller nodes of phase 7. [Several shapes in a body](../physics/physics.md#bodies-of-entities), [Light probes that bake](../rendering/lights-of-entities.md#baking-probes), [Trees](../worlds/procedural-trees.md#trees-of-entities), [Terrain and foliage](../worlds/terrain.md#terrains-of-entities), [water](../worlds/water.md#water-of-entities), [Day and night](../rendering/lights-of-entities.md#day-and-night), [the listener](../audio/audio.md#the-listener-as-an-entity), [adaptive music](../audio/adaptive-music.md#music-as-an-entity), [multimeshes](../rendering/render-world.md#multimeshes), [joints](../physics/physics-joints.md#joints-of-entities), [characters](../animation/entities.md), [models](../assets/entity-scenes.md#models) and [navigation](../navigation/navigation.md#ground-of-entities) are built.
- **Migrations**: component schemas carry a version and `JsonMigration`s, the same machinery saves use today.
- **Authoring path**: code-built scenes (`--write-scenes`), `mfe`, the VS Code extension's preview, and agents. No scene editor is planned.
- **Editor**: Game mode is frozen and will be deleted (ADR 0291). Until then it builds against the facades; once phase 7 removes them, its Game-mode tests are skipped per ADR 0291 rather than ported. Mainframe Music and Mainframe Video use the engine for rendering and audio only, so they need the render and audio phases to keep their APIs, which the facades do.
- **Debugging**: the F12 dev overlay gains an Entities panel (archetypes, counts, a component inspector by entity), and the editor link gains entity messages for the VS Code preview.

## Showcase repo, games, NativeAOT, tests and benchmarks

The facades let games and the showcase repo bump the engine at every phase without code changes until phase 6; after that they port with the converter and a written porting guide.

**Games and the showcase repo**

- `mainframe-engine-showcase` (Forest, Neon) and the Demo bump the submodule after each phase and run their screenshots; any pixel change is a bug in the phase.
- At phase 6 the Demo ports first, as the reference; Forest and Neon follow with `mfe scene upgrade` and their behaviour nodes rewritten as systems. The Crowd game (#242) and the MOTH robots game (#347) are the first real consumers and should port early, since they gain the most.
- The `mfgame` template switches to systems in phase 6. `docs/engine/making-games-without-the-editor.md` gets an ECS version of each recipe.

**NativeAOT and trimming**

- No reflection anywhere in the ECS: component ids, sizes, codecs, bundles and query loops are generated. Components are `unmanaged`, so no `[DynamicallyAccessedMembers]` is needed for them.
- An analyzer rule (`MFG0xx`) rejects a managed field in a component and a capturing lambda in a system body.
- `just template-smoke-aot` and the per-OS NativeAOT export in CI run at every phase; phase 0 adds an AOT-published benchmark to compare JIT and AOT on the M5.

**Tests**

- The existing node tests stay as acceptance tests against the facades until phase 7, then are rewritten to systems or deleted with the API they cover.
- New ECS unit tests: archetype moves, chunk compaction on despawn, generation checks, command buffer ordering, change ticks, scheduler conflicts (two writers never run together), determinism (same input, same output across worker counts).
- Render tests: goldens must not change in any migration phase. A pixel diff blocks the phase.
- The 0-B allocation gate covers every system, including the scheduler and command buffers.

**Benchmarks**

- `Tests/MainframeEngine.Benchmarks` gains an `Ecs` group: the Doraku cases, 100k and 1M entity loops, creation from prefabs, propagation, extraction, culling, locomotion at 1,000 characters.
- Each phase records old and new numbers side by side in its PR and updates `baseline.json` from the M5 only (the 3070 Ti desktop is an optional NVIDIA check, not a target).
- `just bench-allocations` keeps every ECS benchmark at 0 B.

## Scenarios

- Given 1M entities with `LocalTransform` and `Velocity`, when the `FixedUpdate` integrate system runs on the M5 with
  all workers, then it finishes in ≤ 0.15 ms and allocates 0 B. Benchmark: `EcsBenchmarks.Integrate1M`.
- Given 100k visible mesh entities, when culling and the draw-list build run, then the draw list equals the node path's
  draw list and builds in ≤ 600 µs on the M5. Test: `RenderExtractionMatchesNodePath`.
- Given two systems that write the same component, when the scheduler builds its graph, then they never run at the same
  time, and the world state after 600 frames is identical with 0, 1 and 9 workers. Test:
  `SchedulerIsDeterministicAcrossWorkerCounts`.
- Given a format 2 Demo scene, when `mfe scene upgrade` converts it and the Demo loads the result, then its screenshot
  matches the format 2 scene's pixel for pixel. Test: `SceneUpgradeKeepsDemoScenesIdentical`.
- Given 1,000 characters with procedural locomotion, when one frame runs, then the gait and pose systems finish in
  ≤ 1 ms on the M5 and the recorded clips pass `AnimationChecks` as they do on the node path. Benchmark:
  `LocomotionCrowdBenchmarks.Frame1k` (`ProceduralLocomotionBenchmarks` adds each capsule's `MoveAndSlide`, which is
  phase 5's to speed up).
- Given a game written only with `[System]` methods and components, when it is published with NativeAOT and run
  headless for 600 frames, then the build has no trim or AOT warnings and its final state equals the JIT build's. CI:
  the template's NativeAOT smoke.

## Risks, open questions and decisions

The biggest risk is a long half-migrated period with two ways to do everything; the facades and per-phase gates contain it, and phase 7 has to be scheduled, not left as cleanup.

| Risk | Mitigation |
| --- | --- |
| Two models side by side for months confuse agents and people | `AGENTS.md` names which subsystems are ECS at each phase; an analyzer forbids new node types in migrated areas |
| Facade overhead makes phases 1–5 slower than today | Facades write components directly, no events; benchmark gate per phase compares against today's baseline |
| Archetype churn when tags flip often (visibility, LOD) | Hot flags are columns or bitmasks, not tags; benchmark structural changes in phase 0 |
| Hierarchies are awkward in archetype ECS | Depth-sorted propagation index; deep rigs (skeletons) stay as bone arrays in one component, not one entity per bone |
| Physics libraries are object-based | Bulk sync at the edge only (phase 5); no per-entity managed calls in hot loops |
| Game code breaks at phase 6 | Converter, porting guide, the Demo ported first as the example; facades kept one release after phase 6 |
| Overlap with G21c GPU-driven rendering | Phase 1 render chunks feed G21c's GPU instance buffers; whichever lands first, the other builds on it |

**Decisions for the owner**

- [ ] Approve the direction: pure ECS end state, node tree deleted in phase 7.
- [x] Approve in-house ECS with a Friflo fallback decided by the phase 0 spike. Decided 2026-12-23: in-house, 0.42 to 1.06 times Friflo's time on the M5 (ADR 0322).
- [ ] Confirm the M5 targets in the goals table, or give the entity counts your next game needs.
- [ ] Pick the first game to port at phase 6 (Crowd or MOTH).

**Open questions**

- Does a skeleton bone ever need to be its own entity (attachments, per-bone physics), or is `BoneAttachment3D` enough as a component that reads the pose array?
- Do networked games need rollback determinism now, which would make system order and fixed-point choices stricter?

**Next step once approved**: an ADR (next free number after 0312) recording the decision, `docs/engine/ecs.md`, and the phase 0 PR stack.

### Sources

- [Friflo.Engine.ECS release notes](https://friflo.gitbook.io/friflo.engine.ecs/package/release-notes) (fetched 2026-12-21)
- [Arch on NuGet](https://www.nuget.org/packages/arch) (fetched 2026-12-21)
- [Friflo's run of Doraku's ECS benchmark](https://raw.githubusercontent.com/friflo/Friflo.Engine.ECS/main/docs/doraku-benchmark.md) (2024-05-29)
- Engine sources: [Scene tree](../engine/scene-graph-and-nodes.md), [Jobs](../engine/jobs.md), ADRs
  [0289](../../memory/decisions/0289-editor-and-showcase-repos.md),
  [0291](../../memory/decisions/0291-editor-game-mode-frozen.md),
  [0293](../../memory/decisions/0293-job-system.md),
  `Tests/MainframeEngine.Benchmarks/baseline.json` (2026-12-15), at commit `62e536c`
