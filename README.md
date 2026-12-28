<p align="center"><img src="docs/images/brand/logo.svg" width="128" alt="Mainframe Engine logo"></p>
<h1 align="center">Mainframe Engine</h1>

<p align="center"><b>A C# game engine on Vulkan with a data-oriented ECS and its tools inside your game.</b></p>

<p align="center">
  <a href="https://www.nuget.org/packages/MainframeEngine"><img src="https://img.shields.io/nuget/v/MainframeEngine?logo=nuget&label=MainframeEngine" alt="MainframeEngine on NuGet"></a>
  <a href="https://www.nuget.org/packages/MainframeEngine.Templates"><img src="https://img.shields.io/nuget/v/MainframeEngine.Templates?logo=nuget&label=templates" alt="MainframeEngine.Templates on NuGet"></a>
  <a href="https://www.nuget.org/packages/MainframeEngine"><img src="https://img.shields.io/nuget/dt/MainframeEngine?logo=nuget&label=downloads" alt="NuGet downloads"></a>
  <a href="https://github.com/Mainframe-Games/mainframe-engine/actions/workflows/ci.yml?query=branch%3Amain"><img src="https://github.com/Mainframe-Games/mainframe-engine/actions/workflows/ci.yml/badge.svg?branch=main" alt="CI"></a>
  <a href="https://engine.mainframe.games/docs/"><img src="https://img.shields.io/badge/docs-engine.mainframe.games-blue?logo=astro" alt="Documentation"></a>
  <img src="https://img.shields.io/badge/.NET-11-512BD4?logo=dotnet" alt=".NET 11">
  <img src="https://img.shields.io/badge/Vulkan-1.4-AC162C?logo=vulkan" alt="Vulkan 1.4">
  <a href="LICENSE"><img src="https://img.shields.io/github/license/Mainframe-Games/mainframe-engine" alt="MIT licence"></a>
</p>

<p align="center">
  <a href="https://engine.mainframe.games/"><b>Website</b></a> ·
  <a href="https://engine.mainframe.games/docs/"><b>Docs</b></a> ·
  <a href="docs/getting-started.md"><b>Getting started</b></a> ·
  <a href="docs/milestones.md"><b>Roadmap</b></a>
</p>

Mainframe Engine is an open source game engine for making 2D and 3D games in C#. It brings what a game needs in one
package: rendering, physics, animation, audio, UI, multiplayer and saves. The tools are inside the game you are making,
so there is no editor to install.

It runs on macOS (Apple Silicon), Windows x64 and Linux x64, and is in active development. Pull requests and feature
requests are welcome.

It is also an experiment in agentic development: AI coding agents build the engine and its games under my direction. The
question it tries to answer is whether they can take a game from the ground up, engine included, to something shippable.

The engine was inspired by my work as Technical Producer on the [BRUTAL](https://github.com/ahwootech/BRUTAL) framework at
RocketWerkz.

---

## Why Mainframe?

### The game is the engine

There is no runtime for your game to plug into. The engine is a C# library and a game is an ordinary .NET program
that references it: its `Main` is one line, `return GameHost.Run(args, Game.Setup, typeof(Game).Assembly);`, and what you ship is
your executable with the engine inside it.

- **One language, one process.** Engine and game are C# in the same process: no binding layer, no marshalling, no
  second language for the engine's part. The NuGet package carries symbols and sources, so the debugger steps from
  your system into the renderer, the physics or the mixer.
- **The tools are in your game.** Press F9 in any Debug build to fly around, select what you see, change it and keep it
  in the scene file; F12 shows stats and the profiler; Studio writes music and sounds. They are drawn with the same game
  UI your game uses, and none of it is in the build you ship.
- **You run the real game.** `dotnet run` starts the executable you will ship. Scenes, models, shaders, textures and (with `--watch-code`) C#
  reload while it runs, and `--headless` runs that same executable as a dedicated server.
- **Made for agents too.** `mfe run` says whether a run worked, `mfe test` compares scenes with pictures, and
  `mfe debug` asks a running game questions, all as text a coding agent can act on.
- **Your tools just work.** A game is a .NET solution: `dotnet build`, `dotnet test`, Rider or VS Code, NuGet
  packages, analyzers and your CI work as they do for any other C# project.
- **Nothing is out of reach.** The engine is MIT-licensed and small enough to read, and every subsystem has a
  [design doc](docs/README.md#areas) that describes it as it is in the code. Read it, override it, or point your game at a
  checkout (`--engine-source project`) and change it.

---

## Showcase

Every image is the engine rendering in real time. The website's [showcase page](https://engine.mainframe.games/showcase/)
shows the Forest; games made with the engine are coming soon.

### The Beach

<p align="center"><img src="docs/images/demo/gif/beach.gif" width="560" alt="Footprints on a beach; a wave runs up the sand, wipes them out and leaves it wet"></p>
<p align="center"><img src="docs/images/demo/gif/beach_coast.gif" width="560" alt="A beach that runs to the horizon; the surf washes over a line of footprints and takes them"></p>

The [Beach](Examples/Beach) simulates its water and sand on the GPU. Waves break, run up the sand and go around the rocks; the sand gets wet, dries, keeps
footprints until a wave takes them, and logs float in and strand. In your own game, a [`Surf`](docs/worlds/surf.md) in an ocean does the same along a coast of any length,
and whatever has a [`Floating3D`](docs/worlds/water.md#floating) floats and splashes in it, and feet leave [tracks](docs/worlds/surf.md#tracks). The moving sand is the example's own, on the engine's public API ([how it works](docs/proposals/beach-simulation-demo.md)).

### Edit mode

<p align="center"><img src="docs/images/demo/gif/edit_mode.gif" width="800" alt="The Edit button in the Demo opens edit mode; a box is moved and given another colour, and the game goes on with it"></p>

Press F9 in any Debug build, or **Edit** in the Demo. [Edit mode](docs/tools/edit-mode.md) holds the game still while you fly around, select what you see, move it and change its components. Then play on
with the changes, and keep the ones you like in the scene file.

### Studio

<p align="center"><img src="docs/images/demo/gif/studio.gif" width="800" alt="The Studio button in the Demo opens its song; notes are added in the piano roll while it plays, then the mixer shows its meters"></p>

[Studio](docs/audio/daw.md) is a music editor inside your game: tracks, a piano roll, a mixer, a synth and adaptive music. **Studio** in the Demo opens the song that its Music scene plays. Add it to your own game with
`mfe add studio`.

### The Demo

The [Demo](Examples/Demo) has one scene per feature, switched from its nav bar; F12 opens the developer overlay in any
game. The moving pictures are recorded without the nav bar and the scene's panel.

<table>
  <tr>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/basic_3d.gif" width="380" alt="Basic 3D"><br><b>Basic 3D</b><br>primitives, glTF models, sky and shadows</td>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/basic_2d.gif" width="380" alt="Basic 2D"><br><b>Basic 2D</b><br>canvas items, gradients and sprites</td>
  </tr>
  <tr>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/physics_3d.gif" width="380" alt="Physics 3D"><br><b>Physics 3D</b><br>rigid bodies, joints, a ragdoll and save slots</td>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/physics_2d.gif" width="380" alt="Physics 2D"><br><b>Physics 2D</b><br>a chain, a car, a breakable bridge and a lift</td>
  </tr>
  <tr>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/animation_3d.gif" width="380" alt="Animation 3D"><br><b>Animation 3D</b><br>a skinned character with clips, crossfades and root motion</td>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/procedural_locomotion.gif" width="380" alt="Procedural Walk"><br><b>Procedural Walk</b><br>characters that walk, run and limp with no walk clips</td>
  </tr>
  <tr>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/particles.gif" width="380" alt="Particles"><br><b>Particles</b><br>a campfire, smoke and rain on the GPU</td>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/shaders.gif" width="380" alt="Shaders"><br><b>Shaders</b><br>Slang surface shaders: ground, swaying stalks, dissolves</td>
  </tr>
  <tr>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/sky_clouds.gif" width="380" alt="Sky and Clouds"><br><b>Sky &amp; Clouds</b><br>the physical sky, its clouds and their shadows</td>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/world_ui.gif" width="380" alt="World UI"><br><b>World UI</b><br>signs, nameplates, waypoints and a terminal in the scene</td>
  </tr>
  <tr>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/sprites_2d.gif" width="380" alt="Sprites 2D"><br><b>Sprites 2D</b><br>flipbook animations sliced from one sprite sheet</td>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/spine.gif" width="380" alt="Spine"><br><b>Spine</b><br>Spine skeletons under a 3D or 2D camera</td>
  </tr>
  <tr>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/tiles_2d.gif" width="380" alt="Tiles 2D"><br><b>Tiles 2D</b><br>tile map layers with collision and y-sorting</td>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/paths_2d.gif" width="380" alt="Paths 2D"><br><b>Paths 2D</b><br>cars, a lift and a guard following curves</td>
  </tr>
  <tr>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/navigation_2d.gif" width="380" alt="Navigation A* 2D"><br><b>Navigation A* 2D</b><br>chasers on a baked grid, steering round each other</td>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/navmesh_2d.gif" width="380" alt="Navigation Mesh 2D"><br><b>Navigation Mesh 2D</b><br>funnel paths round walls, with ferry links</td>
  </tr>
  <tr>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/navigation_3d.gif" width="380" alt="Navigation A* 3D"><br><b>Navigation A* 3D</b><br>agents walking a grid baked from the walls</td>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/navmesh_3d.gif" width="380" alt="Navigation Mesh 3D"><br><b>Navigation Mesh 3D</b><br>a Recast mesh over a ramp and stairs</td>
  </tr>
  <tr>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/paths_3d.gif" width="380" alt="Paths 3D"><br><b>Paths 3D</b><br>moving platforms that carry a character</td>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/adaptive_music.gif" width="380" alt="Music"><br><b>Music</b><br>adaptive music with layers, sections and a stinger</td>
  </tr>
  <tr>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/audio_3d.gif" width="380" alt="Audio 3D"><br><b>Audio 3D</b><br>attenuation, low-pass and doppler</td>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/gif/audio_2d.gif" width="380" alt="Audio 2D"><br><b>Audio 2D</b><br>panning past a 2D listener, one-shots</td>
  </tr>
  <tr>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/ui.png" width="380" alt="UI"><br><b>UI</b><br>RmlUi widgets, data binding and hot reload</td>
    <td align="center" valign="top" width="50%"><img src="docs/images/demo/settings.png" width="380" alt="Settings"><br><b>Settings</b><br>the drop-in settings menu with rebinding</td>
  </tr>
</table>

### The Forest and Neon

Two first-person games made to show what the engine looks like at full quality: large worlds, lighting,
post-processing, foliage, water, interiors and audio together in one place. They live in their own repository,
[mainframe-engine-showcase](https://github.com/Mainframe-Games/mainframe-engine-showcase), with the engine as a
submodule.

| [Forest](https://github.com/Mainframe-Games/mainframe-engine-showcase#forest) | [Neon](https://github.com/Mainframe-Games/mainframe-engine-showcase#neon) |
|---|---|
| ![The Forest's beach, with surf running up the sand and woods behind it](docs/images/forest/world-beach.jpg) | ![Neon's loft](docs/images/neon/readme-loft.jpg) |
| A world of 8 × 8 km to walk or fly through without a loading screen: a beach with surf, woods, rivers, a waterfall, caves and an old mine. Fish, fell trees, and open the map to jump anywhere. | A loft 20 floors up in a rainy neon city at night: doors, taps, lights, a computer with live monitors, a balcony over the traffic. |

## Features

The short version. Each row links to the doc that describes that part as it is in the code.

### Rendering

| Feature | What you get |
|---|---|
| [Vulkan renderer](docs/rendering/vulkan-renderer.md) | Vulkan 1.4 on macOS, Windows and Linux (a 1.2 driver is enough), HDR with linear lighting, no allocations per frame |
| [Materials & meshes](docs/rendering/materials-and-meshes.md) | PBR materials, [compressed](docs/assets/texture-compression.md) and [streamed](docs/rendering/texture-streaming.md) textures, instancing, [levels of detail and decals](docs/rendering/rendering-features.md) |
| [Lighting & sky](docs/rendering/lighting.md) | Thousands of lights, a physical [sky](docs/rendering/sky.md) with a day/night cycle and [clouds](docs/rendering/clouds.md), [voxel global illumination](docs/rendering/voxel-gi.md), light and [reflection probes](docs/rendering/reflection-probes.md) |
| [Shadows](docs/rendering/shadow-system.md) | Sun cascades, spot and point light shadows, soft edges |
| [Post-processing](docs/rendering/post-processing.md) | Ambient occlusion, [reflections](docs/rendering/screen-space-reflections.md), TAA, fog, depth of field, bloom, colour grading |
| [Upscaling](docs/rendering/post-processing.md#render-and-output-resolution) | TAAU and FSR 1 on every card; [NVIDIA DLSS and DLAA](docs/rendering/post-processing.md#dlss) on RTX cards under Linux. Planned: DLSS on Windows, and DLSS 5 (untested, waits for NVIDIA's SDK) |
| [Particles](docs/rendering/particles-3d.md) | GPU particles in 2D and 3D, up to a million per emitter |
| [Shaders](docs/shaders/shaders.md) | Everything in Slang; your own surface shaders are lit, shadowed and pickable |

### 2D

| Feature | What you get |
|---|---|
| [Canvas & text](docs/2d/canvas.md) | Godot-compatible canvas items, sprites, layers, y-sort and TrueType text |
| [Animated sprites](docs/2d/animated-sprites.md) | Flipbooks sliced from sprite sheets, with the timing of Godot's `AnimatedSprite2D` |
| [Tile maps](docs/2d/tile-maps.md) | Tile sets and maps as in Godot, with collision and custom data |
| [Spine](docs/2d/spine.md) | Spine skeletons under a 2D or 3D camera, lit and casting shadows |

### Worlds

| Feature | What you get |
|---|---|
| [Terrain](docs/worlds/terrain.md) | Heightmap terrain with painted layers, foliage and object scatter; [landscapes made from a recipe](docs/worlds/terrain-generation.md) with water-worn slopes and rivers, and [worlds of many kilometres](docs/worlds/terrain-worlds.md) made around the player |
| [Procedural trees](docs/worlds/procedural-trees.md) | Trees from a seed with wind, levels of detail and impostors |
| [Water](docs/worlds/water.md) | Streams, ponds and falls carved into the terrain, an open ocean, [surf](docs/worlds/surf.md) that breaks on the beach, and things that float |
| [Asset import](docs/assets/asset-pipeline.md) | glTF, FBX and OBJ models as scenes you can instance |

### Gameplay

| Feature | What you get |
|---|---|
| [ECS](docs/engine/ecs.md) | Entities, components and parallel systems with events, prefabs, [JSON scenes](docs/assets/entity-scenes.md) and worlds that [stream in](docs/engine/world-streaming.md) |
| [Animation](docs/animation/animation.md) | Keyframe tracks, skinned characters, IK, and procedural walking with hit reactions and motion matching |
| [Physics](docs/physics/physics.md) | Jolt in 3D and Box2D in 2D, with [joints and ragdolls](docs/physics/physics-joints.md) |
| [Navigation](docs/navigation/navigation.md) | Grids and navigation meshes in 2D and 3D, agents and avoidance, [paths](docs/navigation/paths.md) and moving platforms |
| [Input & cameras](docs/input/cameras-and-input.md) | Named actions for keyboard, mouse and gamepad, with player rebinding |
| [Saves & settings](docs/engine/project-and-gamehost.md#save-games) | Crash-safe save slots with migrations and a drop-in settings menu |
| [Multiplayer](docs/networking/networking.md) | Generated replication and messages over ENet or Steam |
| [Localization](docs/localization/localization.md) | gettext catalogs with plurals and runtime locale switching |
| [Steamworks](docs/networking/steamworks.md) | Lobbies, invites, achievements, rich presence and the overlay |

### Audio & UI

| Feature | What you get |
|---|---|
| [Audio engine](docs/audio/audio.md) | A bus mixer on its own thread, thousands of emitters in 2D and 3D, walls that muffle, sound around corners, streamed WAV, OGG, MP3 and FLAC |
| [Studio](docs/audio/daw.md) | A music editor in your game, as a package you add: arrangement, piano roll, mixer, synth, and impact and granular sounds |
| [Adaptive music](docs/audio/adaptive-music.md) | Sections, layers and beat-quantized transitions that follow the game |
| [Game UI](docs/ui/game-ui.md) | RmlUi (HTML and CSS) with data binding, gamepad navigation and hot reload |
| [World-space UI](docs/ui/world-space-ui.md) | Labels, nameplates, waypoints and interactive panels in the 3D scene |

### Tools

| Feature | What you get |
|---|---|
| [Games in C#](docs/engine/project-and-gamehost.md) | `dotnet new mfgame`: a game is an ordinary .NET project, on [NuGet](docs/export/distribution-nuget.md) |
| [Game export](docs/export/game-export.md) | Export presets per platform, an encrypted content pack, optional NativeAOT |
| [Edit mode](docs/tools/edit-mode.md) | F9 in any Debug build: select, move and change what is in the running scene, and keep it |
| [Hot reload](docs/assets/hot-reload.md) | Scenes, models, shaders and textures reload in a running game, and so does its [C# code](docs/tools/code-reload.md) |
| [Command line](docs/tools/run-reports.md) | `mfe` runs a game and reports on it, [tests its scenes](docs/tools/scenario-tests.md) and [asks it questions](docs/tools/debug-link.md) while it runs |
| [Developer overlay](docs/tools/dev-overlay.md) | F12 in any game: stats panels and a [frame profiler](docs/tools/profiler.md) |
| [Jobs](docs/engine/jobs.md) | An allocation-free parallel-for on shared worker threads |
| [Crash reporting](docs/tools/crash-reporting.md) | Report bundles with the scene, the log and symbolicated frames |
| [Seeded runs & input replay](docs/input/input-replay.md) | `--seed`, and input recorded to a file that replays the same run |
| [Gameplay recording](docs/tools/recording.md) | Record any game to MP4 through your own ffmpeg |
| [Quality](docs/tools/testing.md) | Zero warnings, 5 000 tests, golden-image render tests, a 0-bytes-per-frame gate |

---

## Tech stack

| Area | Technology | Notes |
|---|---|---|
| Language & runtime | C# on [.NET 11](https://dotnet.microsoft.com/) | Nullable, warnings as errors; `unsafe` for Vulkan buffers and matrices |
| Graphics | [Vulkan](https://www.vulkan.org/) 1.2 via [Silk.NET](https://github.com/dotnet/Silk.NET) 2.23 | In-house GPU allocator, upload and deletion queues, pipeline cache |
| Vulkan on macOS | [MoltenVK](https://github.com/KhronosGroup/MoltenVK) (`Silk.NET.MoltenVK.Native`) | Bundled: nothing to install to run |
| Windowing & input | [SDL2](https://www.libsdl.org/) via Silk.NET | Keyboard, mouse, gamepads; HiDPI |
| Shaders | [Slang](https://shader-slang.org/) → SPIR-V | Compiled by `dotnet build` (`slangc`); committed SPIR-V as the fallback |
| Game UI | [RmlUi](https://github.com/mikke89/RmlUi) 6.3 + [FreeType](https://freetype.org/) | Through `mfrmlui`, an in-house C ABI shim, and a Vulkan renderer |
| Physics | [Jolt Physics](https://github.com/jrouwe/JoltPhysics) 5.7 (3D) · [Box2D.NET](https://github.com/ikpil/Box2D.NET) 3.1 (2D) | Behind `PhysicsServer3D` / `PhysicsServer2D` |
| Navigation meshes | [DotRecast](https://github.com/ikpil/DotRecast) | Recast and Detour in C#; baking, agents and avoidance |
| Audio | [SoundFlow](https://github.com/LSXPrime/SoundFlow) 1.4 (miniaudio) · [NVorbis](https://github.com/NVorbis/NVorbis) 0.10 | Mixer on its own thread; OGG decoding. [Steam Audio](https://valvesoftware.github.io/steam-audio/) as an optional package |
| Networking | [ENet-CSharp](https://github.com/nxrighthere/ENet-CSharp) 2.4 | ENet natives built in-house |
| Code generation | Roslyn source generator | Components, systems, resources and replication: no reflection |
| Localization | [GetText.NET](https://github.com/perpetualKid/GetText.NET) 10.0 + `mf-l10n` | `.po` → `.mo` compiled at build time |
| Models & images | [Assimp](https://github.com/assimp/assimp) via Silk.NET · [StbImageSharp](https://github.com/StbSharp/StbImageSharp) 2.30 | glTF, FBX and OBJ models; PNG and JPEG textures |
| Skeletal animation | [Spine](https://esotericsoftware.com/) C# runtime | Vendored submodule ([licence](#license)) |
| Steam | [Facepunch.Steamworks](https://github.com/Facepunch/Facepunch.Steamworks) 2.4.1 + Valve's `steam_api` | Optional; only active when Steam runs |
| Recording | [ffmpeg](https://ffmpeg.org/) as a child process | Your own ffmpeg; the engine never links an encoder |
| Tests | [xUnit](https://xunit.net/) v3 · [BenchmarkDotNet](https://benchmarkdotnet.org/) | Golden images on MoltenVK and Mesa's lavapipe |
| Build & CI | [`just`](https://github.com/casey/just) · GitHub Actions | Linux, Windows and macOS; Docker for lavapipe |
| Docs & website | [Astro](https://astro.build/) + [Starlight](https://starlight.astro.build/) | Generated from the Markdown in [`docs/`](docs/README.md) |

Versions are central in [`Directory.Packages.props`](Directory.Packages.props).

---

## Get started

All it takes is the [.NET 11 SDK](https://dotnet.microsoft.com/download):

```bash
dotnet new install MainframeEngine.Templates
dotnet new mfgame -n MyGame
dotnet run --project MyGame/MyGame.Desktop
```

**[Getting started](docs/getting-started.md)** covers making a game, building from source, the Demo, a tour of the code, tests and releases.

## Documentation & roadmap

- **[Docs site](https://engine.mainframe.games/docs/)** — the documentation, searchable, with the
  landing page at [engine.mainframe.games](https://engine.mainframe.games/).
- **[Design docs](docs/README.md)** — how each subsystem works today, one topic per file, with known issues.
- **[Milestones](docs/milestones.md)** — the roadmap. M0–M10 are done; next are M11 (backend-neutral GPU API, WebGPU),
  M12 (mobile core: Android + iOS) and M13 (mobile platform services), each with a design proposal.

---

## License

- **Engine code** (everything in this repository unless noted otherwise) is MIT licensed — see [LICENSE](LICENSE).
- **Third-party components and assets** keep their own licences; they are listed, with their notices, in
  [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). Keep those notices with any distribution of the engine or a game
  built with it.
- **Spine:** `Plugins/Spine` (spine-csharp) is under the
  [Spine Runtimes License](https://esotericsoftware.com/spine-runtimes-license), **not MIT**. A game that uses
  `SpineFigure` (or anything else from the Spine Runtimes) needs its own
  [Spine Editor licence](http://esotericsoftware.com/spine-editor-license). The bundled Spine example assets
  (SpineBoy) are © Esoteric Software and are not covered by the MIT licence.
