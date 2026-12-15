# Proposal: Speed and image quality (G21 architecture, G22 photoreal lighting)

**Status:** proposed, recorded for later (owner, 2026-12-15: "Don't start on anything yet … I'll do this later").
Nothing here is started.
**Milestone:** G21 Speed and G22 Photoreal lighting ([Milestones](../../milestones.md)). The owner places them
against M11 and the other open rows.
**Depends on:** the rendering PRs in flight landing first, one at a time: SSR (#279), block compression (#280), the
ocean depth fix (#281), then texture streaming phases 2–3.

## Problem

The owner's priorities for the engine are architecture and image quality, not features ([ADR 0290](../../../memory/decisions/0290-game-pulled-engine-scope.md)
already keeps features game-driven):

- **Fast:** quick boot, quick iteration, and frame time that scales to cities, crowds and forests.
- **Photoreal:** a game made on it should read as "that looks like real life". It should not carry an engine's
  signature look. A UE5 game is recognisable as UE5 (its default filmic curve and exposure, Lumen's soft, slightly
  lagging bounce, TSR's softness, default bloom and lens settings, shared scanned content). The target is physical
  ground truth, not another engine.

Content realism (textures, scans, art direction) is the games' job. The engine's job is the light, the shading and the
speed.

Agents write the code, so code style matters only through what it does to speed, scale and the image.

### Where the engine is today

Boot, measured on the Demo (Release, `net11.0`, MacBook Pro M5, three runs, 2026-12-15, from `GameHost`'s own log):

| | Time |
|---|---|
| First frame presented, warm | 0.94 s |
| Start scene on screen, warm | 1.62 s (scene loaded asynchronously in 0.32 s) |
| Whole process, cold first run | 4.3 s |

The log timestamps split the warm run roughly like this (from timestamps, not profiled):

| Phase | Time | Note |
|---|---|---|
| .NET start-up and JIT before the first log line | ≈ 230 ms | 1.15 s of user CPU over the whole run |
| SDL window creation | ≈ 365 ms | |
| Audio device | ≈ 150 ms | on the critical path |
| RmlUi and the first frame | ≈ 130 ms | |
| Scene warm-up after the load | ≈ 450 ms | mostly pipeline creation: MoltenVK translates SPIR-V to Metal |

Rendering, from `docs/design/` on 2026-12-15:

- Forward PBR (GGX, height-correlated Smith, Schlick, Lambert, split-sum IBL), no multiple-scattering compensation.
- A fixed light budget: 4 directional, 16 point and 8 spot lights, nearest-light selection ([ADR 0217](../../../memory/decisions/0217-nearest-light-selection.md)).
- Cached cascades with PCSS and contact shadows, a spot atlas, point cubes.
- Baked probe GI (SH L1) relit by the day/night cycle ([ADR 0300](../../../memory/decisions/0300-probe-relighting.md)), GTAO with bent normals.
- TAA/TAAU, histogram auto exposure, fitted ACES, physical bloom, the Hillaire sky, layer and volumetric clouds.
- Volumetric fog: a half-resolution 24-step march, sun only ([ADR 0171](../../../memory/decisions/0171-volumetric-fog.md)).
- No local reflection probes (a non-goal in [Rendering features](../rendering-features.md)), no area lights, no dynamic GI.

### The platform ceiling

The development machine is a Mac, and Vulkan reaches Metal through MoltenVK. MoltenVK's source (main @5189f8de,
v1.4.2) shows what that hides. `VK_KHR_shader_atomic_int64` is marked not available in `MVKExtensions.def`, and
`MVKDevice.mm` reports the 64-bit atomic features as false. There is no sparse residency (`sparseAddressSpaceSize = 0`),
no ray tracing or ray query, no mesh shaders. The M5 has all of these in Metal ([Metal feature set tables](https://developer.apple.com/metal/capabilities/)).

So:

- Nanite-style software rasterisation (64-bit `InterlockedMax`), hardware ray tracing and MegaLights-style
  stochastic lighting are out of reach through MoltenVK.
- The biggest visible gaps to photoreal are **lighting** gaps, and those close through MoltenVK today, in compute,
  without ray tracing.

## Goals

1. Start scene on screen under 1 s warm on the M5, measured by the benchmark set.
2. A frame architecture that scales: passes declared in a graph, resources bindless, the scene and its culling on the
   GPU, the CPU side spread across cores.
3. A native Metal backend, so the Mac can use what its GPU has.
4. Lighting that converges on physical ground truth: energy-correct shading, physical units, local reflections, many
   and area lights, dynamic bounce, volumetrics.
5. No engine signature in the default image: a neutral display transform, the grade left to each game.

## Non-goals

- New gameplay features. Those start from a game's issue (ADR 0290).
- The editor. Its Game mode is frozen (ADR 0291).
- Changing the host language. C# stays; see [Language and node model](#language-and-node-model).
- Nanite-class geometry, virtual shadow maps, hardware ray tracing and MegaLights now. See [Not now](#not-now).
- Content: textures, scans and art direction belong to the games.

## Language and node model

**C# stays.**

- Image quality is GPU work, written in Slang. The host language does not touch it.
- CPU speed comes from data layout. Per-frame code already allocates 0 B (a gate checks it). `Span`, SIMD, `unsafe`
  and NativeAOT bring hot loops close to C++. GPU-driven rendering moves still more work off the CPU.
- Iteration: an incremental C# build takes seconds and game code reloads without a restart. C++ builds and links take
  minutes, and agent-written C++ adds memory corruption and data races that tests catch late. Rust compiles slowly, and
  agents churn on its borrow checker.
- A rewrite would redo about 195k lines of engine and 102k lines of tests for no gain on screen.

**Nodes stay as the layer games author in, not the layer that scales.**

- Godot-style nodes suit agents: the idioms are everywhere in their training data, and scenes save, load and test
  easily.
- One object per thing with a virtual update per node does not scale. Godot's own docs say the node system's
  performance "is lower than when using simple APIs directly" and point at its servers for tens of thousands of
  instances ([Optimization using Servers](https://docs.godotengine.org/en/stable/tutorials/performance/using_servers.html)).
- The solarpunk-colonysim crowd spike shows the same here: culling stops at the node (24.3 ms from the street against
  9.0 ms from above), and its 1M citizens only ran in compute.
- Rule: hundreds to low thousands of authored things are nodes. Tens of thousands to millions of simulated things are
  server-owned packed data, on jobs ([ADR 0293](../../../memory/decisions/0293-job-system.md)) and the GPU.

## G21 Speed: the foundations, in order

Durations are estimates for one agent lane, including tests and docs.

### G21a Fast start (days)

- ReadyToRun for dev and Release runs (NativeAOT already works for exports).
- Window, audio device and content start-up in parallel instead of in sequence.
- Pipeline warm-up off the main thread, against the pipeline manifest M11 plans.
- `GameHost` already logs first frame and start scene times: add both to the benchmark set and track them.
- **Target:** start scene under 1 s warm on the M5.

### G21b Render graph and bindless resources (3–5 weeks)

- Passes declare what they read and write. The engine derives barriers and layouts, aliases transient memory, and
  schedules async compute. This is Frostbite's FrameGraph ([O'Donnell, GDC 2017](https://www.gdcvault.com/play/1024612/FrameGraph-Extensible-Rendering-Architecture-in)).
- One bindless resource table (descriptor indexing; MoltenVK maps it to Metal argument buffers) replaces the fixed
  set 0 slots and the 16-sampled-image budget per stage.
- It also removes a merge hazard: parallel rendering PRs today collide on set 0 bindings and the image budget.
- Built in M11's vocabulary, so M11's port changes no pass.
- **Trade-off:** bindless breaks the ABP 2022 mobile limits ([ADR 0285](../../../memory/decisions/0285-s6-vulkan-1-1-baseline.md),
  [binding budget](../rendering-features.md#binding-budget)), so bindless becomes a desktop tier and mobile keeps fixed sets. Owner's call.

### G21c GPU-driven scene (about 6 weeks)

The accepted [GPU-driven rendering](gpu-driven-rendering.md) proposal, placed here:

- the public compute API;
- instance data in GPU buffers;
- GPU instance and cluster culling;
- two-phase Hi-Z occlusion;
- indirect draws and culled shadow casters.

Assassin's Creed Unity drew about 250k objects in 2.3 ms of GPU time on an Xbox One this way
([Haar and Aaltonen, SIGGRAPH 2015](https://advances.realtimerendering.com/s2015/aaltonenhaar_siggraph2015_combined_final_footer_220dpi.pdf)).
Clustered lighting, virtual shadow maps, dynamic GI and any Nanite-like path build on it.

### G21d Native Metal backend (8–12 weeks)

- An `IGpuDevice` backend on Metal through [M11's abstraction](rendering-backend-abstraction.md), beside Vulkan
  (Windows, Linux).
- It opens 64-bit atomics, mesh shaders, ray tracing and sparse textures on the M5.
- Precompiled Metal libraries remove most of the 450 ms scene warm-up.
- **Owner's call:** [ADR 0143](../../../memory/decisions/0143-console-strategy.md) makes D3D12 M11's first new backend,
  for the consoles. Metal first serves the development machine; D3D12 first serves Xbox readiness.

### G21e A parallel frame (after G21b and G21c)

Scene update, culling and command recording spread across cores on the job system, instead of one main thread.

### G21f Platform bindings: off Silk.NET (2–3 weeks, before or with G21b)

Silk.NET is the engine's Vulkan, SDL and Assimp binding layer: 95 files use `Silk.NET.Vulkan`, about 30 its windowing,
input and SDL namespaces. It has stalled:

- 2.23.0 (January 2026) is its last release. 3.0 is a rewrite, still unreleased in December 2026.
- It keeps the engine on SDL2. SDL3 is current (3.4.22, December 2026) and SDL2 gets no new releases.
- Its windowing layer reports points, not pixels, under SDL, which is why the engine needs `Engine.FramebufferSize`.

Replace it, behind the engine's own types, so game code sees no change:

| Layer | Today | Replace with | Why |
|---|---|---|---|
| Vulkan | `Silk.NET.Vulkan` 2.23 | [Vortice.Vulkan](https://github.com/amerkoleci/Vortice.Vulkan) (3.4.0, November 2026, Vulkan headers 1.4.363), or bindings generated from the Vulkan headers with ClangSharp | Current headers and extensions; function pointers straight from the loader; maintained |
| Window, input, gamepads | Silk.NET windowing and input over SDL2 | SDL3 through the engine's own bindings, generated from SDL3's headers (the way `mfrmlui` wraps RmlUi), the window and input servers calling them directly | SDL3: pixel-density API, pen and touch, better gamepads, the GPU-friendly window flags; no abstraction layer between the engine and SDL |
| MoltenVK | `Silk.NET.MoltenVK.Native` | MoltenVK from the Vulkan SDK release the engine pins, under `MainframeEngine/runtimes/` like the other natives (`Native/natives.lock`) | Picks the MoltenVK version, instead of waiting for a Silk.NET release |
| Model import | `Silk.NET.Assimp` | The same, generated by ClangSharp, or a native shim | Stops the last Silk.NET dependency |
| Metal (G21d) | none | The engine's own bindings over the Objective-C runtime, as the Harness's `MacNative` does, or a C shim over metal-cpp | SharpMetal, the one C# Metal binding, has had no commit since November 2025 |

New packages and natives need the owner's agreement first (AGENTS.md). The binding cost is the same in any language:
each call is one native call through a function pointer.

## G22 Photoreal lighting, ranked by visible gain per week

Each runs through MoltenVK today and keeps the 0 B and validation gates. Ranked by visible gain against effort (the
gain and effort are estimates).

| Row | What | Why it shows | Depends on | Verify |
|---|---|---|---|---|
| G22a Shading calibration | Multiple-scattering energy compensation on the split-sum LUT ([Fdez-Agüera 2019](https://www.jcgt.org/published/0008/01/03/paper.pdf)); normal and roughness mip filtering; horizon fading for normal-mapped specular; a neutral display transform ([Khronos PBR Neutral](https://github.com/KhronosGroup/ToneMapping) or [AgX](https://github.com/sobotka/AgX)) as the default, ACES kept as an option | Rough metals stop going dark, specular stops shimmering, materials stop looking plastic; the default image carries no engine's grade. Near 0 ms | none | A white-furnace render test: a rough metal sphere under a uniform sky keeps its energy. One golden re-record for the batch |
| G22b Relit reflection probes | A `ReflectionProbe3D`: box-projected cube probes (about 256² a face) that store albedo and normal/depth at bake, then relight round-robin on the GPU from the sun, sky, clouds and probe GI; blended by influence volume, normalised by local probe irradiance, SSR on top ([Patry, Ghost of Tsushima, SIGGRAPH 2021](https://advances.realtimerendering.com/s2021/jpatry_advances2021/index.html)) | The biggest single gap: interiors, Neon, wet streets and every metal reflect their surroundings instead of the sky, and follow day and night | none (reverses the reflection-probe non-goal) | Render tests for a metal sphere in a closed room, a Neon corner and a day/night pair; 0 B per frame; update time in the GPU profiler against Tsushima's 0.7 ms on PS4 |
| G22c Physical units and camera | Lights in lux, lumens and candela, emissive in nits, exposure as EV100 from aperture, shutter and ISO (or automatic in EV space), pre-exposure for FP16 range, local exposure from a bilateral grid ([Lagarde and de Rousiers, Frostbite PBR, 2014](https://seblagarde.wordpress.com/wp-content/uploads/2015/07/course_notes_moving_frostbite_to_pbr_v32.pdf)); old scenes migrate | Day, night, indoors and outdoors balance by themselves; a window and the room behind it are both readable | G22a; before G22e–f so every new light is authored once, in real units | Every golden changes once: re-record in the merge lane and inspect; unit tests for conversions and migrations |
| G22d Ground-truth reference scenes | A furnace sphere, a closed room, a sunlit interior and a night street exported through glTF to a path tracer (Blender Cycles or Mitsuba) with matched camera, units and lights; render tests compare per pass (direct, indirect, reflections) within a tolerance | The image converges on physics, not on any engine's habits, including this one's. Every later change is judged against a reference, not taste | G22c | References stored beside the goldens; a per-pass error number in each rendering PR body |
| G22e Clustered forward lighting | A compute pass bins lights into a froxel grid; shaders read light lists from a storage buffer. Lifts the 16 point and 8 spot cap of ADR 0217; shadow-caster limits stay | Every lamp in Neon and a night city lights its surroundings, not only the nearest 24 | G21c's compute API (or a narrow internal one); G21b makes it simpler | A 256-light render test, a light-count heatmap in the dev overlay, a lit-pass benchmark, 0 B per frame |
| G22f Area lights | Rectangle lights through linearly transformed cosines ([Heitz et al. 2016](https://eheitzresearch.wordpress.com/415-2/)), tube lights for neon, a source radius on point and spot lights; shadows reuse PCSS with the light's size | Highlights take the shape of the lamp, window or tube; interiors stop looking lit by dots | G22e | Goldens against a reference integration of a rectangle light; LUT stability tests |
| G22g Screen-space GI and glossy SSR | The GTAO pass upgraded to a visibility bitmask that also returns indirect diffuse ([Therrien et al. 2023](https://arxiv.org/abs/2301.11376)), composited over the probes; stochastic ray reuse on the Hi-Z SSR for rough surfaces | Lamps and moving objects bounce onto nearby surfaces; rough floors reflect softly instead of noisily | #279 merged | Probe-only against probe + SSGI goldens; a ghosting test under camera motion |
| G22h Motion blur and film camera | Per-pixel motion blur from the velocity buffer (tile maximum plus reconstruction), the shutter tied to G22c's camera, a bokeh depth-of-field quality pass | Motion reads as filmed: little in screenshots, a lot in play | G22c | Velocity-view goldens; a moving-camera golden at a fixed seed |
| G22i Froxel volumetric fog | A compute froxel grid (about 160×90×64) with light from the sun's shadow maps, clustered local lights, the probes' sky and the clouds' shadow; transparents and particles read it; replaces the 24-step march ([Wroński, SIGGRAPH 2014](https://advances.realtimerendering.com/s2014/wronski/bwronski_volumetric_fog_siggraph2014.pdf)) | Glow and shafts around every lamp; fog that matches on glass and water | G22e | Cost against Wroński's 1.1 ms baseline; goldens for a lamp in fog and a window shaft |
| G22j Dynamic diffuse GI | GPU-updated probes: DDGI-style rays with hysteresis and Chebyshev visibility ([Majercik et al. 2019](https://jcgt.org/published/0008/02/01/)), traced in compute against a sparse distance field ([AMD Brixelizer GI](https://gpuopen.com/fidelityfx-brixelizer/)), or relit surfels; baked probes become the fallback | Bounce light that sees player-built and moving geometry and emissive surfaces, with no ray-tracing hardware. Walkaway's colony building needs this most | G21c | Indirect-only goldens for a room built at run time; cost against DDGI's 2.6 ms (hardware rays, RTX 2080 Ti) |

## Scenarios

Written from a caller's view. Each phase's proposal refines its own when it is planned.

G21 Speed:

- Given the Demo built in Release on the M5 with a warm cache, when it starts, then `GameHost` logs the start scene on
  screen under 1 s. Test: a `boot` entry in the benchmark set (G21a).
- Given two passes where B samples what A writes, when both are declared in the render graph, then B sees A's output
  and validation reports no hazard, with no barrier written by either pass. Test: `RenderGraphDerivesBarrier` (render
  test, validation gate) (G21b).
- Given a material that samples 40 textures, when it draws on a desktop device, then it renders through the bindless
  table with no binding-budget error. Test: `BindlessMaterialManyTextures` (render test) (G21b).
- Given the colonysim city from the street, when GPU culling and occlusion are on, then the street-view frame time is
  below the whole-map view's 9.0 ms. Test: the city benchmark (G21c).
- Given the render tests, when they run on the Metal backend, then they match the Vulkan goldens within the driver
  tolerance. Test: the render suite with `--backend metal` (G21d).
- Given a game that uses only engine types for its window and input, when the engine moves to SDL3 and new Vulkan
  bindings, then it builds and runs unchanged. Test: `just template-smoke` and the Demo screenshots (G21f).

G22 Photoreal lighting:

- Given a rough metal sphere under a uniform white sky, when it renders, then it reflects the sky's radiance within 2 %
  at every roughness. Test: `WhiteFurnaceKeepsEnergy` (G22a).
- Given a metal sphere in a closed grey room with one window, when the probes relight, then the sphere reflects the room,
  not the sky, and follows a day/night change within the probe update period. Test: `ReflectionProbeClosedRoom` (G22b).
- Given a scene with a 100 000 lux sun and a 800 lm interior lamp, when exposure is automatic, then both the window and
  the room are within the display range. Test: `PhysicalUnitsWindowAndRoom` (G22c).
- Given each reference scene, when the engine renders it, then its direct, indirect and reflection passes match the path
  tracer within the stored tolerance. Test: `GroundTruthReferences` (G22d).
- Given 256 point lights in view, when the lit pass renders, then each surface is lit by every light in range, with
  0 B per frame. Test: `ClusteredLights256` (G22e).

## Not now

| What | Why not | What would change that |
|---|---|---|
| Nanite-class geometry | Needs 64-bit atomics, which MoltenVK does not expose | G21d (Metal), or a 32-bit two-pass fallback; G21c builds the culling half both need |
| Virtual shadow maps | Worth it only once shadow passes can draw dirty pages alone | G21c's cluster culling; cached cascades and PCSS cover the current games |
| MegaLights, hardware ray-traced GI | Need ray queries | G21d on Metal, or a Windows/Linux-only extra after the compute path exists |
| Substrate, strand hair, heterogeneous volumes | Film-grade characters and effects no current game asks for | A game's issue (ADR 0290) |
| Replacing TAAU | TAAU already follows the TSR lineage | Ghosting tests that show FSR 2 or another upscaler clearly better |

## Open questions (owner)

1. Where G21 and G22 go against M11 and the other open rows.
2. Metal before D3D12 in M11 (G21d against ADR 0143).
3. Bindless as a desktop tier, with fixed sets kept for mobile (G21b against ADR 0285's limits).
4. The default display transform: Khronos PBR Neutral or AgX (G22a). Either way ACES stays as an option.
5. Reversing the reflection-probe non-goal (G22b).

## Human checklist

- Look at the G22d reference comparisons, not only the goldens, at each lighting milestone.
- Check day, night and interior balance on the M5's display after G22c.
- Boot feel after G21a: cold and warm, on the M5.

## Sources

Read between 14 and 15 December 2026. The full research notes, with quotes and fetch failures, are in the owner's
report "Agents, architecture and AAA rendering".

- Yuriy O'Donnell, "FrameGraph: Extensible Rendering Architecture in Frostbite", GDC 2017.
  <https://www.gdcvault.com/play/1024612/FrameGraph-Extensible-Rendering-Architecture-in>
- Godot Engine, "Optimization using Servers", Godot 4 docs.
  <https://docs.godotengine.org/en/stable/tutorials/performance/using_servers.html>
- Ulrich Haar, Sebastian Aaltonen, "GPU-Driven Rendering Pipelines", SIGGRAPH 2015 Advances.
  <https://advances.realtimerendering.com/s2015/aaltonenhaar_siggraph2015_combined_final_footer_220dpi.pdf>
- Khronos Group, MoltenVK `MVKExtensions.def` and `MVKDevice.mm`, main @5189f8de, 2026.
  <https://github.com/KhronosGroup/MoltenVK>
- Apple, Metal Feature Set Tables, 2026. <https://developer.apple.com/metal/capabilities/>
- Brian Karis, Rune Stubbe, Graham Wihlidal, "A Deep Dive into Nanite Virtualized Geometry", SIGGRAPH 2021 Advances.
  <https://advances.realtimerendering.com/s2021/Karis_Nanite_SIGGRAPH_Advances_2021_final.pdf>
- Daniel Wright, Krzysztof Narkowicz, Patrick Kelly, "Lumen: Real-time Global Illumination in Unreal Engine 5",
  SIGGRAPH 2022 Advances. <https://advances.realtimerendering.com/s2022/SIGGRAPH2022-Advances-Lumen-Wright%20et%20al.pdf>
- Sébastien Lagarde, Charles de Rousiers, "Moving Frostbite to Physically Based Rendering 3.0", SIGGRAPH 2014.
  <https://seblagarde.wordpress.com/wp-content/uploads/2015/07/course_notes_moving_frostbite_to_pbr_v32.pdf>
- Carmelo J. Fdez-Agüera, "A Multiple-Scattering Microfacet Model for Real-Time Image-based Lighting", JCGT 8(1), 2019.
  <https://www.jcgt.org/published/0008/01/03/paper.pdf>
- Jasmin Patry, "Real-Time Samurai Cinema: Lighting, Atmosphere, and Tonemapping in Ghost of Tsushima", SIGGRAPH 2021
  Advances. <https://advances.realtimerendering.com/s2021/jpatry_advances2021/index.html>
- Eric Heitz, Jonathan Dupuy, Stephen Hill, David Neubelt, "Real-Time Polygonal-Light Shading with Linearly
  Transformed Cosines", SIGGRAPH 2016. <https://eheitzresearch.wordpress.com/415-2/>
- Olivier Therrien, Yannick Levesque, Guillaume Gilet, "Screen Space Indirect Lighting with Visibility Bitmask",
  2023. <https://arxiv.org/abs/2301.11376>
- Bartłomiej Wroński, "Volumetric Fog: Unified compute shader based solution to atmospheric scattering", SIGGRAPH
  2014 Advances. <https://advances.realtimerendering.com/s2014/wronski/bwronski_volumetric_fog_siggraph2014.pdf>
- Zander Majercik et al., "Dynamic Diffuse Global Illumination with Ray-Traced Irradiance Fields", JCGT 8(2), 2019.
  <https://jcgt.org/published/0008/02/01/>
- AMD, "FidelityFX Brixelizer and Brixelizer GI", GPUOpen, 2024. <https://gpuopen.com/fidelityfx-brixelizer/>
- Khronos Group, "Khronos PBR Neutral tone mapper", 2024. <https://github.com/KhronosGroup/ToneMapping>
- Troy Sobotka, "AgX", 2023. <https://github.com/sobotka/AgX>
