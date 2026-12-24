# Particles

The current state of particles: `GpuParticles3D` on the shared `ParticleProcessMaterial`, drawn by its own
`ParticleRenderer` (G6.3, [ADR 0206](../../memory/decisions/0206-gpuparticles3d.md), issue #120), and simulated in
compute shaders by default, with a CPU target kept for readback ([ADR 0303](../../memory/decisions/0303-gpu-particle-simulation.md)).
Both targets follow [one specification](#simulation); the [GPU path](#gpu-simulation) has compute kernels, indirect
draws, a GPU sort for mixed surfaces and `EmitParticle` into free slots. The 2D emitter, `GpuParticles2D`, runs on the
same simulation and kernels in the XY plane ([2D](#2d-on-the-same-kernels); its node in
[2D canvas → Particles](../2d/canvas.md#particles)). The GPU simulation shipped from the GPU particles proposal in four phases;
what differs from it is under [Changes from the proposal](#changes-from-the-proposal). The G6 plan before it was part
of the [rendering features](rendering-features.md) proposal (now closed); what differs from that is under
[Differences from the plan](#differences-from-the-plan).

## Why the GPU, and the CPU target

ADR 0206 simulated on the CPU because the engine had no compute pipelines: issue #120's 8,000 particles cost about
0.45 ms of main-thread time a frame (step and sorted write) plus the upload, which put 100,000-particle storms out of
reach. The other engines split the work the same way this engine now does:

- **Unreal Niagara** picks a *Sim Target* per emitter (`CPUSim` or `GPUComputeSim`). GPU emitters keep their data in
  GPU buffers, write survivors through an atomic count turned into indirect draw arguments, sort translucent sprites on
  the GPU, need fixed bounds, and read data back only asynchronously. Gameplay that reacts to particles is the reason
  to pick the CPU.
- **Unity VFX Graph** is GPU-only, with a fixed capacity per system and indirect draws of live particles only. It warns
  that an unsorted, compacted, non-commutative blend flickers, because the order changes each frame.
- **Godot 4** simulates `GPUParticles3D` in compute by default, with a fixed pool of `amount` slots, each knowing its own
  restart (no spawn counter or dead list), a bitonic sort for `DRAW_ORDER_VIEW_DEPTH`, and a `finished` signal that
  can arrive late. `CPUParticles3D` is a separate node.

Taken from them: Niagara's per-emitter target (`SimulationTarget`, GPU by default), Godot's slot model and bitonic sort
(one emitter's capacity in a few dispatches; a radix sort pays off only over every emitter at once), VFX Graph's
indirect draw of live particles, and every engine's rule that GPU particles need authored bounds and get late,
asynchronous answers.

## `GpuParticles3D`

`MainframeEngine/Src/Scene/Nodes3D/GpuParticles3D.cs`, a `VisualInstance3D` (Godot's `GPUParticles3D` derives from
`GeometryInstance3D`; here the mesh batcher never sees it). Godot's names throughout. It is a `[Tool]` node, so the
editor's viewport previews it, and it casts no shadows (`CastShadows` defaults to false).

| Member | Default | Notes |
|---|---|---|
| `ProcessMaterial` | null | A `ParticleProcessMaterial`; without one nothing emits |
| `SimulationTarget` | `Gpu` | `ParticleSimulationTarget`: `Gpu`, or `Cpu` for an emitter gameplay reads (`GetParticles`, headless). Changing it on a running, emitting emitter restarts it |
| `DrawPass1` | null | The mesh drawn per particle (Godot's `draw_pass_1`); null: a 1 × 1 `QuadMesh` facing +Z |
| `MaterialOverride` | null | Replaces every draw-pass surface's material |
| `DrawOrder` | `ViewDepth` | `Index`, `Lifetime` (oldest first), `ReverseLifetime`, `ViewDepth` (back to front). Godot defaults to `Index` |
| `Amount` | 8 | Particle slots; arrays are reallocated only when it changes |
| `AmountRatio` | 1 | Fraction of the slots that emit |
| `Lifetime` | 1 | Seconds per cycle |
| `OneShot` | false | Each slot emits once; then `Emitting` goes false and `Finished` fires |
| `Preprocess` | 0 | Seconds simulated when emission starts (or on `Restart`) |
| `SpeedScale` | 1 | Multiplies the simulation's time; 0 pauses |
| `Explosiveness` | 0 | 0 spreads emission over the lifetime, 1 emits every slot at once |
| `Randomness` | 0 | Jitters each slot's start by up to one slot, per cycle (Godot's `randomness`) |
| `FixedFps` | 30 | Simulation steps per second; 0: one step per frame, at most 1/30 s each |
| `Interpolate` | true | Draws particles between their last two fixed steps |
| `UseFixedSeed`, `Seed` | false, 0 | The same random streams every run; otherwise a new seed per `Restart` |
| `LocalCoords` | false | Particles move with the emitter; off, they stay where they were emitted |
| `VisibilityAabb` | ±4 | The culling box in the emitter's space; empty: never culled. An `Aabb` export (codec: min then max corner) |
| `Emitting` | true | Setting it on a one-shot fires it again (`Restart`) |
| `Restart()` | | Kills every particle and starts the schedule over; allocates nothing once sized |
| `EmitParticle(xform, velocity, color, custom, flags)` | | One particle in a free slot: on the CPU now (else the oldest particle's slot); on the GPU in the next simulation pass, or dropped when no slot is free then (Godot's GPU behaviour). `EmitFlags.Position`, `RotationScale` (scale from the X axis), `Velocity`, `Color` replace the material's values; `custom` is ignored |
| `Finished` | | Signal: a one-shot's last particle has ended |
| `LiveCount` | | Particles alive now; on the GPU, the count read back `MaxFramesInFlight` frames late (0 until the first readback after a restart) |
| `GetParticles(Span<ParticleState>)` | | `Cpu` only (throws on `Gpu`): the live particles in slot order, up to the span's length: world position and velocity, age, life, colour (start × ramp, straight sRGB). Allocates nothing |

**Headless.** A `Gpu` emitter simulates only when its tree has a render server: under `HeadlessHost` (a dedicated
server) nothing is stepped, preprocessed or allocated, and `EmitParticle` does nothing. A `Cpu` emitter simulates there
too, so a server sees the particles gameplay reads. Unit tests set the internal `SimulateWithoutRenderer`.

## `ParticleProcessMaterial`

`MainframeEngine/Src/Scene/Particles/ParticleProcessMaterial.cs`, shared with the 2D emitter (it moved out of
`GpuParticles2D.cs`; existing `.mfres` and `.mfscene` files load unchanged, and new members keep their defaults). Members
the 2D emitter ignores are marked "3D only"; since ADR 0303 phase 4 that is only `Flatness` (and 2D reads the rest in
the plane: see [Planar mode](#simulation)).

| Group | Members |
|---|---|
| Emission shape | `EmissionShape`: `Point`, `Sphere` (uniform in volume), `SphereSurface`, `Box`, `Ring` (Godot's value 6; projected onto the plane in 2D); `EmissionBoxExtents`, `EmissionSphereRadius`, `EmissionRingAxis`, `EmissionRingRadius`, `EmissionRingInnerRadius`, `EmissionRingHeight` |
| Direction | `Direction`, `Spread` (degrees), `Flatness` (3D only), `InitialVelocityMin/Max` |
| Accelerations | `Gravity`, `LinearAccelMin/Max`, `DampingMin/Max` |
| Angle | `AngleMin/Max`, `AngularVelocityMin/Max` (degrees, degrees per second) |
| Scale | `ScaleMin/Max`, `ScaleCurve` (a `Curve` over the life) |
| Color | `Color` (sRGB, above 1 for HDR), `ColorInitialRamp` (a `Gradient` sampled at a random offset per particle), `ColorRamp` (over the life), `HueVariationMin/Max` (a fraction of a turn, −1..1) |
| Time | `LifetimeRandomness` |
| Turbulence | `TurbulenceEnabled`, `TurbulenceNoiseStrength`, `TurbulenceNoiseScale`, `TurbulenceNoiseSpeed`, `TurbulenceNoiseSpeedRandom`, `TurbulenceInfluenceMin/Max` |
| Particle flags | `ParticleFlagDisableZ`, `ParticleFlagAlignY` |

**Gravity default.** The material's default `Gravity` is the 2D one, (0, 98, 0) in pixels with Y down. A 3D emitter reads
exactly that value as Godot's 3D default, (0, −9.8, 0) (`DefaultGravity2D`, `DefaultGravity3D`). Any other value is
used as authored (metres per second²). With `LocalCoords` gravity still pulls in world space: it is moved into the
emitter's space each step.

## Simulation

`ParticleSimulation3D` (`Src/Scene/Particles/ParticleSimulation3D.cs`, internal) is the CPU target of both nodes and the
specification the kernels follow. `ParticleEmitterDriver` (same folder) holds what the two nodes share around it: the
clock and step accumulator, `Preprocess`, `Restart`, the one-shot end, the switch between the targets, the CPU steps,
the GPU runs and the `EmitParticle` queue.

- **Schedule.** Slot *i* starts cycle *k* at `k × lifetime + lifetime × (i + randomness × hash(seed, i, k)) / amount ×
  (1 − explosiveness)` on the emitter's clock (Godot's restart phase). Each slot keeps its next start and cycle, so the
  per-cycle jitter needs no search. When the amount, lifetime, explosiveness, randomness or seed change on a running
  emitter, each slot resumes at its first start from now. A start inside a step emits the particle and advances it by the
  part of the step after its start; a start while emission is off (or a one-shot's second cycle) ends the particle.
- **Steps.** `FixedFps` steps of 1/FixedFps s from an accumulator (capped at 0.25 s of catch-up), or one step per frame
  split into ≤ 1/30 s. Each step stores the previous position and angle, and `Interpolate` draws
  `lerp(previous, current, accumulator / step)`.
- **A particle** has an age, an optional life (`LifetimeRandomness`, or a manual particle's), position, velocity, angle,
  scale, linear acceleration, damping, spin, a turbulence influence and its start colour (the material's `Color` × the
  initial ramp, hue-turned with the YIQ rotation Godot uses). Per step: gravity plus linear acceleration along the
  velocity, damping (speed lost per second), turbulence, spin, then the position.
- **Spread** is Godot's: one angle in the direction's horizontal plane, one in its vertical plane scaled by
  1 − `Flatness`, combined and turned onto `Direction`.
- **Turbulence** turns the velocity toward a smooth 3D value-noise flow (`ParticleNoise`: three channels, trilinear with
  smoothstep, drifting with `TurbulenceNoiseSpeed`, changing in place with `TurbulenceNoiseSpeedRandom`), keeping the
  speed. The influence is a share per 1/60 s (`1 − (1 − influence)^(dt × 60)`), so it does not depend on the step rate as
  Godot's per-frame mix does.
- **Random numbers** (ADR 0303): each emission draws from its own stream, `ParticleRandom.ForParticle(seed, slot,
  cycle)`, a 32-bit PCG (RXS-M-XS 32/32, so a kernel can run it without 64-bit integers). What a particle draws depends
  only on those three values, never on other particles. A manual emission's key is the emitter's manual counter with the
  top bit set (reset by `Restart`). Godot's GPU streams are not reproduced.
- **Curves** (`ScaleCurve`, `ColorRamp`, `ColorInitialRamp`) are read through `ParticleCurveTables`: 256 entries,
  entry *i* the resource at *i* / 255, linear between entries (Godot's 256-wide baked textures). `Curve` and `Gradient`
  have no change tracking, so each step rebuilds a table when its resource's content hash changes; allocation-free once
  built. A constant gradient's step blends over one entry.
- **`EmitParticle`** marks the particle manual: it lives one lifetime (or its randomized life) even while its slot is not
  emitting. While the emitter emits, the slot's next start reuses it, as in Godot.
- **Planar mode** (`ParticleEmitterSettings.Planar`, the 2D emitter): the same steps in the XY plane. Position,
  velocity, gravity and the turbulence flow keep z = 0 (the flow is renormalised in the plane); `Sphere` emits uniformly
  in a disc (radius √u), `SphereSurface` on a circle, `Ring` projected onto the plane, `Box` without its z extent. The
  spread is Godot's 2D one, the direction's angle in the plane ± `Spread` (`Flatness` does not apply); the vertical
  angle is still drawn, so every later channel stays where 3D has it. Gravity is read as authored, in pixels with Y
  down.

## Drawing

`ParticleRenderer` (`Src/Rendering/Particles/`, one per `RenderServer`, `RenderServer.Particles`) is separate from the
mesh batcher.

- **Resources.** Draw-pass meshes are `MeshGpu`s (the batcher's upload code, not its instances) and materials have their
  own set 2: one sampler and the albedo and emission images (`TextureGpu`, white 1 × 1 when empty), from a
  `MaterialDescriptorAllocator`. Both are reference-counted by the emitters. The material's parameters ride in the
  128-byte push constants (`ParticlePush`: emitter matrix, linear albedo, emission × energy and alpha cutoff, UV
  transform, flags). Emitters prepare them in `OnProcess`, before the frame records, so uploads join the frame.
- **Instances.** Per view, `ParticleInstances.Write` orders the live particles, interpolates them, samples `ScaleCurve`
  and `ColorRamp` at age / life and writes 48-byte `ParticleInstance`s (position + scale, velocity + angle, linear
  colour) into a per-frame-slot ring (`ParticleInstanceRing`, doubling when full). `ViewDepth` sorts with
  `Span.Sort` over the emitter's preallocated key and index arrays, only when a surface mixes (additive and opaque
  passes need no order). Steady state allocates nothing.
- **One draw per surface.** `Particles/Particle.vk.vert` builds each particle's basis from the material's
  `BillboardMode` and the frame's camera basis (`frame.invViewRotation`):

  | `BillboardMode` | Basis |
  |---|---|
  | `Disabled` | The particle's own: turned by its angle about Y (about Z with `ParticleFlagDisableZ`), or Y along the velocity with `ParticleFlagAlignY`; then the emitter's matrix |
  | `Enabled` | The camera's |
  | `FixedY` | Upright, turned about world Y toward the camera (as `Billboard.Face`) |
  | `Particles` | The camera's, turned by the particle's angle in the view plane (Godot's `BILLBOARD_PARTICLES`); with `ParticleFlagAlignY`, Y along the velocity and turned about it to face the camera: sparks, rain streaks |

  The emitter's scale also sizes camera-facing particles with `LocalCoords`.
- **Materials.** A `StandardMaterial3D` (any other material type draws as the default: unshaded, mixed, vertex colour as
  albedo, `Particles` billboards). Used members: `AlbedoColor` × `AlbedoTexture` × (with `VertexColorUseAsAlbedo`, new,
  Godot's `vertex_color_use_as_albedo`) the particle colour; `ShadingMode` (`Unshaded`, else lit: ambient + diffuse from
  every light with shadows, no highlight, the normal turned toward the viewer); `EmissionColor` × `EmissionEnergy` ×
  `EmissionTexture`; `Transparency` (opaque, cutout with `AlphaCutoff`, blend); `BlendMode` (new, Godot's `blend_mode`:
  `Mix`, `Add`; `Add` blends whatever the transparency); `NoDepthTest`; `CullMode`/`DoubleSided` for unbillboarded
  particles; `BillboardMode` (new on the material, Godot's; `BillboardMode.Particles` is new); `UvScale`/`UvOffset`.
- **Fog and glow.** Fragments are fogged like other geometry (`applyFog`); additive ones fade to nothing in the fog
  instead of toward its colour. Colours and emission above 1 are HDR, so the glow post blooms them.
- **Order in the frame.** Blended emitters (`VisualInstance3D.DrawsTransparent`) draw after the blended meshes, in tree
  order; opaque and cutout emitters draw with the other self-drawn visuals, after the opaque meshes. Pipelines: depth
  test on (off with `NoDepthTest`), depth writes only for opaque and cutout, less-or-equal.
- **Depth prepass and TAA (ADR 0163).** Particles are not in the prepass and have no motion vectors. In the main view
  their pipelines mark TAA's reactive mask in the scene alpha, as water does (`BlendMode.AlphaReactive` for mixed and
  opaque, the new `AdditiveReactive`, `a = dst·(1 − a)`), so moving particles do not smear. Sub-viewports keep their
  alpha (`Alpha`, `Additive`, `Opaque`).
- **Culling.** `VisibilityAabb` through the emitter's world matrix, against each view's frustum.

## GPU simulation

ADR 0303. A `Gpu` emitter simulates in compute shaders when its tree has a render server; otherwise (`Cpu`, headless,
`SimulateWithoutRenderer`) the CPU target runs. The node's `OnProcess` picks the path each frame through
`ParticleEmitterDriver`; switching restarts the emitter.

- **`ParticleSimulator`** (`Src/Rendering/Particles/ParticleSimulator.cs`, `ParticleRenderer.Simulator`), built like
  `MeshSkinner`. Per emitter (`ParticleGpuEmitter`): the slot state (`GpuParticle`, 80 B: position + age, velocity +
  life, previous position + angle, previous angle, scale, acceleration, damping, spin, turbulence, RGBA16F start
  colour; `life < 0` is dead, `0` lives until its slot restarts), the schedule (next start, cycle), the instance buffer
  the vertex shader reads and one `VkDrawIndexedIndirectCommand` per surface. The material's constants and its three
  baked tables (`GpuParticleConstants`, 256-entry scale curve, colour ramp and initial ramp) ride in a per-frame-slot
  host-visible buffer, followed by a 32-byte view block (the sort camera and `DrawOrder`, rewritten every frame for
  sorted emitters); the frame's values (emitter matrix, gravity, step, flags, schedule inputs) in 112-byte push
  constants. A free list (one `uint` per slot), per-frame-slot `EmitParticle` request buffers (64 B each, doubling past
  16) and, while a surface mixes, the sort keys (8 B per entry, the slots padded to a power of two of at least 1,024)
  complete it. Buffers are created on first use and resized when `Amount` changes (clear and reconfigure).
- **The frame.** `OnProcess` turns the frame's fixed steps into runs (`steps`, `dt`, start time; a `Preprocess` is split
  into runs of at most 256 steps) and queues the emitter. `RenderServer.SimulateParticles`, after skinning and before
  the `BeforeShadows` compute stage, records every queued emitter: fill the counters; round by round, one dispatch per
  emitter per run (the kernel loops its steps), with one compute → compute barrier per round across all emitters; then
  the manual emissions (below); then the instance pass for the emitters some view sees (`BeginViews`/`AddView`: the
  main camera and every rendered sub-viewport's), which writes interpolated, table-sampled, linear-colour
  `ParticleInstance`s in slot order, or writes sort keys; then the sort and scatter (below); then the live and
  instance counts are copied into the readback buffer and each surface's `instanceCount`. One barrier to draw-indirect
  and vertex input closes the pass. GPU zones `Particles simulate`, `Particles instances` and `Particles sort`, CPU
  marker `Particles`.
- **Sorting** (phase 3). Only an emitter with a mixed surface sorts: additive, opaque and cutout surfaces draw in slot
  order. Slot *i* writes `instances[i]`, a dead slot a zero-scale instance that draws nothing, and the instance count is
  one past the last live slot (`InterlockedMax`). An atomic append drew in a different order each run, and additive
  blending in another order rounds differently in the HDR target: two runs of the campfire differed by one level in
  about 130 pixels. Godot draws every slot in slot order the same way. A mixed emitter's instance pass writes one (key, slot) pair per padded
  entry, ascending in draw order with the CPU target's keys: `ViewDepth` −dot(position − camera, forward) (farthest
  first), `Lifetime` the life left in seconds (oldest first), `ReverseLifetime` its negation, `Index` the slot. Float
  keys are mapped to order-preserving `uint`s, dead slots and padding get `0xFFFFFFFF`, and the live slots count the
  draw count. `Particles/ParticleSort.vk.comp.slang` sorts them: a bitonic sort in shared memory only (no subgroup
  operations), groups of 128 threads holding blocks of 1,024 pairs (8 KB). One pass sorts every block; each larger merge
  size runs global passes while the stride is 1,024 or more and one block pass for the rest, so *N* keys take
  L(L + 3) / 2 + 1 passes for L = log₂(N / 1,024) (1 up to 1,024 particles, 6 for 4,096, 66 for 1,048,576;
  `ParticleSimulator.SortPass` lists them). Every sorted emitter's pass *r* records in round *r*, with one barrier per
  round. A scatter then writes the instance of sorted entry *i* into `instances[i]`. Keys use the camera of the first
  view of the emitter's world that renders this frame: the root viewport's when it sees that world, otherwise (the
  editor) its scene sub-viewport's. Other views draw in that order.
- **`EmitParticle`** (phase 3). The node queues requests; `OnProcess` hands them to the emitter, and the dispatch writes
  them into this frame slot's request buffer. The simulate pass's last chunk appends the slots it left dead to the free
  list; then the simulate kernel in manual mode gives request *r* the slot `free[r]`, or drops it when fewer are free.
  The particle is `ParticleSimulation3D.EmitManual`'s: random from `(seed, slot, 0x80000000 | key)` with a per-emitter
  request key, at age 0, living one lifetime (or its randomized life), then the request's position, scale, velocity
  and colour. The schedule cycle's top bit marks it manual, so it outlives its slot's restarts while the slot does not
  emit, as on the CPU. A stopped emitter keeps simulating until a readback taken after its last manual emission shows
  nothing alive. `Restart` drops the requests queued before it.
- **Kernels.** `Particles/ParticleSimulate.vk.comp.slang` ports `ParticleSimulation3D.Step` (`include/particles.slang`
  holds the shared layout, the PCG streams, value noise and table sampling): `Clear` kills every slot, `Reconfigure`
  rebuilds the schedule, then each step kills expired particles, starts due slots from the slot's stream
  (`ParticleRandom.ForParticle(seed, slot, cycle)`) and integrates. `ParticleInstances.vk.comp.slang` writes the
  instances, sort keys or the sorted instances, and `ParticleSort.vk.comp.slang` sorts. All stay within Vulkan 1.1 (no
  16-bit types, `packHalf2x16`, no subgroup operations), so they run on MoltenVK and lavapipe.
- **Drawing.** `ParticleRenderer.Draw` binds the instance buffer and issues one `vkCmdDrawIndexedIndirect` per surface
  (draw count 1: no `multiDrawIndirect`); an emitter no view saw this frame wrote nothing and draws nothing. The CPU
  instance ring is untouched.
- **2D emitters** use the same kernels: their `ParticleGpuEmitter` has `Canvas` set (no view culls it, and it sorts by
  `Index` with no camera), the push flag `Planar`, and `GpuParticleConstants.Forward.w` carries the direction's angle in
  the plane. Its draw arguments are one `VkDrawIndirectCommand` (6 vertices; the copied count lands at the same offset
  as an indexed one's `instanceCount`). See [2D on the same kernels](#2d-on-the-same-kernels).
- **Readback.** The live count arrives `MaxFramesInFlight` frames later, tagged with the clock and restart epoch it was
  recorded at: `LiveCount`, and a one-shot's `Finished` (fired once the count read back after the last slot's start is
  0). `Restart` uploads nothing: the next pass clears on the GPU.

## 2D on the same kernels

ADR 0303 phase 4. `GpuParticles2D` ([2D canvas → Particles](../2d/canvas.md#particles)) has `SimulationTarget` too, with
`Gpu` the default: it simulates in `ParticleSimulation3D`'s planar mode on the CPU target, and in the same compute
kernels with the `Planar` flag on the GPU.

- **Clock.** Steps of at most 1/30 s per frame with no interpolation, as the 2D emitter always stepped (`FixedFps` 0,
  `Interpolate` off). The seed is fixed per amount (`Amount × 7919 + 1`). The emitter matrix is the node's global
  `Transform2D` as a 4 × 4.
- **Order.** Particles draw in slot order, the order the 2D emitter always had, with no sort for any blend: since #325
  an unsorted emitter writes slot i into instance i (dead slots as zero-scale instances) and draws them in place.
- **Drawing.** The emitter's `OnDraw` records one particle command (`CanvasDrawList.AddParticles`: no vertices, bounds
  from `VisibilityRect`). The canvas renderer draws it with `Canvas/CanvasParticle.vk.vert.slang`: the instance buffer
  at binding 1 (instance rate, `ParticleInstance`'s three `float4`s), six vertices from `SV_VulkanVertexID`, the
  texture centred on each particle at its scale and angle (turned about Z with `ParticleFlagDisableZ`, Y along the
  velocity with `ParticleFlagAlignY`, otherwise about Y as before), then the item's transform (`LocalCoords`) and the
  canvas's. One `vkCmdDrawIndirect` per emitter. The fragment stage is the canvas's (`Canvas.vk.frag`, or the
  fragment function of a `ShaderMaterial` with no `vertex()`), with the item's modulate, blend, lights and light mask. The canvas push block
  grew from 112 to 128 bytes for the item's modulate, and `lights.y` carries the particle flags.
- **Frame.** `RenderServer.SimulateParticles` records before the canvas, so the simulator's closing barrier covers the
  canvas's vertex and indirect reads. An emitter that wrote nothing this frame (idle, or released) is skipped.
- **CPU target.** A `Cpu` 2D emitter draws CPU-built quads as before, from `ParticleSimulation3D`'s particles: colour
  is the start colour (`Color` × initial ramp, hue-turned) × `ColorRamp`, scale × `ScaleCurve`, both linear as the 2D
  emitter always drew them. `GetParticles` reads it.

## Emitters as entities

An entity of the tree's [ECS world](../engine/ecs.md#in-a-scene-tree) emits with a `ParticleEmitter3D` and a `LocalTransform`
([ADR 0339](../../memory/decisions/0339-particles-of-entities.md)). The settings are in a `ParticleEffect3D`, a resource that any number of entities share:

```csharp
var flames = ResourceHandle.Of(ParticleEffect3D.From(node));   // or new ParticleEffect3D { … }, with the node's property names
var fire = world.Spawn(new LocalTransform(place), new ParticleEmitter3D(flames));

world.Get<ParticleEmitter3D>(fire).Emitting = false;           // the last ones burn out
world.Get<ParticleEmitter3D>(fire).Restart();                  // from the start
```

- The tree simulates them each frame after its last schedule; no system has to be added. CPU emitters run on the job workers and
  `SceneTree.GetParticles(entity, span)` reads them; GPU emitters go through the same kernels as the nodes'. With the same seed the particles are those of the node.
- `LiveCount` and `Finished` (true for one frame, when an effect that fires once ends) are written back by the engine. `Seed` 0 draws a new seed from `GameRandom`.
- The particles end when the entity is despawned; to let them burn out, clear `Emitting` and despawn it at `LiveCount` 0. A copied entity starts its own.
- They draw in the world of the tree's root: opaque ones after the nodes' visuals, blended ones after all blended nodes, in the order of the rows.
- On the 2D canvas it is a [`ParticleEmitter2D`](../2d/sprites-of-entities.md#particles) with a `ParticleEffect2D`.
- `SceneTree.EmitParticle(entity, …)` starts one particle by hand, as the node's `EmitParticle`: also when the emitter does not emit, and never did.

## Performance

Issue #120's budget, 20 emitters × 200 particles plus a 4,000-particle rain box (`particles-stress`), on an Apple M5,
Release, a machine shared with other builds:

- `ParticleBenchmarks.SimulateStep` (one 1/30 s step of all 8,000): ≈ 0.1 ms; `WriteInstancesSorted` (one view, every
  particle sorted back to front): ≈ 0.35 ms; 0 B allocated.
- The render-test frame time held the display's 120 Hz (8.33 ms average, 9.4 ms p95), the same as an almost empty scene:
  MoltenVK paces frames to the display even with VSync off, so the measured CPU time includes the drawable wait and the
  benchmarks are the CPU cost.
- **GPU target** (`particles-million`, 1,000,000 additive particles in one emitter, `FixedFps` 30 at 60 frames a
  second): 2.19 ms of GPU time per frame on the M5 (`Particles simulate` 1.08 ms, `Particles instances` 1.11 ms), over
  the proposal's 1 ms budget. It is bound by memory traffic: the 80-byte state is read and written, and read again by
  the instance pass, about 0.3 GB a frame. A frame with no step due skips the state writes. A smaller state, or the
  instance write fused into the simulate pass, would be the next step. The CPU cost does not depend on `Amount`: 0 B,
  and the same dispatches per emitter.

## Tests

- **Entities** (`Tests/MainframeEngine.Tests/Scene/ParticleEmitterTests.cs`): the node's particles frame by frame, one-shot effects, restart, pause,
  despawn and copies, the same result on 0, 1 and 5 workers, 0 B. `ParticleTests.ACampfireOfEntitiesLooksTheSame`: the campfire's GPU emitters as
  entities against the nodes, pixel for pixel.
- **Specification** (`Tests/MainframeEngine.Tests/Scene/ParticleSpecificationTests.cs`): particles depend only on seed,
  slot and cycle; the stream is uniform and repeatable, with no bias across neighbouring slots; manual emissions draw their own stream; baked curves match their
  resources, rebuild on in-place edits and allocate nothing once built. In `GpuParticles3DTests`: `SimulationTarget`'s
  default and round trip, `GetParticles` (world space, ramp, span length, 0 B; throws on `Gpu`), and a `Cpu` emitter
  simulating under `HeadlessHost` while a `Gpu` one stays inert.
- **Unit** (`Tests/MainframeEngine.Tests/Scene/GpuParticles3DTests.cs`): emission shapes in bounds and uniform; spread
  cone and flatness; the gravity mapping (and local coordinates); hue rotation; the schedule (even emission, stopping),
  an explosive one-shot (`Finished`, allocation-free `Restart`), randomness within each slot's slice, seeded
  determinism; lifetime randomness, damping and turbulence; `FixedFps` stepping, interpolation and `SpeedScale` 0;
  `EmitParticle`; instance order (view depth, lifetime), curves, ramps and interpolation; 0 B steps and writes; inert
  under `HeadlessHost`; a scene round trip of every member; `.mfres` load, including a 2D-era file. Editor:
  `InspectorModelTests.AnAabbEditsAsItsMinAndMaxCorners`.
- **Render** (`Tests/MainframeEngine.RenderTests/ParticleTests.cs`, scenes in `RenderTests.Host/Scenes/ParticleScenes.cs`):
  `particles-campfire` (additive flames and embers, lit smoke sorted back to front, glow on; golden), its glow-off run
  (the halo must be brighter with glow) and a TAA run (validation-clean, flames drawn), a determinism check, and
  `particles-rain` (4,000 streaks; golden). `particles-stress` gates 0 B per frame and the frame rate against an almost
  empty scene.
- **GPU** (`ParticleTests`, scenes in `RenderTests.Host/Scenes/ParticleGpuScenes.cs`, each checking itself):
  `particles-gpu-match` captures a GPU emitter's slots after 90 steps and compares each with a CPU emitter of the same
  settings and seed (ring shape, turbulence, damping, acceleration, spin, curves, ramps, hue and lifetime randomness);
  `particles-gpu-preprocess` does it after 20 s of preprocess; `particles-gpu-draw` checks the indirect draw (no CPU
  instances) and that an emitter behind the camera keeps simulating without writing instances;
  `particles-gpu-resize` grows `Amount` from 1,000 to 4,000; `particles-gpu-oneshot` finishes a one-shot from the read-back
  count and checks `Restart` clears on the GPU. Phase 3: `particles-gpu-sort` captures the drawn instances of four mixed
  emitters, one per `DrawOrder` (the `ViewDepth` one over 3,000 slots, four blocks), checks their order and that every
  live particle is drawn, and that an additive `ViewDepth` emitter records no sort; `particles-gpu-emit` emits three
  particles into a stopped emitter (drawn at their positions with their velocities) and drops a request on a full one;
  `particles-sorted-smoke` (golden: 400 nearly opaque, overlapping discs in strong colours, so a wrong order shows);
  `particles-million` (1,000,000 additive particles: 0 B per frame, and it logs the GPU zone times). Unit tests
  (`ParticleSimulatorTests`) check the C# twins' layouts, the padding and pass counts, and run the sort's passes through
  a CPU copy of the kernel's three modes.
- **2D** (phase 4): `GpuParticles2DTests` (CPU target: planar emission in the disc and spread, gravity in pixels, the
  GPU target inert without a renderer and `GetParticles` refused on it, a GPU emitter's draw list one particle command
  with no vertices); render scenes in `RenderTests.Host/Scenes/Particle2DScenes.cs`: `particles-2d-match` compares a
  GPU 2D emitter's slots with a CPU one's after 90 steps and checks they stay in the plane, `particles-2d-draw` checks
  one indirect draw per emitter, no CPU quads or instances, a sort only for the non-additive emitter, and 0 B per
  frame, `particles-2d` (golden: a lit, sorted fountain in world space and additive sparks in a turned parent's space,
  under a `CanvasModulate`).
- **Benchmarks:** `ParticleBenchmarks` (not in `baseline.json` yet: re-record it on a quiet machine).

## Differences from the plan

- **A renderer of its own**, not the mesh batcher's instance spans: the batcher was being changed at the same time
  (skinning, spatial shaders), and particles need per-particle colour, billboarding in the vertex shader and their own
  order anyway. `MeshInstanceData` is unchanged.
- **A sibling simulation** (the plan's fallback) at first; ADR 0303 phase 4 made `ParticleSimulation3D` the 2D
  emitter's simulation too.
- `DrawOrder` defaults to `ViewDepth`, not Godot's `Index`, so blended particles sort without setup.
- The material's billboard modes apply to particle draw passes only; `MeshInstance3D` surfaces ignore `BillboardMode` and
  `BlendMode` (they always mix), and `Sprite3D` treats `Particles` as `Enabled`.

## Changes from the proposal

The GPU particles proposal (accepted 2026-12-19, ADR 0303) was built in four phases (plans
`memory/plans/2026-12-19-gpu-particles-phase-1.md` and `2026-12-20-gpu-particles-phase-2.md` to `-phase-4.md`). As
built:

- **Phase 2's default.** Phase 1 had already made `Gpu` the default, so in phase 2 a `Gpu` emitter with a mixed surface
  kept simulating on the CPU until phase 3 sorted on the GPU, and `EmitParticle` on a GPU emitter was dropped with a
  warning. Phase 3 removed both.
- **Sort keys.** `Lifetime` keys are the life left in seconds, as the CPU target sorts, not age / life.
- **No `ParticleEmit` kernel.** Emission reuses the simulate kernel in a manual mode.
- **The sort camera** is the first view of the emitter's world that renders this frame (the editor's scene
  sub-viewport when the root viewport does not see it), not always the main camera.
- **Push constants.** The frame's values fit 112 bytes; the material's constants and tables ride in a per-frame-slot
  buffer rather than a buffer uploaded on material changes.
- **Budgets.** 1,000,000 additive particles take 2.19 ms of GPU time on the M5, over the 1 ms bar (see
  [Performance](#performance)). The 100,000 sorted particles budget was not measured on its own. `ParticleRecordCost`
  was not written; `particles-million` checks the CPU side (0 B, the same dispatches). The synchronization-validation
  run was not done.
- **2D (phase 4).** `Sphere` emits in a disc and `SphereSurface` on a circle rather than a projected 3D sphere, and the
  spread is Godot's 2D one, so 2D emission keeps its old shape. The 2D emitter gains the members it ignored before (ring
  emission, initial ramp, hue variation, turbulence) because the simulation is now shared; `Flatness` still does not
  apply. No other new 2D exports: `FixedFps`, `Interpolate`, `SpeedScale`, `Randomness`, a seed, `DrawOrder` and
  `EmitParticle` stay 3D only. The 2D simulation is never culled (`VisibilityRect` bounds the item). A canvas
  `ShaderMaterial` with a `vertex()` function draws GPU particles with the default shader (its vertex stage does not
  run on them).
  `GpuParticles2DTests` moved from exact `System.Random` values to the shared specification; there were no 2D particle
  goldens to re-record, and `particles-2d` is new.

## Not yet

Sorting per view (sub-viewports draw the main view's
order), trails, collision, attractors, sub-emitters, `CpuParticles3D`, particle shadows, picking an
emitter in the editor's viewport (it is not in the object-ID pass), motion vectors, sorting emitters against blended
meshes (they all draw after them, so an emitter behind water draws over it), `Sub`/`Mul`/premultiplied blend modes,
animated (flipbook) textures.

## Related

[ADR 0206](../../memory/decisions/0206-gpuparticles3d.md) · [ADR 0303](../../memory/decisions/0303-gpu-particle-simulation.md) · [ADR 0187](../../memory/decisions/0187-particle-life-features.md) ·
[2D canvas → Particles](../2d/canvas.md#particles) · [Materials & meshes](materials-and-meshes.md) ·
[Post-processing](post-processing.md) · [Rendering features (G6)](rendering-features.md)
