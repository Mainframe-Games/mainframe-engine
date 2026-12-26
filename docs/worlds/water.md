# Water

The current state of water in the engine: `Curve3D`, [rivers](#rivers) and the world's water queries (G8c.2–G8c.3,
[ADR 0155](../../memory/decisions/0155-curve3d-river3d-forest-project.md)); carving, `WaterMaterial3D` (the look without
`SceneTextures`) and ponds from the terrain's water layer (G8c.1, G8c.4, G8c.7 subsets,
[ADR 0159](../../memory/decisions/0159-watermaterial3d-and-stream-carving.md)); refraction, screen-space reflections and
caustics through a [scene copy](#scene-textures), falls with spray (G8e.6,
[ADR 0173](../../memory/decisions/0173-water-scene-copy-refraction-ssr-falls.md)); an [open ocean](#open-ocean): waves,
distance-stable ripples and foam, surf and a grid that follows the camera (G8c.10–G8c.11,
[ADR 0298](../../memory/decisions/0298-open-ocean-gerstner-waves.md)). The full design (pond joins, the
editor tool, audio) is the proposal [future/water.md](../proposals/water.md); what is not built is listed under
[Not yet](#not-yet).

## Water of entities

A river, a sea and spray can each be an entity ([ADR 0395](../../memory/decisions/0395-water-of-entities.md)): a `LocalTransform` with a `River`, an `Ocean` or a `SprayCards`.

```csharp
public static void Setup(GameSetup game)
{
    var world = game.World;
    world.Spawn(new LocalTransform(corner), new Terrain(ResourceHandle.Of(data)));
    var stream = world.Spawn(new LocalTransform(Vector3.Zero), new River(ResourceHandle.Of(curve)));
    world.Resource<Rivers>().FitToTerrain(stream);
    world.Resource<Rivers>().Carve(stream);
    world.Spawn(new LocalTransform(new Vector3(0, -2, 0)), new Ocean());
}

[System(Schedule.FixedUpdate)]
private static void Drown(ref Lantern lantern, in LocalTransform place, Res<WaterQueries> water) =>
    lantern.Lit &= !water.Value.IsUnderwater(place.Translation);
```

- **`Res<WaterQueries>`** has the [queries](#water-queries) over all water of the world: rivers, seas, ponds and simulated [surf](surf.md), and whatever a game registers. Systems on any thread may ask.
- **`Res<Rivers>`** knows single rivers. `Of(entity)` is a `RiverWater`, with the length, the falls, the speed and the height along it. It is null until the start of the frame after the river was spawned, as for
  [terrains](terrain.md#terrains-of-entities).
- **`Carve`, `Uncarve` and `FitToTerrain`** are for the setup of a game or for a system that takes the `World`, and work on what was spawned just before. The terrain is the one under the river's start, or the one that is passed. `River.CarveId` is saved with the scene, so a carved river can be
  carved again. `Rivers.LastCarve` undoes and redoes the last one: the heights, the kept ground and the `CarveId`.
- **The curve is shared**: a change to it shows in every river that has it, in the same frame.
- **What draws them** (ribbon, falls, spray, the grid of the sea) is attached to the entity by the engine and is not part of a saved scene. `Visible = false` hides it, and the queries still answer.
- **From 1.x**: `mfe scene upgrade` converts `River3D`, `Ocean3D` and `SprayCards3D`.

## `Curve3D`

`MainframeEngine/Src/Resources/Curve3D.cs`: a `Resource` with a subset of Godot's `Curve3D` API and two per-point values
Godot does not have.

| Member | Notes |
|---|---|
| `AddPoint(position, in, out, index)`, `RemovePoint`, `ClearPoints`, `PointCount` | `in`/`out` are control offsets relative to the point (Godot) |
| `Get/SetPointPosition`, `In`, `Out`, `Tilt` | Godot's |
| `Get/SetPointWidth` (default 1 m), `Get/SetPointDepth` (default 0 m) | extensions: the **full** width and the centreline water depth |
| `Sample(index, t)` | the Bézier on one segment; out-of-range indices return the end points |
| `BakeInterval` (0.2 m), `GetBakedLength`, `GetBakedPoints`, `GetBakedDistances` | equal-arc-length baked points |
| `SampleBaked(offset, cubic)`, `SampleBakedWithRotation(offset, cubic, applyTilt)` | offsets clamp to 0 … length; cubic is Catmull-Rom through the baked points; the transform looks along the curve with **−Z** (the engine's forward) |
| `SampleBakedTilt/Width/Depth(offset)` | smoothstep between points |
| `GetClosestOffset(point)`, `GetClosestPoint(point)` | projection onto every baked segment |

- **Storage:** one exported `float[] Points`, 12 floats per point (position, in, out, tilt, width, depth). Every setter
  raises `Resource.Changed` and marks the bake dirty.
- **Baking** is lazy. Each Bézier segment is subdivided adaptively (at least 8, at most 1024 pieces, until the curve's
  midpoint is within 1 % of the interval of the chord's), then resampled at equal arc length (`ceil(length / interval)`
  steps, so the step is at most `BakeInterval`). Baked arrays are reallocated only when the baked count grows.
- **Determinism:** baking uses only `+ − × ÷` and `MathF.Sqrt` on floats, with scalar dot products in a fixed order
  (never `Vector3.Dot`, `Length` or `Lerp`, whose SIMD forms may round differently per CPU), so a curve bakes to the same
  bits on x64 and arm64. `Curve3DTests.FixedCurveBakesToACommittedHash` holds a hash of a fixed curve's bake.
- Sampling and closest-point queries allocate nothing.

## Rivers

A `River` component holds a `Curve3D` whose anchor Y is the water surface. `RiverWater` (`MainframeEngine/Src/Scene/Water/RiverWater.cs`, generation in
`RiverBuilder.cs`) makes a ribbon from it and answers the queries as an `IWaterBody3D`.

| Group | Fields (defaults) |
|---|---|
| — | `Curve`, `Material` (none: the [default water](#default-water)) |
| Shape | `SectionLength` 1 m, `CrossSegments` 4, `UvLength` 4 m, `EnforceDownhill` on |
| Flow | `MinSpeed` 0.3 m/s, `MaxSpeed` 4 m/s, `SpeedPerSqrtSlope` 6, `SlopeWindow` 6 m |
| Falls | `FallSlope` 0.7 (0 = no falls), `FallMinHeight` 1 m, `FallMaterial` (none: a default [`WaterfallMaterial3D`](#falls)), `Spray` on, `SprayMaterial` (none: default) |
| Carve | `BankWidth` 2 m, `ShoreLift` 0.05 m, `CarveId` (set by the first carve) |

`Rivers.Of(entity)` gives the `RiverWater`: `MeshData` (`RiverMeshData`), `Length`, `FlowSpeedAt(offset)`, `SurfaceHeightAtOffset(offset)` and `Falls` (`RiverFall`:
lip, foot, width, drop, downstream).

**Generation** runs when the curve or a Shape, Flow or Falls field changes; never per frame. `RiverBuilder` is plain C#:

1. **Downhill clamp:** the baked heights are clamped so they never rise downstream (`y[i] = min(y[i], y[i−1])`); the
   curve itself is unchanged.
2. **Sections** every `SectionLength` of arc length (`ceil(length / SectionLength)` equal steps), each with the clamped
   surface height, the XZ tangent (the previous one where the curve is vertical), half the interpolated width, the depth
   and the flow speed.
3. **Flow speed:** `slope = (y(s − W/2) − y(s + W/2)) / arc distance` over `W = SlopeWindow` (shortened at the ends),
   `speed = clamp(MinSpeed + SpeedPerSqrtSlope × √slope, MinSpeed, MaxSpeed)`: 1 % ≈ 0.9 m/s, 10 % ≈ 2.2 m/s. The slope
   is per metre of arc, not of horizontal run.
4. **Ribbon:** `CrossSegments + 1` vertices per section at `x = −1 … 1` across (left bank to right bank, facing
   downstream), normals square to the slope, triangles counter-clockwise seen from above. **UV.u = 0 … 1 across, UV.v = arc length /
   `UvLength`.**
5. **`RiverMeshData`** (`Positions`, `Normals`, `UVs`, `Custom0`, `Indices`): `Custom0` is x = column depth
   `depth × (1 − x²)`, yz = flow along local X/Z (`tangent × speed × (1 − 0.6x²)`, slower at the banks), w = foam
   (`0.6 × saturate((speed − 2) / 2)`, rapids). The `ArrayMesh` gets positions, normals, UVs, indices and `Custom0`
   (`MeshSurface.Custom0`, the second vertex stream). Arrays are reused while the section count holds.
6. **Grid:** a uniform 4 m grid (river-local XZ) maps cells to the section segments whose quads overlap them.
7. **Falls** ([below](#falls)): runs of sections steeper than `FallSlope` that drop at least `FallMinHeight` leave the
   ribbon; a jet replaces them.

The ribbon is an entity attached to the river, and scenes leave it out. Rivers are meant to be moved and turned about Y; queries assume no tilt or scale.

### Falls

G8e.6 ([ADR 0173](../../memory/decisions/0173-water-scene-copy-refraction-ssr-falls.md)), the subset of G8c.3 the Forest
needs:

- **Detection** (`RiverBuilder.FindFalls`): over the clamped section centres, a run of consecutive segments each dropping
  at least `FallSlope` per horizontal metre (0.7 ≈ 35°) is a fall when its total drop is at least `FallMinHeight`. Its
  first section is the **lip**, its last the **foot**. The water test's stream and existing rivers have none, so their
  ribbons are unchanged.
- **Ribbon:** the quads between lip and foot are left out (the vertices stay; the index count shrinks). Sections below
  the foot get **plunge foam** in `Custom0.w`: 0.8 at the foot, fading over 1.5 widths.
- **Jet** (`RiverBuilder.FallMesh`, drawn by an entity of its own with `FallMaterial`): a ballistic sheet from the
  lip to the foot, `x = run · s`, `y = −drop · s²` (a horizontal launch that lands exactly at the foot), cross-sections
  every 0.25 m of arc, `CrossSegments + 1` columns, half width easing from the lip's to the foot's (12 % narrower in the
  middle). The first and last rows coincide with the ribbon's lip and foot rows, so there is no seam. Normals
  `cross(right, tangent)`: up at the lip, downstream on the vertical part. UV.u across, UV.v the ribbon's arc length
  continued. `Custom0`: x = how far down (0 … 1), y = the speed `√(v_lip² + 2 g · drop · s²)` in UV units per second
  (the water vertex shader rotates yz as a flow, which keeps its length), w = aeration `0.15 + 0.85 smoothstep(0, 0.55, s)`.
- **Spray:** with `Spray`, one [`SprayCards`](#spray) per fall at the foot,
  0.25 widths downstream and 0.35 m up, turned to the flow, `Extents` from the width, `CardSize` `0.6 + 0.35 · drop`
  (0.8–3 m), `Count` `round(1.5 · drop · width) + 4` (6–16).
- Queries are unchanged: between lip and foot they still interpolate the sloped sections (under the jet).

## Carving

`Rivers.Carve(river)` cuts the channel into a [terrain](terrain.md) as **one** height edit (`TerrainEdit.Begin(Height)` … `End()`; inside an edit someone else opened
it joins that one). The terrain is the one that is passed, else the one whose map holds the curve's first point; `Carve` returns false without one or when the
river lies off the map.

The sections are moved into terrain-local space (the river's translation and yaw, then the terrain's origin). For every
height vertex within the widest half width + `BankWidth` of the river, the **nearest centreline segment** (ties: the
first in river order) gives the distance `r`, and interpolated half width `hw`, depth `D` and clamped surface `y`
(`RiverCarver`, plain C#, a fixed loop order):

| Where | New height |
|---|---|
| channel, `r ≤ hw` (`x = r / hw`) | `y + ShoreLift − (D + ShoreLift)(1 − x²)`: the bed meets the surface at `x² = D / (D + ShoreLift)` (x ≈ 0.96 for 0.6 m) |
| bank, `hw < r ≤ hw + BankWidth` | `lerp(y + ShoreLift, original, smoothstep((r − hw) / BankWidth))` |
| past either end | the bank blend from the end section's lip, over the distance beyond the end and beyond the half width |

So the ribbon (at `y`) always sits `ShoreLift` below its banks: the shoreline is a clean cut. Streams made in code put
their points in the ground first: `Rivers.FitToTerrain(river, 0.3f)` sets every point to `HeightAt − 0.3 m` in one curve change (call
it before carving; it samples the current ground). It is `CurveTerrainFit.Fit`, which the editor's curve tool also uses
for Fit to Ground ([Paths → Editor](../navigation/paths.md#editor)).

**Carve records.** The terrain data keeps, per `CarveId`, the original heights of the rectangle the carve wrote
(`TerrainCarveRecord`). `Carve` with a record first writes them back, then carves the current curve, so
carves never stack; `Uncarve` only restores and clears `CarveId`. The records are saved with the terrain's layers
(`TerrainData.SaveLayers`, so on scene save) as `carve_<id>.json` beside them: the rectangle and the heights as the
terrain's 16-bit values (base64). Undo of the edit restores the heights bit for bit; so does `Uncarve`. Sculpting inside
a carved channel is lost on re-carve.

## Editor

> The editor and its panels know the scenes of 1.x: a `River3D` below is that node. See [Editor phase-out](../proposals/editor-phase-out.md).

G8c.4 ([ADR 0272](../../memory/decisions/0272-river-editing-on-the-curve-tool.md)): a `River3D` selected alone in a 3D tab is
edited by the [curve tool](../navigation/paths.md#editor) like a path — the curve bar, points, mirrored tangent handles, Add,
Insert, Delete, Fit to Ground, snap — with what rivers add:

![A carved stream in the editor: its points, the selected point's bank and depth handles, every cross-section, the curve bar with ground snap at −0.3 m and the River3D inspector's Carve, Re-carve, Uncarve and Fit to ground buttons](../images/editor-river.png)

- **Ground snap is the river's own:** on, 0.3 m under the terrain (the carve then makes the channel), remembered apart
  from the paths' setting. New points continue the last point's width and depth (the first: 3 m wide, 0.6 m deep).
- **Sections:** every point draws its cross-section (bank to bank and a tick down to the bed). The selected point gets
  **width handles** at both banks (dragged along the horizontal perpendicular to the curve; the width stays symmetric)
  and a **depth handle** below it (at least 0.25 m down, so a flat stream's is not hidden), with "Width 3.20 m" /
  "Depth 0.60 m" beside the pointer; values snap to the move step with Snap on. A drag is one `SetCurvePointsAction`
  like any curve gesture; Esc puts it back. Rivers have no tilt ring (their sections stay level).
- **Inspector** (`River3DInspector`): **Carve** (`arrow-bar-to-down`), **Re-carve** (`refresh`), **Uncarve**
  (`arrow-back-up`) and **Fit to ground** (`magnet`, every point 0.3 m under the terrain as one curve change) with a
  status line ("4 points, 48.9 m · carved"). A carve is one history entry (`RiverCarveAction` over
  `River3D.LastCarveChange`: the height tiles, the terrain's carve record and `CarveId`, before and after), so undo puts
  the ground, the record and the id back together. Without a terrain under the river a warning names the fix.

## `WaterMaterial3D`

`MainframeEngine/Src/Rendering/Resources/WaterMaterial3D.cs`, shaders `Water/Water.vk.vert` and `Water/Water.vk.frag`
(`ShaderSetId.MeshWater`, always the `MeshInstancedExt` layout). By default the proposal's look **without `SceneTextures`**
(below; with `RefractionEnabled` see [Scene textures](#scene-textures)): no refraction; the surface is alpha-blended over
the bed. Blended (drawn back to front after the opaques), back faces culled,
casts no shadow. It writes depth (#486, `DepthDrawMode.Always`; Unreal's single-layer water does too): what reads the
scene depth after the scene pass sees the surface, not the bed, so the volumetric fog's march ends there
([Color pipeline → Volumetric fog](../rendering/color-pipeline.md#volumetric-fog-adr-0171)), depth of field focuses on
the surface and the light shafts' mask takes water for a surface, not sky. The depth is written last: the colour draw
writes none, and once the view's blended draws are done (meshes, particles, labels) the water draws again with no
fragment stage and no colour writes (`MeshRenderer.DrawDepthAfterBlended`, the same vertex shader, so displaced waves
match). Blended things under the surface (bubbles, a blended fish sprite, a bottle) therefore test the depth without the
water and show as before: particles and labels always, a blended mesh when it sorts after the water (its bounds' centre
nearer than the water's). A blended mesh that sorts before refracting water is still replaced by it, as before #486: the
scene copy holds the opaque surfaces only, so give such a mesh a cutout or opaque material. The water's own shading
reads the bed from the scene copy, made before it draws. In the main view it blends with `BlendMode.AlphaReactive` (ADR 0166): the colour as
before, the scene alpha × (1 − its alpha), which TAA reads as a reactive mask (the flow animates under the bed's static
motion vectors; TAA keeps less history there instead of smearing the ripples).

| Group | Exports (defaults) |
|---|---|
| Surface | `NormalMap` (null: built-in), `NormalScaleNear` 3 m, `NormalScaleFar` 11 m, `NormalStrength` 1, `Roughness` 0.06 |
| Flow | `FlowCycle` 1.6 s, `FlowScale` 1, `WindDrift` 0.05 |
| Colour | `Absorption` (0.45, 0.09, 0.06) /m linear, `ScatterColor` sRGB (13, 56, 61), `ScatterStrength` 0.6 |
| Reflection | `ReflectionStrength` 1 |
| Foam | `FoamTexture` (null: built-in), `FoamScale` 2 m, `ShoreFoamDistance` 0.15 m, `FoamStrength` 1 |
| Edges | `SoftEdgeDistance` 0.1 m |
| Ocean | `WaveHeight`, `WaveLength`, `WaveChoppiness`, `WaveSpread`, `WindResponse`, `WaveDisplacement`, `AntiTiling`, `MacroVariation`, `SurfFoamDepth`, `SurfPeriod`, `SurfBands`, `RibbonEdgeFoam`: all off by default, see [Open ocean](#open-ocean) |

It reads `Custom0` per vertex: x = water column depth (m), yz = flow along the mesh's local X/Z (m/s; the vertex shader
turns it into world XZ), w = foam. The fragment shader, in order:

1. **Flow-advected ripples** (Vlachos, "Water Flow in Portal 2"): flow = `Custom0.yz × FlowScale` + the world's wind ×
   `WindDrift`; `t = time / FlowCycle + noise(worldXZ)`, phases `frac(t)` and `frac(t + ½)` shift world-XZ UVs by
   `−flow × phase × FlowCycle` and blend with weights `1 − |2p − 1|`. Two layers of the normal map (near scale, and far
   scale rotated 36.87°, half as fast, 0.6 as strong), whiteout-blended, in a tangent frame from the vertex normal.
2. **Fresnel** (Schlick, F0 = 0.02) and **reflection**: `iblSpecular(R, roughness) × (0.02·x + y)` with `iblBrdf` (R's
   Y folded up: ripples never reflect the ground) × `ReflectionStrength`.
3. **Glints:** GGX from every light through `pbrLight` with F0 = 0.02, shadowed like `shadeLightsPbr` (the first
   directional light's shadow also darkens the scattered light and the foam).
4. **Water body:** Beer–Lambert `T = exp(−Absorption × column / cos θ)` (θ from the vertex normal), in-scatter
   `ScatterColor × ScatterStrength × (sky diffuse + sun × shadow) × (1 − T)`.
5. **Composition:** added light `scatter (1 − F) + reflection + glints`; the background shows through by
   `mean(T) × (1 − F)`.
6. **Foam:** mask = max(shallow column (`1 − column / ShoreFoamDistance`), the ribbon's UV.u edge band, `Custom0.w`,
   fast flow above 1.5 m/s) × `FoamStrength`, thresholding the flow-advected foam texture; lit as rough white.
7. **Soft edges:** everything fades in over the first `SoftEdgeDistance` of column.
8. `applyFog`; out: colour = added ÷ alpha, alpha = 1 − (share of the background).

**Packing.** Water reuses `StandardMaterial3D`'s set 2 layout (`MaterialParams.From(WaterMaterial3D)`): albedo = scatter
colour + strength, emission = absorption + reflection strength, uvTransform = 1 / near and far scale, normal strength,
roughness; params = flow cycle, flow scale, shore foam distance, foam strength; pbr = 1 / foam scale, soft edge, wind
drift; the albedo slot holds the foam mask (linear), the normal slot the normal map. All textures share the first
texture's sampler (the foam's): custom maps should repeat.

**Built-in textures** (`WaterTextures`, generated on first use, cached per process, 256², linear, mipmapped, repeating):
`Normal`, 32 sine waves with whole-period wave vectors (`|k|` 3–14 per tile, amplitude ∝ `|k|^−1.2`) normalised to an
RMS slope of 0.2; `Foam`, the edges of two scales of tileable Worley cells, broken up.

### Scene textures

With **`RefractionEnabled`** (default off; ADR 0173) the water reads what lies behind it from a copy of the scene, the
proposal's `SceneTextures` on ADR 0163's post system:

| Group | Exports (defaults) |
|---|---|
| Refraction | `RefractionEnabled` off, `RefractionStrength` 1 (water's IOR; 0 = no bend), `RefractionRoughness` 0.15 |
| Reflection | `ScreenSpaceReflections` on (with refraction; quality `rendering.waterSsr`), `ReflectionRipple` 1 (0 = the scene reflects off the smooth surface), `GlintStrength` 1 (how bright sun and lamps glitter, with refraction) |
| Caustics | `CausticsTexture` (null: built-in), `CausticsScale` 3 m, `CausticsStrength` 0.5, `CausticsMaxDepth` 3 m |

**The split.** A view whose sorted draws contain refracting water (`MeshViewDraws.SceneReaders`, counted in `Prepare`)
splits its scene pass in `RenderServer.DrawWorld` after the opaque half (sky, opaques and cutouts, the remaining
visuals): `WaterSceneTextures.SplitScenePass` ends the pass on its target (`RenderTarget.End`: the explicit barrier),
records the copy, and begins `ResumePass` (colour and depth `LOAD`, from and back to their sampled layouts; render-pass
compatible with the scene pass: the same attachments and dependencies), so every scene pipeline and the target's
framebuffer keep working; the blended draws and debug lines follow. The main view (`vk.SceneTarget`)
and every `SubViewport` (`targets.Hdr`, so the editor shows it as the game) have their own copy, created the first frame
they draw refracting water. Views without refracting water are untouched.

**The copy** (`WaterSceneTextures`, `Src/Rendering/Water/`): one `R16G16B16A16_SFLOAT` image at the target's size,
with every level down to 1 texel on the short side (11 at 3024 × 1898; ADR 0299: the reflection's Hi-Z chain;
refraction's blur still scales to level 5 at most, `WaterScenePush.Refraction.z`, so it looks as before), rgb = HDR
colour, a = linear view depth in metres (the sky is 60 000), and an `R32_SFLOAT` image of level 0's view depth at full
precision (ADR 0298), built with fragment passes (`Post/Fullscreen.vk.vert`):

- `Water/SceneCopy`: level 0 = `Load` of the scene colour and depth; the depth is linearised through the view's
  inverse projection (set 0, so perspective, orthographic and jittered projections are exact) and written twice: to
  the chain's alpha (fp16, for the coarser levels) and to the fp32 image (its second colour target). Every read of
  level 0's depth (`sceneDepthAt(p, 0)`: the column, the bent lookup, spray's soft edge) takes the fp32 one;
- `Water/SceneDownsample`: each further level averages the colour of the 2 × 2 below it and keeps the **minimum** depth
  (a ray against a coarse level never steps through thin geometry).

It reads the **scene pass's own depth** (what the opaque half drew, prepass or not), so water needs no depth prepass.
Recreated through the deletion queue when the target's size or images change; recording allocates nothing.

**Bindings.** Refracting water draws with `ShaderSetId.MeshWaterScene` and a pipeline layout of its own: set 0 is the
frame set's lean variant (`FrameContext.LeanSetLayout`: without its two sampled images, the terrain macro and SSR,
which water never reads; ADR 0299), sets 1–2 are the mesh layout's (shadows, the material's usual set 2; the caustic
pattern in the emission slot) and **set 3**
is the copy (binding 0, a combined image sampler, trilinear clamp) and level 0's fp32 depth (binding 1, a sampled image
without a sampler, read with `Load`), and binding 2 a storage buffer with the simulated water of a [`Surf`](surf.md#in-an-ocean), read by both stages. The fragment stage: frame 7 (the variant; the cloud field since ADR 0297) +
shadows 3 (one point cube array since ADR 0285) + material 4 + copy 2 (the fp32 depth since ADR 0298) = 16 sampled
images, 13 samplers: the Android baseline's limit, checked by
`ImageBasedLightingTests.FragmentStageStaysWithinTheBindingBudget`. The material's extra parameters and the
view's quality ride in a 96-byte push block (`MeshRenderer.WaterScenePush`, `include/water_scene.slang`), pushed per
material run. Set 3 is bound again with every such material (binding set 2 with the mesh layout disturbs it). Without a
copy (the object-ID pass, a view that did not split) the same material draws its ADR 0159 look.

**The shader** (`Water/WaterScene.vk.frag`, helpers shared with `Water.vk.frag` in `include/water.slang`):

1. **The true column.** The copy's depth at the pixel gives the bed straight behind; the column (surface − bed height)
   drives the shore foam (so rocks breaking the surface get foam rings) and the soft edge.
2. **Refraction.** The view ray bends at the rippled surface (`refract`, η = 1/1.33, blended towards the unbent ray by
   `RefractionStrength`) and travels the straight path's length (≤ 8 m) to the bed; that point is projected and read
   from the copy, unless the copy there is in front of the surface (a foreground object), in which case the unbent pixel
   is kept. The bed point is rebuilt from the bent pixel's depth. Level `RefractionRoughness × last level ×
   saturate(path / 2 m)` blurs deep water. A flat surface already lifts the bed (water looks shallower), the ripples
   wobble it.
3. **Caustics.** Where the sunbeam reaching the bed entered the water (the bed's XZ moved along the sun by the depth,
   plus the ripple's tilt × depth), two scrolled layers of the pattern (`min` blend, the far layer rotated 36.87° and
   1.37 × denser) × 2.5 brighten the refracted colour: `× (1 + strength · pattern · the bed's sun shadow · fade ·
   exp(−absorption · depth / L.y))`, fading in over 8 cm and out towards `CausticsMaxDepth`. Multiplicative, so dark
   beds get dark caustics; it shows only through the water, with no decal pass.
4. **Absorption** per channel over the refracted path (`exp(−Absorption · path)`), in-scattering where light is absorbed.
5. **Reflection:** [screen-space reflections](#screen-space-reflections) where they hit, the sky's radiance by the rest
   of the confidence; × the split-sum BRDF and `ReflectionStrength`; Schlick Fresnel; GGX glints as before.
   `ReflectionRipple` below 1 bends the screen-space rays less by the ripples, towards the vertex normal. At a low
   angle ripples scatter the rays to a far shore over its whole height, pixel by pixel, and its mirror image falls apart
   into speckles; about 0.1 keeps it readable. The sky's reflection and the glints keep their ripples. Fresnel still
   keeps the image faint: `ReflectionStrength` (up to about 3) brings it out, and lifts the sky's reflection with it.
6. **Foam, fog, soft edge:** foam lit as before, `applyFog`, then the soft edge blends towards the unbent copy (no hard
   shoreline). Fog is applied over the refracted bed too, which the copy already fogged to the bed: a slight double fog
   over long paths.

**Output and TAA.** The water composes the background itself, so the colour replaces the pixel:
`BlendMode.ColorOnlyReactive` in the main view (`rgb = src`, `a = dst · (1 − src.a)`) with `src.a` =
`MeshRenderer.WaterSceneReactivity` (0.85) × the soft edge. TAA's resolve reads `1 − scene alpha` as reactivity as
before (ADR 0166): feedback ≈ 0.31 on water instead of 0.94, so the flowing ripples do not smear while the reflection's
jittered march still averages over a few frames. Other views use `BlendMode.ColorOnly` (destination alpha kept).

#### Screen-space reflections

`include/water_scene.slang` `sceneReflection`, per water pixel, over `include/hiz.slang` `hizTrace` (ADR 0299; ADR 0173
marched in equal steps before):

- **The ray.** The reflected ray (view space) is clipped to the near plane, to `RenderServer.WaterSsrMaxDistance`
  (`rendering.waterSsrMaxDistance`, metres along the ray; 0, the default, means no cap) and to the screen. It is walked
  in pixels with perspective-correct depth along the projected segment, from a start jittered by interleaved gradient
  noise (it moves with the TAA sample).
- **Hi-Z.** The walk starts at level 1 of the copy (half resolution). In each cell, if the ray's depth over the step to
  the cell's far side stays in front of the cell's **minimum** depth, it advances and goes up a level (to the chain's
  last, `WaterScenePush.Extra.y`); otherwise it goes down a level without advancing. At level 1 a crossing is a hit:
  the surface lies within the depths the step swept, less a thickness (0.35 m High, 0.5 m Low, + 3 % of the depth); a
  ray passing behind by more goes on, one cell at a time. Four bisection steps place the hit. The cost per pixel no
  longer grows with the distance: the tier is an iteration budget, `Low` (default) 32 and `High` 64, and a ray still
  running when it is spent is a miss.
- **The back-face test.** At a hit the surface's view-space normal is rebuilt from level 1's depths (the neighbour on
  the side that continues the surface, as GTAO does). The hit counts only where the ray meets the surface's front
  (`dot(N, R) < 0`), fading in over `−dot(N, R)` 0 … 0.15. Rays back towards the camera that land on a camera-facing wall
  keep their reflection (ADR 0173's `facing` fade, view z 0 … 0.4, removed them: the lower third of a 48° strategy
  view had no SSR); rays that would need a back face (a canopy's underside) miss and keep the sky.
- **Colour and confidence.** The colour comes from the copy at level `1 + 4 · roughness` (5 at most), with the lit
  roughness. Confidence fades over the last 15 % towards the screen edges, the last 20 % of the iteration budget, the
  last 20 % of a capped ray, and the material's own `Roughness` 0.3 … 0.6; misses keep the sky's radiance. The fade
  does not use the lit roughness: an ocean export (`waterOcean()`) adds the slope variance its waves and ripples lose to
  filtering far away (Toksvig, about 0.5 beyond 150 m from a camera 30 m up), and fading by it left a distant sea only
  the sky's reflection (issue #298). That variance blurs the reflected scene instead. Unreal fades its SSR by the
  G-buffer's (the material's) roughness, too.

Quality is `RenderServer.WaterSsr` (`rendering.waterSsr`, the editor viewport follows the project): `Off` (sky only),
`Low` or `High` (the Forest). It runs per water pixel at full resolution against the half-resolution level, rather
than as a separate half-resolution pass: water is forward-shaded and not in any G-buffer, so a separate pass would
need its normals first.

**At strategy distances** (`water-ssr-far`, issue #259): before the Hi-Z trace, the 60 m reach cut off tall objects at a
low pitch (a 60 m tower at 260 m and 20°: rays of up to 110 m), and at Walkaway's 48° pitch the `facing` fade removed the
reflection wherever the water is seen more than ~57° down. Flat water's Fresnel at 48° is about 2 %, so only bright
objects read in it whatever SSR finds (stylised boosts belong to an ocean mode, #258).

**Cost** (MacBook Pro M5, 3024 × 1898, `water-ssr-far` at 2300 m and 48°, the sea on most of the screen; the scene
pass's GPU time, mean of 700 frames, medians of interleaved runs): the Hi-Z trace is within the noise of `Off` at both
tiers (`Off` 5.2–6.5 ms, `Low` 5.1–5.5, `High` 5.5–5.7), where the equal-step march cost 6.0 ms at `High` and 9.3–10.1 ms
reaching 400 m. Details: [Screen-space reflections → Cost](../rendering/screen-space-reflections.md#cost).

### Falls look: `WaterfallMaterial3D`

`MainframeEngine/Src/Rendering/Resources/WaterfallMaterial3D.cs`, `Water/Water.vk.vert` + `Water/Waterfall.vk.frag`
(`ShaderSetId.MeshWaterfall`): blended, double-sided, no depth writes, no shadows, `AlphaReactive` in the main view.

| Group | Exports (defaults) |
|---|---|
| Sheet | `FoamTexture` (null: the foam cells), `StreakScale` 4, `StreakLength` 5, `FlowScale` 1, `Roughness` 0.2 |
| Colour | `WaterColor` sRGB (46, 74, 70), `FoamColor` sRGB (232, 238, 236), `Opacity` 0.7, `Aeration` 1 |

The streaks are four layers of noise, from lanes a metre wide down to threads, and the texture as the finest. Every drop keeps its
pattern from the lip to the base, so the streaks stretch as the water falls faster, and they have the same size on a narrow fall and
on one of 40 m. Before, the pattern moved at the speed of each vertex, which sheared it into ever smaller cells. The sheet whitens with the
aeration and the streaks, thins out between the lanes, breaks up at its sides, and is opaque where white. Lit by the
sky and the sun (two-sided, shadowed), a glow where the sun shines through it, glints on the clear water. Packing:
albedo = foam colour + opacity, emission = water colour + aeration, uvTransform = streak scale, length, flow scale,
roughness.

### Spray

A `SprayCards` component: `Count` (8) camera-facing soft cards scattered
deterministically (`Seed`) in a box of half-size `Extents` (1.5, 0.4, 1) m, `CardSize` 1.6 m, `Drift` 0.6 m, drawn with
`Material` (`SprayMaterial3D`, null: default). The mesh (`SprayMesh`) holds four vertices per card at its centre: the normal stream is
the corner (±1) and size, `Custom0` the phase, rise scale and drift; its bounds cover the cards grown, risen and
drifted.

`SprayMaterial3D`: `NoiseTexture` (null: `WaterTextures.Mist`), `Color` sRGB (236, 240, 240), `Opacity` 0.28, `Cycle`
3.5 s, `Rise` 1.2 m, `Growth` 1.8, `SoftDistance` 0.6 m. `Water/Spray.vk.vert` billboards each card with the view's
right and up and moves it over its cycle (rise, growth, drift, fade `sin(π t)`); `Water/Spray.vk.frag` cuts the alpha
from two drifting layers of the noise in a round falloff, fades it over `SoftDistance` against the scene copy's depth
(when the view has a copy; spray uses the water-scene layout with a white fallback set) and near the camera, and lights
it by the sky and the sun, brighter looking towards the sun. Blended, `AlphaReactive` in the main view, no shadows.

This is the cheap stand-in the proposal ships first; G6.3's GPU particles replace it when it lands.

**Built-in textures** (`WaterTextures`, as below): `Caustics`, bright curved lines around 6 × 6 tileable Worley cells in a
domain warped by whole-period sines; `Mist`, four octaves (4–32 per tile) of tileable value noise.

## Ponds

A [terrain](terrain.md) draws its water layer (`water.png`): one entity per chunk with water
(`TerrainGround.GetChunkWater(cx, cz)`, null when dry), its mesh built by `TerrainWaterMesh`:

- the chunk's render triangles (same diagonal rule) with **any** wet vertex, LOD 0 only;
- vertices at the stored height (the water surface) − `ShoreDrop` (0.02 m; 0.04 m Faceted), so a dry shore vertex's bank
  stands above the water and the shoreline is a clean cut. A dry vertex whose ground is higher than the water beside it takes the water's height, or the water would climb a steep shore; normals up; UV (0.5, 0) (no ribbon-edge foam);
- `Custom0` = (column depth in metres, 0, 0, 0): 0 at dry vertices, so the soft edge fades the shore;
- material `Terrain.WaterMaterial` (none: `TerrainGround.DefaultWaterMaterial`, the [default water](#default-water)); no shadows cast.

They rebuild with their chunk on every height or water edit and are freed when the chunk dries.

## Default water

Rivers and ponds without a material share one `WaterMaterial3D`, so a river runs into a lake without a change. It differs from `new WaterMaterial3D()`, whose ripples repeat every few metres, which shows on a lake that is
seen from a hill:

- `AntiTiling` and `MacroVariation` 0.5, so that nothing repeats and calm and rough patches take turns;
- small wind waves in the normals only (`WaveHeight` 0.06 m, `WaveLength` 5 m, `WaveSpread` 110°), with weaker ripples on them (`NormalStrength` 0.35);
- `RefractionEnabled`, so that the bed shows near the shore and the hills are mirrored, with `ReflectionRipple` 0.35;
- `GlintStrength` 0.1: ripples smaller than a pixel spread the sun's glitter evenly, and a calm river towards the sun was plain white;
- the blue-green of a mountain lake.

It costs more than the plain material: 12 normal lookups instead of 4, 12 waves, and the scene copy. Where that matters give a cheaper material of your own.

## Water queries

`MainframeEngine/Src/Scene/Water/WaterQueries.cs`. The world resource `WaterQueries` knows the rivers, seas
and wet terrains of its world; a body of water of a game's own calls `Register` and `Unregister`.

```csharp
public interface IWaterBody3D { Aabb WaterBounds { get; } bool TrySample(Vector3 position, out WaterSample sample); }
public readonly record struct WaterSample(float SurfaceHeight, float ColumnDepth, Vector3 Flow);

var water = world.Resource<WaterQueries>(); // in a system: Res<WaterQueries>
water.TrySample(p, out var sample);  // false when dry; the highest surface wins where bodies overlap
water.WaterDepthAt(p);               // bed-to-surface column, 0 when dry
water.SurfaceHeightAt(p);            // NaN when dry
water.FlowAt(p);                     // m/s, zero when dry or still
water.ImmersionAt(p);                // surface − p.Y; ≤ 0 above the water, 0 when dry
water.IsUnderwater(p, margin: 0.05f);
WaterQueries.WadeSpeedScale(immersion, start: 0.3f, full: 1.2f, minScale: 0.4f); // smoothstep 1 → 0.4
```

- A river sample is **inside** when the point lies between two section lines (each perpendicular to its section's
  tangent) and within the interpolated half width of the interpolated centreline, so bends have no gaps. Column depth
  and flow follow the ribbon's lateral profile.
- A **terrain** sample is over a wet point of the map: surface = `HeightAt + WaterDepthAt`, column = `WaterDepthAt`, no
  flow. Its `WaterBounds` cover the wet vertices (± one quad) and are empty for a dry map, recomputed on water edits.
- Inside a [`Surf`](surf.md#what-systems-know-of-it) it is the simulated water, about a frame old.
- Bodies are skipped by their `WaterBounds` in XZ first. Main thread only; no query allocates (tested).

A character slows while wading and drifts with the flow:

```csharp
[System(Schedule.FixedUpdate)]
private static void Wade(ref Walk walk, in LocalTransform place, Res<WaterQueries> water)
{
    var scale = WaterQueries.WadeSpeedScale(water.Value.ImmersionAt(place.Translation));
    walk.Velocity = walk.Wish * (WalkSpeed * scale) + water.Value.FlowAt(place.Translation) * FlowPush; // FlowPush ≈ 0.3
}
```

## Floating

A dynamic body with a `Floating3D` floats in all of that water: water lifts it, slows it down and takes it along ([`Floaters`](../../MainframeEngine/Src/Scene/Water/Entities/Floaters.cs), `Buoyancy`).

```csharp
var trunk = world.Spawn(place, new Body3D(mass: 1400f), new Collider3D(cylinder), new BodyVelocity3D());
world.Add(trunk, new Floating3D(from: new Vector3(0f, -4f, 0f), to: new Vector3(0f, 4f, 0f), radius: 0.3f));

[System]
private static void Splash(EventReader<WaterEntered> entered, Commands commands)
{
    foreach (ref readonly var one in entered.Span)
        commands.Spawn(new LocalTransform(one.Position), new ParticleEmitter3D(spray) { AmountRatio = MathF.Min(one.Impulse / 6000f, 1f) });
}
```

- **Shape.** To the water a body is a log from `From` to `To`, both in the entity, or a ball when they are the same place. Its collider may be anything. Its centre of mass counts as the middle of the log.
- **Heavy or light.** `Body3D.Mass` decides: water carries 1,000 kg for each m³ of the log. A trunk of 560 kg/m³ lies with 56 % of itself under water.
- **`Drag`** is 1 for something smooth. A tree with its crown takes more, from about 4.
- **`Submerged`** is the share that was under water in the last step.
- **`WaterEntered`** is sent when a body that was dry falls in faster than 1 m/s, with the place, the speed and the `Impulse` for the size of the splash. The engine draws no spray by itself: `Examples/Beach/Beach/Src/Driftwood.cs` has one.
- **It pushes the water** of a [`Surf`](surf.md#what-floats-in-it): waves run away from it and foam stays behind. A river, a pond and the open ocean do not notice.
- **Sleep.** A body that has come to rest sleeps, and wakes when the water rises, falls or pulls at it.
- An entity with a `Parent` does not float; its parent may.

## Open ocean

For waves that break and run up a beach there is [`Surf`](surf.md), which simulates a square of water that the ocean [draws](surf.md#in-an-ocean).

G8c.10–G8c.11, [ADR 0298](../../memory/decisions/0298-open-ocean-gerstner-waves.md), asked for by
[#258](https://github.com/Mainframe-Games/mainframe-engine/issues/258) (Walkaway's strategy camera, 70 m to 2300 m). A sea
is `WaterMaterial3D` with the exports below, on a plain plane (G8c.10) or on an `Ocean` (G8c.11). Every new export
defaults off. While all of `WaveHeight`, `AntiTiling`, `MacroVariation` and `SurfFoamDepth` are off (`waterOcean()` is
false), the shaders take their old paths, so rivers, ponds and falls render as before (their goldens did not move).

**Why.** Before this, the ripples were one normal map at two scales, each repeating once per `NormalScaleNear` /
`NormalScaleFar`, with nothing fading a layer out with distance. At 50° FOV and 1080p, straight down, the 11 m layer
showed 10 repeats across from 70 m and the 90 m layer a 42 × 75 grid from 2300 m; the plane did not move; shore foam
was a 0.15 m pond band whose texture threshold vanished once the foam texture was mip-averaged; and a `PlaneMesh`'s
UV.u put river-bank foam strips along a 40 km plane's X edges.

```csharp
// G8c.10: Walkaway's existing 40 km plane.
var sea = new WaterMaterial3D
{
    RefractionEnabled = true, WaveHeight = 1.5f, AntiTiling = true, MacroVariation = 0.35f,
    SurfFoamDepth = 1.2f, RibbonEdgeFoam = false,
};

// G8c.11: a camera-centred grid with the waves displaced; without a material, OceanSurface.DefaultMaterial.
world.Spawn(new LocalTransform(new Vector3(0f, seaLevel, 0f)), new Ocean());
float h = world.Resource<WaterQueries>().SurfaceHeightAt(boat);
```

### Ocean exports

| Group | Export (default; `OceanSurface.DefaultMaterial`) | Meaning |
|---|---|---|
| Waves | `WaveHeight` (0; 1.5 m) | significant wave height Hs (4 × the height's standard deviation); 0 = no waves |
| Waves | `WaveLength` (60 m) | the longest of the 12 waves; each next one is 0.72 × as long (60 m down to 1.6 m) |
| Waves | `WaveChoppiness` (0.6) | Gerstner steepness of the sum, 0 round to 1 sharp (never looping) |
| Waves | `WaveSpread` (60°) | spread of the wave directions around `SceneEnvironment.WindDirection` |
| Waves | `WindResponse` (0) | 0: the wind sets the direction only; 1: height × `WindStrength` |
| Waves | `WaveDisplacement` (off; on) | displace the vertices too (`Water.vk.vert`), meant for the grid of an `Ocean` |
| Surface | `AntiTiling` (off; on) | hex-tile both ripple layers |
| Surface | `MacroVariation` (0; 0.35) | ± fraction of ripple (340 m noise) and wave (1.9 km noise) strength |
| Foam | `SurfFoamDepth` (0; 1.2 m) | column under which surf bands run toward the shore; 0 = none |
| Foam | `SurfPeriod` (8 s) | seconds between bands, rounded to a whole divisor of the clock's hour; 0 = the longest wave's period |
| Foam | `SurfBands` (3) | bands across the surf depth |
| Foam | `RibbonEdgeFoam` (on; off) | the UV.u bank band (rivers want it; a `PlaneMesh`'s u runs across its whole width) |

**Packing.** The values fill the material block's foliage slots, which water never used: foliage0 = wave height,
length, choppiness, spread (radians); foliage1 = wind response, macro variation, anti-tiling, displacement; foliage2 =
surf depth, surf period, surf bands, 1 without ribbon-edge foam. The UBO did not grow; `pbr.w` and foliage3 are free.

### Waves

`include/ocean_waves.slang` (`oceanWaves`) and its CPU replica `OceanWaves` (`Src/Scene/Water/OceanWaves.cs`,
the same tables; `OceanWavesTests` parses the shader to check them). Wave i has wavelength λᵢ = `WaveLength` × 0.72ⁱ,
direction the wind's XZ turned by `WaveSpread` / 2 × a fixed table value in −1…1, a fixed phase, and the deep-water
speed ω = √(g k) rounded to a whole number of turns per 3600 s, the wrap of the shader clock (`SceneTree.ShaderTime`),
so the waves do not jump at the wrap. Amplitudes aᵢ ∝ λᵢ (the same steepness s = kᵢaᵢ for every wave), scaled so
Hs = `WaveHeight` × lerp(1, `WindStrength`, `WindResponse`) × the macro variation. Finch's steepness Qᵢ =
`WaveChoppiness` / (12 s) sharpens crests without loops.

- **Normals, every distance** (both water fragment shaders, through `waterSurface` in `include/water.slang`): the
  analytic Gerstner normal, each wave weighted by `smoothstep(2f, 4f, λᵢ)` with f the pixel footprint in metres (from
  the world XZ derivatives). The ripple layers are tangent to it. No texture is read: the fragment stage's image count
  is unchanged.
- **Lost slope is roughness** (Toksvig): the faded waves' slope variance, Σ (1 − wᵢ²) s² / 2, and the ripple layers'
  (`kRippleVariance` 0.04, the built-in map's RMS slope², times what the mips average away once a layer's ripples fall
  under 4 pixels) are added to α². From 2300 m the sun's highlight is a wide, dim streak, not a mirror.
- **Displacement** (`WaveDisplacement`, `Water.vk.vert`): the same sum moves the world position. Each wave fades by
  `smoothstep(4f, 8f, λᵢ)` with the vertex's pixel footprint, and by `smoothstep(2c, 4c, λᵢ)` with c the instance's
  cell size (a patch's scale), so the grid never undersamples a wave. The rest position's XZ is a new
  varying (`outBase`): normals and ripples are evaluated there and ride the waves. Water stays out of the depth prepass
  and the velocity buffer; its TAA reactivity (ADR 0166) already keeps moving water from smearing.

### Ripples, macro variation, foam and surf

- **Hex-tiling** (`AntiTiling`): the terrain splat's hex-tiling (Mikkelsen 2022) moved to `include/hex_tiling.slang`,
  shared by `TerrainSplat.vk.frag` (its goldens unchanged) and the water's two ripple layers: 12 normal-map taps instead
  of 4. On the ocean path each ripple layer fades out as its repeat falls under 8 pixels and is then not sampled.
- **Macro variation:** value noise at 340 m scales the near/far ripple balance, and at 1.9 km the wave height, by
  1 ± `MacroVariation`.
- **Foam that holds with distance** (ocean path only, question 8): each flow sample's foam is thresholded on its own,
  then the threshold blends to its expected coverage for the mask, `kFoamCoverage` (a 16-entry table of the built-in
  foam texture's histogram, `WaterTextures.FoamCoverage`, checked by `WaterTexturesTests`), by
  `smoothstep(0, 1, log2 texels per pixel)`: full coverage from 2 texels per pixel. Foam over the same mask covers the same share of the surface from 5 m and
  from 2300 m.
- **Surf bands** (`SurfFoamDepth > 0`): over columns shallower than `SurfFoamDepth`, `b = frac(column / depth × bands +
  t / period)`; a narrow band of b adds to the foam mask, faded by `1 − column / depth`. Lines of constant b move toward
  shallower water, so bands run up the beach and over the reef. With `RefractionEnabled` the column is the scene depth's
  (a plain plane gets surf); without it, `Custom0.x`.
- **Surf distance:** the column comes from the scene copy's level-0 depth in fp32 ([Scene textures](#scene-textures)).
  The chain's fp16 alpha alone stepped 0.25 m at 260 m and 2 m at 2300 m, coarser than a 1.2 m surf column, and the
  surf vanished beyond about 200 m. Far away a pixel spans several bands (a band is about 1 m wide, 5 to 8 m apart on
  the test reef, and a pixel 8 m from 2300 m at 480 × 270): once the band phase changes by more than 0.1 across a
  pixel (`ddx`/`ddy` of `column / depth × bands`), 16 stratified phases across it (a whole period at most) are
  averaged, each one's foam rather than its mask, since the coverage curve is not linear. Unfiltered, the surf aliased
  into the few pixels whose centres fell on a band. The reef's surf brightens the sea as much at 2300 m as at 70 m
  (within ±25 %, `ocean-surf`).

### The grid of an `Ocean`

An `Ocean` component, whose grid and queries are `OceanSurface` (`Src/Scene/Water/OceanSurface.cs`):

| Field (default) | Meaning |
|---|---|
| `Material` (none) | none: `OceanSurface.DefaultMaterial`, shared (the ocean column above, refraction on) |
| `BaseSpacing` (0.25 m) | vertex spacing of the finest level |
| `PatchQuads` (32) | a level's ring is 4 × this cells a side (128) around a hole of half that |
| `Extent` (20 km) | levels are added until a ring reaches it (12 at the defaults, about 300k triangles) |
| `FallbackDepth` (50 m) | `Custom0.x` of every vertex, and the queries' column |
| `LodBias` (1) | scales which levels are skipped below the camera (0: none) |

- **Grid:** a geometry clipmap. Level L has cells of `BaseSpacing` × 2ᴸ and is snapped to twice its spacing around
  the camera, so the finer level sits in its hole at one of four one-cell offsets. The grid is five
  meshes: a full patch (the first drawn level) and four ring variants, each drawn as instances of one `MultiMesh` by an
  attached entity that is never saved. `OceanSurface.Update` (once a frame) rewrites only the
  instance transforms that moved and hides a variant no level uses (0 B per frame, tested).
- **Seams:** no skirts. Each level morphs into the next towards its outer edge, as Crest's `lodAlpha` does: a patch
  vertex's normal is (0, 1 + w, 0), w rising from 0 a little past the hole's edge (half the ring's half size + 2
  cells) to 1 at the outer edge, and the water vertex shader filters the waves at `length(normal)` cells (clamped to
  1–2; unit normals, every other mesh, are unchanged). The outer edge's odd vertices move onto their even neighbour,
  a vertex of the coarser grid. So both sides of a seam are the same vertices displaced by the same waves: no crack
  and no step. Skirts showed through the blended, depth-write-free water as stripes that moved with the camera (#296).
  The grid's outermost edge is open; it lies past `Extent`.
- **Skipping levels:** levels whose cells are under a quarter of a pixel straight below the camera (× `LodBias`) are
  skipped, and the first drawn level is the full patch (two levels skipped at 2300 m).
- **Queries:** `TrySample` answers within ±`Extent` of the grid's centre. `SurfaceHeight` is sea level + the
  unfiltered wave height on `SceneTree.ShaderTime` (the horizontal Gerstner shift inverted by 8 fixed-point steps,
  under 5 mm off); `ColumnDepth` is `FallbackDepth`; `Flow` is zero. A higher body (a lagoon from the terrain's water
  layer) wins. Far away the render drops short waves, a sub-pixel difference.
- **One grid per sea**, following one camera (question 5): other cameras see it centred on that camera.

**`SceneTree.ShaderTime`** (public, read-only, wrapping at `SceneTree.ShaderTimePeriod` = 3600 s) is the clock
`frame.clip.z` carries. `Engine` and `HeadlessHost` advance it before the tree ticks, so a query in a system sees
the time the frame renders with, and servers and clients agree.

**`MultiMeshGpu`:** a multimesh rebuilt with the same instance count rewrites its instance buffer through the upload
queue instead of creating a new one (the grid moves every frame the camera crosses a snap).

### Changes from the proposal (open ocean)

- **Rings, not GPU Gems blocks:** four ring variants and a full patch replace the 12 blocks, fix-ups and L-shaped trim;
  the last level is not stretched to `Extent` (levels are added until a ring reaches it).
- **No skirts (#296):** the first grid hung skirts from every outer and hole edge to hide the cracks between levels,
  but the water is blended without depth writes, so a skirt under a coarser level was drawn through it: a band of
  short streaks at each ring edge from a strategy camera. The levels now morph into each other at their edges (Crest's
  `lodAlpha`; Losasso and Hoppe's geometry clipmaps blend their transition regions the same way), and
  `OceanGridHasNoCracks` sees no red floor without skirts.
- **Vertex fade also by grid cell** (2–4 cells), not only by pixel: a 0.25 m grid cannot carry a 1.6 m wave at a
  grazing angle.
- **`WindResponse` defaults to 0** (question 2), so a new sea is not flat because `WindStrength` is 0.
- **Ripple roughness** uses an analytic lost variance (`kRippleVariance` × the faded share), not the length of the
  mip-averaged normal: the flow phases' blend shortens it on its own.
- **Foam coverage** thresholds each flow sample before blending: thresholding their blend narrowed its spread and lost
  a third of the coverage. The blend to the expected coverage is done by 2 texels per pixel: a first blend from 2 to 16
  texels per pixel under-covered in between (lavapipe's 480 × 270 frames at 5 m: 0.71 of the far coverage).
- **`HeightAt` inverts in 8 steps**, not 3: each step shrinks the error by at most the choppiness, and 3 missed the
  rendered surface by more than the queries test's tolerance.
- **The clock advances before the tick**, not after: the rendered value is the same.
- **Tests measure differently:** the tiling metric high-passes relative to the local mean, with waves off (Gerstner
  waves correlate with themselves), an overhead sun and roughness 0.25 (a wide glint that shows the ripples); the wind
  test uses an overhead sun (the sun's azimuth biased the structure tensor). Coverage with distance is tested on a
  `Custom0` foam plane (5 m vs 2300 m); surf with distance came later, once the copy had an fp32 depth. The reef is a sloped
  ridge with a 0.5 m crest; the cracks scene shows a red floor 40 m down through absorbing water, not a red clear
  colour (the sky covers the clear colour).
- **No GPU pass timing:** the render host has no per-pass GPU zone for water. Frame time instead (MoltenVK, M-series,
  Release, the strategy view at 2300 m, 400 frames): 3840×2160, 14.0 ms with the issue's settings and 24.8 ms with the
  ocean exports (`AntiTiling` and the waves about 4.5 ms each, macro and surf under noise); 1920×1080, 8.4–9.2 ms
  either way (not GPU bound).
- **No `OceanWaves.Sample10k` benchmark** in `baseline.json`: the allocation gate covers queries (0 B), and the
  baseline is recorded on a quiet machine.

## Changes from the proposal (editing)

- No separate `River3DTool` on the viewport-tool API (ADR 0270): rivers join the curve tool, which already edits
  `Curve3D` points with undo, snap and Fit to Ground; width and depth are curve-tool handles rather than G7 handle
  providers (whose undo captures property values, not the curve's points). ADR 0272.
- Width and depth handles show on the selected point only (every point shows its cross-section); Carve, Re-carve,
  Uncarve and Fit to ground are inspector icon buttons together (no overflow menu); the `ripple` icon was already the
  river's.
- `Rivers.LastCarve` (`RiverCarve`) is new: a carve's undo must restore the terrain's carve record and the
  river's `CarveId` as well as the heights.

## Reflections under probes

G8e.6, [ADR 0279](../../memory/decisions/0279-water-sky-reflection-under-probes.md): with a light probe volume
(ADR 0170) the sky water reflects (`waterSkyReflection` in `include/water.slang`, both water shaders) is the sky only where
the probes see it along the reflected ray, widened with roughness as lit surfaces' specular occlusion is, and the probes'
bounce light where they do not. Screen-space reflections still replace it where the ray finds the scene on screen, so
water under a canopy no longer mirrors the bright sky on SSR misses. Without probes nothing changes. Render test:
`water-ssr --count 3` (a roofed pool with a baked volume, SSR off: the water under the roof reflects 0.36 of the open
water's light; 1.0 without the volume, `--count 4`), golden `water-roof-probes_frame0030.png`.

## Not yet

From [future/water.md](../proposals/water.md): pond joins, plunge pools carved below falls and the `Faceted` look (the
palette sheet; Faceted ponds draw with `WaterMaterial3D` for now) (G8c.3); audio (G8c.5); back-face (underwater) shading (G8c.6–8; water writes depth since #486);
`rendering.sceneTextures` (`Off`/`Half`/`Full`; the copy is always full resolution); G8e.6's wet banks (the terrain
splat's fragment stage has no image to spare and its vertices no stream for a wetness value; ADR 0279); particles for
spray (G6.3). Refracted transparent surfaces behind water are not
in the copy (as in Godot). Pond surfaces have no LOD levels. Things that [float](#floating) push only the water of a `Surf`.

The ocean's G8c.12 ([future/water.md](../proposals/water.md#g8c12-later-each-only-when-a-game-asks)): whitecaps,
shallow-water damping, FFT waves, per-view grids. Also not yet: distance-stable foam for rivers and ponds (it would
move their goldens), and an `OceanWaves` benchmark in `baseline.json`.

## Tests

`EntityWaterTests` (answers, curve edits, carving, falls and spray, the grid of the sea, 0 B frames).

`Tests/MainframeEngine.Tests/Water/`: `Curve3DTests` (Bézier values, a quarter circle's length within 0.1 %, clamped
sampling, closest offset, width/depth/tilt interpolation, rotation, a scene round trip, `Changed` on every setter, 0 B
sampling, the committed bake hash), `RiverBuilderTests` (section count, UVs, normals and winding, bank order, the downhill
clamp, speed from slope, `Custom0`, array reuse, lateral sampling), `WaterQueriesTests` (registration, regeneration on curve changes, inside/outside/edge, transforms, bends, overlaps, `WadeSpeedScale`, 0 B
queries). `RiverCarveTests` (the channel and bank profile against the formulas, closed ends, the bed under the surface,
undo and `Uncarve` bit for bit, re-carving equals carving once and equals carving a moved river into the original
ground, the terrain found by position, `FitToTerrain`, carve records through the layer folder),
`TerrainWaterTests` (pond surfaces on wet chunks only, at the stored height − `ShoreDrop`, `Custom0` depths, freed when
dry, the terrain as a water body, empty bounds when dry), `WaterMaterial3DTests` (render state, setters, the parameter
packing, the built-in textures deterministic and tiling).

ADR 0173 (`WaterSceneTests`): the refraction defaults and setters, the push block's size and contents per quality, the
copy's level count, a pipeline slot for every shader set, the caustic and mist textures deterministic and tiling, the
falls' and spray's packing, falls found on a step (jet from lip to foot, speeds and aeration rising, facing downstream,
plunge foam, the ribbon's quads left out) and not on gentle rivers or with `FallSlope` 0, a river with its
falls and spray (following `Spray` and `FallSlope`), deterministic spray cards, `rendering.waterSsr`
round trips. Render ([`WaterSceneTextureTests`](../../Tests/MainframeEngine.RenderTests/WaterSceneTextureTests.cs),
goldens on both drivers): `water-refraction` (a striped bed under a clear pool: frame 10 the bed alone, 20 the pool flat
and unbent, which must show the bed straight behind, 30 rippled and bent, which must move the stripes while the bed
beside the pool stays), `water-ssr` (a red pillar beyond a dark mirror pool: its mirror image is red with SSR and not
without; again under TAA, and in a post-processed sub-viewport with TAA), `water-fall` (a stream over a 4 m cliff: one
fall, its jet and spray, refracting water with caustics), `water-underwater` (#486: yellow bubbles from a blended
`ParticleEmitter3D`, a glass box that sorts after the water and an opaque box, all 0.6 m under a clear pool, show through
it; pixel checks, golden, and the same probes with the water hidden), 0 B per frame with TAA for `water-refraction`
(orbiting) and `water-fall`.

Render ([`WaterRenderTests`](../../Tests/MainframeEngine.RenderTests/WaterRenderTests.cs), scene `water`): a 64 m
terrain with a fitted and carved stream, a pond from the water layer and a pillar shadowing the stream, procedural sky
for ambient and reflections, the sun ahead (glints); golden at frame 30 (fixed step, so a fixed flow phase), self-checks
(carve record, water at the centre, bed under the surface, the pond's surface height and node, the material), and a 0 B
allocation gate while the camera orbits.

Ocean (ADR 0298): `OceanWavesTests` (Hs within 10 % over 10,000 points and 60 s, seamless across the clock's wrap,
directions follow the wind, the tables equal the shader's, whole turns per hour and no looping crests, `HeightAt`
within 5 mm over 400 points, clock periods dividing the hour, `SceneTree.ShaderTime` advancing and wrapping),
`OceanTests` (every level drawn once under a low camera, two skipped at 2300 m, levels nesting without gaps or
overlaps, a patch's hole, no skirts and its outer edge equal to the coarser level's hole edge, the grid not saved, wave-height queries, 0 B while the camera flies and
zooms), `WaterMaterial3DTests` (ocean exports off by default and round-tripping, their packing, the foam-coverage table
equal to the texture's and the shader's). Render ([`OceanRenderTests`](../../Tests/MainframeEngine.RenderTests/OceanRenderTests.cs),
host scenes `ocean-*`; an island with a beach, a lagoon and a reef, a 40 km plane or an `Ocean`): goldens of the
strategy view at 70 m, 260 m and 2300 m (`ocean`) and of the waves of an `Ocean` (`ocean-waves`); no ripple repeat
straight down at all three heights (autocorrelation under 0.2) while today's look scores above 0.5 (`ocean-tiling`,
`ocean-tiling-today`); crests turning 90° ± 15° with the wind; a calm sea with `WindResponse` 1 and no wind equal to
one without waves; surf on the beach and reef and none in the lagoon at 70 m, and the reef's surf brightening the sea
at 2300 m within ±25 % of that at 70 m (`ocean-surf`: straight above the reef, the mean over ten band phases at 70 m
and ten sub-pixel camera offsets at 2300 m; 0 with the fp16 depth, −33 % to +78 % with unfiltered bands); foam
coverage within ±25 % from 5 m and
2300 m; no edge bands with `RibbonEdgeFoam` off; queries matching the rendered surface; no cracks over 120 frames of
flight; an `Ocean` without displacement from 300 m pitched 25° down equal to a flat plane with the same material under
a held clock (`ocean-seams`: under 0.1 % of the pixels differ by more than 4, 2.9 % with the skirts of #296); 0 B per frame while flying and zooming (after one fly cycle uploads every variant); no validation warnings
through a resize. The existing water and terrain goldens did not move. The `ocean` goldens were re-recorded when the
copy's level-0 depth became fp32: continuous bands at 70 m, no depth-step rows in the lagoon at 260 m and no stepped
rungs over the reef at 2300 m (the band filter moves them by a pixel or two); the other water goldens did not move.

## Related

[Physics](../physics/physics.md) · [Materials & meshes](../rendering/materials-and-meshes.md) · [Forest](https://github.com/Mainframe-Games/mainframe-engine-showcase/blob/main/docs/tools/forest.md) ·
[future/water.md](../proposals/water.md) · [ADR 0149](../../memory/decisions/0149-terrain-trees-water-engine-features.md) ·
[ADR 0155](../../memory/decisions/0155-curve3d-river3d-forest-project.md) ·
[ADR 0159](../../memory/decisions/0159-watermaterial3d-and-stream-carving.md) ·
[ADR 0173](../../memory/decisions/0173-water-scene-copy-refraction-ssr-falls.md) ·
[ADR 0298](../../memory/decisions/0298-open-ocean-gerstner-waves.md) · [Post-processing](../rendering/post-processing.md)
