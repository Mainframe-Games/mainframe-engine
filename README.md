<p align="center"><img src="docs/images/brand/logo.svg" width="128" alt="Mainframe Engine logo"></p>
<h1 align="center">Mainframe Engine</h1>

<p align="center"><b>A C# game engine on Vulkan with a Godot-style node tree, and an editor built on its own game UI.</b></p>

<p align="center">
  <a href="https://www.nuget.org/packages/MainframeEngine"><img src="https://img.shields.io/nuget/v/MainframeEngine?logo=nuget&label=MainframeEngine" alt="MainframeEngine on NuGet"></a>
  <a href="https://www.nuget.org/packages/MainframeEngine.Templates"><img src="https://img.shields.io/nuget/v/MainframeEngine.Templates?logo=nuget&label=templates" alt="MainframeEngine.Templates on NuGet"></a>
  <a href="https://www.nuget.org/packages/MainframeEngine"><img src="https://img.shields.io/nuget/dt/MainframeEngine?logo=nuget&label=downloads" alt="NuGet downloads"></a>
  <a href="https://github.com/Mainframe-Games/mainframe-editor/releases/latest"><img src="https://img.shields.io/github/v/release/Mainframe-Games/mainframe-editor?logo=github&label=editor" alt="Latest editor release"></a>
  <a href="https://github.com/Mainframe-Games/mainframe-engine/actions/workflows/ci.yml?query=branch%3Amain"><img src="https://github.com/Mainframe-Games/mainframe-engine/actions/workflows/ci.yml/badge.svg?branch=main" alt="CI"></a>
  <a href="https://engine.mainframe.games/docs/"><img src="https://img.shields.io/badge/docs-engine.mainframe.games-blue?logo=astro" alt="Documentation"></a>
  <img src="https://img.shields.io/badge/.NET-11-512BD4?logo=dotnet" alt=".NET 11">
  <img src="https://img.shields.io/badge/Vulkan-1.2-AC162C?logo=vulkan" alt="Vulkan 1.2">
  <a href="LICENSE"><img src="https://img.shields.io/github/license/Mainframe-Games/mainframe-engine" alt="MIT licence"></a>
</p>

<p align="center">
  <a href="https://engine.mainframe.games/"><b>Website</b></a> ·
  <a href="https://engine.mainframe.games/docs/"><b>Docs</b></a> ·
  <a href="docs/getting-started.md"><b>Getting started</b></a> ·
  <a href="https://github.com/Mainframe-Games/mainframe-editor/releases/latest"><b>Download the editor</b></a> ·
  <a href="docs/milestones.md"><b>Roadmap</b></a>
</p>

Mainframe Engine is a modular game engine written in C# for .NET 11. Games are trees of nodes, as in Godot: scenes are
JSON, nodes are plain C# classes whose properties a source generator registers, and servers own everything behind them
— a Vulkan renderer with HDR, PBR and a full post-processing stack, Jitter2 and Box2D physics, a SoundFlow audio mixer,
RmlUi (HTML/CSS) game UI, multiplayer replication, gettext localization, save games and Steam. The editor is built with
the engine's own game UI and lives in its own repository,
[mainframe-editor](https://github.com/Mainframe-Games/mainframe-editor).

It runs on macOS (Apple Silicon), Windows x64 and Linux x64, ships as the
[`MainframeEngine`](https://www.nuget.org/packages/MainframeEngine) NuGet package and a self-updating editor, and is
open source under the MIT licence. It started as a way to learn how engines work and to build a framework I like
working in, inspired by my work as Technical Producer on [BRUTAL](https://github.com/ahwootech/BRUTAL). It doesn't use
BRUTAL under the hood because work on this engine began well before BRUTAL was open-sourced. It is in active
development (milestones M0–M10 are done; see the [roadmap](docs/milestones.md)). Feel free to use it, and to send pull
requests or feature requests in Issues 😁

It is also an experiment in agentic development. The engine, the editor and the games are built with AI coding agents
doing the work under my direction: they write the code, tests, docs and design decisions, run the gates and open the
pull requests, following a shared workflow (`AGENTS.md`, `.agents/`, `memory/`). The question it tries to answer: can
agentic workflows take a game from the ground up, engine included, all the way to something shippable?

---

## Why Mainframe?

### The game is the engine

There is no runtime for your game to plug into. The engine is a C# library and a game is an ordinary .NET program
that references it: its `Main` is one line, `return GameHost.Run(args, typeof(Player).Assembly);`, and what you ship is
your executable with the engine inside it.

- **One language, one process.** Engine and game are C# in the same process: no binding layer, no marshalling, no
  second language for the engine's part. The NuGet package carries symbols and sources, so the debugger steps from
  your node into the renderer, the physics or the mixer.
- **The editor is a game too.** `EditorApp` is an `Engine` subclass. Its panels are the engine's RmlUi game UI, its
  viewports are the same scene tree and `SubViewport`s your game uses, and its music, sound designer and video modes
  run on the same audio and UI servers. What the editor does, your game can do.
- **Play runs the real game.** Play builds your project and starts the executable you will ship, in its own process,
  talking to the editor over the editor link. `--headless` runs that same executable as a dedicated server.
- **Your tools just work.** A game is a .NET solution: `dotnet build`, `dotnet test`, Rider or VS Code, NuGet
  packages, analyzers and your CI work as they do for any other C# project.
- **Nothing is out of reach.** The engine is MIT-licensed and small enough to read, and every subsystem has a
  [design doc](docs/README.md#areas) that describes it as it is in the code. Read it, override it, or point your game at a
  checkout (`--engine-source project`) and change it.

### Why not Godot?

If Godot works for you, use it. It is mature, it has a large community and asset library, it exports to the web and
mobile, and it has GDScript. Mainframe is for people who want Godot's way of making games with three differences:

- **C# all the way down.** Godot is a C++ engine with C# as one of its scripting languages. Here the engine itself is
  C# (see above), and per-frame code makes no allocations, which a CI gate enforces.
- **Godot's model, kept.** Nodes, the scene tree, signals, `[Export]`, `MoveAndSlide`, `AStarGrid2D`, `TileMapLayer`
  and surface shaders with Godot's built-ins (written in Slang) work as you know them, so moving over costs little.
- **The shipping kit is built in.** Save games with backups and migrations, a drop-in settings menu with rebinding,
  Steam and Steam demo builds, export presets with `mf-export` for CI (content packed into one encrypted `Assets.mfpak`, the game optionally one NativeAOT executable), crash reports, gettext localization, gameplay
  recording with a video mode that cuts trailers, and a music editor and sound designer: most of it is what Godot
  leaves to add-ons or other programs.

The trade-offs: Mainframe targets desktop (macOS, Windows and Linux) for now, and it is young. Pick it if you would
rather read and change your engine than work around it.

---

## Showcase

Every image is the engine rendering in real time.

### The Demo

The [Demo](Examples/Demo) has one scene per feature, switched from its nav bar; F12 opens the developer overlay in any
game. The moving pictures are recorded without the nav bar and the scene's panel.

<table>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/gif/basic_3d.gif" width="380" alt="Basic 3D"><br><b>Basic 3D</b> — primitives, glTF, sky, cascaded and spot shadows</td>
    <td align="center" valign="top"><img src="docs/images/demo/basic_2d.png" width="380" alt="Basic 2D"><br><b>Basic 2D</b> — canvas items, gradients, sprites</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/gif/physics_3d.gif" width="380" alt="Physics 3D"><br><b>Physics 3D</b> — Jitter2, joints, a 6-DOF gimbal and drawer, a ragdoll, save slots</td>
    <td align="center" valign="top"><img src="docs/images/demo/gif/physics_2d.gif" width="380" alt="Physics 2D"><br><b>Physics 2D</b> — Box2D, a chain, a car, a breakable bridge, a lift</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/audio_3d.png" width="380" alt="Audio 3D"><br><b>Audio 3D</b> — attenuation, low-pass, doppler</td>
    <td align="center" valign="top"><img src="docs/images/demo/audio_2d.png" width="380" alt="Audio 2D"><br><b>Audio 2D</b> — panning past a 2D listener, one-shots</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/ui.png" width="380" alt="UI"><br><b>UI</b> — RmlUi widgets, data binding, hot reload</td>
    <td align="center" valign="top"><img src="docs/images/demo/spine.png" width="380" alt="Spine"><br><b>Spine</b> — under a 3D or 2D camera</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/settings.png" width="380" alt="Settings"><br><b>Settings</b> — the drop-in settings menu: volumes, rebinding, display</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/gif/particles.gif" width="380" alt="Particles"><br><b>Particles</b> — a campfire's glowing flames and smoke, rain</td>
    <td align="center" valign="top"><img src="docs/images/demo/gif/animation_3d.gif" width="380" alt="Animation 3D"><br><b>Animation 3D</b> — a skinned glTF character: clips, crossfades, events, a torch on its hand, a ragdoll that can stay active; a body walked and jumped by root motion; a workshop lift, door, lamp and chime on keyframe tracks</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/gif/procedural_locomotion.gif" width="380" alt="Procedural Walk"><br><b>Procedural Walk</b> — characters with no walk clips walk, run and limp over a hill and ridges: feet planted on the ground, legs solved to them; a robot of plain nodes walks the same way; click one to shove it</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/gif/shaders.gif" width="380" alt="Shaders"><br><b>Shaders</b> — Slang surface shaders: a procedural ground, swaying stalks, dissolving props</td>
    <td align="center" valign="top"><img src="docs/images/demo/sprites_2d.png" width="380" alt="Sprites 2D"><br><b>Sprites 2D</b> — AnimatedSprite2D flipbooks sliced from one sprite sheet: idle, run, jump, spinning coins</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/gif/tiles_2d.gif" width="380" alt="Tiles 2D"><br><b>Tiles 2D</b> — TileMapLayers with collision and custom data; a hero walks behind and in front of y-sorted trees while a shadow chases it on a grid read from the walls; click to add walls</td>
    <td align="center" valign="top"><img src="docs/images/demo/navigation_2d.png" width="380" alt="Navigation 2D"><br><b>Navigation 2D</b> — a baked grid, mud, and twelve chasers walking to the clicked point, steering round each other and a rolling boulder; click to add walls</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/paths_2d.png" width="380" alt="Paths 2D: four cars lapping an oval track, a lift on an arc and a guard walking a rounded patrol route"><br><b>Paths 2D</b> — Path2D curves: cars lapping a track, a ping-pong lift and a guard patrolling by the carrot recipe</td>
    <td align="center" valign="top"><img src="docs/images/demo/adaptive_music.png" width="380" alt="Music: the Demo's adaptive song with its sections, the bar's beats and three layer gain bars, and a panel with intensity, area and a stinger button"><br><b>Music</b> — adaptive music baked from the editor: intensity brings layers in, area changes section on the bar, a stinger</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/paths_3d.png" width="380" alt="Paths 3D: a capsule riding an orange lift beside a landing, a ferry between two pads, a turntable and a green guard on a dotted patrol route"><br><b>Paths 3D</b> — moving platforms on Path3D followers carry a capsule: a lift, a ferry, a turntable; a guard on patrol, a camera rail</td>
    <td align="center" valign="top"><img src="docs/images/demo/gif/world_ui.gif" width="380" alt="World UI: a street with Label3D shop signs, walkers with nameplate markers and health bars, a press-E prompt, a gate waypoint and a gate-control terminal panel"><br><b>World UI</b> — Label3D signs in the scene; nameplates, a prompt and an edge-clamped waypoint as UiMarker3D rows on one HUD document; a UiPanel3D terminal that opens the gate</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/navmesh_2d.png" width="380" alt="Navigation Mesh 2D: a navigation mesh baked round slanted walls, pillars and a pond, chasers on funnel paths crossing a river by two ferry links"><br><b>Navigation Mesh 2D</b> — polygons baked round slanted walls, pillars and a carved pond; funnel paths and two ferries the chasers hop across</td>
    <td align="center" valign="top"><img src="docs/images/demo/navigation_3d.png" width="380" alt="Navigation 3D: capsules walking round walls on a grid baked on the floor, the solid cells drawn in red"><br><b>Navigation 3D</b> — a grid baked on the floor from the walls; capsules with NavigationAgent3D walk to the clicked point</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/gif/navmesh_3d.gif" width="380" alt="Navigation Mesh 3D: a Recast navigation mesh over a floor, a ramp up to a terrace and stairs up to a deck, capsules walking on it"><br><b>Navigation Mesh 3D</b> — a navigation mesh baked with Recast; capsules climb the ramp and the stairs to the clicked surface</td>
    <td align="center" valign="top"><img src="docs/images/demo/gif/sky_clouds.gif" width="380" alt="Sky and Clouds: cumulus clouds over a wide grey plain with pillars, their shadows on the ground"><br><b>Sky &amp; Clouds</b> — the physical sky's clouds and their shadows; sliders for the hour, the coverage, the wind and the shadows</td>
  </tr>
</table>

### The editor

The editor lives in its own repository, [mainframe-editor](https://github.com/Mainframe-Games/mainframe-editor), with
the engine as a submodule: a scene tree, a generated inspector, 3D and 2D gizmos, Play in its own process with C# code
reload, and music and video modes. Download it from its
[releases](https://github.com/Mainframe-Games/mainframe-editor/releases).

### The Forest and Neon

Two first-person games made to show what the engine looks like at full quality: lighting, post-processing, foliage,
water, interiors and audio together in one place. They live in their own repository,
[mainframe-engine-showcase](https://github.com/Mainframe-Games/mainframe-engine-showcase), with the engine as a
submodule; the editor's Download menu fetches either.

| [Forest](https://github.com/Mainframe-Games/mainframe-engine-showcase#forest) | [Neon](https://github.com/Mainframe-Games/mainframe-engine-showcase#neon) |
|---|---|
| ![The Forest's glade](docs/images/forest/readme-glade.jpg) | ![Neon's loft](docs/images/neon/readme-loft.jpg) |
| A walk through a generated 320 m valley: a stream over a fall, a pond in the mist, a log cabin, procedural audio. | A loft 20 floors up in a rainy neon city at night: doors, taps, lights, a computer with live monitors, a balcony over the traffic. |

## Features

Every subsystem has a design doc that describes it exactly as it is in the code.

### Rendering

| Feature | What you get |
|---|---|
| [Vulkan renderer](docs/rendering/vulkan-renderer.md) | Vulkan 1.2 on macOS (MoltenVK), Windows and Linux: HDR with linear lighting, an in-house GPU allocator and upload queue, a persisted pipeline cache, zero allocations per frame |
| [Materials & meshes](docs/rendering/materials-and-meshes.md) | PBR `StandardMaterial3D` (the default shading; older scenes keep Blinn-Phong), sRGB-aware textures with GPU mips, [block-compressed textures](docs/assets/texture-compression.md) (BC7, BC5 normal maps, BC4; `.ktx2` loaded as stored; a quarter of the GPU memory, terrains included; encoded once per machine and cooked into exports), instanced and sorted batches (10 000 instances in a few draws), frustum culling, GPU picking, `SubViewport`s, billboarded `Sprite3D`s that cast shadows, outlined `Label3D` name tags |
| [Rendering features](docs/rendering/rendering-features.md) | Mesh levels of detail picked by projected error (`LodBias`, a project-wide threshold, shadows at the same level, authored `_LOD0…7` nodes from model files or levels generated by meshoptimizer on import); visibility ranges that dither-fade a node into its far stand-in, shadows and depth prepass included; forward decals that change albedo, normal, roughness/metal and emission before lighting, with angle and distance fades and a box gizmo in the editor |
| [Lighting & sky](docs/rendering/lighting.md) | Directional, omni and spot lights, with thousands of unshadowed omni and spot lights per view through clustered (froxel) shading; procedural, physical, panoramic (`.hdr` too) and cubemap [skies](docs/rendering/sky.md) with image-based lighting; a physical day/night cycle; baked light probes over a terrain or any heightfield, whose bounce follows the cycle's sun (relit on the job workers) and that re-bake only near geometry the game changed, with an indirect-light view and a probe overlay in the editor; box-projected [reflection probes](docs/rendering/reflection-probes.md) that glass and water reflect where screen-space reflections miss, re-captured as the sun steps |
| [Clouds](docs/rendering/clouds.md) | A cloud layer on the physical sky, animated from clear to overcast: volumetric (a quarter-resolution ray march) or a 2D layer; lit by the sun and the moon, drifting on the wind, with cloud shadows on every lit surface, the water and the volumetric fog, and in the sky's ambient light and reflections |
| [Shadows](docs/rendering/shadow-system.md) | Four sun cascades, a spot/secondary-directional atlas, point-light cubes, PCF and PCSS soft shadows, cutout casters, per-light settings |
| [Post-processing](docs/rendering/post-processing.md) | SSAO/GTAO, [screen-space reflections](docs/rendering/screen-space-reflections.md) on glossy PBR surfaces, TAA and upscaling, volumetric fog, depth of field (and a tilt-shift mode), auto exposure, glow and a threshold-free bloom, light shafts, FXAA, colour grading (LUTs on display values or, before the tonemap, on ACEScct scene colour), ACES and AgX |
| [2D canvas & text](docs/2d/canvas.md) | Godot-compatible canvas items, sprites, skinned polygons with bones, canvas groups that fade as one image, layers, z-order and y-sort, wrapped multi-line TrueType text from the engine's own rasterizer; Godot's `BitMap` and `Geometry2D` (alpha to polygons, polygon booleans and offsets) |
| [Animated sprites](docs/2d/animated-sprites.md) | Godot's `SpriteFrames` and `AnimatedSprite2D`: flipbooks sliced from sprite sheets (count or cell size, margins, separation), Godot's timing and signals with no allocation per frame, a SpriteFrames editor and a Select Frames dialog |
| [Tile maps](docs/2d/tile-maps.md) | Godot 4.3's `TileSet` and `TileMapLayer`: atlas sources with padding, alternatives and flips, collision polygons and typed custom data; chunked layers drawn in about one batch per atlas, y-sorted row by row with characters, one static Box2D body per chunk (merged rectangles, convex pieces), one base64 line per chunk in scenes; paint tools, a palette and a TileSet editor in the 2D view |
| [Navigation](docs/navigation/navigation.md) | Godot's `AStarGrid2D` (diagonal modes, heuristics, weights, jump point search) and `AStar2D`/`AStar3D` with allocation-free, deterministic queries; `NavigationServer2D`, grids baked from static bodies or read live from a tile map layer, `NavigationAgent2D` with Godot's repath rules and signals; ORCA local avoidance (RVO2) between agents and radius or polygon `NavigationObstacle2D`s, deterministic and allocation-free; 2D navigation meshes (`NavigationPolygon` baked from collision shapes, tiles and obstacles, `NavigationRegion2D` in any rotation, `NavigationLink2D` jumps, funnel paths); async path queries on the shared job workers, delivered deterministically at the next sync; 3D grids with `NavigationGrid3D` and `NavigationAgent3D`; 3D navigation meshes baked with Recast (DotRecast) over ramps, stairs and terraces; Visible Navigation, Bake and Clear in the editor |
| [Paths](docs/navigation/paths.md) | Godot's `Path2D`/`PathFollow2D` and `Path3D`/`PathFollow3D` on Bézier curves baked to equal arc length: closed curves, smooth tangents, rotation-minimising up vectors that never flip on a loop, followers that move by themselves (speed, loop, ping-pong) with no allocation; fast closest-point queries; moving platforms (`AnimatableBody3D/2D`) that carry characters, turntables included; a curve tool in the editor's 2D and 3D views with tilt rings and terrain snapping |
| [Spine animation](docs/2d/spine.md) | Spine skeletons under a 2D or 3D camera, lit and casting alpha-tested silhouette shadows, optionally billboarded to the camera, with animation tracks and queues |
| [Particles](docs/rendering/particles-3d.md) | `GpuParticles3D` and `GpuParticles2D` on Godot's `ParticleProcessMaterial`: point, sphere, box and ring emission, spread, gravity, damping, turbulence, scale and colour curves, hue variation; camera-facing or velocity-aligned billboards, mixed or additive HDR particles that fog and glow; 2D particles lit and modulated on the canvas; simulated, sorted and drawn indirectly on the GPU in compute in 2D and 3D (a million particles per emitter), with a CPU target for particles gameplay reads; deterministic seeds |
| [Animation](docs/animation/animation.md) | Keyframe tracks for any property (cubic, eased, sub-components such as `Position:y`), method keys calling `[AnimationMethod]`s through generated invokers, audio keys, an editor Animation panel; skinned glTF/FBX characters with their clips: `Skeleton3D`, GPU (compute) skinning that shadows, outlines and picking all see, an `AnimationPlayer` with crossfades, queues and events (also on a headless server, 0 B per frame), root motion that moves a `CharacterBody3D`, `BoneAttachment3D`, runtime two-bone IK (`TwoBoneIk3D`) on bones or plain node chains to plant feet and reach hands; clip-free procedural walking (`ProceduralLocomotion3D`: walk, run, sneak and limp styles with feet planted and rolling heel to toe on slopes and bumps, kerbs and stairs, inertialized starts, stops and turns, `MoveTo`, an upper-body clip layered over the gait, a head that looks at a point, on skinned skeletons or robots of plain nodes; crowds solve their poses on the job workers with a level of detail by distance to the camera, 0 B per frame for 1 000 walkers; shoves that make it stagger towards its capture point, with the upper body swaying or taking the hit as an active ragdoll; shoves too big to catch knock it down as a ragdoll, and it gets up from face up or face down; legs get hurt, and a hurt leg limps, braces less and falls sooner; `mfe anim gait` records it as a checked clip; motion matching plays a database of captured motion over the upper body, and with `MatchLegs` over the legs' swing and the pelvis too, while the feet stay planted, built from BVH (100STYLE supported, not shipped) with `mfe anim motiondb build`) |
| [Slang shaders](docs/shaders/shaders.md) | Every shader in Slang, compiled to SPIR-V at build time, with shared includes and light limits generated from one file; your own surface shaders (`import mainframe.spatial;`) on sprites and meshes, lit, shadowed and pickable, with the engine generating every pass; global shader parameters (`struct Globals`, `RenderServer.SetGlobalShaderParameter`) that every spatial shader reads |

### Worlds

| Feature | What you get |
|---|---|
| [Terrain](docs/worlds/terrain.md) | `Terrain3D`: chunked heightmap meshes with LOD, splat material layers (one copy shared by the tiles of a larger world, seamless at their edges), foliage scatter, object scatter (rocks, stumps, crates: scenes with stable ids games can remove and save), exact collision and height queries; the editor's Terrain dock sculpts (raise, lower, smooth, flatten, set height, ramps), paints surfaces, layers, channels and foliage, lays water and scatters objects with a brush ring, one undo per stroke |
| [Procedural trees](docs/worlds/procedural-trees.md) | A port of Ez Tree: 15 presets, realistic or low-poly styles, wind, levels of detail and impostors, from a seed; an editor inspector with presets, a seed dice, a LOD table, Bake, and Bake Variants into colliding tree scenes and a terrain scatter type |
| [Water](docs/worlds/water.md) | Streams carved into the terrain along a curve, ponds and falls with spray, refraction, Hi-Z screen-space reflections out to the screen edge and caustics; an open ocean (`Ocean3D`): wind-driven Gerstner waves on a camera-centred grid, ripples that do not tile from 70 m to 2 km, surf on beaches and reefs, wave-height queries; draw, widen, deepen and carve streams in the editor with the curve tool |
| [Asset import](docs/assets/asset-pipeline.md) | glTF, FBX and OBJ through Assimp into scenes you can instance, with import settings, an import cache and stable UIDs |

### Gameplay

| Feature | What you get |
|---|---|
| [Scene system](docs/engine/scene-graph-and-nodes.md) | A Godot-style `SceneTree`: lifecycle callbacks, signals, groups, `NodePath`, pause, `[Tool]` nodes; `.mfscene`/`.mfres` JSON with stable UIDs and nested scenes; `[Export]` metadata from a Roslyn source generator, no runtime reflection |
| [Physics](docs/physics/physics.md) | Jitter2 in 3D and Box2D in 2D: rigid, static and character bodies, areas that detect bodies and other areas, layers, queries, `MoveAndSlide`, interpolation, debug draw |
| [Joints and ragdolls](docs/physics/physics-joints.md) | `PinJoint3D`, `HingeJoint3D`, `SliderJoint3D`, `ConeTwistJoint3D`, `DistanceJoint3D`, `WeldJoint3D`, `Generic6DofJoint3D` (6-DOF: every axis free, limited or locked) and seven 2D joints (`MotorJoint2D` among them): limits, motors, springs, breaking, collision exclusion, debug draw, editor gizmos and limit handles; `Ragdoll3D` for rigid-part characters (drives towards the animated pose and one limb simulated at a time, for hit reactions that buckle and recover), `PhysicalBone3D` ragdolls on skinned skeletons (active ones keep their pose under physics: stagger when pushed, then recover) and Create physical skeleton in the editor |
| [Input & cameras](docs/input/cameras-and-input.md) | Named input actions for keyboard, mouse and gamepad, player rebinding, captured and window-confined mouse modes, 2D, 3D and fly cameras |
| [Saves & settings](docs/engine/project-and-gamehost.md#save-games) | Save slots with thumbnails, versioned JSON with migrations, crash-safe writes with recovery, a drop-in settings menu |
| [Multiplayer](docs/networking/networking.md) | Generated `[Replicated]` and `[Rpc]`, delta snapshots, interpolation, authority, late join; ENet, Steam relay sockets, loopback and simulated bad networks |
| [Localization](docs/localization/localization.md) | gettext catalogs with plurals and contexts, runtime locale switching, translated UI and scenes, a pseudo-locale, `mf-l10n` tooling |
| [Steamworks](docs/networking/steamworks.md) | Lobbies, invites, rich presence, overlay, achievements and avatars (as textures, in the game UI) over Facepunch.Steamworks, with Valve's natives for Windows, Linux and macOS |

### Audio

| Feature | What you get |
|---|---|
| [Audio engine](docs/audio/audio.md) | A bus mixer on its own thread, 2D and 3D players, streaming WAV, OGG, MP3 and FLAC, attenuation, low-pass and doppler, a null device fallback |
| [Adaptive music](docs/audio/adaptive-music.md) | Sections, layers, parameters and beat-quantized transitions authored in the song editor (heard live as you write), baked to sample-aligned OGG stems in one command, played by an `AdaptiveMusicPlayer` (`SetParameter`, `TriggerStinger`, beat and bar signals); a running game's music driven from the editor's Adaptive tab or the F12 overlay, and re-baked while it plays |

### Tools

| Feature | What you get |
|---|---|
| [Crash reporting](docs/tools/crash-reporting.md) | A crash leaves a report bundle (exception, the node and callback it left, scene, GPU and driver, the last log lines); native crashes and kills are noticed on the next start, with optional native dumps; a next-launch prompt for players, opt-in upload to Sentry or your own endpoint; the editor shows a game's crash as one Output row with click-to-source frames |
| [Seeded runs & input replay](docs/input/input-replay.md) | `--seed` and `GameRandom` for repeatable random numbers; record the input devices to an `.mfinput` file and replay it for the same run at every tick, with screenshots at the frames you name |
| [Gameplay recording](docs/tools/recording.md) | Record any game to MP4 through your own ffmpeg: F10 in the editor or `--record`, live or offline, with a sidecar of input, loading and pauses |
| [World-space UI](docs/ui/world-space-ui.md) | `Label3D` text in the scene (multi-line, autowrap, fallback fonts for the locale, billboards, fixed screen size, through walls; hundreds of labels in a few batched draws, optionally untouched by exposure) and `UiMarker3D` nameplates, health bars, prompts and waypoints on the HUD at 3D points: distance fade and scale, edge clamping with an arrow angle, physics occlusion, 0 B per frame; `UiPanel3D` terminals and menus on quads or any mesh (a whole RmlUi context rendered before the scene pass, mouse, crosshair or code input through the mesh's UVs, focus and typing; stand-in data in the editor); anti-aliased [world lines](docs/rendering/gizmos.md#world-lines-for-games) for grids, road guides and footprints, with a width in metres or pixels, fading out rather than breaking up far away |
| [Game UI](docs/ui/game-ui.md) | RmlUi (HTML and CSS) on Vulkan: data binding, gamepad navigation, hot reload and a widget library; the editor is built with it |
| [Developer overlay](docs/tools/dev-overlay.md) | F12 in any game: frame, renderer, shadow maps, GPU memory, audio mixer, adaptive music, physics and network panels; add your own in one call |
| [Texture streaming](docs/rendering/texture-streaming.md) | KTX2 mips stream under `rendering.textureBudgetMB`: the tail loads with the scene, finer levels are read on the job workers (loose files or the encrypted pack) and swapped in one level at a time as the camera needs them, at 0 B a frame; terrain layer arrays stream whole up to 8192²; requests from texel density, distance and camera lookahead; an F12 Textures panel with budget, bias and per-texture residency |
| [Frame profiler](docs/tools/profiler.md) | Zero-allocation CPU scopes on any thread, GPU timestamps per pass and post effect, counters, a frame history with spike capture; a Profiler section in the F12 overlay, an editor Profiler tab (frame graph, timeline, scope table) and Chrome/Perfetto trace export (`--profile-trace`) |
| [Jobs](docs/engine/jobs.md) | An allocation-free parallel-for on one shared set of worker threads: schedule CPU work early in the frame, chain jobs, complete them later; a thread index for per-thread scratch, zones per worker in the profiler, `jobs.workers` in `project.mfproj`; navigation's async path queries run on the same workers |
| [Games in C#](docs/engine/project-and-gamehost.md) | `dotnet new mfgame`, `project.mfproj` and `GameHost`: input actions, autoloads, structured logs, the editor link, headless dedicated servers |
| [Game export](docs/export/game-export.md) | File › Export: presets in `project.mfproj` per platform (Windows, macOS, Linux), full and demo builds from one project, Steam checks, icons and signed macOS bundles written for you, zip/tar.gz or a depot folder; content and the project file packed into one encrypted `Assets.mfpak` (AES-256, Brotli, seekable media, small Steam patches) instead of loose files; `nativeAot` for one native executable with no .NET assemblies to decompile (the engine is trim- and AOT-clean); the same exporter as `mf-export` for scripts and CI |
| [NuGet packages](docs/export/distribution-nuget.md) | The engine and the project template on nuget.org: build a game with the .NET SDK alone, no checkout or editor needed |
| [Quality](docs/tools/testing.md) | Zero warnings, 1 600+ tests, golden-image render tests on MoltenVK and lavapipe, a Vulkan validation gate and a 0-bytes-per-frame allocation gate |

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
| Physics | [Jitter2](https://github.com/notgiven688/jitterphysics2) 2.9 (3D) · [Box2D.NET](https://github.com/ikpil/Box2D.NET) 3.1 (2D) | Behind `PhysicsServer3D` / `PhysicsServer2D` |
| Audio | [SoundFlow](https://github.com/LSXPrime/SoundFlow) 1.4 (miniaudio) · [NVorbis](https://github.com/NVorbis/NVorbis) 0.10 | Mixer on its own thread; OGG decoding |
| Networking | [ENet-CSharp](https://github.com/nxrighthere/ENet-CSharp) 2.4 | ENet natives built in-house |
| Code generation | Roslyn source generator | Node/resource registration, replication and RPCs: no reflection |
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

Download the editor from its [releases](https://github.com/Mainframe-Games/mainframe-editor/releases/latest), or make a
game with the .NET 11 SDK alone:

```bash
dotnet new install MainframeEngine.Templates
dotnet new mfgame -n MyGame
```

**[Getting started](docs/getting-started.md)** covers installing the editor, building from source, making a game in
the editor, the Demo, a tour of the code, tests and releases.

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
  [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). Keep those notices with any distribution of the engine, the editor
  or a game built with it.
- **Spine:** `Plugins/Spine` (spine-csharp) is under the
  [Spine Runtimes License](https://esotericsoftware.com/spine-runtimes-license), **not MIT**. A game that uses
  `SpineNode` (or anything else from the Spine Runtimes) needs its own
  [Spine Editor licence](http://esotericsoftware.com/spine-editor-license). The bundled Spine example assets
  (SpineBoy) are © Esoteric Software and are not covered by the MIT licence.
