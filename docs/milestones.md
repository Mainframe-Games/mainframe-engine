# Milestones

Roadmap for Mainframe Engine. Each row links to a design doc: completed features link to the
current-state doc, and future features link to a proposal in [`design/future/`](design/future/).

The gameplay toolkit, the features most games need, is a set of small milestones (3D animation through Video editor)
whose rows keep their G numbers ([ADR 0283](../memory/decisions/0283-gameplay-toolkit-split-into-milestones.md)). They
do not depend on M11–M13 or on each other except where a section says so, so they can be interleaved, and the owner
can skip any row, or a whole milestone, that the games do not need.

**Legend:** ✅ done · 🚧 in progress · ⬜ planned · ⏭ skipped (not needed for now; its proposal stays)

```mermaid
flowchart LR
    M0["M0 Foundation ✅"] --> M1["M1 Stabilization ✅"]
    M1 --> M2["M2 Node system & scenes ✅"]
    M1 --> M3["M3 Materials, meshes & resources ✅"]
    M2 --> M3
    M3 --> M4["M4 Shadows v2 ✅"]
    M2 --> M5["M5 Multiplayer ✅"]
    M2 --> M6["M6 Physics ✅"]
    M2 --> M7["M7 Audio ✅"]
    M0 --> M8["M8 Game UI (RmlUi) ✅"]
    M3 --> M8
    M8 --> M9["M9 Localization ✅"]
    M2 --> M10["M10 Editor ✅"]
    M3 --> M10
    M8 --> M10
    M3 --> M11["M11 Backend abstraction / D3D12 / WebGPU"]
    M10 --> M12["M12 Mobile core (Android + iOS)"]
    M3 --> M12
    M4 --> M12
    M8 --> M12
    M11 -. "optional (native Metal later)" .-> M12
    M12 --> M13["M13 Mobile platform services"]
    subgraph GT["Gameplay toolkit (any order, each skippable)"]
        ANIM["3D animation 🚧"]
        SPR["2D sprites and tile maps ✅"]
        NAV["Navigation ✅"]
        SHIP["Shipping games ✅"]
        REN["Rendering ✅"]
        DEV["Developer tools ✅"]
        WORLD["World building 🚧"]
        SHOW["Showcases 🚧"]
        PHYS["Physics and paths ✅"]
        PUI["Player UI, input and accessibility 🚧"]
        VPLAY["Video playback ⬜"]
        SKEL["2D skeletal animation ⬜"]
        VED["Video editor 🚧"]
        ANIM -. "skeletons → ragdolls" .-> PHYS
        ANIM -. "timeline, animation graph" .-> SKEL
        REN --> WORLD
        WORLD --> SHOW
        SHIP -. "settings" .-> PUI
    end
    M10 --> GT
    M3 --> GT
    SHIP -. "saves → cloud saves" .-> M13
    SHIP -. "export presets → mobile export" .-> M12
    M11 -. "D3D12 base, GPU API" .-> CON["Consoles (PS5 + Xbox Series), after program access"]
    M12 -. "seams, AOT, cook" .-> CON
```

| Milestone | Theme | Status |
|---|---|---|
| [M0](#m0--foundation-) | Vulkan renderer, lighting, shadows, sky, Spine, tooling, SDL windowing | ✅ |
| [M1](#m1--stabilization-) | Fix correctness bugs blocking everything else | ✅ |
| [M2](#m2--node-system--scenes-) | Godot-style node tree, scene tree, scene files | ✅ |
| [M3](#m3--materials-meshes--resources-) | Materials, model loading, GPU memory, color, build pipeline | ✅ |
| [M4](#m4--shadows-v2-) | Cascades, PCF, atlas | ✅ |
| [M5](#m5--multiplayer-) | Message protocol, replication, Steam | ✅ |
| [M6](#m6--physics-) | Jitter2 (3D) + Box2D.NET (2D) physics nodes | ✅ |
| [M7](#m7--audio-) | SoundFlow audio nodes, buses, 3D panning | ✅ |
| [M8](#m8--game-ui-rmlui-) | RmlUi HTML/CSS game UI (also the editor's UI) | ✅ |
| [M9](#m9--localization-) | GetText.NET translations for code, UI and scenes | ✅ |
| [M10](#m10--editor-) | `MainframeEngine.Editor`, built on the game UI | ✅ |
| [Demo & polish](#demo--polish-) | Demo game project, ImGui → RmlUi dev overlay, project icons, demo download | ✅ |
| [3D animation](#3d-animation-) | Keyframe animation, glTF skinning, Claude-authored clips (`mfe anim`), root motion; posing tools and non-humanoid rigs (G1) | 🚧 |
| [2D sprites and tile maps](#2d-sprites-and-tile-maps-) | Animated sprites, tile maps (G2) | ✅ |
| [Navigation](#navigation-) | 2D/3D grids and navigation meshes, agents, avoidance, async queries (G3) | ✅ |
| [Shipping games](#shipping-games-) | Save games and settings, export from the editor, protected exports (G4, G5, G19) | ✅ |
| [Rendering](#rendering-) | PBR, 3D particles, LOD, decals, SSAO, Slang surface shaders (G6, G18) | ✅ |
| [Speed and image quality](#speed-and-image-quality-) | Fast start, render graph and bindless, GPU-driven scene, Metal; photoreal lighting (G21, G22) | 🚧 |
| [Developer tools](#developer-tools-) | Editor viewport tools, frame profiler, crash reports (G7, G10, G15) | ✅ |
| [World building](#world-building-) | Terrain, procedural trees, water (G8a–G8c) | 🚧 |
| [Showcases](#showcases-) | The Forest and its visual quality pass, Neon (G8d, G8e) | 🚧 |
| [Physics and paths](#physics-and-paths-) | Joints, ragdolls, paths (G9, G13) | ✅ |
| [Player UI, input and accessibility](#player-ui-input-and-accessibility-) | World-space UI, haptics and input glyphs, accessibility (G11, G12, G14) | 🚧 |
| [Video playback](#video-playback-) | Video in games (G16) | ⬜ |
| [2D skeletal animation](#2d-skeletal-animation-) | Engine-owned 2D skeletons, the Skeleton tab, constraints, animation graph (G17) | ⬜ |
| [Video editor](#video-editor-) | The editor's Video mode, a timeline editor (G20) | 🚧 |
| [M11](#m11--backend-abstraction--webgpu-) | Backend-neutral render API, D3D12 (Windows), WebGPU | ⬜ |
| [M12](#m12--mobile-core-android--ios-) | Android 10+ / iOS 16+ (arm64): lifecycle, touch, TBDR tiers, ASTC/KTX2, AOT, editor deploy, store builds | ⬜ |
| [M13](#m13--mobile-platform-services-) | IAP, achievements/leaderboards/cloud saves, ads + consent, notifications, analytics/crashes | ⬜ |
| [Consoles](#consoles-) | PS5 + Xbox Series X\|S: readiness now (M11 shape, seams, plumbing), private ports after program access | ⬜ |

---

## M0 — Foundation ✅

The engine runs on Windows, Linux and macOS (MoltenVK, including Apple Silicon at 120 fps in the
test game, later replaced by the [Demo](design/demo.md)). It renders a lit, shadowed 3D scene with a sky, a reference grid, an animated Spine character
and a debug overlay (an immediate-mode one then, the RmlUi [dev overlay](design/dev-overlay.md) since D2). Networking and Steam exist only as scaffolds. The last M0 item moves
windowing and input from GLFW to SDL2 (via Silk.NET 2.22), so later input, gamepad and Steam work builds on it.

| Feature | Status | Design doc |
|---|---|---|
| `Engine` base class, game loop, `GameTime`, FPS limiter, VSync | ✅ | [Engine lifecycle](design/engine-lifecycle.md) |
| Vulkan 1.2 renderer (swapchain, 2 frames in flight, resize) | ✅ | [Vulkan renderer](design/vulkan-renderer.md) |
| macOS / MoltenVK support (`VulkanLoaderBootstrap`, portability) | ✅ | [Build & platforms](design/build-and-platforms.md) |
| Node types: `Node3D`, `Box3d`, `Quad` (lit, flat color) | ✅ | [Scene graph & nodes](design/scene-graph-and-nodes.md) |
| Directional / point / spot lights, Blinn-Phong | ✅ | [Lighting](design/lighting.md) |
| Shadow maps (dir 2D, spot 2D, point cube) | ✅ ¹ | [Shadow system](design/shadow-system.md) |
| Procedural / panoramic / cubemap sky | ✅ | [Sky](design/sky.md) |
| Spine skeletal animation, lit + shadow-casting | ✅ | [Spine](design/spine.md) |
| 2D/3D cameras, fly camera controls | ✅ | [Cameras & input](design/cameras-and-input.md) |
| Scene grid 2D/3D | ✅ | [Scene grid](design/scene-grid.md) |
| Debug overlay backend, `Log`, axis and light gizmos (since D2: RmlUi `DevOverlay` + Vulkan `ScreenGizmos`) | ✅ | [Developer overlay](design/dev-overlay.md) |
| Shader set + SPIR-V | ✅ | [Shaders](design/shaders.md) |
| ENet client/server + pooled buffers (scaffold) | ✅ ² | [Networking](design/networking.md) |
| Steamworks wrappers (scaffold, inert) | ✅ ² | [Steamworks](design/steamworks.md) |
| Switch windowing and input from GLFW to SDL (macOS loader handoff via `SDL_Vulkan_LoadLibrary`) | ✅ | [Build & platforms: SDL2](design/build-and-platforms.md#windowing-sdl2) |

¹ Correct only with a single shadow-casting directional/spot light until M1 (per-pass light matrices).
² Scaffold only; completed in M5.

## M1 — Stabilization ✅

Fix the correctness bugs found while documenting M0, so every later milestone builds on a renderer
that is correct with multiple lights, any swapchain size, and validation enabled. Also bring the README
and CLAUDE.md back in line with the code.

| Feature | Status | Design doc |
|---|---|---|
| Per-pass shadow light matrix (dynamic-offset ring) | ✅ | [Shadow system: light VP ring](design/shadow-system.md#light-view-projection-ring) |
| Per-frame-slot resources; swapchain image-count robustness | ✅ | [Vulkan renderer: per-frame-slot resources](design/vulkan-renderer.md#per-frame-slot-resources) |
| Remove the double depth remap | ✅ | [Coordinate conventions: depth](design/coordinate-conventions.md#depth) |
| Depth hazard dependency, dynamic-indexing feature, depth-format features, explicit cull mode | ✅ | [Vulkan renderer](design/vulkan-renderer.md#render-passes) · [Shadow system](design/shadow-system.md#pipelines) |
| Spine without `ShadowSystem` (dummy set) | ✅ | [Shadow system: without a ShadowSystem](design/shadow-system.md#without-a-shadowsystem) |
| Exit code, validation in Debug only, overlay frame pairing and HiDPI, no busy-wait when minimised | ✅ | [Engine lifecycle](design/engine-lifecycle.md) · [Developer overlay](design/dev-overlay.md) |
| `SpineNode` scale, animation order, `SetAnimation`, vertex growth, pixel release | ✅ | [Spine](design/spine.md) |
| `SpineNode` alpha-tested shadows (`ShadowAlphaThreshold`, cascades/spot/point) and `Billboard` (ADR 0204, #122) | ✅ | [Spine](design/spine.md#shadows) |
| CLAUDE.md sync with the code (README synced 2026-10-05) | ✅ | [CLAUDE.md](../CLAUDE.md) |

## M2 — Node system & scenes ✅

Adopt a Godot-style node system. Everything in a game becomes a node in an engine-owned `SceneTree`:
- lifecycle callbacks, signals, groups and node paths;
- lights, cameras, the sky, physics, audio and UI as node types;
- servers behind the nodes instead of the static `Node.Initialize`.

Scenes and resources are saved as text files with stable UIDs. This is the foundation for the
editor and for replication. Physics, audio and UI nodes arrive with their milestones (M6–M8) on the server
registration pattern M2 defines; `Box3d`/`Quad` give way to `MeshInstance3D` in M3.

| Feature | Status | Design doc |
|---|---|---|
| Node tree: children, owner, unique names, `NodePath`, `GetNode<T>`, groups | ✅ | [Scene graph & nodes](design/scene-graph-and-nodes.md#the-tree) |
| `SceneTree`: lifecycle (enter/ready/process/physics/exit), pause, deferred calls, `QueueFree` | ✅ | [Scene graph & nodes](design/scene-graph-and-nodes.md#lifecycle) |
| `[Signal]` events + serializable connections | ✅ | [Scene graph & nodes](design/scene-graph-and-nodes.md#signals) |
| `Node2D`/`Node3D` with cached global transforms; lights, cameras, sky as nodes | ✅ | [Scene graph & nodes](design/scene-graph-and-nodes.md#transforms) |
| Servers (`RenderServer`, …) replace static `Node.Initialize`; `NodeId` registry | ✅ | [Scene graph & nodes](design/scene-graph-and-nodes.md#servers-and-render-nodes) |
| Input events routed through the tree (`OnInput` / `OnUnhandledInput`) | ✅ | [Scene graph & nodes](design/scene-graph-and-nodes.md#input) |
| `[Export]` + source-generated type registry (`MainframeEngine.Generators`) | ✅ | [Scene serialization](design/scene-serialization.md#property-model) |
| `.mfscene` / `.mfres` files, `PackedScene`, nested instances, UIDs + `AssetDatabase` | ✅ | [Scene serialization](design/scene-serialization.md) |
| Test-game scene loaded from a `.mfscene` file (today: every Demo scene) | ✅ | [Demo](design/demo.md) |

## M3 — Materials, meshes & resources ✅

Make the renderer scale beyond a handful of objects and support real content: shared pipelines,
textured materials, model loading, pooled GPU memory, non-blocking uploads, a linear/HDR color
pipeline, and shaders compiled as part of the build.

| Feature | Status | Design doc |
|---|---|---|
| Pipeline cache + per-frame shared descriptor sets | ✅ persisted `VkPipelineCache`, shader modules, set 0/1 (`FrameContext`, per view), state-hash `PipelineStateCache` for mesh pipelines | [GPU resources](design/gpu-resources.md#pipeline-cache), [Materials & meshes](design/materials-and-meshes.md#pipelines-pipelinestatecache) |
| `Material`, `Mesh`, `MeshInstance3D`, `Sprite3D`, textures (sRGB/UNORM per usage, GPU mips, `.mfmeta` settings); `Box3d`/`Quad` removed | ✅ | [Materials & meshes](design/materials-and-meshes.md) |
| Instanced, sorted batches (opaque by state, transparent back to front), frustum culling, instanced shadow casters, draw stats | ✅ | [Materials & meshes](design/materials-and-meshes.md#frame) |
| Model loading via Assimp (glTF/FBX/OBJ → `PackedScene`), import settings, import cache | ✅ | [Asset pipeline](design/asset-pipeline.md) |
| Object-ID picking (`PickAsync`), `SubViewport` offscreen views (shown through `engine://` UI textures) | ✅ | [Materials & meshes](design/materials-and-meshes.md#picking-object-ids) |
| GPU allocator, upload queue, deferred deletion | ✅ | [GPU resources](design/gpu-resources.md) |
| Linear lighting, HDR target, tonemapping, sRGB, Spine PMA | ✅ | [Color pipeline](design/color-pipeline.md) |
| Build-time shader compilation, includes, `ContentPaths` | ✅ | [Shaders](design/shaders.md), [Build & platforms](design/build-and-platforms.md#shaders) |

## M4 — Shadows v2 ✅

Production-quality shadows: cascades for the sun, soft filtering, and an atlas that cuts memory and
the sampler count.

| Feature | Status | Design doc |
|---|---|---|
| Cascaded shadow maps for the primary directional light | ✅ 4 cascades, practical split, sphere fit, texel snapping, blend, debug tint | [Shadow system](design/shadow-system.md#cascades) |
| PCF for 2D and cube maps; normal-offset bias | ✅ hard / 3×3 / Poisson 16, 20-tap cube disc, receiver + slope bias | [Shadow system](design/shadow-system.md#sampling-and-filtering) |
| Spot / secondary-directional shadow atlas | ✅ quadtree tiles, 6 shadow samplers (was 15), every spot casts | [Shadow system](design/shadow-system.md#atlas) |
| Per-light `CastsShadows`, resolution; allocation-free pass | ✅ exported on light nodes; per-pass caster culling; cutout casters | [Shadow system](design/shadow-system.md#settings-debug-and-statistics) |

## M5 — Multiplayer ✅

Turn the networking and Steam scaffolds into a working multiplayer stack: a typed message protocol,
server-authoritative node replication, a transport abstraction (ENet / Steam sockets), working lobbies, and Apple
Silicon support.

| Feature | Status | Design doc |
|---|---|---|
| Message header, registry, dispatch, public events | ✅ | [Networking](design/networking.md#wire-format) |
| Spawn/despawn (by scene UID), `[Replicated]` delta snapshots, interpolation, RPCs, authority | ✅ | [Networking: replication](design/networking.md#replication) |
| Connection lifecycle (handshake, fingerprints, timeouts, kick), bandwidth stats | ✅ | [Networking: replication](design/networking.md#handshake-timeouts-and-leaving) |
| `ITransport` (ENet, loopback, simulated bad network; Steam Networking Sockets stubbed ³) | ✅ | [Networking](design/networking.md#layers) |
| ENet osx-arm64 native | ✅ | [Natives](design/natives.md) |
| Steam init / callback pump; native packaging ³ | ✅ | [Steamworks](design/steamworks.md#engine-hook) |
| Lobby fixes, lobby → transport handoff, achievements persistence; avatars as textures ³ | ✅ | [Steamworks](design/steamworks.md#lobby--transport-handoff) |

³ At M5, Steam natives could not ship (the Steamworks SDK needs a partner login, and Steamworks.NET 2024.8.0 is x86-64
only), so Steam never started: `SteamSocketsTransport` and avatar textures were designed but not implemented, and the
lobby handoff falls back to ENet. See [ADR 0044](../memory/decisions/0044-steam-features-without-natives.md). Since
[ADR 0189](../memory/decisions/0189-facepunch-steamworks.md), Facepunch.Steamworks 2.4.1 replaces Steamworks.NET and
Valve's `steam_api` natives ship, so Steam starts on Windows, Linux and macOS (Apple Silicon too);
`SteamSocketsTransport` and avatar textures remain follow-ups.

## M6 — Physics ✅

Godot-style physics nodes on two pure-C# engines:
- **Jitter2** for 3D;
- **Box2D.NET** (a Box2D v3 port) for 2D, because Jitter2 is 3D-only.

Both run on a fixed timestep with interpolated rendering, collision layers, signals and queries. Shipped with a
custom `MoveAndSlide`, collision-shape debug drawing (`DebugLines`), allocation-free 3D steps and physics render tests;
editor gizmos follow with M10.

| Feature | Status | Design doc |
|---|---|---|
| `PhysicsServer3D` (Jitter2 2.15) + `PhysicsServer2D` (Box2D.NET 3.1) per world | ✅ | [Physics](design/physics.md#servers-and-spaces) |
| Body nodes (static, rigid, character, area) + `CollisionShape` children + shape resources | ✅ | [Physics](design/physics.md#node-model) |
| Fixed step, `OnPhysicsProcess`, interpolation | ✅ | [Physics](design/physics.md#fixed-timestep-and-interpolation) |
| Layers/masks, contact and area signals, raycast/shape-cast queries | ✅ | [Physics](design/physics.md#contacts-areas-and-signals) |
| `CharacterBody.MoveAndSlide`, debug draw | ✅ | [Physics](design/physics.md#characterbody-moveandslide) |

## M7 — Audio ✅

Audio nodes on **SoundFlow** 1.4.2 (MIT, miniaudio natives for every desktop platform including osx-arm64):
- an `AudioServer` with a bus mixer and pooled voices, fed by a batched lock-free command queue;
- in-memory and streamed sounds (WAV, OGG via NVorbis, MP3, FLAC);
- positional audio with engine-side attenuation curves, listener orientation, smoothing and optional doppler (the
  engine pans itself: SoundFlow's `SurroundPlayer` turned out unusable, see the ADR);
- a silent null device when no audio device exists, so startup never fails.

| Feature | Status | Design doc |
|---|---|---|
| `AudioServer`: device (null-device fallback), bus tree, batched command queue | ✅ | [Audio](design/audio.md#architecture) |
| `AudioPlayer` / `AudioPlayer2D` / `AudioPlayer3D` / `AudioListener3D` | ✅ | [Audio](design/audio.md#nodes) |
| `AudioStream` resources (memory vs stream), OGG via NVorbis | ✅ | [Audio](design/audio.md#streams-and-resources) |
| Positional audio: listener-space projection, attenuation curves, pan smoothing (engine panner, [ADR 0031](../memory/decisions/0031-positional-audio-engine-panner.md)) | ✅ | [Audio](design/audio.md#spatialization) |
| Voice pool, polyphony, stealing, pause handling | ✅ | [Audio](design/audio.md#voices) |
| Audio bus panel (the `AudioBusLayout` mixer inspector), audio range spheres in the editor viewport | ✅ (M10) | [Editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#resource-files-and-custom-inspectors) |
| Audio preview in the editor (FileSystem/inspector previews, ZzFX sound designer) | ✅; the engine no longer has ZzFX ([ADR 0304](../memory/decisions/0304-remove-zzfx.md)), and the sound designer leaves with the editor | [Editor → Audio previews](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#audio-previews), [ADR 0144](../memory/decisions/0144-editor-audio-previews-and-silent-edit-mode.md) |
| Music editor: song tab (arrangement, piano roll, mixer, render to WAV) with the built-in ZzFX instrument | ✅ done (2026-10-08): built-in instrument, `mfplughost` helper with Vorbis encoding, VST3 instruments/inserts, MIDI keyboard input and recording; gaps in the proposal's open questions | [Editor → Song tab](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#song-tab-music-editor), [Future: music editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/future/music-editor.md) |
| Music editor: built-in wavetable synth (2 wavetable oscillators, unison, 2 filters, envelopes, LFOs, mod matrix, FX chain, presets) | ✅ engine, presets, window, FX panels and goldens (#84, #85, #87, #89) | [Future: wavetable synth](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/future/wavetable-synth.md), [ADR 0195](../memory/decisions/0195-wavetable-synth.md) |
| Adaptive music: sections, layers, parameters and quantized transitions authored in the song editor, baked to stems for an `AdaptiveMusicPlayer` node | ✅ A1 logic, A2 runtime, A3 bake, A4 editor + Live preview, A5 Curves pane, transition popover and Baked audition, A6 editor link (protocol 6: the Target menu, reload after a bake), dev overlay Music panel and the Demo's Music scene | [Adaptive music](design/adaptive-music.md), [ADR 0196](../memory/decisions/0196-adaptive-music-baked-stems.md) |
| Draggable audio range handles in the editor | ✅ | [Editor viewport tools](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#range-handles-and-the-handle-api) (G7.3) |

## M8 — Game UI (RmlUi) ✅

HTML/CSS-style UI using **RmlUi 6.3**, through an engine-owned native binding and a Vulkan render
interface on the engine's device. This same stack is the editor's UI. Documents render into an offscreen
premultiplied sRGB layer composited after the tonemap (below the dev overlay), with clip masks, layers, filters and
gradients; the UI sees input before the scene tree.

| Feature | Status | Design doc |
|---|---|---|
| Native C ABI shim (RmlUi 6.3 + FreeType) and CI builds per platform | ✅ | [Native libraries](design/natives.md) |
| Managed binding: `LibraryImport`, SafeHandles, `[UnmanagedCallersOnly]` callbacks, ABI check | ✅ | [Game UI](design/game-ui.md#managed-binding-mainframeengineuirml) |
| `VulkanUiRenderer`: geometry arena, textures (`engine://`), scissor, transforms | ✅ | [Game UI](design/game-ui.md#rendering-vulkanuirenderer) |
| Clip masks (stencil), layers, filters, gradients | ✅ | [Game UI](design/game-ui.md#rendering-vulkanuirenderer) |
| `UiServer`, `UiLayer`, `UiDocument`, data binding, element events | ✅ | [Game UI](design/game-ui.md#uiserver-uilayer-uidocument) |
| Input routing, IME placement, clipboard, gamepad navigation | ✅ | [Game UI](design/game-ui.md#input-routing) |
| Hot reload, debugger (F8), shared widget library, bundled fonts | ✅ | [Game UI](design/game-ui.md#development-tools) |
| Demo panels as the game-UI reference; the F12 developer overlay | ✅ | [Game UI](design/game-ui.md#demo), [Demo](design/demo.md) |
| Inline IME composition (shim ABI 1.1 `TextInputContext`) | ⬜ | [Game UI](design/game-ui.md#known-issues) |

## M9 — Localization ✅

Translations with **GetText.NET**, using the gettext workflow (`.pot` → `.po` → `.mo`). Strings are
extracted from C#, RML documents and scene files, and the language can be switched at runtime.

| Feature | Status | Design doc |
|---|---|---|
| `Tr` API, catalog management, runtime locale switching | ✅ | [Localization](design/localization.md#runtime-api) |
| Extraction (C# extractor + `mf-l10n` for RML and scenes), `.mo` build step (in-house, `msgfmt`-identical) | ✅ | [Localization](design/localization.md#workflow) |
| `[Export(Translatable)]` scene strings, re-translation on locale change | ✅ | [Localization](design/localization.md#scene-strings) |
| RmlUi `TranslateString` hook, `no-tr`, translated attributes, per-locale fonts, live re-translation (`UiServer`) | ✅ | [Localization](design/localization.md#game-ui-rmlui) |
| Pseudo-locale for testing | ✅ | [Localization](design/localization.md#pseudo-localization) |

## M10 — Editor ✅

A Godot-style editor in a separate `MainframeEngine.Editor` project. It depends only on the engine
core, and its UI is built entirely with the M8 game UI stack (RmlUi).

| Feature | Status | Design doc |
|---|---|---|
| E1 Shell: editor csproj, `EditorApp`, RmlUi layout, Output panel, open/save scenes | ✅ | [Editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md) |
| E2 Scene tree + inspector (`[Export]`) + undo/redo | ✅ | [Editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#inspector) |
| E3 Viewport: render target in RmlUi, editor camera, ID picking, gizmos | ✅ | [Editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#viewport) |
| Icons over text: Tabler icon atlas (`just editor-icons`), `[EditorIcon]` + families for every node/resource type, tooltips, icons in the scene tree, inspector (every property), toolbar, menus, Output, dialogs; Godot-style create dialog (tree, fuzzy search, favourites, recent) | ✅ | [Editor: icons](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#icons) |
| E4 engine side: `project.mfproj` + `ProjectSettings`, `GameHost`, input actions, autoloads, `ILogSink` routing, editor link (play/stop/pause/reload, log streaming), collectible game-assembly load/unload/reload, `mfgame` template + CI smoke | ✅ | [Projects & GameHost](design/project-and-gamehost.md) |
| E4 editor side: Project Manager (recent projects, .NET SDK check), New Project wizard (`dotnet new mfgame`), Project Settings (every section, input map binding capture, undo), FileSystem panel (tree/list/grid, thumbnails, badges, create/rename/move with UID reference fix-ups, OS trash, drag and drop), Play (F5/F6/F7/F8, build errors and game logs in Output, several instances), code reload into a collectible context with scenes re-created | ✅ | [Editor: projects](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#projects) · [Play](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#play) · [FileSystem](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#filesystem-panel) |
| E5 Polish: signals tab, multi-select editing, 2D editing mode, resource files and `[CustomInspector]` example (audio bus mixer), editor settings (accent, autosave, external code editor), resizable inspector name column | ✅ | [Editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#signals) |
| Video editing mode: a Game\|Video toggle; Cutback's trimming (silence, idle gameplay from the recording sidecar), Whisper transcripts and filler-word cuts, edit by transcript, a gapless ffmpeg preview, Precise/Fast export, `.mfcut` projects (replaced by the G20 timeline editor, ADR 0241) | ✅ (2026-10-14) | [Video editing mode](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/video-editor.md), [ADR 0191](../memory/decisions/0191-video-editing-mode.md) |
| After M10: remote scene tree, simulate mode, box selection, multi-node gizmo, docking | ⏭ skipped: Game mode is frozen ([ADR 0291](../memory/decisions/0291-editor-game-mode-frozen.md)) | [Future: editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/future/editor.md) |

## Demo & polish ✅

Replace the old test game with a real, downloadable game project that shows one feature per scene, retire ImGui, and polish
the Project Manager. Order: D1 → D2 → D3 → D4.

| Feature | Status | Design doc |
|---|---|---|
| D1 `Examples/Demo` (GameHost project): nav-bar autoload, Basic 3D / Basic 2D / Audio 2D / Audio 3D / UI + hot reload / Physics 2D / Physics 3D / Spine (Camera2D ↔ Camera3D) scenes, README screenshot gallery; the old test game and the editor-screenshot project removed | ✅ | [Demo](design/demo.md) (proposal: [Demo project](design/future/demo-project.md)) |
| D2 Remove ImGui: RmlUi `DevOverlay` (F12, panels, `AddPanel`), Vulkan `ScreenGizmos` (light + axis gizmos) | ✅ | [Developer overlay](design/dev-overlay.md) (proposal: [Remove ImGui](design/future/remove-imgui.md), [ADR 0115](../memory/decisions/0115-remove-imgui.md)) |
| D3 Project icons in the Project Manager (`window.icon`, template default icon, RmlUi absolute-path fix) | ✅ | [Project icons](design/future/project-icons.md) |
| D4 "Download Demo Project" (release zip asset, download + extract + engine-path rewrite) | ✅ | [Demo download](design/future/demo-download.md) |

## 3D animation 🚧

Keyframe animation, glTF skinning and Claude-first character animation. Order: G1a core (G1.1–G1.4) → G1b → G1c +
G1e → the G1a panel → G1d → G1f. What is left is for hand-posing in the editor (G1d) and for rigs that are not humanoid
(G1f); skip either if clips come from `mfe anim` and the characters are humanoids.

| Feature | Status | Design doc |
|---|---|---|
| G1a Keyframe animation: `Animation` resource (property, transform, method tracks), `AnimationPlayer`, editor Animation panel (timeline) | ✅ value, bezier, method and audio tracks, cubic, the Animation panel on the shared timeline (ADRs 0207, 0244) | [Animation and skinning](design/animation.md) |
| G1b glTF skeletons, skinning (GPU) and animation clips played through `AnimationPlayer` | ✅ (ADR 0207, 0208) | [Animation and skinning](design/animation.md) |
| G1c Animation authoring: humanoid map, pose scripts baked to keys, `mfe` CLI (`anim rig/bake/describe/check/render`), editor reload of changed resources, `animate` Claude Code skill | ✅ G1.12–G1.19 (ADRs 0281, 0282): humanoid map, pose scripts and baker, describe and edit scripts, checks, `mfe anim` (rig, poses, bake, describe, check, list, render), contact sheets, editor reload and instanced preview, the `animate` Claude Code skill; `mfe` in the NuGet package not yet | [Animation authoring](design/future/animation-authoring.md) |
| G1d Character animation editing: bones in the viewport, IK handles, curve view, onion skinning | ⬜ | [Animation authoring](design/future/animation-authoring.md) |
| G1e Root motion: `AnimationPlayer` root motion track, `CharacterBody3D.ApplyRootMotion` | ✅ (ADR 0210; the baker's `root: "motion"` waits for G1c) | [Animation and skinning](design/animation.md#root-motion) |
| G1f Non-humanoid rigs (native bone channels, rig profiles) and auto-rigging | ⬜ | [Animation authoring](design/future/animation-authoring.md) |
| G1g Procedural locomotion: `ProceduralLocomotion3D`, `GaitStyle`, foot planting on uneven ground, stairs, inertialization, active-ragdoll reactions, optional motion matching | ✅ G1g.1–G1g.4 (proposal approved 2026-12-21): G1g.1 walks, runs, sneaks and limps on skeletons and `Node3D` joint rigs; G1g.2 inertialized switches, kerbs and stairs, upper-body clip layers, look-at, crowds on the job workers with a level of detail; G1g.3 shoves, staggers, falls and get-up, injury-aware reactions; G1g.4 motion matching (`MotionDatabase`, `mfe anim motiondb`, the search, matched playback under the procedural layer, BVH import and retargeting; 100STYLE supported, not shipped). Remains: falls for rigs of nodes, healing and arm injuries, matched legs (the database drives the upper body only), the owner's human checks | [Procedural animation](design/future/procedural-animation.md) |

## 2D sprites and tile maps ✅

| Feature | Status | Design doc |
|---|---|---|
| G2a Animated sprites: sprite sheet slicing, `SpriteFrames`, `AnimatedSprite2D` | ✅ (ADR 0223, 0224) | [Animated sprites](design/animated-sprites.md) |
| G2b Tile maps: `TileSet`, tile map layer node (chunked rendering + physics), paint tools in the 2D view | ✅ (ADR 0225, 0226) | [Tile maps](design/tile-maps.md) |

## Navigation ✅

2D grids first (G3a), then avoidance, 2D navigation meshes, async queries and 3D (G3b).

| Feature | Status | Design doc |
|---|---|---|
| G3a Navigation 2D: grid A* and point graphs, `NavigationServer2D`, `NavigationAgent2D`, editor bake + debug overlay (G3.1–G3.5), tile map source (G3.6) | ✅ (ADR 0227, 0228) | [Navigation](design/navigation.md) |
| G3b Later: avoidance, 2D navmesh polygons, async queries, 3D grid + `NavigationAgent3D`, 3D navmesh baking (G3.7–G3.12) | ✅ G3.7 avoidance (ADR 0250); G3.8 grid polish closed as not needed (owner, 2026-11-07); G3.9 2D navigation meshes (ADR 0261); G3.10 async queries (ADR 0262); G3.11 3D grids and `NavigationAgent3D` (ADR 0263); G3.12 3D navigation meshes on DotRecast (ADR 0264) | [Navigation](design/navigation.md#3d-navigation-meshes-g312), [later phases](design/navigation.md#changes-from-the-proposal) |

## Shipping games ✅

What a game needs to ship: saves and settings, an export button, protected content. G4 lays the storage that M13 cloud
saves extend; G5 lays the export presets that M12.7 extends.

| Feature | Status | Design doc |
|---|---|---|
| G4 Save games and settings: `SaveServer` (slots, versioned JSON + migrations, durable writes, recovery, thumbnails, cloud seam), `UserSettings`/`ConfigFile`, rebinding, drop-in settings menu | ✅ | [Save games and settings](design/future/save-and-settings.md) |
| G5 Export from the editor: File › Export, presets in `project.mfproj`, shared export runner (`mf-export`) | ✅ | [Game export](design/game-export.md) |
| G19 Protected exports: `IContentFileSystem` for every runtime content read, `Assets.mfpak` packs (deterministic, Brotli, seekable stored media), AES-256-CTR encryption with a per-project key compiled into the game, then a `nativeAot` preset key | ✅ | [Protected exports](design/protected-exports.md); phase 1 (content file system), phase 2 (`Assets.mfpak` packs, [ADR 0247](../memory/decisions/0247-pack-anchors-for-steampipe.md)), phase 3 (AES-256-CTR encryption, the project's `packKey`) and phase 4 (NativeAOT exports: the engine trim- and AOT-clean, Steam compiled in, native crash symbols; ADRs 0259/0260) ✅; CI exports NativeAOT per OS |

## Rendering ✅

| Feature | Status | Design doc |
|---|---|---|
| G6 Rendering features: PBR (metallic/roughness + IBL), 3D particles, LOD, decals, SSAO | ✅ (ADRs 0150, 0165, 0206, 0245, 0246); PBR is the default shading, old content keeps Blinn-Phong through migrations (ADR 0255); generated LODs through meshoptimizer, `Native/MeshOpt` (ADR 0256); `GpuParticles3D` and `GpuParticles2D` simulate, sort and draw on the GPU (ADR 0303, all four phases) | [Rendering features](design/rendering-features.md), [3D particles](design/particles-3d.md) |
| G18 Slang surface shaders: game shaders are `.slang` files against `import mainframe.spatial;`/`mainframe.canvas;` (entry functions over camelCase built-in structs, `struct Material` read through slangc's reflection, literal defaults), the engine generating every pass; the Godot front end removed, the 19 in-repo shaders ported | ✅ (ADR 0237) | [Shaders → Surface shaders](design/shaders.md#surface-shaders) |
| G6.7 Clouds and cloud shadows on the physical sky: a cloud layer animated from clear to overcast, Volumetric (a quarter-resolution march) and Layer tiers, shadows on every directional light, clouds in the sky's lighting capture | ✅ (ADR 0297) | [Clouds](design/clouds.md) |
| #261 Probe bounce follows the day/night cycle (game-pulled, Walkaway) | ✅ `LightProbeVolume.Relight` and `GroundHeight` (ADR 0300) | [Lighting → Relighting with the day/night cycle](design/lighting.md#relighting-with-the-daynight-cycle) |
| #311 Light probes re-baked near changed geometry (game-pulled): `LightProbeVolume.Invalidate(Aabb)`, budgeted batches over frames | ✅ (ADR 0310) | [Lighting → Re-baking changed geometry](design/lighting.md#re-baking-changed-geometry) |
| #259 Screen-space reflections: water's Hi-Z trace to the screen edge, opt-in opaque PBR SSR | ✅ (ADR 0299); half resolution, 1.55–1.85 ms on the M5 against a 1.0 ms target | [Screen-space reflections](design/screen-space-reflections.md) |
| #263 GPU block compression: BC7/BC5/BC4 by `.mfmeta` slot (`mfbcn`), KTX2 loaded as stored, compressed terrain layer arrays, the export's texture cook | ✅ (ADR 0301) | [Texture compression](design/texture-compression.md) |
| #264 Texture streaming: CPU mip requests and the dev overlay's Textures panel, KTX2 mips under `rendering.textureBudgetMB`, terrain layer arrays streamed whole up to 8192² | ✅ phases 1–3 (ADR 0302); phase 4 (per-layer terrain residency) skipped: the measurement shows it would not help | [Texture streaming](design/texture-streaming.md) |
| #309 Visibility ranges dither-fade over margin bands (`VisibilityRangeFadeMode.Self`) in the scene, prepass and shadows | ✅ single `StandardMaterial3D`/`OutlineMaterial3D` instances; multimeshes, foliage, terrain, water, impostors and spatial shaders switch at the band edges | [Rendering features → Visibility-range fade](design/rendering-features.md#visibility-range-fade-309) |
| #312 Global shader parameters for spatial surface shaders: `struct Globals`, `RenderServer.SetGlobalShaderParameter` | ✅ (ADR 0308) | [Shaders → Global parameters](design/shaders.md#global-parameters) |

## Speed and image quality 🚧

The owner's priorities: a fast engine (boot, iteration, frame time at scale) and a photoreal image (G21 architecture,
G22 photoreal lighting). Recorded for later: the owner places the rows against M11 and the other open rows.

| Feature | Status | Design doc |
|---|---|---|
| G21a Fast start | ⬜ | [Speed and image quality](design/future/speed-and-image-quality.md) |
| G21b Render graph and bindless resources | ⬜ | [Speed and image quality](design/future/speed-and-image-quality.md) |
| G21c GPU-driven scene | ⬜ | [Speed and image quality](design/future/speed-and-image-quality.md) |
| G21d Native Metal backend | ⬜ | [Speed and image quality](design/future/speed-and-image-quality.md) |
| G21e Parallel frame | ⬜ | [Speed and image quality](design/future/speed-and-image-quality.md) |
| G21f Platform bindings off Silk.NET (SDL3, Vulkan bindings) | ⬜ | [Speed and image quality](design/future/speed-and-image-quality.md) |
| G22a Shading calibration | ⬜ | [Speed and image quality](design/future/speed-and-image-quality.md) |
| G22b Relit reflection probes | ✅ `ReflectionProbe3D` (ADR 0307) | [Speed and image quality](design/future/speed-and-image-quality.md) |
| G22c Physical units and camera | ⬜ | [Speed and image quality](design/future/speed-and-image-quality.md) |
| G22d Ground-truth reference scenes | ⬜ | [Speed and image quality](design/future/speed-and-image-quality.md) |
| G22e Clustered forward lighting | ✅ unshadowed omni and spot lights (ADR 0306) | [Speed and image quality](design/future/speed-and-image-quality.md) |
| G22f Area lights | ⬜ | [Speed and image quality](design/future/speed-and-image-quality.md) |
| G22g Screen-space GI and glossy SSR | ⬜ | [Speed and image quality](design/future/speed-and-image-quality.md) |
| G22h Motion blur and film camera | ⬜ | [Speed and image quality](design/future/speed-and-image-quality.md) |
| G22i Froxel volumetric fog | ⬜ | [Speed and image quality](design/future/speed-and-image-quality.md) |
| G22j Dynamic diffuse GI | ⬜ | [Speed and image quality](design/future/speed-and-image-quality.md) |

## Developer tools ✅

Tools that help every other milestone, so they went early.

| Feature | Status | Design doc |
|---|---|---|
| G7 Editor viewport tools: range handles, Save as .mfres / Make unique, box selection, multi-node gizmo, simulate mode | ✅ | [Editor → Viewport tools](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#viewport-tools) |
| G10 Frame profiler: zero-allocation CPU scopes, GPU timestamp queries per pass, dev overlay panel, trace export, editor Profiler panel | ✅ (ADR 0219, 0220) | [Frame profiler](design/profiler.md) |
| G15 Crash reporting: managed and native crash capture, report bundle with recent logs and GPU info, next-launch dialog, editor capture of game crashes | ✅ | [Crash reporting](design/crash-reporting.md) |

## World building 🚧

G8a Faceted terrain → G8b low-poly trees (both on the Blinn-Phong renderer) → G6.1/G6.2 → G8a Realistic profile and
G8b realistic trees → G8c water ([ADR 0149](../memory/decisions/0149-terrain-trees-water-engine-features.md)). Each
row lists what is not built yet.

| Feature | Status | Design doc |
|---|---|---|
| G8a Terrain: `Terrain3D` + `TerrainData` (image layers, chunks, queries, collision), Faceted and Realistic (splat PBR) profiles, Terrain dock (sculpt, paint, foliage, objects, water), `MultiMesh` scatter | 🚧 core, Realistic look, foliage scatter ✅; viewport-tool API and Terrain dock: create, sculpt, paint, water, foliage, objects ✅ (ADR 0270); Faceted `TerrainMaterial3D` ✅; painted foliage density ✅; object scatter (`Nodes` mode) and the Objects mode ✅ ([ADR 0273](../memory/decisions/0273-terrain-objects-list-and-nodes.md)). Not built: sub-rectangle texture uploads (G8a.1/G8a.15), the foliage build radius (G8a.8), the objects' `MultiMesh` mode (dropped: forests are `TreeScatter`'s, ADR 0274), `CollisionMode.NearBodies` (G8a.13), layer thumbnails in the dock (G8a.15), Realistic grass's distance shrink (G8a.16) ⬜ | [Terrain](design/terrain.md), [proposal](design/future/terrain.md) |
| G8b Procedural trees: Ez Tree port (`TreeGenerator`, `Tree3D`, 15 presets), LowPoly and Realistic styles, `FoliageMaterial3D` wind, impostors | ✅ G8b.1–G8b.7: the port, options and presets, LowPoly and Realistic, `Tree3D` and Bake, the inspector ([ADR 0271](../memory/decisions/0271-tree-inspector-bake-staleness.md)), wind and `FoliageMaterial3D`, impostors (G8e.5, ADR 0172), Bake Variants into colliding tree scenes and a terrain scatter type ([ADR 0274](../memory/decisions/0274-tree-variants-and-scatter-scenes.md)); not built: `RuntimeGeneration` modes, impostors on `Tree3D` and in the bake, the trellis ([Procedural trees → Not yet](design/procedural-trees.md#not-yet)) | [Procedural trees](design/procedural-trees.md) |
| G8c Water: terrain ponds and lakes, `River3D` streams, `WaterMaterial3D` (flow, refraction, foam), `SceneTextures` | 🚧 ponds, streams, carving, the water material, scene textures, SSR, falls ✅; river editing and carving in the editor (G8c.4) ✅ (ADR 0272); open ocean G8c.10–G8c.11 (`Ocean3D`, Gerstner waves and surf, ADR 0298) ✅; G8c.12 waits for a game; pond joins and plunge pools, the Faceted water look, river audio, underwater shading ⬜ | [Water](design/water.md), [proposal](design/future/water.md) |

## Showcases 🚧

Example games that prove the features together. The Forest (G8d) builds on [World building](#world-building-); G8e is
its "Unreal look" in eight phases ([ADR 0164](../memory/decisions/0164-forest-visual-quality-plan.md)), with the frame
budget and the owner's sign-offs still open.

| Feature | Status | Design doc |
|---|---|---|
| G8d Forest showcase: `Examples/Forest` first-person walk, physical sky, fog and light shafts, TAA, auto exposure, grading | ✅ G8d.1–G8d.8 (physical sky, height fog, auto exposure, FXAA and the LUT, PCSS, shafts, contact shadows, TAA), the project, controller, valley, vegetation and props, audio, look and reference shots, `--benchmark` and `--autowalk`, the release zip and the editor's example picker, and `forest-mini` goldens on both drivers (G8d.15); not built: a CI step for `Forest.Tests`, `build/forest-smoke.sh`, self-contained player zips, butterflies | [Forest](design/forest.md) |
| G8e Forest visual quality (photoreal look): baked probe GI with GTAO, cached soft shadows, volumetric light, cinematic post, Ez Tree cluster foliage and impostors, water SSR/refraction/falls, art pass, TAA upscaling | 🚧 all eight phases built and merged: G8e.1 probe GI ([ADR 0170](../memory/decisions/0170-light-probe-volume.md)) with the indirect-light view and probe overlay (0275), G8e.2 shadows (0167, 0179), G8e.3 volumetric fog (0171) with a Medium tier (0276), G8e.4 cinematic post (0168) with the glow map (0277), G8e.5 Ez Tree foliage and impostors (0172) with grass gusts (0278), G8e.6 water (0173) with probe-occluded sky reflections (0279), G8e.7 art pass (0175, look-dev 0177–0181), G8e.8 TAAU (0174); [changes from the proposal](design/forest.md#visual-quality-g8e). Open (owner): the frame budget (a quiet-machine `forest-bench` at 1440p and an RTX 3060 run; ≈ 21 ms at 1440p on a busy base M5, target 14 ms), sign-off of each phase's shots; not built: wet banks, `rendering.sceneTextures`, `FarShadowResolution`, `rendering.probes` levels, visibility-range fade margins on every node, impostors on `Tree3D`, the macro texture's distant shading | [Forest → Visual quality](design/forest.md#visual-quality-g8e) |
| Neon showcase: `Examples/Neon` cyberpunk apartment (interactables, live monitors and terminal, instanced neon city, traffic on paths, synthesised audio) | ✅ (ADR 0218) | [Neon](design/neon.md) |

## Physics and paths ✅

G9's ragdolls build on G1b skeletons.

| Feature | Status | Design doc |
|---|---|---|
| G9 Physics joints and ragdolls: 3D/2D joint nodes over Jitter2 and Box2D (limits, motors, springs, breaking), anchor gizmos, ragdolls on G1b skeletons | ✅ | [Physics joints and ragdolls](design/physics-joints.md) (ADR 0211, 0212, 0234, 0235): G9.1–G9.9 (G9.7: limit handles in the viewport); G9.10a `MotorJoint2D`, G9.10b `Generic6DofJoint3D`, G9.10c active ragdolls |
| G13 Paths: `Path3D`/`PathFollow3D` and 2D equivalents on `Curve3D`, baked arc length, curve editing gizmos | ✅ (ADR 0215, 0242, 0243) | [Paths](design/paths.md) |

## Player UI, input and accessibility 🚧

Independent rows. G12's rebinding glyphs and G14's settings plug into G4's settings.

| Feature | Status | Design doc |
|---|---|---|
| G11 World-space UI: `Label3D`, UI anchored to 3D points (nameplates, markers), RmlUi panels rendered onto meshes with ray-picked input | ✅ G11.1–G11.9 (multi-line `Label3D` with fallbacks and fixed size, drawn by a batched text renderer; `UiMarker3D` markers; `UiPanel3D` panels rendered before the scene with mouse, crosshair, manual and mesh input; opt-in `IgnoreExposure`; panels with stand-in data in the editor; Demo terminal; ADRs 0251–0254, 0257, 0258) | [World-space UI](design/world-space-ui.md) |
| G12 Gamepad haptics and input glyphs: rumble, controller type and last-used device, action → glyph for RmlUi and canvas text | ⬜ (the proposal awaits owner review) | [Haptics and input glyphs](design/future/input-haptics-and-glyphs.md) |
| G14 Accessibility: UI scale, colour-vision filters, subtitles and captions, motion comfort options, input assists | ⬜ | [Accessibility](design/future/accessibility.md) |

## Video playback ⬜

Video in games. Its codec dependency needs approval before any work starts.

| Feature | Status | Design doc |
|---|---|---|
| G16 Video playback: `VideoStream`, `VideoPlayer`, `VideoTexture`, GPU YUV conversion, audio through `AudioServer` (codec choice pending) | ⬜ | [Video playback](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/future/video-playback.md) |

## 2D skeletal animation ⬜

Engine-owned 2D skeletons ([ADR 0184](../memory/decisions/0184-engine-owned-2d-skeletal-animation.md)), runtime first:
G17a → G17b → G17c → G17d, with G17e alongside G17c/G17d, then G17f and G17g. G17b builds on the shared timeline G1a
extracted; G17f's animation graph is shared with 3D. Until this ships, `SpineNode` covers 2D skeletal animation.

| Feature | Status | Design doc |
|---|---|---|
| G17a 2D skeletal runtime: `.mfskel`/`.mfanim` data, bake cache, SoA pose, weighted meshes, skins, `AnimationTracks` mixing, events, `SkeletonSprite2D`, compute skinning, canvas skinned commands and blend modes, Spine 4.x JSON importer | ⬜ | [2D skeletal animation](design/future/skeleton-2d.md) |
| G17b Skeleton tab, Setup mode: `IDocumentTab`, shared `Timeline/` (song tab moved onto it), hierarchy, bones, slots, skins, PNG import | ⬜ | [Skeleton editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/future/skeleton-2d-editor.md) |
| G17c Skeleton tab, Animate mode: dopesheet, graph editor, auto-key, IK posing, pose mirror, onion skin, mix preview, audio | ⬜ | [Skeleton editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/future/skeleton-2d-editor.md) |
| G17d Meshes and weights (auto mesh, vertex edit, heat weights, brush), PSD import and re-import, canvas normal maps | ⬜ | [Skeleton editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/future/skeleton-2d-editor.md) |
| G17e IK, transform, path and physics constraints; clipping and path attachments | ⬜ | [2D skeletal animation](design/future/skeleton-2d.md) |
| G17f Animation graph: state machines, 1D/2D blend spaces, masked layers (shared with 3D), graph tab | ⬜ | [Animation graph](design/future/animation-graph.md) |
| G17g `SkeletonSprite3D`, bone attachments, hitboxes, network sync, `AnimationPlayer` bridge, `mfe skel` + Claude skill, Demo scene | ⬜ | [2D skeletal animation](design/future/skeleton-2d.md) |

## Video editor 🚧

The editor's Video mode, a timeline editor inside the game project ([ADR 0241](../memory/decisions/0241-video-mode-nle.md)).

| Feature | Status | Design doc |
|---|---|---|
| G20a Video NLE, engine prerequisites: `SceneTree.FilesDropped` (OS drag-drop), `Assets/Video` editor-only (never built or exported), recordings into the project, in-place canvas texture updates | ✅ (2026-11-04) | [Video NLE](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/future/video-nle.md) (ADR 0241) |
| G20b Video NLE, timeline library: `.mftimeline` model, edits (razor, trim, ripple, link), snapping, multi-input export graph and presets | ✅ (2026-11-04) | [Video NLE](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/future/video-nle.md) |
| G20c Video NLE, the editor: Resolve-style Edit page (media pool, Source and Timeline viewers, Inspector, multi-track timeline, cut editor), import and drop, reframe, Premiere keys, export presets | ✅ (2026-11-05) | [Video editing mode](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/video-editor.md), [Video NLE](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/future/video-nle.md) |
| G20d Video NLE, per-clip Cutback tools: Transcribe, Remove Fillers, Detect Silence and Idle on a clip, transcript cache | ✅ (2026-11-05) | [Video editing mode](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/video-editor.md), [Video NLE](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/future/video-nle.md) |
| G20.2 Video NLE polish: volume and fades, dissolves and fade to black, titles, images, speed, auto-captions | ✅ (2026-11-05) | [Video NLE](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/future/video-nle.md) |
| G20.3 Video NLE later: nested timelines, proxies, roll/slip, sync lock, timeline crash recovery | ⬜ | [Video NLE](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/future/video-nle.md) |

## M11 — Backend abstraction / WebGPU ⬜

Hide Vulkan behind a backend-neutral GPU API, so nodes no longer record raw `Vk` commands. Add a D3D12 backend on
Windows first (it validates the API against a second explicit API and is the public base for an Xbox port, see
[Consoles](#consoles-)), then the WebGPU backend the README promises.

| Feature | Status | Design doc |
|---|---|---|
| `IGpuDevice` / encoder API; port all subsystems | ⬜ | [Rendering backend abstraction](design/future/rendering-backend-abstraction.md) |
| Shader language: Slang, every engine shader ported ([ADR 0144](../memory/decisions/0144-slang-shader-language.md)) | ✅ | [Shaders](design/shaders.md) |
| DXIL (+ WGSL) targets of the Slang shaders, with their backends | ⬜ | [Rendering backend abstraction](design/future/rendering-backend-abstraction.md) |
| Pipeline manifest: every pipeline known at build, pre-warmed at load | ⬜ | [Rendering backend abstraction](design/future/rendering-backend-abstraction.md) |
| D3D12 backend (Windows), render tests on WARP | ⬜ | [Rendering backend abstraction](design/future/rendering-backend-abstraction.md) |
| WebGPU backend selected by `EngineOptions.RenderingBackend` | ⬜ | [Rendering backend abstraction](design/future/rendering-backend-abstraction.md) |

## M12 — Mobile core (Android + iOS) ⬜

Ship the same 3D + 2D feature set on phones and tablets: **Android 10+ (API 29), arm64-v8a** on native Vulkan 1.1+, and
**iOS 16+ arm64** on MoltenVK (the existing Vulkan renderer; native Metal only later, through M11, if profiling demands
it). 60 fps on ~3-year-old mid-range phones through tile-friendly passes and quality tiers. Games add `MyGame.Android` /
`MyGame.iOS` head projects from the `mfgame` template; the editor builds, installs and launches on a device, emulator or
simulator and live-previews content over the editor link. M11 is not a prerequisite. Spikes first (M12.0) because
several dependencies (Silk.NET SDL on mobile, SoundFlow natives, NativeAOT) are unproven there.

| Feature | Status | Design doc |
|---|---|---|
| M12.0 Spikes: Silk.NET 2.23 bump (Android SDL 16 KB + iOS; vendor SDL2/MoltenVK only if it fails), .NET version + runtime pick on the then-current SDK, MoltenVK iOS, SoundFlow/miniaudio, natives per RID, Vulkan 1.1 baseline | ⬜ | [Mobile](design/future/mobile.md#m120--spikes) |
| M12.1 Platform layer: `MainframeEngine.Android`/`.iOS` hosts, natives (android-arm64, ios-arm64, iossimulator-arm64; 16 KB pages), content VFS, head projects + template | ⬜ | [Mobile](design/future/mobile.md#platform-layer-and-project-structure) |
| M12.2 Lifecycle & display: pause/resume, surface loss, iOS background GPU rules, orientation + Android pre-rotation, safe areas, multi-window, low memory, audio session | ⬜ | [Mobile](design/future/mobile.md#windowing-and-lifecycle) |
| M12.3 Rendering: TBDR pass layout (transient attachments, merged tonemap, direct UI), quality tiers, dynamic resolution, thermal governor, frame pacing, 30/60/120 Hz | ⬜ | [Mobile](design/future/mobile.md#rendering) |
| M12.4 Input: touch events, gesture recognisers, virtual controls (RmlUi) → `InputMap`, sensors, haptics, gamepads | ⬜ | [Mobile](design/future/mobile.md#input) |
| M12.5 Assets: ASTC/ETC2 in KTX2, per-platform `.mfmeta` presets, cook step, packs, Play Asset Delivery / iOS Background Assets, size budgets | ⬜ | [Mobile](design/future/mobile.md#asset-pipeline) |
| M12.6 AOT, size and startup budgets; trim/AOT analyzers clean | ⬜ | [Mobile](design/future/mobile.md#aot-app-size-and-startup) |
| M12.7 Editor: export presets, one-click build/install/launch, remote logs + play control, live preview, device simulation | ⬜ | [Mobile](design/future/mobile.md#editor-integration) |
| M12.8 Pipeline + compliance: `just android-*`/`ios-*`, CI jobs, signed AAB/IPA, `mobile-publish.yml` → Play internal + TestFlight, privacy manifest, data safety | ⬜ | [Mobile](design/future/mobile.md#build-and-distribution-pipeline) |

## M13 — Mobile platform services ⬜

Store and platform services behind engine servers, through thin engine-owned native shims (Swift on iOS, Kotlin on
Android) with a flat, versioned C ABI built in CI — the `mfrmlui` pattern. Desktop gets null/fake backends, and Steam
backs achievements, leaderboards and cloud saves where it maps.

| Feature | Status | Design doc |
|---|---|---|
| M13.0 Shim skeleton: `mfplatform` ABI, Swift xcframework + Kotlin AAR + JNI bridge, CI legs, fake backends | ⬜ | [Mobile services](design/future/mobile-services.md#shim-architecture) |
| M13.1 Consent & privacy: `ConsentServer` (UMP/TCF, ATT), privacy manifest + data-safety mapping | ⬜ | [Mobile services](design/future/mobile-services.md#privacy-and-consent) |
| M13.2 In-app purchases: `StoreServer` (StoreKit 2, Play Billing 8+), entitlements, restore, validation hook | ⬜ | [Mobile services](design/future/mobile-services.md#in-app-purchases) |
| M13.3 Game services: achievements, leaderboards, cloud saves (Game Center + iCloud, Play Games v2 + Saved Games, Steam) | ⬜ | [Mobile services](design/future/mobile-services.md#achievements-leaderboards-and-cloud-saves) |
| M13.4 Notifications: local + push (APNs, FCM) | ⬜ | [Mobile services](design/future/mobile-services.md#notifications) |
| M13.5 Ads (mediation, behind consent) | ⬜ | [Mobile services](design/future/mobile-services.md#ads) |
| M13.6 Analytics + crash reporting | ⬜ | [Mobile services](design/future/mobile-services.md#analytics-and-crash-reporting) |

## Consoles ⬜

PlayStation 5 and Xbox Series X|S for Mainframe Games' own titles. Not numbered: nothing is scheduled until the
developer programs grant access. Until then the work is public readiness through M11, M12 and the
[console-ready plumbing checklist](design/future/consoles.md#console-ready-plumbing-checklist); the ports themselves live
in private repositories ([ADR 0143](../memory/decisions/0143-console-strategy.md)).

| Feature | Status | Design doc |
|---|---|---|
| C0 Readiness: plumbing checklist, `IsAotCompatible`, desktop NativeAOT smoke in CI | ⬜ | [Consoles](design/future/consoles.md#c0--readiness-in-the-public-engine-now-alongside-other-work) |
| C1 M11 shaped for explicit APIs: D3D12 on Windows, shader language, pipeline manifest | ⬜ | [Consoles](design/future/consoles.md#c1--m11-with-consoles-in-mind) |
| C2 Platform layer: SDL3, `IUserPlatform`, `IAudioOutput`, `IGlyphProvider`, controller-first UI, system text input | ⬜ | [Consoles](design/future/consoles.md#c2--platform-layer) |
| C3 Spikes after access (private): runtimes, GPU backends, natives, requirements | ⬜ | [Consoles](design/future/consoles.md#c3--access-and-spikes-after-program-approval-private) |
| C4 First port and certification (private) | ⬜ | [Consoles](design/future/consoles.md#c4--ports-and-certification-private) |

---

*Updating this file:* flip a row to 🚧 when work starts and to ✅ when it merges. When a proposal ships,
move its content into the matching current-state doc in `design/` and repoint the row's link there. A row the owner
decides is not needed becomes ⏭ with the date and the reason, e.g. "⏭ skipped (owner, 2026-11-15): no hand-posing
needed"; its proposal stays, and un-skipping is flipping it back to ⬜. A milestone is ✅ when each of its rows is ✅ or
⏭, and ⏭ when every row is ⏭.
