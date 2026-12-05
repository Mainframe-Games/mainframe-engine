<p align="center"><img src="docs/images/brand/logo.svg" width="128" alt="Mainframe Engine logo"></p>
<h1 align="center">Mainframe Engine</h1>

<p align="center"><b>A C# game engine on Vulkan with a Godot-style node tree, and an editor built on its own game UI.</b></p>

<p align="center">
  <a href="https://www.nuget.org/packages/MainframeEngine"><img src="https://img.shields.io/nuget/v/MainframeEngine?logo=nuget&label=MainframeEngine" alt="MainframeEngine on NuGet"></a>
  <a href="https://www.nuget.org/packages/MainframeEngine.Templates"><img src="https://img.shields.io/nuget/v/MainframeEngine.Templates?logo=nuget&label=templates" alt="MainframeEngine.Templates on NuGet"></a>
  <a href="https://www.nuget.org/packages/MainframeEngine"><img src="https://img.shields.io/nuget/dt/MainframeEngine?logo=nuget&label=downloads" alt="NuGet downloads"></a>
  <a href="https://github.com/Mainframe-Games/mainframe-engine/releases/latest"><img src="https://img.shields.io/github/v/release/Mainframe-Games/mainframe-engine?logo=github&label=editor" alt="Latest editor release"></a>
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
  <a href="https://github.com/Mainframe-Games/mainframe-engine/releases/latest"><b>Download the editor</b></a> ·
  <a href="docs/milestones.md"><b>Roadmap</b></a>
</p>

Mainframe Engine is a modular game engine written in C# for .NET 11. Games are trees of nodes, as in Godot: scenes are
JSON, nodes are plain C# classes whose properties a source generator registers, and servers own everything behind them
— a Vulkan renderer with HDR, PBR and a full post-processing stack, Jitter2 and Box2D physics, a SoundFlow audio mixer,
RmlUi (HTML/CSS) game UI, multiplayer replication, gettext localization, save games and Steam. The editor is built with
the engine's own game UI: scenes and inspectors, Play in its own process with C# code reload, a music mode (a DAW over
the whole window) and a sound designer, and a video mode that turns gameplay recordings into promo footage.

It runs on macOS (Apple Silicon), Windows x64 and Linux x64, ships as the
[`MainframeEngine`](https://www.nuget.org/packages/MainframeEngine) NuGet package and a self-updating editor, and is
open source under the MIT licence. It started as a way to learn how engines work and to build a framework I like
working in, inspired by my work as Technical Producer on [BRUTAL](https://github.com/ahwootech/BRUTAL). It doesn't use
BRUTAL under the hood because work on this engine began well before BRUTAL was open-sourced. It is in active
development (milestones M0–M10 are done; see the [roadmap](docs/milestones.md)). Feel free to use it, and to send pull
requests or feature requests in Issues 😁

![The editor: a 3D scene with a spot light selected, its inspector, the FileSystem and Output panels](docs/images/editor.png)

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
  [design doc](docs/design/) that describes it as it is in the code. Read it, override it, or point your game at a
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
game.

<table>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/basic_3d.png" width="380" alt="Basic 3D"><br><b>Basic 3D</b> — primitives, glTF, sky, cascaded and spot shadows</td>
    <td align="center" valign="top"><img src="docs/images/demo/basic_2d.png" width="380" alt="Basic 2D"><br><b>Basic 2D</b> — canvas items, gradients, sprites</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/physics_3d.png" width="380" alt="Physics 3D"><br><b>Physics 3D</b> — Jitter2, joints, a 6-DOF gimbal and drawer, a ragdoll, save slots</td>
    <td align="center" valign="top"><img src="docs/images/demo/physics_2d.png" width="380" alt="Physics 2D"><br><b>Physics 2D</b> — Box2D, a chain, a car, a breakable bridge, a lift</td>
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
    <td align="center" valign="top"><img src="docs/images/demo/sound_fx.png" width="380" alt="Sound FX"><br><b>Sound FX</b> — ZzFX presets, randomize/mutate, a looping song</td>
    <td align="center" valign="top"><img src="docs/images/demo/settings.png" width="380" alt="Settings"><br><b>Settings</b> — the drop-in settings menu: volumes, rebinding, display</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/particles.png" width="380" alt="Particles"><br><b>Particles</b> — a campfire's glowing flames and smoke, rain</td>
    <td align="center" valign="top"><img src="docs/images/demo/animation_3d.png" width="380" alt="Animation 3D"><br><b>Animation 3D</b> — a skinned glTF character: clips, crossfades, events, a torch on its hand, a ragdoll that can stay active; a body walked and jumped by root motion; a workshop lift, door, lamp and chime on keyframe tracks</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/shaders.png" width="380" alt="Shaders"><br><b>Shaders</b> — Slang surface shaders: a procedural ground, swaying stalks, dissolving props</td>
    <td align="center" valign="top"><img src="docs/images/demo/sprites_2d.png" width="380" alt="Sprites 2D"><br><b>Sprites 2D</b> — AnimatedSprite2D flipbooks sliced from one sprite sheet: idle, run, jump, spinning coins</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/tiles_2d.png" width="380" alt="Tiles 2D"><br><b>Tiles 2D</b> — TileMapLayers with collision and custom data; a hero walks behind and in front of y-sorted trees while a shadow chases it on a grid read from the walls; click to add walls</td>
    <td align="center" valign="top"><img src="docs/images/demo/navigation_2d.png" width="380" alt="Navigation 2D"><br><b>Navigation 2D</b> — a baked grid, mud, and twelve chasers walking to the clicked point, steering round each other and a rolling boulder; click to add walls</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/paths_2d.png" width="380" alt="Paths 2D: four cars lapping an oval track, a lift on an arc and a guard walking a rounded patrol route"><br><b>Paths 2D</b> — Path2D curves: cars lapping a track, a ping-pong lift and a guard patrolling by the carrot recipe</td>
    <td align="center" valign="top"><img src="docs/images/demo/adaptive_music.png" width="380" alt="Music: the Demo's adaptive song with its sections, the bar's beats and three layer gain bars, and a panel with intensity, area and a stinger button"><br><b>Music</b> — adaptive music baked from the editor: intensity brings layers in, area changes section on the bar, a stinger</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/paths_3d.png" width="380" alt="Paths 3D: a capsule riding an orange lift beside a landing, a ferry between two pads, a turntable and a green guard on a dotted patrol route"><br><b>Paths 3D</b> — moving platforms on Path3D followers carry a capsule: a lift, a ferry, a turntable; a guard on patrol, a camera rail</td>
    <td align="center" valign="top"><img src="docs/images/demo/world_ui.png" width="380" alt="World UI: a street with Label3D shop signs, walkers with nameplate markers and health bars, a press-E prompt, a gate waypoint and a gate-control terminal panel"><br><b>World UI</b> — Label3D signs in the scene; nameplates, a prompt and an edge-clamped waypoint as UiMarker3D rows on one HUD document; a UiPanel3D terminal that opens the gate</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/navmesh_2d.png" width="380" alt="Navigation Mesh 2D: a navigation mesh baked round slanted walls, pillars and a pond, chasers on funnel paths crossing a river by two ferry links"><br><b>Navigation Mesh 2D</b> — polygons baked round slanted walls, pillars and a carved pond; funnel paths and two ferries the chasers hop across</td>
    <td align="center" valign="top"><img src="docs/images/demo/navigation_3d.png" width="380" alt="Navigation 3D: capsules walking round walls on a grid baked on the floor, the solid cells drawn in red"><br><b>Navigation 3D</b> — a grid baked on the floor from the walls; capsules with NavigationAgent3D walk to the clicked point</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/demo/navmesh_3d.png" width="380" alt="Navigation Mesh 3D: a Recast navigation mesh over a floor, a ramp up to a terrace and stairs up to a deck, capsules walking on it"><br><b>Navigation Mesh 3D</b> — a navigation mesh baked with Recast; capsules climb the ramp and the stairs to the clicked surface</td>
  </tr>
</table>

### The editor

A Godot-style editor whose UI is built with the engine's own RmlUi game UI. It works on game projects: a Project
Manager and New Project wizard, a scene tree, an inspector generated from the nodes' `[Export]` metadata with undo/redo,
a 3D or 2D viewport with GPU picking and gizmos, a FileSystem panel (a Simplified view of just Assets and Scripts, or the
whole project folder) that keeps references when files move, and Play — the game builds and runs in its own process,
its log streams into Output, and code changes reload into the open editor. Scenes open in tabs, each in its own world;
nothing but `[Tool]` nodes runs while editing — until **Simulate** (Alt+F6) runs the scene's physics and scripts on a
copy in the view and Stop gives the authored scene back. The gizmo moves, rotates and scales every selected node around
a median, active or per-node pivot; a drag on empty space box-selects what is visible; locked nodes stay out of the way;
light and audio ranges (and game floats marked `[Export(Handle = …)]`) are dragged in the view; and an inline resource
can be saved as a `.mfres` or made unique from the inspector.

<table>
  <tr>
    <td align="center" valign="top"><img src="docs/images/editor-project-manager.png" width="380" alt="The Project Manager with recent projects"><br><b>Project Manager</b> — recent projects with their engine version, New Project, the Demo download</td>
    <td align="center" valign="top"><img src="docs/images/editor-add-node.png" width="380" alt="The create dialog: favourites, recent types, a searched inheritance tree and the type's description"><br><b>Create New Node</b> — favourites, recents, a searchable type tree</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/editor-game-project.png" width="380" alt="A new game project in the editor after a code reload: the Spinner's new Wobble property in the inspector"><br><b>Code reload</b> — add an <code>[Export]</code> in C#, Build &amp; Reload, edit it</td>
    <td align="center" valign="top"><img src="docs/images/editor-sound-designer.png" width="380" alt="The inspector's ZzFX sound designer on the Demo's explosion: waveform, presets, randomize/mutate and the parameters"><br><b>Sound designer</b> — ZzFX sounds: presets, randomize, mutate, waveform</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/editor-song.png" width="380" alt="Music mode on the Demo's song: the transport in the toolbar, four ZzFX tracks in the arrangement and the Lead clip in the piano roll"><br><b>Music mode</b> — a full-window DAW: arrangement, piano roll, mixer, built-in effects, VST3, MIDI</td>
    <td align="center" valign="top"><img src="docs/images/editor-video.png" width="380" alt="Video mode: a narrated Physics 2D recording on a 9:16 timeline with its silences cut and its filler words struck in the Transcript tab"><br><b>Video mode</b> — a multi-track timeline editor for socials and trailers</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/editor-song-effects.png" width="380" alt="The Channel EQ's plugin window on the Demo song's master: the curve with its band handles and a column of knobs per band"><br><b>Built-in effects</b> — 15 effects: EQ with a draggable curve, dynamics, tempo-synced delay and modulation</td>
    <td align="center" valign="top"><img src="docs/images/editor-song-browser.png" width="380" alt="Music mode with the Browser open on the right (songs and plugins by category) and the mixer below, its strips showing insert slots"><br><b>Browser and mixer</b> — songs and plugins (F), drag onto a track; insert slots per strip</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/editor-song-adaptive.png" width="380" alt="The Demo's adaptive song in music mode: the Sections lane with Combat outlined, the Adaptive tab targeting the running game's music player, and the Curves pane on the Lead layer's volume"><br><b>Adaptive music</b> — sections, layers, parameters and transitions baked to stems; drive a running game's music from the editor</td>
    <td align="center" valign="top"><img src="docs/images/editor-song-synth.png" width="380" alt="The Mainframe Wavetable window on the Demo song's Lead track playing the Evolving Pad preset: two stacked wavetables, the filter curve, sub, noise and voicing, LFO 1's editor, the modulation strip and a keyboard"><br><b>Wavetable synth</b> — two wavetable oscillators, filters, drag-to-modulate, presets</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/editor-simulate.png" width="380" alt="Simulating the Demo's Physics 3D scene in the editor: the dropper's crates stacked in the view, the pusher's inspector live and read-only under a Simulating banner"><br><b>Simulate</b> — physics and scripts in the view (Alt+F6); Stop restores the scene, Keep Transforms keeps where things landed</td>
    <td align="center" valign="top"><img src="docs/images/editor-box-select.png" width="380" alt="Box selection in the Demo's Basic 3D scene: the floor, plinth and camera locked, the ring's meshes selected, a Shift rectangle held and the move gizmo at their median"><br><b>Box selection and multi-node gizmo</b> — select what is visible, lock nodes, move them around a shared pivot</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/editor-range-handles.png" width="380" alt="Dragging the blue omni light's range handle: the handle on the range circle and a Range 6.22 m label"><br><b>Range handles</b> — drag light and audio ranges and cone angles; game nodes get them from <code>[Export(Handle)]</code></td>
    <td align="center" valign="top"><img src="docs/images/editor-resource-menu.png" width="380" alt="The inspector's resource row More menu on a mesh: Save as .mfres, Make Unique, Make Unique (Deep), Open, Show in FileSystem"><br><b>Resource actions</b> — Save as .mfres, Make Unique (deep), Open, Show in FileSystem</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/editor-joints.png" width="380" alt="A hinge of the Demo's rope bridge selected: its axis, limit arc and angle drawn on the planks, and its inspector with Rebuild and Swap A/B"><br><b>Joints</b> — the selected joint's gizmo, Rebuild and Swap A/B</td>
    <td align="center" valign="top"><img src="docs/images/editor-joint-limits.png" width="380" alt="Dragging the upper limit of a rope bridge hinge: the limit arc with a handle at each end and an Upper Angle 72.0° label"><br><b>Joint limit handles</b> — drag hinge, slider, cone-twist, distance and 2D joint limits; one undo per drag</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/editor-physical-skeleton.png" width="380" alt="The Demo's skinned character with a physical skeleton: capsules on its limbs, created from the Skeleton3D inspector"><br><b>Physical skeleton</b> — one click: a capsule and a cone-twist joint per bone</td>
    <td align="center" valign="top"><img src="docs/images/editor-sprite-frames.png" width="380" alt="The Demo's Sprites 2D scene with the showcase hero selected: the SpriteFrames editor in the inspector with its animations and frame strip"><br><b>SpriteFrames editor</b> — animations and a frame strip in the inspector, previewed on the sprite</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/editor-sheet-slicer.png" width="380" alt="The Select Frames dialog slicing the Demo's hero sheet into a 4 by 4 grid with the run row picked and numbered"><br><b>Select Frames</b> — slice a sprite sheet by count or cell size, pick frames in order</td>
    <td align="center" valign="top"><img src="docs/images/editor-tilemap.png" width="380" alt="The Demo's Tiles 2D scene with its Walls layer selected: the paint bar over the 2D view, the stone tile's ghost under the mouse and the TileMap palette in the bottom dock"><br><b>Tile map painting</b> — paint, line, rect, bucket, picker, eraser, random scatter; one undo per stroke</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/editor-tileset.png" width="380" alt="The TileSet tab with the bush tile's collision polygon: snap points, the polygon's edges and points over the magnified tile"><br><b>TileSet editor</b> — atlas sources, tiles, tile data and collision polygons in the bottom dock</td>
    <td align="center" valign="top"><img src="docs/images/editor-crash.png" width="380" alt="A played game's crash in the Output panel: one red row naming the exception, the node and the scene, expanded to its stack frames, the game's frame with a link to its source and the engine's muted"><br><b>Crash reports</b> — a game's crash as one row: the node, scene and frames, click-to-source</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/editor-navigation.png" width="380" alt="The Demo's Navigation 2D maze in the editor with Visible Navigation on: the baked grid's solid cells and dashed mud, the NavigationGrid2D inspector with its Bake and Clear buttons and status line"><br><b>Navigation</b> — Visible Navigation, Bake and Clear with undo, out-of-date bakes flagged</td>
    <td align="center" valign="top"><img src="docs/images/editor-export.png" width="380" alt="File › Export on the Demo: Windows, macOS, Linux and Linux server presets, the server preset's options and a validation warning"><br><b>Export</b> — presets per platform, demo and Steam builds, one click or <code>mf-export</code> in CI</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/editor-6dof-handles.png" width="380" alt="The Demo's 6-DOF gimbal selected: arcs about its X and Z axes with a lower and upper handle each, and the Generic6DofJoint3D inspector"><br><b>6-DOF joints</b> — every axis free, limited or locked; a handle pair per axis that isn't locked</td>
    <td align="center" valign="top"><img src="docs/images/editor-path2d.png" width="380" alt="A new Path2D in the Demo's Paths 2D scene: a closed, smoothed curve with its points and tangent handles, the curve bar over the 2D view, and the other paths drawn in blue"><br><b>Curve tool</b> — draw Path2D curves: add, insert, delete, drag points and mirrored handles, close, reverse, smooth</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/editor-path3d.png" width="380" alt="The Demo's camera rail selected in the 3D view: its points, mirrored tangent handles and a selected point's tilt ring, with the curve bar's 3D tools"><br><b>3D curves</b> — the same tool on Path3D: camera-plane and vertical drags, tilt rings, snap and fit to the terrain</td>
    <td align="center" valign="top"><img src="docs/images/editor-animation.png" width="380" alt="The Animation panel in the bottom dock editing an AnimationPlayer's animation: transport and animation tools, position and rotation tracks with keys on a seconds ruler, and the playhead"><br><b>Animation panel</b> — key any property from the inspector, cubic and eased keys, method and audio tracks, scrub and preview; saves never keep a preview</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/editor-decal.png" width="380" alt="A Decal added under the Demo's blue light: its projection box and size handles in the view, its textures and fades in the Inspector"><br><b>Decals</b> — a projection box with size handles; albedo, normal, ORM and emission maps with Godot's fades</td>
    <td align="center" valign="top"><img src="docs/images/editor-world-ui.png" width="380" alt="The Demo's World UI scene in the editor: map-pin badges at the nameplate markers' points with dashed lines to the walkers, the Label3D signs, a marker's Inspector"><br><b>World-space UI</b> — UiMarker3D badges at their points, Label3D signs drawn and picked in the view</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/editor-terrain.png" width="380" alt="The Terrain dock beside the 3D view: Sculpt mode with the Raise tool and brush settings, and the brush ring draped over a raised hill with its size, strength and height label"><br><b>Terrain dock</b> — create terrain data, sculpt, paint surfaces, layers, channels and foliage, lay water, scatter objects; one undo per stroke</td>
    <td align="center" valign="top"><img src="docs/images/editor-world-ui-panel.png" width="380" alt="The Demo's gate terminal selected in the editor's scene view: its UiPanel3D shows Gate control, Gate open and a Close gate button from the UI preview's stand-in data, with the panel's Inspector"><br><b>World-space panels</b> — UiPanel3D terminals show their documents in the scene view, bound to the UI preview's stand-in data</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/editor-tree.png" width="380" alt="A new Oak Medium Tree3D in the editor: the tree inspector's preset, seed and style, the LOD table with triangles, vertices and distances, Bake and its status, the Variants count with Create Collider and Bake Variants, and the options' level 1"><br><b>Tree inspector</b> — preset, seed dice, style, a LOD table with forced levels, Bake with stale bakes flagged, Bake Variants into colliding tree scenes for terrain scatter</td>
    <td align="center" valign="top"><img src="docs/images/editor-river.png" width="380" alt="A stream carved into a Faceted valley in the editor: the River3D's points, the selected point's bank and depth handles, cross-sections, and the inspector's Carve, Re-carve, Uncarve and Fit to ground buttons"><br><b>River tool</b> — draw streams on the ground, drag banks and depth, carve the channel; one undo per step</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/editor-probes.png" width="380" alt="The Forest in the editor's Indirect Light Only view with Show Light Probes: a path under the canopy lit by the sky, the probes and AO alone, the probes as grey crosses, dim under the trees"><br><b>Light probe debugging</b> — Indirect Light Only shows the ambient term alone; Show Light Probes draws the baked probes by sky visibility and bounce</td>
    <td></td>
  </tr>
</table>

**Video mode:** Run › Play and Record (F10) records the game into the project's `Assets/Video/Recordings`, and the
Game|Video toggle turns the editor into a multi-track timeline editor laid out like Resolve's Edit page: a media pool
(import from a picker or drag files in from Finder), Source and Timeline viewers, video and audio tracks with Premiere's
keys (razor, add edit, ripple trim and delete, link and unlink, insert and overwrite), per-clip reframing for 9:16, a
cut editor for the selected clip's source, Cutback's tools on a clip (Detect Silence, Detect Idle Gameplay, a Whisper
transcript you edit by clicking words, Remove Fillers for the "um"s), titles and auto-captions, cross dissolves and
dips to black, volume, fades and speed, and export through presets for TikTok, Reels and Shorts, YouTube and Steam,
X and Discord, and GIF or WebM loops. `Assets/Video` stays in the editor: games never ship it.

### The Forest

The Forest and Neon live in their own repository, [mainframe-engine-showcase](https://github.com/Mainframe-Games/mainframe-engine-showcase), with the engine as a
submodule; the editor's Download menu fetches either.

The [Forest](https://github.com/Mainframe-Games/mainframe-engine-showcase/tree/main/Examples/Forest) is a first-person walk through a generated 320 m valley: a stream over a fall, through
three pools and under a log bridge into a pond, a sand beach on a lake, cliffs and distant mountains round the rest, a
log cabin with a crackling fire and a door that opens, about 2 400 Ez Tree trees and dense ground cover, all generated
at load. PBR
materials lit by a physical sky and its image-based light, baked light probes, volumetric fog, histogram auto exposure,
AgX and a colour-grading LUT, at 2560 × 1440 with 3D at 75 % and TAA upscaling.

<table>
  <tr>
    <td align="center" valign="top"><img src="docs/images/forest/readme-glade.jpg" width="380" alt="Forest glade"><br><b>Glade</b> — volumetric fog shafts, back-lit translucent meadow grass</td>
    <td align="center" valign="top"><img src="docs/images/forest/readme-woodland.jpg" width="380" alt="Forest woodland"><br><b>Woodland</b> — PCSS soft shadows, contact shadows, GTAO, light probes</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/forest/readme-pond.jpg" width="380" alt="Forest misty pond"><br><b>Misty pond</b> — screen-space reflections, haze over impostor canopies</td>
    <td align="center" valign="top"><img src="docs/images/forest/readme-fall.jpg" width="380" alt="Forest fall"><br><b>The fall</b> — waterfall spray, refraction and caustics on the gravel bed</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/forest/readme-ferns.jpg" width="380" alt="Forest fern floor"><br><b>Fern floor</b> — 32-tap depth of field, near and far, over moss and ferns</td>
    <td align="center" valign="top"><img src="docs/images/forest/readme-cabin.jpg" width="380" alt="Forest cabin"><br><b>The cabin</b> — firelight with cube shadows, particles, Poly Haven furniture</td>
  </tr>
</table>

---

### Neon

[Neon](https://github.com/Mainframe-Games/mainframe-engine-showcase/tree/main/Examples/Neon) is a first-person walk round a two-bedroom industrial loft 20 floors up in a rainy neon city at
night: open the doors, run the shower, flip the lights and the blinds, watch TV, put music on, sit at a computer whose
six monitors are live and whose terminal runs the apartment, and step out on the balcony over traffic, holograms and
an elevated train — but never leave. Textured CC0 interiors built by a Blender script, about 820 instanced towers whose
neon is all emission and glow, cars on baked curves, a train and fly-bys on `Path3D` followers, sub-viewport screens,
nearest-light selection, baked probes, and synthesised sound with an adaptive-music stereo
([design](https://github.com/Mainframe-Games/mainframe-engine-showcase/blob/main/docs/design/neon.md)).

<table>
  <tr>
    <td align="center" valign="top"><img src="docs/images/neon/readme-loft.jpg" width="380" alt="Neon living room"><br><b>The loft</b> — the city through the window wall, a koi hologram</td>
    <td align="center" valign="top"><img src="docs/images/neon/readme-balcony.jpg" width="380" alt="Neon balcony"><br><b>The balcony</b> — instanced towers, traffic streams, rain</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/neon/readme-computer.jpg" width="380" alt="Neon computer room"><br><b>The rig</b> — six live sub-viewport monitors and a terminal</td>
    <td align="center" valign="top"><img src="docs/images/neon/readme-skyline.jpg" width="380" alt="Neon skyline"><br><b>The skyline</b> — holograms, an ad airship, emissive facades</td>
  </tr>
  <tr>
    <td align="center" valign="top"><img src="docs/images/neon/readme-mezzanine.jpg" width="380" alt="Neon mezzanine"><br><b>The mezzanine</b> — 16 room lights, nearest-light selection, the TV's feed</td>
    <td align="center" valign="top"><img src="docs/images/neon/readme-shower.jpg" width="380" alt="Neon bathroom"><br><b>The shower</b> — water, steam and misting glass</td>
  </tr>
</table>

## Features

Every subsystem has a design doc that describes it exactly as it is in the code.

### Rendering

| Feature | What you get |
|---|---|
| [Vulkan renderer](docs/design/vulkan-renderer.md) | Vulkan 1.2 on macOS (MoltenVK), Windows and Linux: HDR with linear lighting, an in-house GPU allocator and upload queue, a persisted pipeline cache, zero allocations per frame |
| [Materials & meshes](docs/design/materials-and-meshes.md) | PBR `StandardMaterial3D` (the default shading; older scenes keep Blinn-Phong), sRGB-aware textures with GPU mips, instanced and sorted batches (10 000 instances in a few draws), frustum culling, GPU picking, `SubViewport`s, billboarded `Sprite3D`s that cast shadows, outlined `Label3D` name tags |
| [Rendering features](docs/design/rendering-features.md) | Mesh levels of detail picked by projected error (`LodBias`, a project-wide threshold, shadows at the same level, authored `_LOD0…7` nodes from model files or levels generated by meshoptimizer on import); forward decals that change albedo, normal, roughness/metal and emission before lighting, with angle and distance fades and a box gizmo in the editor |
| [Lighting & sky](docs/design/lighting.md) | Directional, omni and spot lights; procedural, physical, panoramic (`.hdr` too) and cubemap [skies](docs/design/sky.md) with image-based lighting; baked light probes, with an indirect-light view and a probe overlay in the editor |
| [Shadows](docs/design/shadow-system.md) | Four sun cascades, a spot/secondary-directional atlas, point-light cubes, PCF and PCSS soft shadows, cutout casters, per-light settings |
| [Post-processing](docs/design/post-processing.md) | SSAO/GTAO, TAA and upscaling, volumetric fog, depth of field, auto exposure, glow, light shafts, FXAA, colour grading, ACES and AgX |
| [2D canvas & text](docs/design/canvas.md) | Godot-compatible canvas items, sprites, skinned polygons with bones, canvas groups that fade as one image, layers, z-order and y-sort, wrapped multi-line TrueType text from the engine's own rasterizer; Godot's `BitMap` and `Geometry2D` (alpha to polygons, polygon booleans and offsets) |
| [Animated sprites](docs/design/animated-sprites.md) | Godot's `SpriteFrames` and `AnimatedSprite2D`: flipbooks sliced from sprite sheets (count or cell size, margins, separation), Godot's timing and signals with no allocation per frame, a SpriteFrames editor and a Select Frames dialog |
| [Tile maps](docs/design/tile-maps.md) | Godot 4.3's `TileSet` and `TileMapLayer`: atlas sources with padding, alternatives and flips, collision polygons and typed custom data; chunked layers drawn in about one batch per atlas, y-sorted row by row with characters, one static Box2D body per chunk (merged rectangles, convex pieces), one base64 line per chunk in scenes; paint tools, a palette and a TileSet editor in the 2D view |
| [Navigation](docs/design/navigation.md) | Godot's `AStarGrid2D` (diagonal modes, heuristics, weights, jump point search) and `AStar2D`/`AStar3D` with allocation-free, deterministic queries; `NavigationServer2D`, grids baked from static bodies or read live from a tile map layer, `NavigationAgent2D` with Godot's repath rules and signals; ORCA local avoidance (RVO2) between agents and radius or polygon `NavigationObstacle2D`s, deterministic and allocation-free; 2D navigation meshes (`NavigationPolygon` baked from collision shapes, tiles and obstacles, `NavigationRegion2D` in any rotation, `NavigationLink2D` jumps, funnel paths); async path queries on worker threads, delivered deterministically at the next sync; 3D grids with `NavigationGrid3D` and `NavigationAgent3D`; 3D navigation meshes baked with Recast (DotRecast) over ramps, stairs and terraces; Visible Navigation, Bake and Clear in the editor |
| [Paths](docs/design/paths.md) | Godot's `Path2D`/`PathFollow2D` and `Path3D`/`PathFollow3D` on Bézier curves baked to equal arc length: closed curves, smooth tangents, rotation-minimising up vectors that never flip on a loop, followers that move by themselves (speed, loop, ping-pong) with no allocation; fast closest-point queries; moving platforms (`AnimatableBody3D/2D`) that carry characters, turntables included; a curve tool in the editor's 2D and 3D views with tilt rings and terrain snapping |
| [Spine animation](docs/design/spine.md) | Spine skeletons under a 2D or 3D camera, lit and casting alpha-tested silhouette shadows, optionally billboarded to the camera, with animation tracks and queues |
| [3D particles](docs/design/particles-3d.md) | `GpuParticles3D` on Godot's `ParticleProcessMaterial`: point, sphere, box and ring emission, spread, gravity, damping, turbulence, scale and colour curves, hue variation; camera-facing or velocity-aligned billboards, mixed or additive HDR particles that fog and glow, sorted back to front; deterministic seeds; 8 000 particles in under half a millisecond of CPU |
| [Animation](docs/design/animation.md) | Keyframe tracks for any property (cubic, eased, sub-components such as `Position:y`), method keys calling `[AnimationMethod]`s through generated invokers, audio keys, an editor Animation panel; skinned glTF/FBX characters with their clips: `Skeleton3D`, GPU (compute) skinning that shadows, outlines and picking all see, an `AnimationPlayer` with crossfades, queues and events (also on a headless server, 0 B per frame), root motion that moves a `CharacterBody3D`, `BoneAttachment3D` |
| [Slang shaders](docs/design/shaders.md) | Every shader in Slang, compiled to SPIR-V at build time, with shared includes and light limits generated from one file; your own surface shaders (`import mainframe.spatial;`) on sprites and meshes, lit, shadowed and pickable, with the engine generating every pass |

### Worlds

| Feature | What you get |
|---|---|
| [Terrain](docs/design/terrain.md) | `Terrain3D`: chunked heightmap meshes with LOD, splat material layers, foliage scatter, object scatter (rocks, stumps, crates: scenes with stable ids games can remove and save), exact collision and height queries; the editor's Terrain dock sculpts (raise, lower, smooth, flatten, set height, ramps), paints surfaces, layers, channels and foliage, lays water and scatters objects with a brush ring, one undo per stroke |
| [Procedural trees](docs/design/procedural-trees.md) | A port of Ez Tree: 15 presets, realistic or low-poly styles, wind, levels of detail and impostors, from a seed; an editor inspector with presets, a seed dice, a LOD table, Bake, and Bake Variants into colliding tree scenes and a terrain scatter type |
| [Water](docs/design/water.md) | Streams carved into the terrain along a curve, ponds and falls with spray, refraction, screen-space reflections and caustics; draw, widen, deepen and carve streams in the editor with the curve tool |
| [Asset import](docs/design/asset-pipeline.md) | glTF, FBX and OBJ through Assimp into scenes you can instance, with import settings, an import cache and stable UIDs |

### Gameplay

| Feature | What you get |
|---|---|
| [Scene system](docs/design/scene-graph-and-nodes.md) | A Godot-style `SceneTree`: lifecycle callbacks, signals, groups, `NodePath`, pause, `[Tool]` nodes; `.mfscene`/`.mfres` JSON with stable UIDs and nested scenes; `[Export]` metadata from a Roslyn source generator, no runtime reflection |
| [Physics](docs/design/physics.md) | Jitter2 in 3D and Box2D in 2D: rigid, static and character bodies, areas that detect bodies and other areas, layers, queries, `MoveAndSlide`, interpolation, debug draw |
| [Joints and ragdolls](docs/design/physics-joints.md) | `PinJoint3D`, `HingeJoint3D`, `SliderJoint3D`, `ConeTwistJoint3D`, `DistanceJoint3D`, `WeldJoint3D`, `Generic6DofJoint3D` (6-DOF: every axis free, limited or locked) and seven 2D joints (`MotorJoint2D` among them): limits, motors, springs, breaking, collision exclusion, debug draw, editor gizmos and limit handles; `Ragdoll3D` for rigid-part characters, `PhysicalBone3D` ragdolls on skinned skeletons (active ones keep their pose under physics: stagger when pushed, then recover) and Create physical skeleton in the editor |
| [Input & cameras](docs/design/cameras-and-input.md) | Named input actions for keyboard, mouse and gamepad, player rebinding, captured and window-confined mouse modes, 2D, 3D and fly cameras |
| [Saves & settings](docs/design/project-and-gamehost.md#save-games) | Save slots with thumbnails, versioned JSON with migrations, crash-safe writes with recovery, a drop-in settings menu |
| [Multiplayer](docs/design/networking.md) | Generated `[Replicated]` and `[Rpc]`, delta snapshots, interpolation, authority, late join; ENet, Steam relay sockets, loopback and simulated bad networks |
| [Localization](docs/design/localization.md) | gettext catalogs with plurals and contexts, runtime locale switching, translated UI and scenes, a pseudo-locale, `mf-l10n` tooling |
| [Steamworks](docs/design/steamworks.md) | Lobbies, invites, rich presence, overlay, achievements and avatars (as textures, in the game UI) over Facepunch.Steamworks, with Valve's natives for Windows, Linux and macOS |

### Audio

| Feature | What you get |
|---|---|
| [Audio engine](docs/design/audio.md) | A bus mixer on its own thread, 2D and 3D players, streaming WAV, OGG, MP3 and FLAC, attenuation, low-pass and doppler, a null device fallback |
| [Sound designer](docs/design/editor.md#sound-designer) | ZzFX sounds synthesised at run time: presets, randomize, mutate, a live waveform and export to WAV, in the inspector |
| [Music editor](docs/design/editor.md#song-tab-music-editor) | A DAW in the editor's music mode, over the whole window: arrangement, piano roll and mixer (resizable, P / X), a Browser of songs and plugins (F), a built-in [wavetable synth](docs/design/future/wavetable-synth.md) (unison, warps, two filters, mod matrix, 39 presets, `.wav` wavetable import), 15 [built-in effects](docs/design/music-effects.md) with plugin windows (EQ curve, gain-reduction meters, tempo-synced delays and LFOs), VST3 instruments and effects, MIDI recording, render to OGG or WAV |
| [Adaptive music](docs/design/adaptive-music.md) | Sections, layers, parameters and beat-quantized transitions authored in the song editor (heard live as you write), baked to sample-aligned OGG stems in one command, played by an `AdaptiveMusicPlayer` (`SetParameter`, `TriggerStinger`, beat and bar signals); a running game's music driven from the editor's Adaptive tab or the F12 overlay, and re-baked while it plays |

### Tools

| Feature | What you get |
|---|---|
| [Editor](docs/design/editor.md) | Project Manager, scene tree, generated inspector with undo, 3D/2D gizmos (multi-node, pivots), range handles, box selection and lock, Simulate in the view, resource Save as .mfres / Make Unique, FileSystem panel, Play in its own process, C# code reload |
| [Crash reporting](docs/design/crash-reporting.md) | A crash leaves a report bundle (exception, the node and callback it left, scene, GPU and driver, the last log lines); native crashes and kills are noticed on the next start, with optional native dumps; a next-launch prompt for players, opt-in upload to Sentry or your own endpoint; the editor shows a game's crash as one Output row with click-to-source frames |
| [Gameplay recording](docs/design/recording.md) | Record any game to MP4 through your own ffmpeg: F10 in the editor or `--record`, live or offline, with a sidecar of input, loading and pauses |
| [Video mode](docs/design/video-editor.md) | A multi-track timeline editor for the project's recordings and media: tracks, Premiere's keys, reframing, a cut editor, export presets for socials and trailers |
| [World-space UI](docs/design/world-space-ui.md) | `Label3D` text in the scene (multi-line, autowrap, fallback fonts for the locale, billboards, fixed screen size, through walls; hundreds of labels in a few batched draws, optionally untouched by exposure) and `UiMarker3D` nameplates, health bars, prompts and waypoints on the HUD at 3D points: distance fade and scale, edge clamping with an arrow angle, physics occlusion, 0 B per frame; `UiPanel3D` terminals and menus on quads or any mesh (a whole RmlUi context rendered before the scene pass, mouse, crosshair or code input through the mesh's UVs, focus and typing; stand-in data in the editor) |
| [Game UI](docs/design/game-ui.md) | RmlUi (HTML and CSS) on Vulkan: data binding, gamepad navigation, hot reload and a widget library; the editor is built with it |
| [Developer overlay](docs/design/dev-overlay.md) | F12 in any game: frame, renderer, shadow maps, GPU memory, audio mixer, adaptive music, physics and network panels; add your own in one call |
| [Frame profiler](docs/design/profiler.md) | Zero-allocation CPU scopes on any thread, GPU timestamps per pass and post effect, counters, a frame history with spike capture; a Profiler section in the F12 overlay, an editor Profiler tab (frame graph, timeline, scope table) and Chrome/Perfetto trace export (`--profile-trace`) |
| [Games in C#](docs/design/project-and-gamehost.md) | `dotnet new mfgame`, `project.mfproj` and `GameHost`: input actions, autoloads, structured logs, the editor link, headless dedicated servers |
| [Game export](docs/design/game-export.md) | File › Export: presets in `project.mfproj` per platform (Windows, macOS, Linux), full and demo builds from one project, Steam checks, icons and signed macOS bundles written for you, zip/tar.gz or a depot folder; content and the project file packed into one encrypted `Assets.mfpak` (AES-256, Brotli, seekable media, small Steam patches) instead of loose files; `nativeAot` for one native executable with no .NET assemblies to decompile (the engine is trim- and AOT-clean); the same exporter as `mf-export` for scripts and CI |
| [NuGet packages](docs/design/distribution-nuget.md) | The engine and the project template on nuget.org: build a game with the .NET SDK alone, no checkout or editor needed |
| [Self-updating editor](docs/design/editor-updates.md) | The editor finds new releases on GitHub and updates itself in place on macOS, Windows and Linux |
| [Quality](docs/design/testing.md) | Zero warnings, 1 600+ tests, golden-image render tests on MoltenVK and lavapipe, a Vulkan validation gate and a 0-bytes-per-frame allocation gate |

---

## Tech stack

| Area | Technology | Notes |
|---|---|---|
| Language & runtime | C# on [.NET 11](https://dotnet.microsoft.com/) | Nullable, warnings as errors; `unsafe` for Vulkan buffers and matrices |
| Graphics | [Vulkan](https://www.vulkan.org/) 1.2 via [Silk.NET](https://github.com/dotnet/Silk.NET) 2.23 | In-house GPU allocator, upload and deletion queues, pipeline cache |
| Vulkan on macOS | [MoltenVK](https://github.com/KhronosGroup/MoltenVK) (`Silk.NET.MoltenVK.Native`) | Bundled: nothing to install to run |
| Windowing & input | [SDL2](https://www.libsdl.org/) via Silk.NET | Keyboard, mouse, gamepads; HiDPI |
| Shaders | [Slang](https://shader-slang.org/) → SPIR-V | Compiled by `dotnet build` (`slangc`); committed SPIR-V as the fallback |
| Game & editor UI | [RmlUi](https://github.com/mikke89/RmlUi) 6.3 + [FreeType](https://freetype.org/) | Through `mfrmlui`, an in-house C ABI shim, and a Vulkan renderer |
| Physics | [Jitter2](https://github.com/notgiven688/jitterphysics2) 2.9 (3D) · [Box2D.NET](https://github.com/ikpil/Box2D.NET) 3.1 (2D) | Behind `PhysicsServer3D` / `PhysicsServer2D` |
| Audio | [SoundFlow](https://github.com/LSXPrime/SoundFlow) 1.4 (miniaudio) · [NVorbis](https://github.com/NVorbis/NVorbis) 0.10 | Mixer on its own thread; OGG decoding; [ZzFX](https://github.com/KilledByAPixel/ZzFX) synthesis |
| Networking | [ENet-CSharp](https://github.com/nxrighthere/ENet-CSharp) 2.4 | ENet natives built in-house |
| Code generation | Roslyn source generator | Node/resource registration, replication and RPCs: no reflection |
| Localization | [GetText.NET](https://github.com/perpetualKid/GetText.NET) 10.0 + `mf-l10n` | `.po` → `.mo` compiled at build time |
| Models & images | [Assimp](https://github.com/assimp/assimp) via Silk.NET · [StbImageSharp](https://github.com/StbSharp/StbImageSharp) 2.30 | glTF, FBX and OBJ models; PNG and JPEG textures |
| Skeletal animation | [Spine](https://esotericsoftware.com/) C# runtime | Vendored submodule ([licence](#license)) |
| Steam | [Facepunch.Steamworks](https://github.com/Facepunch/Facepunch.Steamworks) 2.4.1 + Valve's `steam_api` | Optional; only active when Steam runs |
| Recording | [ffmpeg](https://ffmpeg.org/) as a child process | Your own ffmpeg; the engine never links an encoder |
| Video mode | [Whisper.net](https://github.com/sandrohanea/whisper.net) 1.9 | Local speech recognition, in the editor only |
| Tests | [xUnit](https://xunit.net/) v3 · [BenchmarkDotNet](https://benchmarkdotnet.org/) | Golden images on MoltenVK and Mesa's lavapipe |
| Build & CI | [`just`](https://github.com/casey/just) · GitHub Actions | Linux, Windows and macOS; Docker for lavapipe |
| Docs & website | [Astro](https://astro.build/) + [Starlight](https://starlight.astro.build/) | Generated from the Markdown in [`docs/`](docs/README.md) |

Versions are central in [`Directory.Packages.props`](Directory.Packages.props).

---

## Get started

Download the editor from [Releases](https://github.com/Mainframe-Games/mainframe-engine/releases/latest), or make a
game with the .NET 11 SDK alone:

```bash
dotnet new install MainframeEngine.Templates
dotnet new mfgame -n MyGame
```

**[Getting started](docs/getting-started.md)** covers installing the editor, building from source, making a game in
the editor, the Demo, a tour of the code, tests and releases.

## Documentation & roadmap

- **[Docs site](https://engine.mainframe.games/docs/)** — the documentation, searchable, with the
  landing page and editor downloads at [engine.mainframe.games](https://engine.mainframe.games/).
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
