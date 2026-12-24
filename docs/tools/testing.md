# Testing

## Purpose

How the engine is tested: fast unit tests, headless Vulkan render tests with golden images and two
gates (validation, allocation), and benchmarks with a stored baseline. Every recipe below is in the
[`justfile`](../../justfile); CI runs the same commands (see [Build & platforms](../export/build-and-platforms.md#ci)).

## Projects

The editor's tests (unit, UI, video, QA scripts, render smoke runs and their goldens) live in
[mainframe-editor](https://github.com/Mainframe-Games/mainframe-editor) since the repo split
([ADR 0289](../../memory/decisions/0289-editor-and-showcase-repos.md)).

| Project | Kind | Runs on |
|---|---|---|
| [`Tests/MainframeEngine.Tests`](../../Tests/MainframeEngine.Tests/) | xUnit v3 unit tests, no window/GPU | every OS in CI (`just test`) |
| [`Tests/MainframeEngine.RenderTests`](../../Tests/MainframeEngine.RenderTests/) | xUnit v3 render tests (also `mfe anim render`, G1.17) | lavapipe in CI and in Docker (`just render-tests-linux`), MoltenVK locally (`just test-render`) |
| [`Tests/MainframeEngine.RenderTests.Host`](../../Tests/MainframeEngine.RenderTests.Host/) | Console app that runs one scene | launched by the render tests |
| [`Examples/Demo/Demo.Tests`](../../Examples/Demo/Demo.Tests/) | xUnit v3 tests of the Demo game (own solution, not in `MainframeEngine.slnx`): scene files vs their builders, nav, every scene's panels; run by `build/demo-smoke.sh` and CI's `template` job, see [Demo](demo.md#tests-and-ci) | CI (`template` job), locally (`dotnet test Examples/Demo/Demo.Tests`) |
| [`Tests/Content`](../../Tests/Assets/) | Shared test assets (not a project): the showcase fixture scene, glTF test model, SpineBoy, sky, ambience, logo, a Spanish catalog; linked into the test projects' output | — |
| [`Tests/MainframeEngine.Benchmarks`](../../Tests/MainframeEngine.Benchmarks/) | BenchmarkDotNet, `MemoryDiagnoser` | locally (`just bench`) |
| [`Tests/MainframeEngine.CrashTests.Fixture`](../../Tests/MainframeEngine.CrashTests.Fixture/) | A `GameHost` game that crashes on purpose (`++ crash=managed\|ready\|thread\|task\|failfast\|stackoverflow\|native`, and `error\|check\|hang\|quit` for [run reports](run-reports.md)), headless | launched by `MainframeEngine.Tests` (`Crash/CrashProcessTests`, `Runs/RunReportProcessTests`): real crashes never take the test run down ([Crash reporting](crash-reporting.md#tests)) |

The test projects run through VSTest (`Microsoft.NET.Test.Sdk` + `xunit.runner.visualstudio`, with
`UseMicrosoftTestingPlatformRunner=false`) so `coverlet.collector` works; `just coverage` writes
Cobertura XML to `artifacts/coverage`. The engine exposes internals to the test assemblies with
`InternalsVisibleTo`.

Unit tests cover pure logic: `GameTime`/`FPSCounter`, `EngineOptions` defaults (validation on in
Debug, off in Release, `ContentScale` 0), the fixed-content-scale size math (`WindowPixelsTests`: layout points ×
scale → pixels, pixels ÷ display scale → OS window points; `UiServerTests`: a fixed `ContentScale` is the dp ratio of
`Dpi` layers while input keeps the display's pixels per point), the macOS Vulkan loader probe order, the shadow light-VP ring offsets and pass
indices, `ChooseUp`, the shadow-fallback matrix, `SpineNode` (scale setter, `SetAnimation` replace vs
`QueueAnimation`, Spine's update order, vertex growth past the initial capacity, atlas pixel release —
SpineBoy is linked into the test output and a non-Vulkan `IRenderer` skips GPU work), `NetBuffer` round trips
and the pool, `PeerId`/`NodeId`, `Log` filtering, camera matrices against
[Coordinate conventions](../math/coordinate-conventions.md), the 1200-byte std140 lights UBO (linear colours), the
PNG codec, `VulkanValidationLog`, the M3 meshes/materials suites
([Materials & meshes](../rendering/materials-and-meshes.md#testing): generators, bounds/culling, pipeline keys and cache, draw
sorting, mesh/material/texture serialization, `.mfmeta` import settings, the Assimp glTF import), and since M3: the GPU allocator through a fake device (`FreeListBlock`
alignment, granularity, best fit, fragmentation/coalescing, randomised invariants; memory-type choice,
dedicated path, block reuse and release, exhaustion fallback, stats), the staging ring (wrap-around,
release), the deletion queue (frame ordering, zero allocation), `ContentPaths`, the generated shader
limits against `limits.json`, the pipeline-cache header/file name/directory rules, `FrameData` (std140
size, near/far recovery), sRGB curves, the ACES tonemap, the swapchain-format choice and `SilkNativeResolver` (portable `runtimes/<rid>/native` probing). Tests that touch process-wide state (`NetBufferPool`, `Console`, `Log.LogLevel`)
share a non-parallel collection.

The scene system (M2) has its own suites under [`Scene/`](../../Tests/MainframeEngine.Tests/Scene/), with
test node and resource types in `TestNodes.cs` (registered by the source generator like a game's):

| Suite | Covers |
|---|---|
| `NodeTreeTests` | children/order, unique and sanitized names, the name index, owners, reparenting, `NodePath` (relative, absolute, `%unique`), `GetPathTo`, wildcards, freeing |
| `SceneTreeTests` | enter/ready/exit order, ready-once, built-in signals, children added during callbacks, priority/tree order, `SetProcess`, the fixed-step accumulator (clamp, substep cap, backlog drop), pause modes, `QueueFree` during iteration, deferred call order, groups, `NodeId` registry, `ChangeScene`, timers, input routing, shutdown |
| `SignalTests` | generated signal infos, connect/disconnect by name, `[SignalHandler]`, one-shot, deferred, auto-disconnect on free |
| `TransformTests` | Euler ↔ quaternion vs the legacy `Rx·Ry·Rz` matrices, model matrix, dirty propagation, global setters, `Reparent` keep/drop global, `LookAt`, notification batching, `Transform3D`/`Transform2D` math |
| `WorldTests` | visual registration order, light nodes ↔ `LightEnvironment`, active camera selection, camera sync vs the legacy camera, `WorldEnvironment` ambient, render-server resource tracking (non-Vulkan renderer), server ticking |
| `SerializationTests` | every property type round-trips, non-default-only output, LF-only files on every OS, encodings, owned-only saving, outside-the-tree instancing, groups/unique names, persisted connections and flags, nested instances (overrides, added children, sub-scene edits flowing through), self-instancing rejection, external resources and the cache, ref counting, UID stability across re-save and file moves, asset database scan/meta/index, migrations, `MissingNode`, error reporting, the showcase fixture scene re-saving byte-identically |
| `GeneratorTests` | `CSharpGeneratorDriver` over game-like sources: emitted registration compiles, loads in a collectible context and works (properties, groups, hints, signals, migrations, abstract/tool/TypeName), every diagnostic, incremental caching; the engine's own registrations |
| `SceneTreeAllocationTests` | **0 bytes** over 120 steady-state ticks of a 10 002-node tree (physics, process, transform propagation and notifications, input, groups) and over `GetNode` lookups |

The networking suites live under [`Networking/`](../../Tests/MainframeEngine.Tests/Networking/), with networked test
node types in `ReplicationTestNodes.cs` and `NetHarness` (a server and clients, each with its own `SceneTree` and
`MultiplayerApi`, over `LoopbackTransport`, optionally degraded by a seeded `SimulatedTransport`, stepped at a fixed
60 Hz on a manual clock):

| Suite | Covers |
|---|---|
| `ReplicationTests` | handshake and peer ids, spawn with initial state, networked descendants, every codec type, delta size (only the changed member), derived types, spawn under networked/path parents, nested spawn and despawn cascade, spawn+free in one frame, freeing a descendant, late join (full state, absent descendants, authority), authority replication, locally freed nodes not stalling acks, bandwidth stats, tick rate |
| `RpcTests` | authority client → server with `RemoteSender`, local refusal and forged calls rejected by the server, server-only RPCs, targeted calls, unreliable `AnyPeer`, `CallLocal`, offline calls, derived wire indices, RPC after a same-frame spawn, unknown ids and bad indices |
| `InterpolationTests` | buffer blending, hold samples, extrapolation clamp, capacity, every blend type (quaternion extrapolation), client motion matching the server's samples at `RenderTick`, extrapolation stopping when snapshots stop, still members not drifting, interpolation off |
| `ConnectionLifecycleTests` | owned nodes despawned (or handed back) when a client leaves, server shutdown, kicks, registry and replication fingerprint mismatches, handshake timeouts (both sides), silent peers, misuse |
| `TransportTests` | multi-client loopback, `SimulatedTransport` latency, seeded loss/duplication, jitter reordering (reliable stays ordered), replication converging under 10–30 % loss with jitter and duplication |
| `TransportHandoffTests` | `NetworkAddress` parsing/formatting, connect lists, selector fallback, a lobby connect string connecting a `MultiplayerApi` over loopback |
| `ReplicationGeneratorTests` | emitted state/dispatch/senders compile, load and round-trip in a collectible context, RPC parameter names that clash with generated locals, every MFG007–MFG009 diagnostic, the handshake fingerprint ignoring unrelated registered types |
| `NestedSceneReplicationTests` | scenes registered by path and UID from `.mfscene` files, nested scene instances replicating |
| `EnetReplicationTests` | real ENet: a server and two clients in-process (spawn, authority RPCs, server RPCs, leave, shutdown) |
| `ReplicationRobustnessTests` | review regressions: a throwing client RPC is contained (and optionally kicks), despawn handlers freeing other nodes, snapshot byte budgets (spread and converge, also under loss), stalled acknowledgements disconnect, malformed spawns and snapshot lengths, connect-string fallback after a failed attempt, misuse (tick rate while running, unknown authority, kicked peers stop receiving), messages from non-server peers ignored |
| `ReplicationAllocationTests` | **0 bytes** over 240 frames of a server and a client with 100 interpolated boxes moving and RPCs both ways |

Audio (M7) suites live under [`Audio/`](../../Tests/MainframeEngine.Tests/Audio/). They run the real SoundFlow mixer
graph on the **manual null device** (`AudioDeviceMode.NullManual`): `RenderNullDevice(frames, capture)` renders on the
test thread into a buffer, so levels, panning, ramps, pitch and timing are asserted on output samples. Test sounds
(`Assets/Audio/`, stored in LFS) are generated: a 440 Hz mono 16-bit WAV, and a 440/660 Hz stereo tone as OGG, MP3
and FLAC; WAV layouts are written by the tests themselves.

| Suite | Covers |
|---|---|
| `AudioMathTests` | dB conversions, every attenuation curve against its formula (monotonic, max-distance cut, rolloff, custom curve, NaN safety), listener-space projection (orientation, elevation, scale), the pan law, doppler, 2D attenuation |
| `SpscRingTests` | the lock-free ring: FIFO across wrap-around, batch publishing, slot references released, a two-thread 2-million-item ordering stress |
| `AudioDecoderTests` | WAV 8/16/24/32-bit PCM, float 32/64, `EXTENSIBLE`, extra chunks; 5.1 downmix; OGG (NVorbis), MP3 and FLAC (miniaudio) content checks; sample-accurate decoder seeks; memory/stream/auto load modes, shared clips, error reporting; `.mfmeta` import settings |
| `AudioServerTests` | default layout, real-time null device, broken layout fallback, unity gain through the bus chain, voice × bus × master volumes, mute and solo (incl. nested solo), one-shot finish, click-free stop, play + stop in one batch, stealing (priority → quietest → oldest, rejection), node polyphony, `Finished` only on natural ends, autoplay/exit, pause vs `ProcessMode` (`Pausable`, `Always`, `WhenPaused`, `Disabled`, `StreamPaused`), resampling and pitch, seek/position, 3D panning/attenuation/zipper bound/listener rotation, camera as listener, distance low-pass, doppler, streamed loop continuity and finish, streamed vs memory sample equality, bus layout save/load/apply with effects, runtime layout swap, unknown bus / broken stream |
| `AudioSerializationTests` | every audio node property and a shared inline `AudioStream` round-trip through `.mfscene` byte-identically; defaults write nothing; scene audio plays in a tree; the showcase fixture scene's ambience plays |
| `AudioRegressionTests` | review regressions: the engine reverb (tail, decay, 0 B), a bus with every effect mixing at 0 B, a seek racing a stream's natural end, stream seek position, a stream whose file vanishes (error, no `Finished`), stream generations never read into the next one, NaN pitch/velocity sanitizing, listener switches not causing doppler, whole-or-nothing command batches, unsent graph swaps disposed |
| `GranularSoundTests` | granular sounds: the same grains for a seed and for every block size, a parameter sweep against recorded loudness, each curve target, density at constant power, regions, durations, the grain limit, `GranularParams`, changes waiting on a full command ring, what is left out, `.mfres` round-trip; **0 bytes** with sweeps and short sounds taking over voices |
| `AudioAllocationTests` | **0 bytes** over 300 frames of tree tick + `AudioServer.Process` + rendering on the same thread, with 8 moving 3D voices (every attenuation model, low-pass, doppler), a streamed music loop, a 2D voice, UI one-shots finishing and restarting, `PlayOneShot`, pause toggles and bus fader changes |

Physics (M6) has its suites under [`Physics/`](../../Tests/MainframeEngine.Tests/Physics/), on headless trees with
the physics servers (`PhysicsHarness3D`/`PhysicsHarness2D`; 3D single-threaded). Box2D keeps worlds in a process-wide
table, so the 2D suites share the non-parallel `SerialBox2D` collection.

| Suite | Covers |
|---|---|
| `Physics3DTests` | free fall, rest and sleep, static moves, layer/mask OR semantics (incl. runtime changes on resting bodies), gravity scale, axis locks, contact monitor, areas (static/character bodies, mask, `Monitoring`), removal and `QueueFree` during signals, dispatch order, main-thread dispatch, lifecycle, shape rebuilds, kinematic pushing, server disposal, default server registration |
| `Physics3DQueryTests` | raycasts (closest, exclude, mask, misses, moved bodies, areas ignored), shape casts, overlaps, concave/height-map shapes, every shape with scale, `MoveAndSlide` (floor, walls, 30° slope, steep slope, ceiling, snap down a step, recovery, pushing crates), interpolation (exact lerp, physics pose in `OnPhysicsProcess`, teleport, pause) |
| `Physics2DTests` | the same behaviours on Box2D in pixels |
| `PhysicsSerializationTests` | every 3D/2D body and shape round-trips through `.mfscene` (shared resources stay shared), a loaded 2D scene simulates, every type is registered |
| `Navigation/` suites (G3a) | grid A* and JPS (optimality against Dijkstra on 200 seeded grids, golden maze), point graphs, maps and sync points, the physics bake, the RLE data, agents; `NavigationAllocationTests`: **0 bytes** over 300 ticks of 64 agents chasing moving targets on a 128 × 128 grid with cell edits and the debug draw ([Navigation → Tests](../navigation/navigation.md#tests)) |
| `PhysicsAllocationTests`, `Physics2DAllocationTests` | **0 bytes** per steady-state frame with ~500 bodies, monitors, areas, characters, debug draw and every query (3D single- and multi-threaded); 2D: 0 bytes beyond Box2D.NET's own step allocations (one joint of each 2D type included) |
| `Joints3DTests`, `JointBreakTests`, `Physics2DJointTests`, `Ragdoll3DTests`, `PhysicalBonesTests`, `JointAllocationTests` | joints, breaking, ragdolls and physical bones ([Physics joints → Tests](../physics/physics-joints.md#tests)); 0 bytes per frame with 320 3D joints  |
| `JobSystem/` (#242) | the [job system](../engine/jobs.md): every chunk once, dependencies, completion on the caller, failures, stale handles, the thread index, worker-count changes, profiler zones per thread; `ScheduleAndCompleteAllocateNothing`: **0 bytes** on the caller and the workers (`JobScheduler.WorkerAllocatedBytes`: `GC.GetAllocatedBytesForCurrentThread` sees one thread) over 100 rounds of a three-job chain |
| `DebugDrawTests`, `FixedStepHookTests` | `DebugLines` primitives and cap, server debug draw; `BeforeFixedSteps`/`AfterFixedSteps` order and pause |

Skeletal animation (ADR 0207/0208) has its suites under [`Animation/`](../../Tests/MainframeEngine.Tests/Animation/):
`SkinnedImportTests` (the generated `character.glb`: skeleton, skin, clips, loop modes and events, CPU skinning, posed
bounds), `AnimationPlayerTests` (playback, crossfades, queue, events, process modes, `BoneAttachment3D`, round trip) and
`AnimationHeadlessTests` (events under `HeadlessHost`, **0 bytes** of steady playback with crossfades); see
[Animation and skinning → Testing](../animation/animation.md#testing).

Compute (docs/shaders/compute.md) has `Rendering/ComputeShaderBuildTests` (a kernel's layout from slangc's reflection,
refused bindings, the build and its lock, with slangc), `Rendering/ComputePassTests` (a pass's setup checks) and
`Rendering/GpuInstanceSourceTests` (GPU instance sources' checks); see
[Compute → Testing](../shaders/compute.md#testing).

Projects and tooling (M10, engine side) have suites under [`Project/`](../../Tests/MainframeEngine.Tests/Project/)
(project file and migrations, `GameHost` options and `GameSession`, the editor link over real sockets, collectible
game-assembly load → unload → **GC-verified collection** → reload with Roslyn-compiled game assemblies), plus
`LogRoutingTests`/`LogSinkTests` (0 B when filtered) and `InputMapTests` (0 B polling); details in
[Projects & GameHost → Testing](../engine/project-and-gamehost.md#testing). The `mfgame` template is built and run by CI's
`template` job (`just template-smoke`), which then exports it for the host RID with `mf-export --preset`, unpacks the
archive and runs it `--headless`. CI's `native-aot` job (one per OS runner) exports it with `nativeAot` and separate symbols for
the runner's RID, checks it ships no managed assembly, PDB or runtimeconfig and that the symbols zip holds the native
symbols, and runs it `--headless` (`build/template-smoke.sh` with `NATIVE_AOT=1 HEADLESS_ONLY=1`; `just template-smoke-aot`).

Game export (G5) has `Project/ExportPresetFormatTests` (the `export` section and format 5) and
[`Export/`](../../Tests/MainframeEngine.Tests/Export/), which covers the export library with no SDK (globs, content
filter, natives pruning, icons, archives and their Unix modes, the plan's publish arguments, every validation code, the
runner end to end over a fake `dotnet publish`/`codesign`/`ditto`/`xcrun`, `mf-export` parsing and exit codes). The
editor repo tests its `ExportService`, dialog and menus, and an SDK-gated export of a template game; details in
[Game export → Testing](../export/game-export.md#testing).

The frame profiler (G10) has its suites under [`Profiling/`](../../Tests/MainframeEngine.Tests/Profiling/), in the
serial `SerialProfiler` collection because `Profiler` is process-wide: `ProfilerTests` (off records nothing; nesting
with `Auto` and `Begin`/`End` mixed; unbalanced scopes closed and counted; `Acquire`/`Release` and `Paused`; the
`AppContext` switch through `Profiler.ReadAvailability`; ring wrap and the history ring; a full thread ring drops and
counts; background threads record once named and land in the frame they ended in; a released lane is reused; counter
rules and GC counters; spikes survive a wrap and `FreezeOnSpike` waits for GPU data; literal and same-line markers;
allocation tracking; self/total statistics), `ProfilerAllocationTests` (**0 bytes** recording frames of scopes on two
threads with counters and spikes, and scopes while not recording), `ChromeTraceTests` (golden JSON, read back, a saved
history parses), `ProfilerLinkTests` and `ProfilerCommandLineTests` (see
[Projects & GameHost → Testing](../engine/project-and-gamehost.md#testing)). `Debugging/DevOverlayProfilerTests` (`SerialRmlUi`)
check that the overlay section holds the profiler only while expanded and shown, refreshes at 0 B and saves a trace under
the game's user data; the editor's `ProfilerPanelTests` are in the editor repo. See
[Profiler → Testing](profiler.md#testing).

The game UI (M8) has its own suites under [`UI/`](../../Tests/MainframeEngine.Tests/UI/), in the serial
`SerialRmlUi` collection because RmlUi is process-global: `RmlBindingTests` (the managed binding against the real
`mfrmlui`), `UiServerTests` (headless `UiServer` with `NullUiRenderer`: documents, layers, input routing, hot reload,
0 B per HUD frame) and `UiHelperTests` (input maps, reload batching, premultiplication, blur parameters, paths). See
[Game UI → testing](../ui/game-ui.md#testing).

## Render tests

```mermaid
sequenceDiagram
    participant T as RenderTests (xUnit)
    participant H as RenderTests.Host (child process)
    participant E as Engine + VulkanRenderer
    T->>H: dotnet Host.dll <scene> --out artifacts/render-tests/<scene> --capture 1,60 --hidden
    H->>E: Run() with MaxFrames, FixedDeltaTime = 1/60, EnableValidation, EnableFrameCapture, VSync off
    loop every frame
        E->>H: OnUpdate: CaptureFrame() on listed frames#59; allocation counter at window edges
        E-->>H: OnFrameCaptured → <scene>_frameNNNN.png
    end
    H->>T: result.json (device, platform tag, validation counts + messages, allocated bytes, captures)
    T->>T: gates + golden comparison
```

- **Out of process.** Windowing must own the process main thread on macOS (Cocoa), and a driver crash
  then fails one test, not the run. The host is referenced by the test project, so it sits in the test
  output folder; the runner launches it with `DOTNET_HOST_PATH`.
- **Deterministic frames.** `EngineOptions.FixedDeltaTime` gives every update the same delta, so frame
  *N* always shows the same pose. `CapturesAreDeterministicAcrossRuns` checks two runs are bit-identical.
- **Scenes** (in the host). They are described with the 1.x node types of `Tools/MainframeEngine.Upgrade`, which are data, and shown as the
  entities that `mfe scene upgrade` makes of them (`RenderTestGame.Show`, `ShownScene`): the scene class moves the data nodes and `ShownScene`
  writes their places to the entities, and `Shown.Get<T>(node)` is a component of a node's entity. A scene whose nodes have no counterpart
  fails (`LeftBehind`). What a node drew in `OnDraw` is a `Drawn` with a `CanvasDrawing`, a sub-viewport an `OffscreenView` (`Show(root, view)`), and a
  document without a file `ShowDocument(rml)`. Only `render-extraction` is still a tree of engine nodes:
  `lit-shapes` (procedural sky, grid, floor quad,
  two boxes, one shadow-casting directional light), `multi-light` (same geometry, directional + spot +
  point shadow casters; self-checks that every shadow sub-pass's ring slot holds its own matrix),
  `spine` (adds SpineBoy, content linked from `Tests/Content`), `spine-no-shadows` (Spine and shapes with
  no `ShadowSystem`: the fallback shadow set), `spine-small-scale` (the `spine` scene at `SpineScale` 0.005 with a
  4× node scale; compared with the `spine` golden), `spine-shadow` / `spine-shadow-quads` (ADR 0204: SpineBoy's
  alpha-tested shadow under a 20° sun vs the quad shadow of `ShadowAlphaThreshold` 0), `spine-shadow-spot` /
  `spine-shadow-omni` (the same through a spot tile and a point cube; `--count 1` quads), `spine-billboard` /
  `spine-billboard-yaw` (a `FixedY` and an `Enabled` + `FlipX` skeleton from two camera yaws; `--count 1` edge-on),
  `showcase` (mirrors the showcase fixture scene: the dev overlay with every panel expanded and a
  test panel, the light and axis screen gizmos, the audio bus mixer panel and the RmlUi HUD with bindings dirtied every frame, a
  streamed ambience and an orbiting doppler voice, and self-checks that both play, plus a stack of physics crates; not used for goldens because it shows timings), `color-pipeline` (a solid-colour sRGB
  panorama fills the frame; screen-gizmo rectangles; exposure changes on frame 8), `physics` (crates and a ball dropped on a
  floor and ramp), `physics-debug` (the same with
  collision-shape debug lines, drawn into the HDR scene target with sRGB-authored colours converted to linear),
  `physics-joints` (ADR 0211: a hinged plank bridge, a cone-twist box mannequin and a shelf whose breakable weld a crate
  breaks, with the joint debug draw; frame 90),
  `sky-grid` (only the procedural sky and the grid, camera inside the grid so lines pass beside and behind it), since
  M3 `materials` (textured, cutout, normal-mapped, emissive, mirrored and blended primitives), `gltf` (the generated
  glTF test model imported through Assimp, plus a mirrored instance), `instances` (`--count` boxes, default 1 000,
  one mesh and material; self-checks the batch statistics) and `mouse-look` (the lit-shapes scene with a mouse-look camera; self-checks the `--input` drag turned it) and `picking` (object-ID picks in the main view and a
  `SubViewport` shown through a `UiDocument` `<img src="engine://picking-preview"/>`; self-checked), and the game-UI scenes (M8) `ui-hud` (HUD over lit-shapes),
  `ui-effects`, `ui-text`, `ui-widgets` (documents in the host's `Assets/UI/` and the engine's widget demo;
  `--size` gives them larger windows), and the shadow scenes (M4) `csm`, `shadow-pcf`, `shadow-lights`,
  `shadow-cutout` and `shadow-shimmer` ([Shadow system → testing](../rendering/shadow-system.md#testing)), the G6 scenes `lod` (ADR 0245:
  levels of detail by distance, bias, an index-only level and a visibility range; self-checked at both pixel scales), `decals`
  (ADR 0246: albedo, normal, ORM and emission decals on PBR and Blinn-Phong surfaces with angle and distance fades; atlas
  rebuilds and selection self-checked; `--count 1` moves one) and `pbr-ibl-hdr` (a generated `.hdr` sky as RGBA16F, its sun
  reflected), `sprite-billboard` (ADR 0199:
  Y-billboard, flipped and full-billboard sprites with their shadows; `--count 1`: billboards off, edge-on), `spatial-shaders`
  and `spatial-shaders-taa` (ADR 0205: spatial surface shaders, ADR 0237 — a procedural ground, swaying multimesh stalks and shadows, a
  dissolve cutout from a `.mfres`, a rim next pass and overlay; picks self-checked; the `.slang` surface shaders' SPIR-V in the host's
  `Assets/Shaders`, `just canvas-shaders`), `spatial-cull` and `spatial-cull-taa` (issue #262: clockwise quads whose back
  faces an opaque `[cull(Cull.Disabled)]` spatial shader draws, picks and shadows like a `DoubleSided` standard material;
  a single-sided control stays culled), `viewport-material` (ADR 0216: a 2D sub-viewport's pattern and a 3D one's
  camera view on unshaded albedo, emission and a spatial shader sampler, filled in only after both views resize; `--count 1`:
  the view's box spins, the allocation run), `label3d`
  (ADR 0200: Snake Oil-style name tags behind a wall, one `NoDepthTest`; `--count 1`: depth-tested), `label3d-layout`
  (ADR 0251: multi-line, autowrap, a Cyrillic fallback, alpha cut, two `FixedSize` tags self-checked equal on screen),
  `label3d-batch` (ADR 0258: 300 labels over two fonts self-checked to draw in ≤ 3 calls per atlas page group and to pick;
  `--count 1`: labels sway and the camera orbits, 0 B), `label3d-exposure` (ADR 0257: at exposure 4, `--count 1` at 1:
  `IgnoreExposure` labels and panels keep their exposure-1 colour),
  `ui-markers` (ADR 0254: nameplates, a prompt, health, an edge-clamped waypoint, an occluded marker; `#3366cc` exact),
  `ui-panel3d` (ADR 0252: an angled `UiPanel3D` terminal with a gradient, clip mask and blur, a swatch panel, a
  sub-viewport monitor; the swatch turns green in the frame its document changes, the same-frame check; `--count 1`: the
  terminal's text changes every frame, 0 B), `gizmos` /
  `gizmos-taa` (the editor's gizmo list: 3 and 8 px lines, a shaded cone and box, debug lines lying on a crate and on a
  floor seen at a grazing angle; `GizmoRenderTests`: line widths and blended edges, the outlines under TAA, 0 B per
  frame; [Gizmos](../rendering/gizmos.md#tests)), `depth-precision` (ADR 0288: a red wall 1.5 km away with a green panel 2 cm in
  front of it, near plane 0.05 m; `DepthPrecisionTests.ReversedDepthResolvesDistantLayers` counts wall pixels inside
  the panel: every one of them on standard depth, none on reversed), `particles-campfire`
  and `particles-rain` (ADR 0206: additive flames and lit smoke with glow, `--count 1` glow off, `--count 2` TAA; 4,000
  rain streaks), `particles-stress` (the #120 budget: `--alloc` and `--perf` only), the GPU target's self-checked
  `particles-gpu-*` scenes and `particles-million`, and the 2D emitter's `particles-2d-match`, `particles-2d-draw` (the 0
  B gate) and `particles-2d` (golden) (ADR 0303; [Particles → tests](../rendering/particles-3d.md#tests)), `polygon2d-skin` (ADR 0202:
  a textured strip at rest and skinned to three bent bones, a vertex-coloured fan), `skinned` (ADR 0207: two imported
  skinned characters posed by their `AnimationPlayer`s with CSM and point shadows, an outline overlay and a hand-attached
  hammer and torch; self-checks the skinning dispatches and a pick on the raised hand; golden) and `skinned-crowd`
  (`--count` characters, default 12, crossfading: the 0 B gate with the prepass and TAA, and the 120 fps budget),
  `compute-readback`, `compute-chain` and `compute-dispose` (the public compute API: readback values and latency, passes
  across both stages, the 0 B gate, named GPU zones, disposal mid-run; self-checked; [Compute → Testing](../shaders/compute.md#testing)),
  `gpu-instances` (GPU instance sources: 3 of 10 instances a pass writes, drawn indirect in every pass; `--count` 0–3:
  still with a golden and picks, moving with and without last frame's instances, bounds outside the frustums), `canvas-group` (#109: overlapping
  squares in canvas groups faded by `Modulate` and `SelfModulate`; pixel checks against Godot's values, no golden), the forest-slice
  scenes (ADR 0151) `vertex-colors`, `multimesh` (`--count` instances, default 1 000; self-checked) and `foliage-wind`
  (`--count 1`: no wind) ([Materials & meshes → testing](../rendering/materials-and-meshes.md#testing)), and `terrain` (G8a: a
  Realistic `Terrain3D` noise hill with LOD levels under a low sun; self-checked, plus a 0 B gate while the camera orbits;
  [Terrain → testing](../worlds/terrain.md#testing)), `water` (ADR 0159: a carved stream and a pond with `WaterMaterial3D`
  under the procedural sky; self-checked, plus a 0 B gate while the camera orbits; [Water → tests](../worlds/water.md#tests)),
  `water-refraction`, `water-ssr` and `water-fall` (ADR 0173: a bent striped bed, a pillar reflected only with SSR, also
  under TAA and in a post-processed sub-viewport, a River3D fall with spray; self-checked, goldens, 0 B gates with TAA),
  `water-underwater` (#486: blended particles and glass under a clear pool show through it; pixel checks, golden),
  `terrain-faceted` (G8a.4: the Faceted `TerrainMaterial3D` default palette with a path, sand, rock, a banded and tinted
  lawn and a box's shadow on the facets; self-checked surfaces and tags, golden, a 0 B orbit gate that repaints a cell
  every frame), `terrain-splat` (ADR 0156: the `TerrainSplatMaterial3D` with four generated layers, a triplanar cliff and
  height-blended paths; self-checked, plus a 0 B orbit gate; `--count 4`, ADR 0296: the same map as 2 × 2 neighbouring
  tiles sharing the material, one packed copy of the layers self-checked, compared with the one-terrain golden), `terrain-blend` (ADR 0175: that ground with its macro texture
  and two rows of sunk boulders, `TerrainBlend` 1 and 0; self-checks the macro's heights and colours, golden, 0 B orbit
  gate) and the tree scenes (ADR 0158) `tree-realistic`,
  `tree-lowpoly` (an oak and a pine `Tree3D`; `--count 1`: no wind) and `tree-forest` (a `TreeScatter`; `--count` trees,
  default 160; a CPU device flies through at most 120 without sun shadows; with `--perf` or `--alloc` a fly-through;
  self-checked) ([Procedural trees → testing](../worlds/procedural-trees.md#testing)), `forest-mini` (G8d.15: the Forest's frame
  in miniature from engine assets only, no `Examples/Forest` content: a 32 × 32 m splat terrain of three generated
  layers, six Ez Tree trees (pine, aspen) with G8e.5's clusters, per-instance levels and impostors, grass, a carved
  `River3D`, a baked terrain-following probe volume, the physical sky, height and volumetric fog, histogram auto exposure,
  staggered PCSS cascades with contact shadows, under TAAU 0.75; self-checks the terrain under each tree, the stream as
  water, the splat tags, the grass, the bake and the sky's LUTs; golden at frame 90; a 0 B gate over 300 frames with the
  camera walking round the glade, on lavapipe without sun shadows; `ForestMiniTests`, [Forest → tests](https://github.com/Mainframe-Games/mainframe-engine-showcase/blob/main/docs/tools/forest.md#tests)), and the post-processing scenes (ADR 0163)
  `velocity` (a yawing camera and a gravity-less rigid body under the velocity view, self-checked against the camera's
  matrices; `--count 1` still with jitter, `--count 2` the allocation run) and `post-copy` (a test `BeforeTonemap` effect
  writing the scene colour through a pooled history; self-checked) ([Post-processing → testing](../rendering/post-processing.md#testing)),
  and the cinematic scenes (ADR 0168) `post-grade` (a colour chart of unshaded patches tiling the view; `--count` picks
  the baseline, an identity or a channel-rotation LUT, adjustments, or a tonemapper), `post-dof` (a box before a striped
  wall; far, near or no depth of field, `--count 3` everything at once with the camera turning) and `post-film` (flat grey
  and black bars: vignette, grain, aberration) ([Color pipeline → testing](../rendering/color-pipeline.md#testing)). Scenes that read `frame.clip.z` see t = frame / 60 s: `Engine` sums the
  fixed deltas into `FrameContext.Time`. The lit and physics scenes use `MeshInstance3D`s with primitive meshes since
  M3 (the physics crates share one `BoxMesh` and one material per colour). Every host scene runs audio on the silent
  null device.
- **Host hooks** (command line): `--size WxH` (layout points), `--scale S` (fixed content scale, see *Window* below),
  `--resize WxH@frame` (layout points, through `Engine.ResizeWindow`), `--toggle-vsync frame` (swapchain recreation
  mid-run), `--quit-error frame` (`Quit(ExitCode.Error)`; the host exits with `Run()`'s code and
  `result.json` records it), `--minimize frame` (minimise, restore after 1.5 s; the host fails if frames render while
  minimised) and `--input frame` (a synthetic SDL right-button drag, read by the `mouse-look` scene's camera), `--pipeline-cache dir`, `--count N` (scene size), `--perf warmup:frames` (wall-clock
  and CPU frame times: average and p95 in `result.json`, plus the shadow pass's CPU/GPU milliseconds), `--perf-on-cpu
  warmup:frames` (the `--perf` window on a CPU device such as lavapipe, which then quits after it: for tests that enforce
  timings only on a GPU), `--no-validation`,
  `--no-shadows` (every light's `CastsShadows` off), `--prepass` (`RenderServer.ForceDepthPrepass`), `--jitter` (the TAA
  projection jitter without TAA), `--velocity-view` (`RenderDebugView.Velocity`), `--profile` (G10: the profiler records
  from the first frame and the showcase expands the overlay's Profiler section; `ProfileProbe` puts `GpuZones` (average
  ms per zone), `TopCpuScopes`, `GpuZoneOrder`, the read-back latency, `ProfiledFrames` and the profiler's unbalanced and
  dropped counts in `result.json`: logged, not gated) and `--stream` (`gamehost`: streams profiler frames to an
  editor-link server in the host process; `StreamedFrames`). Scene self-check failures are reported in
  `SceneCheckFailures`; `result.json` also records the Vulkan device type (`DeviceType`), GPU allocator totals, shader-module count and the
  pipeline-cache bytes loaded. The runner points `MAINFRAME_PIPELINE_CACHE_DIR` at
  `artifacts/render-tests/pipeline-cache`.
- **Tests:** `LitShapesRenderCleanlyAndMatchGoldens`, `MultipleShadowCastingLightsEachUseTheirOwnMatrix`,
  `SpineRendersCleanlyAndMatchesGolden`, `SpineRendersWithoutAShadowSystem`,
  `SwapchainRecreationOnResizeAndVSyncToggleIsClean` (exact pixel sizes before and after the resize),
  `FixedContentScaleCapturesAtTheExactPixelSize` (`--scale 1` and `--scale 3` — 3 is no Mac or CI display's backing scale,
  so the window is always resized — at start-up and after a resize), `QuitWithErrorReturnsErrorExitCode`,
  `MinimiseAndRestoreIsCleanAndResumesRendering`, `ASyntheticRightDragLooksAroundThroughTheInputPath`,
  `ShowcaseSteadyStateAllocatesNothing`, `GameHostSteadyStateAllocatesNothing` (the `gamehost` run: a real `GameHost`
  with `ProjectSettings`, the default audio device playing a stream, a 240 FPS cap, SDL input, the hidden dev overlay,
  a `FileLogSink` and a HUD; real SDL events every measured frame, mouse motion, a key and a window event, each counted
  arriving at a node), `CapturesAreDeterministicAcrossRuns`,
  `PipelineCacheIsPersistedAndReloaded` (cold run writes, warm run loads; one file per application, background load on MoltenVK),
  `HdrTonemapSrgbTextureAndOverlayMatchTheReferenceMath` (scene pixels = sRGB decode × exposure → ACES →
  encode within ±2 at two exposures; screen-gizmo colour exact and blended in sRGB space),
  `PhysicsSceneRendersCleanlyAndMatchesGoldens` (frames 30, 150), `PhysicsDebugDrawRendersCleanlyAndMatchesGolden`,
  `PhysicsCapturesAreDeterministicAcrossRuns`,
  `ProceduralSkyAndGridMatchTheReferenceMath` (`SkyGridReference` recomputes each pixel's sky colour and
  projects the grid lines on the CPU: every pixel > 2 px from a line must be the sky within ±3, and every
  line over the ground must be visibly drawn — driver-independent, so it runs on both drivers without
  goldens), `MaterialFeaturesRenderCleanlyAndMatchGolden`, `ImportedGltfModelRendersAndMatchesGolden`,
  `ThousandInstancesBatchIntoAFewDrawsAndMatchGolden`, `ObjectIdPickingAndSubViewportsWork`,
  `TenThousandInstancesAllocateNothingPerFrame` (0 B over 120 frames with 10 000 instances) and
  `TenThousandInstancesRenderAtSixtyFps` (validation off, Release builds: the CPU frame time —
  `Engine.LastFrameCpuMilliseconds`, update + draw lists + command recording without GPU/swapchain waits — must be
  < 16.7 ms on every device; the wall-clock frame time too, except on a `VK_PHYSICAL_DEVICE_TYPE_CPU` device such as
  lavapipe, whose software rasterizer takes ~50 ms per frame of this scene). The
  multi-light test also asserts sub-allocation (≤ 16 `VkDeviceMemory`). `UiRenderTests`:
  `HudOverTheSceneMatchesGoldenWithExactSrgbColours`, `ClipMasksTransformsFiltersAndGradientsMatchGolden`,
  `TextMatchesGolden`, `WidgetLibraryMatchesGolden`, `UiCapturesAreDeterministicAcrossRuns`,
  `UiSurvivesSwapchainRecreation`. `ShadowTests`: `CascadesCoverTheShadowDistanceAndMatchGoldens`,
  `PcfSoftensShadowEdges`, `EveryLightTypeCastsShadowsAtOnce`, `DevOverlayShadowsPanelIsValidationClean` (the dev overlay is hidden in every scene unless it opts in;
  this one shows the Shadows panel, also across a resize),
  `ShadowsOfEveryLightTypeAllocateNothingPerFrame`, `CutoutMaterialsCastCutoutShadows`,
  `ShadowEdgesDoNotShimmerWhenTheCameraMoves`.
- **Profiler GPU zones** (G10, both drivers): `ProfilerGpuZoneTests.TheShowcaseRecordsEveryPassAsAZoneReadBackTwoFramesLate`
  (`--profile`, 150 frames) checks the pass-level zones in frame order (`Uploads`, `Shadows`, `Offscreen`, `Main pass`,
  `UI offscreen`, `Tonemap`, `Overlay`), durations ≥ 0, the read-back exactly `MaxFramesInFlight` frames late, no
  unbalanced scopes and a clean validation log (query resets outside render passes, debug labels); it skips on a device
  without graphics-queue timestamps. Structure only, never durations; no goldens (the profiler draws nothing unless the
  overlay shows it).
- **Window.** 320×240 layout points, hidden (`--hidden`); the swapchain still presents on MoltenVK and Xvfb. On macOS a
  hidden window also makes the process a background app (`SDL_MAC_BACKGROUND_APP`, `MacBackgroundApp`): no Dock icon,
  never activated, so render tests, smoke tests and QA runs do not take focus from the app you are typing in. The host
  sets `EngineOptions.ContentScale` (`--scale`, default `HostOptions.CanonicalScale`: **2 on macOS, 1 elsewhere**), so
  captures are exactly the layout size × the scale in pixels — 640×480 for the `moltenvk` goldens, 320×240 for
  `lavapipe` — whatever the backing scale of the display the window lands on (a 1× external monitor or a 2× Retina
  panel), and RmlUi's dp ratio and the gizmo scale are that scale too, so UI goldens match as well. The engine sizes the
  OS window for the display (640×480 pt on a 1× monitor, 320×240 pt on Retina) before the swapchain exists and fails
  start-up if the framebuffer cannot reach the request; `result.json` records the scale (`ContentScale`).
  Scene self-checks run at both scales (a Mac at 2, CI at 1), so a probe must hold at either: a patch of 1-pixel lines
  dense enough at 320×240 can leave empty rows at 640×480 (`subviewport-post`'s floor lines are 0.005 apart for that).
- **Comparing drivers at one resolution.** `--scale 1` on a Mac renders 320×240, the size of the lavapipe frames, so
  MoltenVK and lavapipe output can be diffed pixel for pixel.

### Running them

Targeted while developing, the full suite once before pushing:

```sh
just test-render-filter Water          # a bare word: FullyQualifiedName~Water (seconds to a few minutes)
just test-render-filter "FullyQualifiedName~TaaTests|FullyQualifiedName~TaauTests"
just test-render                       # the whole suite (about 20 minutes on an M-series Mac), once before the push
```

#### Render lock

`just test-render`, `test-render-filter`, `golden-update` and `render-tests-linux` run through
[`build/render-lock.sh`](../../build/render-lock.sh), which holds one machine-wide lock for the command:
`flock(2)` on `~/.cache/mainframe/render.lock` (`$XDG_CACHE_HOME/mainframe`), through Perl since macOS has no `flock(1)`.
Worktrees then queue for the one GPU instead of sharing it: five render suites at once on one Mac made each 2–3× slower
and broke timing and allocation checks. A second run prints `waiting for render lock held by <checkout> (pid, command,
since)` and waits; the lock belongs to the open file, so a run that is killed or crashes releases it. The Docker suite
takes the same lock, as lavapipe under emulation fills every core. CI calls `dotnet test` directly and takes no lock;
Windows recipes run without it.

### Frame capture

`Engine.CaptureFrame()` (requires `EngineOptions.EnableFrameCapture`) asks the renderer to copy the
frame being built. After the main pass, `VulkanRenderer` transitions the swapchain image
`PRESENT_SRC → TRANSFER_SRC`, copies it to a host-visible buffer, transitions it back, and after present
waits on that frame's fence and converts BGRA → RGBA with alpha forced to 255. `OnFrameCaptured`
receives a `FrameCapture` (`SavePng`). The swapchain only gets `TRANSFER_SRC` usage when capture is
enabled. The same API drives the render tests' captures.

PNG files are written and read by the in-house [`Png`](../../MainframeEngine/Src/Imaging/Png.cs) codec
(`ZLibStream`, adaptive filters; reads 8-bit RGB/RGBA non-interlaced).

### Golden images

Goldens live in `Tests/MainframeEngine.RenderTests/Goldens/<platform-tag>/<scene>_frameNNNN.png`. The
tag comes from the Vulkan driver ID: `lavapipe` (CI), `moltenvk` (local Macs), otherwise the driver
name. Every render test always runs its scene and enforces everything else it checks (validation, allocation,
self-checks, its own pixel assertions). Only the golden comparison depends on a golden existing for the current
tag: without one, `Gates.AssertMatchesGolden` skips just that comparison, reports an xUnit **warning** (CI also lists
the frame as a `No golden` annotation and in the job summary) and copies the frame to
`artifacts/render-tests/new-goldens/<tag>/`, ready to review and commit. The test itself passes or fails on its other
checks.

A pixel differs when any channel differs by more than **4**; a frame matches when at most **0.5 %** of
pixels differ. On mismatch the test writes `<name>.expected.png` and `<name>.diff.png` (differences in
red over a dimmed greyscale copy) next to the actual frame, and CI uploads the folder.

**Updating goldens:** run `just golden-update` (`UPDATE_GOLDENS=1`), look at every changed PNG, and
commit them with the change that caused them. PNGs are stored in Git LFS.

#### Recording goldens

`moltenvk`: `just golden-update` on a Mac. `lavapipe` (any change to rendered output needs both sets): from CI, with no
local Docker run. Push the branch (`git rm` the `lavapipe` goldens whose output changed on purpose first; a new scene has
none); the render-tests jobs pass, list each frame without a golden as a `No golden` warning, and upload it in their
`render-tests-<shard>` artifacts. Then

```sh
gh run list --workflow ci.yml --branch "$(git branch --show-current)"   # the run's id
just goldens-from-ci <run-id>   # its new-goldens/lavapipe/*.png into Goldens/lavapipe/ (new or replaced, listed)
```

([`build/goldens-from-ci.sh`](../../build/goldens-from-ci.sh); about a minute.) Locally with Docker instead
([Linux tests in Docker](#linux-tests-in-docker)), from the repository root:

```sh
just render-tests-linux        # optionally: just render-tests-linux --filter "FullyQualifiedName~SceneTests"
cp artifacts/linux/render-tests/new-goldens/lavapipe/*.png Tests/MainframeEngine.RenderTests/Goldens/lavapipe/
just render-tests-linux        # every test passes and "Every compared frame has a golden."
```

Then **look at every copied PNG** next to its `moltenvk` golden: the only allowed differences are the ones listed
below; anything else is an engine bug to fix, not a golden to commit. Commit the PNGs and run the render tests on lavapipe
twice more (Docker or CI): both runs must pass with no frame left without a golden (`CapturesAreDeterministicAcrossRuns` and the other determinism
tests cover run-to-run stability).

Expected `lavapipe` vs `moltenvk` differences (rasterizer, resolution and CPU, not bugs). Rendered at the same
resolution (`--scale 1` locally), the scenes with a grid differ in about 1.2 % of pixels (`shadow-lights`
1.5 %), all on grid lines; sky, floor, lit and shadowed surfaces match. `csm`, `shadow-pcf`, `shadow-cutout`,
`shadow-shimmer`, `gltf`, `instances` and `physics` frame 30 match to within ±4 on ≥ 99.99 % of pixels. The UI scenes
(`ui-*`), `picking` and `color-pipeline` lay out RmlUi in points, so compare them at their own sizes (the `moltenvk`
set is at scale 2): layout, colours and effects must match, glyph rasterization differs.

- **Resolution.** Frames are 320×240 (scale 1), not the 640×480 of the `moltenvk` set (scale 2), so the distant grid
  aliases more.
- **Line rasterization.** Distant 1-pixel grid lines step differently (scattered single pixels).
- **Lines on pixel boundaries.** The camera looks straight down −Z, so the Y (yellow) and Z (blue) axis
  lines project exactly onto the boundary between two pixel columns. Lavapipe rasterizes such lines as
  nothing or as dashes; Metal fills one column.
- **Coplanar lines.** Grid lines on the floor quad z-fight, because line and triangle depths are
  interpolated differently. Lavapipe shows the receding ones dashed; MoltenVK hides them.
- **Texture LOD.** Lavapipe picks mip levels slightly differently, so the high-frequency normal map on the
  `materials` sphere shades differently on ~0.7 % of the pixels (the bumps look the same).

Before the grid clipped its lines in the vertex shader ([Scene grid](../rendering/scene-grid.md#clipping-in-the-vertex-shader)),
lavapipe also dropped grid lines whose endpoints projected far off-screen and drew stray fragments that
covered the ground below the horizon with a grey haze; that was a real difference, not one of the above.

Lavapipe output changes with the Mesa/LLVM version in the runner image (recorded on Ubuntu 24.04:
`llvmpipe (LLVM 20.1.2, 256 bits)`, Mesa 25.2.8). If an image update breaks the goldens, re-record them as above
([Recording goldens](#recording-goldens)).

### Gates

| Gate | Rule | Where |
|---|---|---|
| Validation | 0 warnings and 0 errors from `VK_LAYER_KHRONOS_validation`, including teardown (leaks, in-use destruction) | every scene |
| Allocation | 0 managed bytes (`GC.GetAllocatedBytesForCurrentThread` on the main thread, plus the [job workers](../engine/jobs.md)' own totals, `JobScheduler.WorkerAllocatedBytes`) over 300 frames after 120 warm-up frames, host run with `DOTNET_TieredCompilation=0` (`HostRunner` sets it for every `--alloc` run); a failing run lists its first allocating frames (`AllocatingFrames`: bytes and frame time) in the test output, each with the profiler scopes that allocated in it, innermost first (an `--alloc` run records with `ProfilerOptions.TrackAllocations`; `AllocatingScopes`), so a gate that fails only on CI says where | `jobs` scene (`JobsScheduledInPhysicsAndCompletedInProcessAllocateNothing`: a chain scheduled in the physics step and completed in process); `showcase` scene, and again with `--profile` (`ShowcaseRecordingTheProfilerAllocatesNothing`: scopes on every engine path, GPU zones, counters, the overlay section's refresh; also 0 unbalanced scopes and 0 dropped events); `gamehost` run (a real `GameHost`, real audio device), and again with `--stream` (`GameHostStreamingProfilerFramesToTheEditorAllocatesNothing`) |

The debug messenger listens to WARNING and ERROR only, with a static `[UnmanagedCallersOnly]` callback,
and records into `IVulkanContext.Validation` (`VulkanValidationLog`: counters plus the first 64
messages). Without the layers installed the validation gate skips locally and fails on CI (`CI=true`).

The allocation gate's host runs without tiered compilation: tier-0 code of some generic BCL methods allocates where
the optimized code does not (the interpolated-string handlers' `AppendFormatted<T>` boxes each value until the
background JIT promotes it), and when that promotion lands depends on timing, so with tiering about one run in three
measured a few dozen frames of tier-0 text formatting. The gate checks the optimized code the steady state runs. Until
2026-12 only a few tests passed the variable and the other gates ran tiered; under CPU load (several worktrees' suites
at once) the probe-relight and 50k-multimesh gates measured a few hundred bytes (696 B over 120 frames) that never showed
alone, which fits tier-0 code still running when the starved background JIT is late, so `HostRunner` now sets it for
every `--alloc` run.

On a CPU device (lavapipe, CI) an allocation gate measures at most 60 frames of its window
(`HostOptions.CpuAllocationMeasuredFrames`; the warm-up is never shortened), and `Gates.AssertAllocationWindow` expects
that. There the frames are rasterised on the CPU, and the gates' frames were 58% of the suite's (2026-12). Whether code
allocates does not depend on the device: the whole window still runs on a GPU (`just test-render`), so a long-period
allocation (a camera lap, a turn of streaming) shows there first.

`LightProbeTests.FoliageLeavesPassTheirTranslucencyToTheBake` failed in full runs only: tree presets are loaded and
released by many parallel test classes, and `Resource.Release` dropped its count outside the loader's lock, so a
release racing another thread's `Load` lost a reference (fixed in `ResourceLoader.Release`;
`SerializationTests.LoadsAndReleasesOnManyThreadsKeepTheCountExact`). Unit-test classes that clear the process-wide
loader cache (`ResourceLoader.ClearCache`, also `HeadlessHost.Dispose`) belong to the `SerialResources` collection: run
in parallel, a clear between another test's `Load` and `Release` drops the reference it holds. Wall-clock
budgets in unit tests take the fastest of several windows (`Polygon2DSkinningTests`): other test threads preempt a
window now and then, while a real slowdown is in every one. On a 3-core macOS runner with coverage on, the fastest of
three still measured 5.6 ms against a 5 ms guard (about 0.3 ms alone), so such a class also runs in the `SerialTiming`
collection, alone.

Per-frame code must not allocate: use static lambdas with state (`ShadowSystem.RenderShadows<TState>`),
cached arrays, and bound numbers formatted by the RML (dev overlay panels bind `int`/`float`, not strings). Unit-test
allocation gates run in parallel with other test classes, so per-frame code must not rely on process-wide pools that
other threads share (`ArrayPool<T>.Shared` partitions): the in-process transports use a private `PacketPool` for that
reason (a loopback test once failed ~1 in 15 runs when another test thread drained the shared pool). The unit gates measure
through `AllocationGate.SmallestWindow` (`Tests/MainframeEngine.Tests/AllocationGate.cs`), which runs the steady-state window up to three times and keeps the smallest
count: with many test threads running, a window occasionally reported a few KB (always under one 8 KB allocation
quantum) that instrumentation placed in code that cannot allocate, and that never appears when the test runs alone. A
real per-frame allocation repeats in every window, so it still fails the gate.

The limit is 0 bytes and stays there. A byte threshold was considered and rejected: the noise is 2 to 7 KB, real
regressions have been as small as 120 B (a lock's first wait event), so a threshold wide enough for the noise passes
the leaks the gates exist for. What separates the two is repetition, not size. Every 0-byte gate therefore goes through
the gate: `AllocationGateTests.EveryZeroByteGateMeasuresThroughTheGate` fails a unit test that reads
`GC.GetAllocatedBytesForCurrentThread` itself (the three unit gates that failed CI on 2026-12-21, `Ocean3DTests`,
`RmlBindingTests` and `RagdollDriveAllocationTests`, each measured one window; no test on the gate did). The gate takes
two optional running totals: `elsewhere` adds bytes other threads allocated (`JobScheduler.WorkerAllocatedBytes`) and
`excluded` removes a library's own (`PhysicsSpace3D.LibraryAllocatedBytes`). A measurement of an event that happens once (a
thread's first blocking wait) repeats the whole scenario instead, through `AllocationGate.SmallestScenario`, and one that
checks a budget rather than 0 says why on its line with `// alloc-direct:`.
`AllocationGateTests` also checks the gate: bytes in one window are ignored, 24 B in every window fail.

Localization (M9) has its suites under [`Localization/`](../../Tests/MainframeEngine.Tests/Localization/) (collection
`LocalizationState`, since `Tr` is process-wide), with a fixture project (RML, scenes, a C# file) copied to the test
output: `TrTests` (catalogs, fallback chain, contexts, Polish/Russian plurals, format safety, interpolation, 0-byte
lookups), `RmlLocalizationTests`, `NodeLocalizationTests` (re-translation immediate/deferred/cross-thread),
`GettextFormatTests` (`.po`/`.mo`, byte equality with GNU `msgfmt` when installed — CI installs gettext on Linux),
`ExtractionTests` (runs the pinned `GetText.Extractor` local tool: `dotnet tool restore`) and `L10nCliTests`
(end-to-end `mf-l10n`); the game UI's translation (`UI/UiLocalizationTests`, in the `SerialRmlUi` collection, restoring
`Tr` through the fixture) includes a 0-byte gate over translated HUD frames. The render tests' `showcase` allocation gate
runs in Spanish with the RmlUi HUD. See [Localization](../localization/localization.md#testing).

### Linux tests in Docker

`just test-linux` and `just render-tests-linux` run CI's Linux jobs locally ([`build/linux/run.sh`](../../build/linux/run.sh)):
an `ubuntu:24.04` container for **linux/amd64** ([`build/linux/Dockerfile`](../../build/linux/Dockerfile): the apt
packages of `ci.yml` — `mesa-vulkan-drivers`, `vulkan-validationlayers`, Xvfb, the X libraries, gettext — plus
`libasound2t64`, which the GitHub runner image preinstalls, and the .NET SDK from `global.json` via `dotnet-install.sh`), with CI's environment
(`VK_DRIVER_FILES`/`VK_ICD_FILENAMES` = lavapipe, `SDL_VIDEODRIVER=x11`, `SDL_AUDIODRIVER=dummy`, `CI=true`). x86_64
matters: the `lavapipe` goldens are CI's x86_64 llvmpipe output, and physics after contact differs between x64 and arm64
(see below).

- The script sends the working tree — tracked and untracked-but-not-ignored files (so new goldens count), the Spine
  C# sources, and `.git` without LFS objects (SourceLink stamps the commit; from a linked worktree, whose `.git` is a
  file pointing at a host path, a self-contained `.git` built from the common dir plus the worktree's `HEAD`, index and
  Spine module; the worktree needs `git submodule update --init Plugins/Spine`) — into a cached volume
  (`mainframe-linux-work`; NuGet packages in `mainframe-linux-nuget`), builds the solution Release with
  `-warnaserror -p:CompileShaders=false`, and runs the suite: `unit` (engine tests and `mf-l10n check --msgfmt`), `render` (`xvfb-run … dotnet test Tests/MainframeEngine.RenderTests`, extra arguments passed through) or
  `all` (`build/linux/run.sh all`).
- Results land in `artifacts/linux/`: `TestResults/*.trx` and `render-tests/` (failed comparisons' actual/expected/diff
  PNGs; frames without a golden in `render-tests/new-goldens/lavapipe/`, also listed at the end of the run).
- Every checkout and worktree shares the one build volume, so its `bin/`/`obj/` stay warm whichever checkout ran last.
  Two things keep that safe ([`inside.sh`](../../build/linux/inside.sh)):
  - **One run at a time.** A run holds `flock` on `/work/.linux-tests.lock` from the sync to the end. A second run (from
    any checkout) prints which checkout and container hold it, then waits; Ctrl-C while it waits stops its container
    (`docker run --init`, killing the process group). The lock goes with the holder's process, so a killed run never
    leaves it stuck. A second run from the *same* checkout empties that checkout's `artifacts/linux/` when it starts.
  - **Sync by content.** The tree is synced with `rsync --checksum` without `-t`: only files whose content differs from
    the volume's copy are rewritten, and they get the current time, so they are newer than every output built from
    another checkout's version (MSBuild's incremental targets and `PreserveNewest` copies compare timestamps, and `tar`
    keeps the host's mtimes; syncing by time once let a run test another checkout's newer `.spv`). Unchanged files keep
    their stamps, so an unchanged tree rebuilds in seconds. A volume last synced by an older `inside.sh` (by time, from a
    checkout that does not have this yet) is detected by the missing `/work/.linux-tests.synced` marker, which that
    script's `--delete` removes, and every source is restamped once (one full rebuild).
- The container builds with `-p:CompileShaders=false`, like CI: it tests the committed `.spv`, not the `.slang`. After
  a shader edit run `just shaders` before a Docker run.
- The image is built on every run (cached layers; a Dockerfile change rebuilds from the changed instruction) and labelled
  with a hash of the Dockerfile and `global.json`; the script stops if the image's label does not match. Its build
  context is a temporary directory holding those two files (the legacy builder, without buildx, rejects a tar context
  on stdin with `-f`).
- Hosts: macOS (Docker Desktop, bsdtar) and Linux (GNU tar, with or without buildx); the script picks the tar flags
  for whichever `tar` it finds.
- Docker Desktop on Apple Silicon runs the container under x86_64 emulation (Rosetta): the first run builds the image
  and restores packages; later runs rebuild incrementally. Docker needs about 8 GB of memory. Emulated test processes can stall
  with every thread idle (seen ~190 tests into the parallel unit suite, while tests start processes, SDL and sockets;
  never on native x64): the image sets `DOTNET_EnableWriteXorExecute=0`, which makes it rare, every suite runs with
  `--blame-hang-timeout 5m`, and a run aborted that way (not one with failed tests) is retried once.
- The image's Mesa must match CI's for the goldens to match: both are Ubuntu 24.04's `mesa-vulkan-drivers`
  (recorded with `llvmpipe (LLVM 20.1.2, 256 bits)`, Mesa 25.2.8). An image update that changes the output needs the
  goldens re-recorded.

## Benchmarks

`just bench` runs every benchmark (`NetBuffer` write/read, replication capture/encode/decode at 100 and 1000
nodes, camera and model matrices, lights UBO packing, the mesh draw list for 10k instances
(`MeshDrawListBenchmarks`: build + sort opaque/transparent, instance writes), the scene tree: `ProcessTick10k`,
`TransformPropagationDirtySubtree10k`, `GetNodePathLookup`, `SceneSaveLoadRoundTrip1k`; GPU allocator
alloc/free and churn; audio: `CommandBatchEnqueueAndDrain64`, `AttenuationCurvesAllModels`,
`SpatialProjection32Emitters`, `ServerFrame32PositionalVoices`, `MixBlock480Frames32Voices`,
`MixBlock480FramesGranular`; physics:
`Step1kRigidBodies3D`, `Step1kRigidBodies2D`, `Raycast10k3D`; the game UI: `Update500Idle`,
`Update500DirtyBindings`, `Relayout500`, `Render500Callbacks`; `LocalizationBenchmarks`: `Tr` hit/miss/context
lookups, formatting, `TranslateMarkup`, locale switch; `ShadowSetupBenchmarks`: `PlanSunCascades`, `PlanEveryLightType`,
`PackAtlasElevenTiles`; `ProfilerBenchmarks` (G10): `ScopeOff` (the `AppContext` switch set, in its own process),
`ScopeIdle`, `ScopeRecording`, `ScopeRecordingWithAllocations`, `CounterAdd`, `EndFrame500Events`, `GpuZoneOffCpuSide`,
all 0 B; `NavigationBenchmarks` (G3a): 256² open field and maze, A* and JPS, 8- and 4-way, and a 64-agent repath tick,
all 0 B) and compares with
[`baseline.json`](../../Tests/MainframeEngine.Benchmarks/baseline.json): a benchmark
fails when its mean is **more than 10 % slower** or it allocates more per operation. A run fails too when a benchmark produces no result
or nothing runs at all (a filter that matches nothing, a build failure), and `just bench-baseline` then writes
nothing. BenchmarkDotNet builds the benchmarks from the project file recorded at build time (`BenchmarkProjectFile`
assembly metadata) instead of searching the repository, whose search also finds the copies in git worktrees under
`.claude/worktrees/` and then builds nothing. Results also land
in `artifacts/bench`. Baselines are machine-specific (the file records machine and runtime), so
compare on the machine that recorded them; refresh with `just bench-baseline` when a change is
intentionally slower or a new benchmark is added, and commit the file.

Whether code allocates does not depend on the machine. A benchmark that seems to is measured twice more and the smallest count holds: BenchmarkDotNet counts the whole process, whose threads get memory in blocks of 8 KB. `just bench-allocations` (`--allocations-only`) runs every
benchmark on a short job (1 launch, 3 warm-ups, 3 iterations of 100 ms, set on the host's own job: BenchmarkDotNet's
`--job short` replaces the toolchain that builds from the recorded project file) in the host's own process
(`InProcessEmitToolchain`: no generated project to build, which took as long as the benchmarks on CI), and fails only
when a benchmark that is 0 B in `baseline.json` allocates. A benchmark marked `[OwnProcess]` (`ProfilerBenchmarks.ScopeOff`
sets an `AppContext` switch the profiler reads once) runs in a child process, and the host merges its result.
`--shard k/n` runs the k-th of n shards of the benchmark classes (every class in exactly one, balanced on their benchmark
counts): CI's three `bench-allocations` jobs. The byte counts of benchmarks that allocate by
design (content loading, scene save/load, locale switch) drift by a few hundred bytes between runtimes, so only `just
bench` checks those. A benchmark missing from `baseline.json` is reported `NEW` and not checked until the baseline is
re-recorded.

BenchmarkDotNet 0.15.8 has no version entry for .NET 11 and throws `GetRuntimeVersion not implemented for
NotRecognized` while deciding on parallel builds; the host sets `ConfigOptions.DisableParallelBuild`, which skips that
check (the benchmarks build as one partition anyway).

The baseline was re-recorded on 2026-10-05 (M0–M10 complete, quiet machine). Against the previous entries, which
dated from the milestone that added each benchmark, four had moved, each investigated before re-recording:
`SceneSaveLoadRoundTrip1k` allocated 16 B more per node (`Node` grew 224 → 240 B with replication, localization and
`[Tool]` state; the modes are now bytes, 232 B); `SwitchLocale` allocates ~300 B more (listener isolation iterates
`GetInvocationList()`); `Node3DModelMatrix` (+1.5 ns) and `TransformPropagationDirtySubtree10k` (+10 %) bisect to the
M9 commit that added a field to `Node`, with no change to the transform code: padding the M2 `Node` to 240 B
reproduces it and removing the M6 transform hooks does not help, so it is object layout (where `Node3D`'s transform
fields land), not slower code. Shrinking today's `Node` to 232 B did not bring it back (the exact field offsets differ
from M2's), so the new numbers are the baseline.

## Related docs

[Build & platforms](../export/build-and-platforms.md) · [Engine lifecycle](../engine/engine-lifecycle.md) ·
[Vulkan renderer](../rendering/vulkan-renderer.md) · [Coordinate conventions](../math/coordinate-conventions.md)
