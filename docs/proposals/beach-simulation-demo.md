# Proposal: A beach that simulates its water and sand (demo)

**Status:** B0 to B2 accepted (owner, 2026-12-26). B0 is built, before the 2.0 release after all (owner, the same day), and
within its [budget on both machines](#measured-in-b0); B1 to B3 are built (B3 accepted by the owner on 2026-12-26 too); B4 is decided with the demo in hand.
**Milestone:** [Beach demo](https://github.com/Mainframe-Games/mainframe-engine/milestone/18), issues [#668](https://github.com/Mainframe-Games/mainframe-engine/issues/668) (B0),
[#669](https://github.com/Mainframe-Games/mainframe-engine/issues/669) (B1) and [#670](https://github.com/Mainframe-Games/mainframe-engine/issues/670) (B2).
**Pulled by:** the owner, after TimurMurMurik's [My GPU-driven Physics Game Engine That
Simulates an Entire Island](https://youtu.be/S9sXiY7JiLA). No game is blocked on it (see [ADR
0290](../../memory/decisions/0290-game-pulled-engine-scope.md) under Decisions).
**Related:** [Compute](../shaders/compute.md), [Shaders](../shaders/shaders.md), [Water](../worlds/water.md),
[Water proposal, G8c.12](water.md#g8c12-later-each-only-when-a-game-asks), [Physics](../physics/physics.md),
[Particles](../rendering/particles-3d.md).

## Problem

The engine draws good-looking water, but none of it moves by itself. The ocean's waves are a formula, surf is a painted
band, and a river's flow is fixed when it is built. Water cannot run up a beach, go around a rock, wet the sand or carry
a log. A game could write that simulation today, because it can run its own compute kernels, but it could not draw the
result: kernels write buffers, and a game's surface shaders read only textures and parameters.

## Summary and recommendation

Build one small beach, 64 × 64 m, as an example game (`Examples/Beach`). Waves come in from the sea, run up the sand,
drain back and bend around rocks. The sand they reach turns dark and dries again. A few logs and coconuts float, drift
and strand. That is **phases B0 to B2**, which are approved. Moving sand (B3) and spray (B4)
are decided afterwards, on the demo's own timings.

- **Grids, not particles.** Water and sand are height fields: per cell, how deep the water is, how fast it flows, how
  high the sand is and how wet. It is far cheaper than simulating drops or grains, and a beach is mostly thin water on a
  slope, which is what the method is good at.
- **One new engine hook:** a texture that a compute kernel writes and a game's shader reads. Everything else lives in
  the example, on the engine's public API.
- **B0 is a gate.** It measures the water on the M5 and on the RTX 3070 Ti before any art is made.

## What the video shows

The author calls it a custom Vulkan engine in C++ and GLSL that simulates and draws on the GPU, with no models, textures
or baked animation. They report 25 fps on an RTX 4060 (50 with frame generation), and have not published the method. One
caption says that sand on the seabed moves by "a modified Meyer-Peter–Müller-type" formula, a standard one for sediment
in rivers and on coasts. That formula works on a bed with a height, so the sand is very likely a height field. The rest
of our reading (shallow water on a grid, foam and spray as particles) is inferred from still frames.

This demo aims for the shoreline of that video, not for its island, plants or frame content.

## Published results it builds on

| Work | What we take | Reported cost |
| --- | --- | --- |
| Chentanez and Müller, [Real-time Simulation of Large Bodies of Water with Small Scale Details](https://matthias-research.github.io/pages/publications/hfFluid.pdf) (2010) | Shallow water on a staggered grid over any terrain, wet and dry cells, absorbing edges, forces both ways between bodies and water, spray and foam as particles | About 10 ms a frame for its beach on a GTX 480, with about 220,000 particles |
| [Real-time Height-field Simulation of Sand and Water Mixtures](https://kuiwuchn.github.io/rtsw.html) (SIGGRAPH Asia 2023) | A reference for B3: how wetness changes the strength of sand, and how sand and water push each other. We start with a simpler model | 0.46 to 3.54 ms a step on an RTX 4080, for grids from 512² to 1024² |

Neither was measured on our machines, so they show that the size is plausible and no more.

## What the engine has and lacks

| Need | Today on `2.0` | Gap |
| --- | --- | --- |
| Run a simulation on the GPU | `ComputeShader`, `ComputePass`, `GpuStorageBuffer`: ordered passes, derived barriers, a GPU profiler zone per pass, asynchronous readback | None for the solver itself |
| Draw what it computed | Compute can feed the instances of a `MultiMesh`. Kernels bind buffers only, and surface shaders read only textures and parameters | **The one engine hook**, below |
| Displace and shade a surface | Surface shaders with `vertex()` and `fragment()`, up to 4 textures | None |
| Sea outside the patch | `Ocean` with 12 Gerstner waves, and `OceanWaves` with the same waves on the CPU | It cannot leave a hole for the patch, so the demo draws its own sea |
| Floating bodies | Jolt, `PhysicsSpace3D.ApplyForce` at a point, `HeightMapShape3D` | Buoyancy, in the demo |
| Spray | GPU particles, without collision | B4 |

The terrain's splat shader is not used: it has no texture slot to spare for wetness. The beach is a mesh of its own
with its own shader.

## Goals

- Waves that run up, drain back and pass around rocks because the simulation says so, with no scripted surf.
- Wet sand that follows the water's reach and dries over tens of seconds.
- Bodies that float, drift and strand, and that push the water back.
- Measured cost per pass on both machines, at two grid sizes.
- 0 B per frame and no validation messages, as for every scene.

## Non-goals

- Waves that curl over. A height field has one height per cell; breaking is shown with foam, later with spray.
- Water drops or sand grains as the simulation (SPH, FLIP, DEM, MPM).
- A general simulation framework in the engine.
- An island, new plants, simulated wind, procedural audio.
- Exact physics. It should behave believably and pass the [scenarios](#scenarios).
- Multiplayer, saves and bit-exact replays of the water.

## Design

```mermaid
flowchart LR
    waves[Wave formula at the sea edge] --> water[Water kernels, 2 to 4 steps]
    bed[Sand height] --> water
    bodies[Jolt bodies] -->|positions and speeds| water
    water --> sand[Wetness, B3: sand transport]
    sand --> bed
    water --> textures[Surface and sand textures]
    sand --> textures
    textures --> draw[Sea and sand shaders]
    water -->|water at the floating points, 2 frames later| bodies
```

### The engine hook: a texture a kernel writes

```csharp
var surface = new ComputeTexture(512, 512, ComputeTextureFormat.Rgba16Float);
var publish = new ComputePass("Beach publish")
{
    Kernel = publishKernel,
    Bindings = { ["water"] = water.Read(), ["surface"] = surface.ReadWrite() },
};
sea.SetShaderParameter("surface", surface.Texture); // an ordinary Sampler2D in the shader
```

It is built ([Compute](../shaders/compute.md#textures)). What changed:

- `ComputeShaderLayout` accepts a `RWTexture2D<float4>` beside storage buffers. The layout file of a kernel that has one is version 2.
- `ComputeScheduler` moves the image between its written and sampled layouts and adds the barrier to the vertex and
  fragment stages.
- `Texture2D.FromGpuSource`, which is internal and already lends an engine image to a material, serves the texture.

`RGBA16F` can be written by kernels and filtered on every Vulkan device, MoltenVK included. Heights are stored relative
to sea level, where half floats step by 2 mm at most up to 4 m. The kernel stores normals too, so that step does not
show in the lighting. The solver keeps full floats in its buffers.

The hook is general: colony-sim maps of heat or water, fog of war and painted snow need the same one.

### Water

Each cell holds depth, flow in x and z, and foam. A step moves the flow by the slope of the surface and by friction with
the sand, then moves the water by the flow. A cell may not give away more water than it has, which keeps dry sand dry
and the total amount right.

- **Size:** 512² cells of 12.5 cm on both machines, with 256² cells of 25 cm as the low setting.
- **Steps:** the smaller the cells, the shorter the step has to be. In 3 m of water with a flow of 4 m/s, 12.5 cm cells
  need about 4 steps per 60 Hz tick and 25 cm cells about 2. A `ComputePass` runs once a frame, so the demo adds a set of
  passes for the most steps a frame may take, and enables as many as are due. After a long frame the water runs slow for
  a moment rather than adding steps without end.
- **Sea edge:** in a band at the outer edge the water is steered to the Gerstner waves of the sea, so waves enter the
  patch and returning ones fade out. Shallow water moves long waves well and short ones badly. Short ripples therefore
  stay in the shader, carried by the simulated flow.
  As built, the band is 9 m wide on the side of the sea and the other three edges are walls, so the waves come in nearly straight. Four sines of 12 to 31 m
  make sets of higher and lower waves.
- **Soaking:** sand above the still sea takes in 2 mm of water a second, or a film stays where a wave has been.
- **Waterline:** the water ends inside a cell. For drawing, `publish` evens out the surface of the wet cells and draws it on over the dry ones beside them, so
  the shoreline is where that surface meets the sand, not the edge of a cell. Low mounds in the sand make the last thin water run in tongues.
- **Foam** is made where the surface steepens or the flow is squeezed together, drifts with the water, and fades.

### Sand

In B1 and B2 the height of the sand does not change. Wetness is 1 under water and falls at a rate the scene sets. The
shader darkens and smooths wet sand, and shows caustics under shallow water, whose depth it knows. As built, a film of water on it
mirrors the sky for the first seconds, the edge runs unevenly and damp creeps a little beyond it.

B3 lets the sand move, in this order, each step being useful alone:

1. **Tracks and dents** under bodies, pushed down and out to a rim.
2. **Slumping:** a slope steeper than sand can hold slides; damp sand holds more.
3. **Transport:** flowing water carries sand by the Meyer-Peter–Müller formula and drops it where it slows down.

As built (`Sand.cs`, `sand_bed.comp`, `sand_tracks.comp`) the sand is two layers:

- **The bed** has the cells of the water. Two passes a frame carry sand over the edges between the cells, so none is made or lost, and let slide
  what is too steep. Below it lies rock, or sand 40 cm down that never moves. The start is taken as the shape the waves keep the beach in: from where sand
  has gathered more goes away than comes. In a sped-up run of six and a half minutes' worth of transport no place changed by more than 9 cm.
- **The tracks** are cells of 3 cm on the 32 × 32 m where one walks. Logs, coconuts and feet press dents with a rim, dry sand slides back into them,
  damp sand holds, and flowing water wipes them out. They only show; nothing collides with them.

The feet belong to a walker who is not drawn (`Stroll.cs`). Jolt keeps the beach as it was at the start: the change of the bed is too small to matter for what floats.
Logs and coconuts collide with a slightly smaller shape than they show, so they lie in the sand.

### Bodies

Each body has up to 8 floating points. A small kernel reads the water at those points and the result comes back to the
CPU, a few kilobytes a frame. The next `FixedUpdate` applies lift and drag at each point. The other way, positions and
speeds go to the water kernels, which move the water a body displaces.

As built (`Floating.cs`, `water_bodies` and `water_probe`): four points along a log, lift by the share of its round section that is under water, drag towards the
flow, and a breeze from the sea on what stands out. Where a wave breaks its top runs ahead of the column's mean speed, by up to 80 %; without that nothing drifted ashore.
A body lifts the water columns it is in by the volume it takes up, and they sink again when it leaves (Chentanez and Müller, 2010).

The answer is 2 frames old. That is fine for logs and coconuts. It also means that a body's path depends on the frame
rate, so scenario tests run with `--fixed-fps`.

### Drawing

- **Sand:** a grid of mesh tiles displaced by the sand texture, coarser with distance, an opaque PBR surface shader.
- **Sea:** one surface shader for the patch and the open water around it. Inside it reads the simulation, outside it
  computes the same waves the sea edge is steered to, and a band blends the two.
- **As built in B1:** the ground is one mesh for the patch and three coarser ones around it, not displaced by a texture yet, since the sand does not move before B3. Rocky headlands close
  the cove at both sides, where the simulation has walls and the open sea would not fit. The open sea lies in front of the patch only.
- **Water look:** colour by the simulated depth, sky reflection, foam, ripples. A game's shader has no access to the
  scene copy, so B1 has no refraction or screen-space reflections. If the water looks poor without them, giving
  `WaterMaterial3D` a simulated height is the alternative, and it has to find a texture slot: the refracting shader
  already uses all 16.

## The ChatGPT suggestions

The owner shared a ChatGPT conversation on the same video. Its author had not seen the video or this repository.

| Suggestion | Here |
| --- | --- |
| Different methods at different scales: wave formula at sea, shallow water at the shore, particles for close detail | Taken |
| The 2023 sand and water paper | Taken, as the reference for B3 |
| A GPU time budget for every pass, simulation kept on the GPU | Taken; the profiler zones exist |
| Start with a particle fluid (PBF or SPH) and spatial hashing | Not taken: it is the dearest way to fill a beach, and it needs a surface built from particles every frame |
| A `SimulationWorld` with a scheduler, registry, clock and solver interfaces | Not taken: `ComputeScheduler` already orders passes, places barriers and times them. A framework can follow when a second simulation needs it |
| GLSL, Synchronization 2, timeline semaphores | Not taken: shaders are Slang, and the renderer's baseline is Vulkan 1.1 ([ADR 0285](../../memory/decisions/0285-s6-vulkan-1-1-baseline.md)) |

## Budgets

These are the targets that B0 tested.

| | MacBook M5 (MoltenVK) | RTX 3070 Ti |
| --- | --- | --- |
| Output | 1440p | 1440p |
| Whole frame | 14 ms | 10 ms |
| All simulation passes | 2.5 ms at 512², else 256² | 1.5 ms at 512² |
| Main thread for the demo's own systems | 0.5 ms | 0.5 ms |

### Measured in B0

All water passes together, summed over the frame, in Release without VSync: the median of three runs of 600 frames, p50 / p95
(the p95 adds up those of the passes). 2026-12-26, commit 2b1ecd19.

| Cells, steps a frame | MacBook M5 | RTX 3070 Ti |
| --- | --- | --- |
| 256², 2 | 0.14 / 0.59 ms | 0.04 / 0.04 ms |
| 512², 4 | 0.78 / 0.95 ms | 0.20 / 0.23 ms |

The M5 drew 2560 × 1440 and still kept to its display's 120 Hz, so its GPU was not under full load and may have run at a lower clock; its times are more likely
too high than too low. The desktop drew 1280 × 720, which does not change the cost of the water. With VSync the 3070 Ti lowers its clock and reports ten times as much.

## Phases

| Phase | What | Where | Size | Done when |
| --- | --- | --- | --- | --- |
| **B0** Hook and spike | `ComputeTexture`; the water kernels on a plain slope with a grey shader | Engine, `Examples/Beach` | Medium | Its scenarios pass and both machines are timed at 256² and 512² |
| **B1** Water on the beach | Sand and rocks, waves from the sea, run-up and backwash, foam, both shaders | `Examples/Beach` | Large | The owner has looked at it on both machines |
| **B2** Wet sand and bodies | Wetness and drying, floating logs and coconuts, water pushed by bodies | `Examples/Beach` | Medium | A log floats in, strands and is lifted again; budgets hold |
| **B5** Water in the engine | The simulation as a component whose bed comes from any terrain, its waves, foam and look, and a hole for it in the engine's `Ocean`; the example uses it | Engine | Large | A second scene has simulated water on a terrain without code of its own |
| **B6** The cove | A scene in the showcase with the beach in front and the Forest's trees behind, under one sun, shadows, fog and sky | `mainframe-engine-showcase` | Large | It holds 60 fps at 1440p on the RTX 3070 Ti and the owner likes it |
| **Stop and decide** | | | | |
| **B3** Moving sand | Tracks, slumping, transport | `Examples/Beach` | Large | Tracks last until a wave takes them |
| **B4** Spray and finish | Spray at rocks and breakers, sound of the surf, plants in the wind | `Examples/Beach`, perhaps particle collision in the engine | Medium | The owner signs off a short video |

B5 and B6 were added on 2026-12-26: the owner wants the beach in the showcase, in one scene with the Forest's trees, and later in the colony sim. So the water moves into the engine
([ADR 0290](../../memory/decisions/0290-game-pulled-engine-scope.md) asks for a second game first; the showcase and the colony sim are those). Where beaches are, and what the water does to buildings and people, stays in the game.
They come after B3.

**B0 stops the project** if 256² costs more than 2.5 ms on the M5 or the water cannot be kept stable. One pull request a
phase for B0 and B2, and two for B1 (simulation, then look).

## Water in the engine (B5)

Status: done ([surf](../worlds/surf.md), [tracks](../worlds/surf.md#tracks), [floating bodies](../worlds/water.md#floating)). The first user is the coast of the Forest's large world ([terrain generation](terrain-generation.md), T8), the second the colony sim. There a beach is kilometres long and the camera walks along it,
so one fixed patch is not enough.

**What a game writes.** An `Ocean`, a `Terrain`, and one entity more:

```csharp
world.Spawn(new LocalTransform(new Vector3(0, seaLevel, 0)), new Surf { Size = 64f, Cells = 512, FollowCamera = true });
```

| Step | What | Done when |
| --- | --- | --- |
| **B5a** Component | `Surf` with the kernels and look of the example (floating bodies stayed in the example at first; the engine has had its own since B5d); its bed from the `Terrain` under it. `Examples/Beach` uses it and loses its copy | The example's scenarios pass on it; a second scene on a `Terrain` needs no code of its own |
| **B5b** Sea | The waves of the engine's `Ocean` drive it, from any direction, over a band at its edges; the `Ocean` draws the simulated water itself instead of leaving a hole for it | No visible seam from 2 m and from 50 m above the shore, while the wind turns |
| **B5c** Along the coast | The patch follows the camera in steps of whole cells. What stays inside keeps its water and wetness; new cells start from the ocean's height | A walk of 500 m along a shore has no jump in the water, no frame over budget and 0 B a frame |
| **B5d** Sand | Wet sand and tracks in the ground of `TerrainSplatMaterial3D`, for layers that say they are sand; `WaterQueries` answers with the simulated water where there is some | Prints of a character stay on the Forest's beach until a wave takes them |

What has to be found out first, in this order:

1. **Which waves reach the shore.** The `Ocean`'s 12 waves are deep-water waves. The example has its own few long ones, which break well. Answered in B5b: all 12 go in, held to 0.4 of the depth, and they break well.
2. **How the patch ends on the land side and at its sides along the shore.** The example has headlands there; an open coast has none. Outside the patch the ocean's own surf bands go on.
3. **Moving sand on a patch that moves.** The change of the bed would have to be kept for the whole coast, so B5 lets it go when the patch leaves. Tracks go the same way.

## Scenarios

B0 (hook and water kernels):

- Given a kernel that writes a `ComputeTexture`, when a surface shader displaces a mesh by it, then the mesh shows this
  frame's values, with 0 B a frame and no validation messages. Test: a render test with goldens on both drivers.
- Given still water over an uneven bed, when 1,000 steps run, then it does not flow beyond rounding.
- Given a closed basin, when the water sloshes, then its total stays within 0.1 %.
- Given a dam on a flat, dry, frictionless bed, when it breaks, then the front moves at 2√(g·depth) at most.
- Given a 10 minute run, then no cell goes below zero depth and no value becomes infinite.

B1 (water on the beach):

- Given waves from the sea, when one reaches the slope, then it runs up the sand and drains back.
- Given a rock in the shallows, when a wave passes, then the water goes around it.

Both are checked by the scenario `surf`: in 113 s of waves of up to 0.7 m the water ran 7 m up the sand and back again, and parted at the lone rock at 1.3 m/s.

B2 (wet sand and bodies):

- Given dry sand, when water covers it and leaves, then it is dark at once and dry again after the time the scene sets.
- Given a log at the sea edge, when waves carry it, then it floats in, strands, and a larger wave lifts it again.

The first is checked by `surf`, the second by `flotsam`: in 110 s all ten bodies floated, six stranded and five of those were lifted again. `FloatingTests` holds the draught of a log against Archimedes.

B3 (moving sand):

- Given somebody who walks along the beach, when no wave comes, then the prints stay, and their sides are no steeper than dry sand holds.
- Given a print near the water, when a wave runs over it, then it is gone.
- Given waves, when they run for a minute, then they have moved sand, and there is as much as before.

`tracks` checks all three: in 50 s the waves moved about 1 m³, and the sum of the bed changed by 0.02 litres.

## Testing

The hook has a render test. The solver's scenarios, like those of B1 and B2, are scenario tests with `mfe test` at fixed
fps, which CI runs on lavapipe. `mfe perf` times the demo on both machines. The owner judges the
look.

## Risks

| Risk | Answer |
| --- | --- |
| Surf looks flat without curling waves | Judge it at the end of B1; foam first, spray in B4 |
| A visible seam between patch and sea | Same wave formula on both sides and a blend band; the band can lie further out |
| Thin water at the edge flickers or crawls | A minimum depth to flow and to draw, and foam at the edge |
| TAA smears moving water | Water is not in the velocity buffer; check it in B1 with TAA on and off |
| The sea hides the cost of the rest | Timings are per pass, so simulation and drawing are read apart |

## Decisions for the owner

Decided on 2026-12-26: build B0 to B2 in `Examples/Beach`, at first after 2.0 ships, later that day at once.

1. **Without a game asking.** ADR 0290 says games pull engine features and demos do not. This demo is an exception. The
   engine gets only the texture hook, and the simulation stays in the example.
2. **Where.** `Examples/Beach` in this repository, because B0 changes the engine and the example together. It can move to
   the showcase repository once it looks good.
3. **When.** Now. The recommendation was to wait for the 2.0 release, since the hook adds public API and nothing in 2.0 waits for it.
4. **How far.** B0 to B2. B3 and B4 are open.
