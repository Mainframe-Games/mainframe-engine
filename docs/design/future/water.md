# Proposal: Water (ponds and lakes, River3D streams, WaterMaterial3D)

**Milestone:** [World building](../../milestones.md#world-building-) (G8c) · **Status:** ⬜ planned ·
**Depends on:** [Terrain](terrain.md) (G8a: `Terrain3D`, the water layer, the edit API, `MeshSurface.Custom0`,
`IEditorViewportTool`), [Rendering features](../rendering-features.md) (G6.1 PBR and G6.2 IBL for `WaterMaterial3D`;
G6.3 particles for spray; G6.6's depth prepass), [Shaders](../shaders.md)
([ADR 0144](../../../memory/decisions/0144-slang-shader-language.md)) · **Related:**
[Procedural trees](../procedural-trees.md) (G8b: the shared wind), [Forest showcase](https://github.com/Mainframe-Games/mainframe-engine-showcase/blob/main/docs/design/forest.md) (G8d: streams,
fog), [Editor viewport tools](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#viewport-tools) (G7: handle style), [Mobile core](mobile.md) (TBDR rules),
[Audio](../audio.md), [ADR 0149](../../../memory/decisions/0149-terrain-trees-water-engine-features.md) · **Open ocean:**
[draft](#open-ocean) (#258)

## Problem

The engine has no water: no water surface or material, no flowing water and no way to ask "is this point in water?".
What a water feature would build on is partial:

- **No curves.** A search of `MainframeEngine/` and `MainframeEngine.Editor/` for `Curve3D`, `Path3D` and
  `PathFollow3D` finds nothing, and there is no 1D `Curve` either (G6.3 plans one for particle scale).
- **Transparency is one blended list.** `AlphaMode.Blend` is "drawn back to front after the opaque pass, no depth
  writes, casts no shadow" (`MainframeEngine/Src/Rendering/Resources/Material.cs:9-19`, `:107-119`). The mesh renderer
  sorts blended surfaces by depth (`MainframeEngine/Src/Rendering/Meshes/MeshRenderer.cs:646-647`) and draws them
  last (`:731-732`, `MainframeEngine/Src/Servers/RenderServer.cs:475-497`). A translucent sheet is the best water this
  allows.
- **Built-in 3D materials only.** The shader sets are `MeshLit`, `MeshObjectId` and `MeshOutline`
  (`MainframeEngine/Src/Rendering/Meshes/PipelineStateCache.cs:6-16`). There is no 3D `ShaderMaterial`; new looks are
  built-in materials (the ADR 0132 pattern, restated by ADR 0149).
- **Nothing to sample behind a surface.** The scene pass clears depth and discards it (`Clear/DontCare`,
  [Vulkan renderer → render passes](../vulkan-renderer.md#render-passes)). The frame is `PrepareFrame`, `BeginFrame`,
  shadows, offscreen, one scene pass (`MainframeEngine/Src/Core/Engine.cs:511-541`). No pass leaves scene depth or a
  copy of the scene colour for a later draw. `RenderTarget` can keep a sampleable depth
  (`MainframeEngine/Src/Rendering/Vulkan/RenderTarget.cs:24-29`), but only `SubViewport` uses it. Refraction, depth
  colour, soft shorelines and foam need one or both.
- **The sky does not reflect.** Sky images are 8-bit with one mip ([sky.md](../sky.md#gpu-resources)); IBL arrives
  with G6.2.
- **Shader inputs.** The frame set carries time (`frame.clip.z`) and a `linearizeDepth` helper
  (`MainframeEngine/Assets/Shaders/include/frame.slang:17`, `:23`). The vertex is a fixed 32 B
  (`MainframeEngine/Src/Rendering/Meshes/MeshVertex.cs:13`), so per-vertex water data waits for G8a's optional
  `MeshSurface.Custom0` stream.
- **Gameplay and audio.** `CharacterBody3D.Velocity` (`MainframeEngine/Src/Physics/3D/CharacterBody3D.cs:40`) and
  `AudioPlayer3D` (`MainframeEngine/Src/Audio/Nodes/AudioPlayer3D.cs:17`, a point source) exist, and the audio server
  exposes the listener (`MainframeEngine/Src/Audio/AudioServer.cs:242`). Nothing slows a character in water or places
  a sound along a stream.

Painted ponds were first designed for a low-poly game built on the engine, modelled on
[TerraBrush](https://github.com/spimort/TerraBrush) (MIT): a water depth layer lowers the terrain bottom while the
surface stays at the painted height. G8a upstreams the layer. This proposal defines what it means and how it renders in
both terrain profiles, then adds flowing water and a water material.

## Goals

- **Ponds and lakes** from the terrain's water layer (`water.png`, `WaterDepthAt`) with per-chunk water meshes: a
  flat translucent palette sheet for the Faceted profile on today's renderer, `WaterMaterial3D` for Realistic.
- **`River3D`:** a spline stream with a minimal `Curve3D` resource. It generates a ribbon, carves its bed as one
  undoable terrain edit, derives flow speed from slope, forms small falls, ends cleanly in a pond, and has a gizmo.
- **`WaterMaterial3D`:** a built-in Slang material: flow-advected normals, absorption and scattering, refraction,
  Fresnel, sky/IBL reflection with optional SSR, foam, sun specular, optional caustics, soft edges.
- **`SceneTextures`:** a depth prepass (shared with G6.6 SSAO) and a mipmapped copy of the opaque colour, with costs,
  a mobile story and a defined fallback.
- **Queries:** `WaterDepthAt`, `SurfaceHeightAt` and `FlowAt` over every water body; wading and underwater helpers.
- **Audio:** a stream sound that follows the river's nearest point, plus falls loops, at 0 B per frame.
- Per-frame code allocates nothing; frames without visible water are bit-identical to today's.

## Non-goals

- Oceans, FFT or Gerstner waves, vertex displacement, tessellation, shallow-water simulation. [Open ocean](#open-ocean)
  (G8c.10–G8c.12, a draft) proposes waves for one sea body.
- Interactive ripples (TerraBrush's ripple buffer), wakes, a splash system (games spawn particles).
- Swimming, drowning, an engine buoyancy node ([decisions](#decisions)).
- Underwater rendering beyond detection; planar reflections, reflection probes, refraction of transparent surfaces.
- Compute shaders (the engine has none; everything here is raster passes).
- Painted flow on lakes in the core steps (the layer reserves channels for it).

## Design

| Piece | Kind | Ships in | Renders with |
|---|---|---|---|
| Pond and lake meshes | internal `MeshInstance3D` per terrain chunk with water | G8c.1 | Faceted: `StandardMaterial3D` (Blend); Realistic: `WaterMaterial3D` |
| `Curve3D` | resource | G8c.2 | — |
| `River3D` | node, `IWaterBody3D` | G8c.3–G8c.5 | Faceted: the palette sheet, flat-shaded; Realistic: `WaterMaterial3D` |
| `SceneTextures` | per-view render resources | G8c.6 | — |
| `WaterMaterial3D` | built-in material, `ShaderSetId.Water` | G8c.7–G8c.8 | — |
| `WaterQueries` | `World3D.Water` | G8c.1, G8c.3 | — |

### Ponds and lakes from the terrain water layer

**The model** is the contract G8a and G8c share. `water.png` is RGBA8 with one texel per height vertex: R is the depth
fraction `d` (0 dry … 255 = `MaxWaterDepth`), G and B are reserved for painted flow (TerraBrush keeps flow there), A is
reserved. At a height vertex with heightmap value `h`:

| Quantity | Value |
|---|---|
| Terrain bottom (rendered, collided, `HeightAt`, `NormalAt`, `Raycast`) | `h − d × MaxWaterDepth` |
| Water surface | `h` (the mesh sits `ShoreDrop` lower, below) |
| `Terrain3D.WaterDepthAt` | `d × MaxWaterDepth`, interpolated on the same render triangle as `HeightAt` |

Both terms are linear on the same triangle, so `HeightAt + WaterDepthAt` is the water surface everywhere, exactly. G8a
applies the lowering once, in its chunk mesh builder, collision faces and queries, so they cannot disagree. A pond is
flat only where `h` is flat: G8a's Water mode has a **Level** option (on by default) that moves `h` toward a picked
level while it paints depth, so a pond painted into a dip fills to the brim. `MaxWaterDepth` and its default live in
`TerrainData`'s water settings (G8a).

**The water mesh.** `Terrain3D` keeps one internal, unowned, unsaved `MeshInstance3D` per chunk that has water, rebuilt
on every change that touches that chunk's `Water` or `Height` layer.

- Triangles: the chunk's render triangles (same diagonal rule) where **any** vertex has `d > 0`.
- Vertices at `h − ShoreDrop`. At a dry shore vertex the bank is at `h` and the water just below it, so the shoreline
  is a clean cut with no z-fighting. `ShoreDrop` is 0.05 m (Faceted) and 0.02 m (Realistic, where soft edges hide it).
- `Custom0` per vertex (G8a's stream): `x` column depth in metres, `yz` flow in m/s (0 until painted flow exists),
  `w` foam. `WaterMaterial3D` reads `x` when `SceneTextures` is off.
- **Faceted:** unshared vertices, so each triangle keeps its flat normal. One shared `StandardMaterial3D` with
  `Transparency = AlphaMode.Blend`, the palette's `water` swatch at `WaterAlpha` 0.65, a strong specular, back faces
  culled. No new shader. The bed is painted with the terrain's surface paint and reads as shallow water through it.
- **Realistic:** shared vertices (smooth normals) and `WaterMaterial3D`.
- `TerrainData`'s water settings gain `WaterMaterial` (`Material?`; null picks the profile default).
- Cost: one triangle per wet terrain triangle; a 64 × 64 m lake at 0.5 m spacing is 32k triangles in a few chunk draws.
  If G8a's Realistic chunks have LOD levels, the water mesh is built per level the same way.

Scatter (G8a) skips `WaterDepthAt > 0`; to skip river channels too it tests the world query
([gameplay queries](#gameplay-queries)).

### `Curve3D`

A resource with Godot's `Curve3D` API subset plus two per-point values Godot does not have, `Width` and `Depth`. Points
are cubic Bézier anchors; `in` and `out` are control offsets relative to the point, as in Godot.

```csharp
public sealed class Curve3D : Resource                        // new, MainframeEngine/Src/Resources/Curve3D.cs
{
    [Export] public float BakeInterval { get; set; } = 0.2f;  // Godot's bake_interval (metres)
    public int PointCount { get; }
    public void AddPoint(Vector3 position, Vector3 @in = default, Vector3 @out = default, int index = -1);
    public void RemovePoint(int index);
    public void ClearPoints();
    // Get/SetPointPosition, Get/SetPointIn, Get/SetPointOut, Get/SetPointTilt (Godot),
    // Get/SetPointWidth (default 1) and Get/SetPointDepth (default 0) (extensions)
    public Vector3 Sample(int index, float t);                // Bézier on one segment
    public float GetBakedLength();
    public ReadOnlySpan<Vector3> GetBakedPoints();
    public Vector3 SampleBaked(float offset, bool cubic = false);
    public Transform3D SampleBakedWithRotation(float offset, bool cubic = false, bool applyTilt = false);
    public float SampleBakedWidth(float offset);              // extension
    public float SampleBakedDepth(float offset);              // extension
    public float GetClosestOffset(Vector3 toPoint);
    public Vector3 GetClosestPoint(Vector3 toPoint);
}
```

- **Storage:** one internal `[Export] float[] Points`, 12 floats per point (position, in, out, tilt, width, depth): a
  compact JSON array, in the style ADR 0011 uses for mesh arrays. Setters call `Touch()`, which raises
  `Resource.Changed` (`MainframeEngine/Src/Resources/Resource.cs:45`).
- **Baking** is lazy (a dirty flag) and follows Godot: segments subdivide until the chord error is under the interval,
  then resample at equal arc length with cumulative distances. Tilt, width and depth interpolate with smoothstep between
  anchors. Baked arrays grow only when the point count grows.
- **Sampling** is a binary search over the distances; `GetClosestOffset` projects onto each baked segment. Neither
  allocates. Godot's up vectors are left out ([decision 8](#decisions)).
- **Determinism:** baking uses only `+ − × ÷` and `MathF.Sqrt`, which IEEE 754 rounds correctly and the .NET JIT never
  contracts into FMAs, so a curve bakes to the same bits on x64 and arm64. The carve relies on this.

### `River3D`

```csharp
[EditorIcon("ripple", Family = EditorIconFamily.Space3D)]     // Tabler "ripple", added to the icon atlas
public class River3D : Node3D, IWaterBody3D                   // new
{
    [Export] public Curve3D? Curve { get; set; }              // anchor Y = water surface height
    [Export] public Material? Material { get; set; }          // null: WaterMaterial3D, or the Faceted terrain's sheet
    [Export] public bool Faceted { get; set; }                // flat-shaded ribbon
    // Shape, Flow, Carve and Sound groups: see the table below
    [Export] public string CarveId { get; set; } = "";        // set by the first carve; names its record
    public bool CarveTerrain();                               // false when no Terrain3D lies under the river
    public bool Recarve();                                    // restore the last carve's heights, then carve again
    public bool Uncarve();
    [Signal] public event Action? Regenerated;
}
```

| Group | Exports (defaults) |
|---|---|
| Shape | `SectionLength` 1 m, `CrossSegments` 4, `UvLength` 4 m (flow per UV.v repeat), `EnforceDownhill` on |
| Flow | `MinSpeed` 0.3 m/s, `MaxSpeed` 4 m/s, `SpeedPerSqrtSlope` 6, `SlopeWindow` 6 m, `FallSlope` 1, `FallMinHeight` 0.3 m, `PlungeDepth` 0.4 m |
| Carve | `BankWidth` 2 m, `ShoreLift` 0.05 m |
| Sound | `StreamSound`, `StreamVolumeDb` −6, `FallsSound`, `FallsVolumeDb` −3, `Bus` (master), `MaxFallSounds` 4 |

The river regenerates when the curve raises `Changed` or a Shape or Flow export changes, in the editor and in games;
nothing is generated per frame. Generation is plain C# in `RiverBuilder` (internal, testable without a GPU) and reuses
its arrays while the section count does not grow. Its internal, unowned, unsaved children are one `MeshInstance3D`
(the ribbon), a `GpuParticles3D` per falls (G6.3) and the `AudioPlayer3D`s.

#### Ribbon mesh

1. Bake the curve. With `EnforceDownhill`, clamp the baked surface heights so they never rise along the flow
   (`y[i] = min(y[i], y[i−1])`); the curve itself is not changed.
2. Place cross-sections every `SectionLength` of arc length, plus one at each falls lip and base.
3. Each section has a horizontal right vector `normalize(tz, 0, −tx)` from the tangent (the previous one where the
   tangent is vertical) and `CrossSegments + 1` vertices across the width at the surface height, at `x` from −1 to 1.
4. Vertex data: normal up (or flat per triangle when `Faceted`); **UV.u = 0 … 1 across** (left to right bank) and
   **UV.v = arc length / `UvLength` along the flow**; `Custom0` = column depth `depth(s) × (1 − x²)`, flow (tangent XZ
   × `speed(s)` × `(1 − 0.6x²)`, slower at the banks) and foam.
5. One `ArrayMesh` surface. A 500 m stream at the defaults is 501 sections × 5 vertices.

`WaterMaterial3D` samples its normal map in world XZ, not ribbon UV, so a river and the pond it feeds tile alike. The
ribbon UV drives foam streaks and the falls sheet.

#### Flow speed from slope

On the clamped heights, `slope(s) = (y(s − W/2) − y(s + W/2)) / W` with `W = SlopeWindow`, then
`speed(s) = clamp(MinSpeed + SpeedPerSqrtSlope × √slope, MinSpeed, MaxSpeed)`. The square root follows Manning's
open-channel formula (speed grows with the square root of the slope) without asking for roughness coefficients. A 1 %
slope flows at about 0.9 m/s, a 10 % slope at about 2.2 m/s. Above 2 m/s foam ramps in (`w` up to 0.6) as rapids.

#### Falls

A falls is a run of the clamped profile whose drop per horizontal metre exceeds `FallSlope`, with a total drop of at
least `FallMinHeight`. The ribbon replaces the run with a level surface to the **lip**, a **jet** (a vertical section
along `x = v·t`, `y = −½·g·t²` from the lip speed `v`, compressed horizontally if it would land past the base, sections
every 0.25 m, foam 1, double-sided) and a **plunge** (foam fading over one river width; the carve deepens the bed).
Spray is a `GpuParticles3D` at the base (white blended billboards, `Amount = clamp(8 × drop × width, 8, 64)`), so it
arrives with G6.3; without it the falls still render.

#### Carving the terrain bed

`CarveTerrain()` writes the channel through G8a's edit API as **one** edit, `TerrainEdit.Begin(TerrainLayers.Height)`
… `End()`, which rebuilds collision for the touched chunks. The editor wraps it in one `TerrainEditAction` (G8a), so
Undo restores the heights bit for bit. Games may call it at run time for procedural levels.

For every height vertex inside the river's bounds (expanded by the widest half width plus `BankWidth`), in row-major
order:

1. Find the nearest baked segment through the river's grid: arc offset `s`, signed lateral distance `r`, and the
   interpolated half width `hw`, depth `D` and clamped surface height `y`.
2. **Channel** (`|r| ≤ hw`, `x = |r| / hw`): `h = y + ShoreLift − (D + ShoreLift) × (1 − x²)`. The bed meets the
   surface just inside the ribbon's edge (at about 96 % of the half width for `D` = 0.6 m): a clean shoreline cut, as
   `ShoreDrop` gives ponds.
3. **Bank** (`hw < |r| ≤ hw + BankWidth`): `h = lerp(y + ShoreLift, original, smoothstep((|r| − hw) / BankWidth))`,
   raising low ground and cutting through high ground.
4. **Plunge pools:** within `hw` of a falls base, `h −= PlungeDepth × (1 − (d / hw)²)`.

**Carve records.** Carving current heights again would stack a second channel on the first. The first carve therefore
stores the original heights of the touched rectangle as `<scene>_terrain/carve_<CarveId>.png` (R16, rectangle and range
in a `.mfmeta` sidecar), written by the terrain's `SaveExternalData` hook (G8a). `Recarve()` restores the rectangle and
carves the current curve into a new record; `Uncarve()` only restores. Each is one edit. Sculpting inside an old channel
is lost on re-carve, and the inspector says so.

**Determinism.** The carve is a pure function of the baked curve, the settings and the original heights, with correctly
rounded operations, a fixed loop order and no parallel reduction: the same bits on every OS and CPU (tested).

#### Joining a pond

The ribbon stops at the first section whose centre lies over another water body (the world query, so a pond, lake or
another `River3D` works). Bisection along `s` finds the crossing; the last section goes there at that body's surface
height. Flow tapers to 0 over the last 3 m and a light foam band (`w` 0.2) hides the seam. Both surfaces use world-XZ
normals with zero flow at the joint, so the ripples line up. If the clamped river arrives below the pond surface, the
inspector warns ("the river ends 0.3 m below the pond").

#### Editor

![River3D editing in the viewport: control points, tangent, width and depth handles, a falls and the pond join, with the River3D inspector](../../images/water-river-gizmo.svg)

`River3DTool` implements G8a's `IEditorViewportTool` and is active while one `River3D` is selected:

- **Control points** (circles) drag on the terrain with snapping on (to `HeightAt − 0.3 m`, so the carve makes a
  channel); Alt+drag moves vertically. **Add** (or Ctrl+click) appends a point, **Insert** splits the nearest segment,
  Delete removes the selected point. Toolbar actions are icon buttons with tooltips.
- **Tangent handles** (diamonds) of the selected point, symmetric unless Shift is held, as in Godot's Path3D editor.
- **Width handles** (squares at both banks, symmetric) and a **depth handle** below the point, in G7's handle style
  with its drag label ("Width 3.20 m").
- **Carve** and **Re-carve** are inspector icon buttons; Uncarve is in the overflow menu.
- **Undo:** a drag is one step (a snapshot of `Curve3D.Points` before and after); a carve is one step.

The selected river's centreline and cross-sections draw through `SceneViewport.OverlayLines`.

### `WaterMaterial3D`

```csharp
public sealed class WaterMaterial3D : Material                // new, built-in; ShaderSetId.Water
{
    [Export] public Texture2D? NormalMap { get; set; }        // null: the built-in procedural normal map
    [Export] public Texture2D? FoamTexture { get; set; }      // null: built-in procedural foam
    [Export] public Texture2D? CausticsTexture { get; set; }  // null: no caustics
    [Export] public Vector3 Absorption { get; set; } = new(0.45f, 0.09f, 0.06f);   // per metre, linear RGB
    // the groups below; setters Touch() like every material
}
```

| Group | Exports (defaults) |
|---|---|
| Surface | `NormalScaleNear` 3 m, `NormalScaleFar` 11 m (rotated, slower), `NormalStrength` 1, `Roughness` 0.06 |
| Flow | `FlowCycle` 1.6 s, `FlowScale` 1, `WindDrift` 0.05 |
| Colour | `Absorption`, `ScatterColor` sRGB (0.05, 0.22, 0.24), `ScatterStrength` 0.6 |
| Refraction | `RefractionStrength` 0.04, `RefractionRoughness` 0.15 |
| Reflection | `ReflectionStrength` 1, `ScreenSpaceReflections` on (quality from `rendering.waterSsr`) |
| Foam | `FoamScale` 2 m, `ShoreFoamDistance` 0.4 m, `FoamStrength` 1 |
| Caustics | `CausticsScale` 3 m, `CausticsStrength` 0.5, `CausticsMaxDepth` 3 m |
| Edges | `SoftEdgeDistance` 0.15 m |

The parameters fit a 112 B material UBO in set 2.

#### Fragment shader

`Water/Water.vk.frag.slang`, helpers in `include/water.slang`, in order:

1. **Flow-advected normals** (the two-phase flow-map technique; Vlachos, "Water Flow in Portal 2", SIGGRAPH 2010).
   Flow is the vertex flow × `FlowScale` plus G8b's shared wind × `WindDrift`. With `t = time / FlowCycle +
   noise(worldXZ)`, phases `p0 = frac(t)` and `p1 = frac(t + 0.5)` offset the UVs by `−flow × p × FlowCycle` and blend
   with weights `1 − |2p − 1|`; the noise hides the common pulse. Two layers (near and far scale) of one normal map give
   four taps, combined with a whiteout blend.
2. **Water column.** With `SceneTextures`: the prepass depth at the pixel gives the bed's view position, and the column
   along the ray is `bedDistance − surfaceDistance`. Without: see [the fallback](#without-scenetextures).
3. **Refraction.** Offset the screen UV by `normal.xz × RefractionStrength × saturate(column)`, re-read depth there, and
   keep the unoffset UV if the offset sample is in front of the surface (no leaking of foreground objects). Sample the
   colour copy at mip `RefractionRoughness × maxMip × saturate(column / 2 m)`: deeper water blurs more.
4. **Caustics** (optional): project the bed position along the sun direction to the surface, take the minimum of two
   crossing-scrolled samples, add `× sun colour × shadow × CausticsStrength` to the refracted colour, faded out at
   `CausticsMaxDepth`. Terrain and other bed materials need no change.
5. **Absorption and scattering** (Beer–Lambert): `T = exp(−Absorption × column)`, `water = refracted × T +
   ScatterColor × ScatterStrength × ambient × (1 − T)`, with `ambient` G6.2's diffuse IBL along up.
6. **Reflection:** G6.2's radiance cube along the reflected vector at the mip for `Roughness`, replaced by SSR where it
   hits. Schlick Fresnel with F0 = 0.02 (IOR 1.33): `colour = lerp(water, reflection × ReflectionStrength, F)`.
7. **Sun specular:** G6.1's GGX light loop (`shadeLightsPbr`) at `Roughness`, with shadows.
8. **Foam:** `1 − saturate(column / ShoreFoamDistance)` (which also rings rocks and logs that break the surface) plus
   the vertex foam (falls, rapids, mouths) masks the flow-scrolled foam texture, lit as diffuse white.
9. **Soft edges:** blend toward the unrefracted copy over `SoftEdgeDistance` of column, so shorelines have no hard line.
10. **Back faces** (camera under the surface): refraction and absorption only.

**SSR** is an option for water only (a G6 non-goal that G8c picks up): a view-space linear march along the reflected
ray against the prepass depth with binary refinement (16 + 4 steps at `Low`, 32 + 6 at `High`, 0.3 m thickness),
sampling the colour copy's mip 0. Hits fade near screen edges, for rays toward the camera and with distance, and blend
into the IBL by confidence. `rendering.waterSsr` is `Off` | `Low` | `High`, default `Low`.

#### Pipeline, phase and bindings

- **Shader set `Water`:** `Water/Water.vk.vert.slang` (the mesh vertex code through a shared include, plus the
  `Custom0` stream) and `Water/Water.vk.frag.slang`. Water casts no shadows; picking uses the `MeshObjectId` set.
- **A water phase.** `MaterialRenderState` gains a phase (`Opaque`, `Water`, `Transparent`), and `MeshViewDraws` a
  `Water` list sorted by material, then front to back. With `SceneTextures` water writes depth, outputs alpha 1 (it
  composes the refraction itself) and draws first after the opaque half of the scene pass, so particles and glass sort
  correctly against it. Transparent surfaces under water are not refracted (as in Godot).
- **Bindings.** `SceneTextures` bind in **set 3**, only in the water pipeline layout, so opaque pipelines keep G6's
  count; set 3 stays free for skinning (G1b), which water never uses. The fragment-stage budget is ≤ 16 sampled
  images, ≤ 16 samplers and ≤ 4 sets ([mobile checklist item 10](mobile.md#mobile-ready-plumbing-checklist)):

| Set | Images | Samplers |
|---|---|---|
| 0 frame (after G6): radiance cube, BRDF LUT, AO, decal atlas | 4 | 1 shared linear-clamp, mipmapped |
| 1 shadows | 6 | 6 |
| 2 water material: normal map, foam, caustics (1×1 fallbacks) + UBO | 3 | 1 repeat |
| 3 `SceneTextures`: prepass depth (read with `Load`), colour copy (set 0's sampler) + 16 B UBO | 2 | 0 |
| **Total** | **15** | **8** |

One normal map sampled at two scales, rather than two textures, leaves one image of headroom.

#### Without `SceneTextures`

A specialization constant selects the fallback when the view has no `SceneTextures` (`rendering.sceneTextures = Off`,
or a tier that disables it):

- no refraction, caustics or SSR; the surface is alpha-blended (`alpha = 1 − T`) and still writes depth;
- **absorption from distance only:** the column is the vertex column depth (painted or carved) divided by the cosine of
  the view angle, so deep water and grazing views still darken;
- shore foam from the same vertex depth; normals, Fresnel, IBL reflection and sun specular are unchanged.

It is the low-tier look, not an error path, and has a render golden of its own.

**Default textures.** The built-in normal map, foam and caustics are generated in C# on first use (tileable, 256²,
deterministic, cached per process): summed tileable noise, Worley cells and a Voronoi edge pattern. No texture files and
no licences to track (ADR 0149: CC0 or procedural).

### `SceneTextures`

What lies behind a surface, for draws after the opaques: G6.6's depth prepass and a mipmapped copy of the opaque
colour. They are created per view, lazily, only for views that draw a `Water` phase surface (or run SSAO, for the
depth), so frames without water stay bit-identical to today's.

```mermaid
flowchart LR
    P["PrepareFrame<br/>cull, sort; Water list"] --> B["BeginFrame"] --> S["Shadows, offscreen"]
    S --> D["Depth prepass (G6.6)<br/>opaque + cutout runs → D32 sampled"]
    D -. "SSAO on" .-> A["GTAO chain (G6.6)"]
    D --> O["Scene pass A<br/>Clear colour + depth<br/>sky, opaque, cutout<br/>Store colour + depth"]
    A -.-> O
    O --> C["Colour copy<br/>fullscreen downsample passes<br/>mips 0 … 5 (RGBA16F)"]
    C --> T["Scene pass B<br/>Load colour + depth<br/>Water phase, transparents,<br/>debug lines, OnRenderMainPass"]
    T --> E["EndFrame<br/>glow, tonemap, overlay"]
```

1. **Depth prepass:** G6.6's `RenderServer.RenderPrepass`, run when SSAO **or** `SceneTextures` needs it. If G8c lands
   first, G8c.6 builds that step as G6.6 specifies it.
2. **Scene pass split.** On frames whose view draws water, `RenderMain` ends the scene pass after the opaque and cutout
   runs (and the visuals with `RenderPriority < 0`), storing colour and depth. A second render pass, `ScenePassLoad`
   (colour `Load/Store`, depth `Load/DontCare`), is compatible with the scene pass (same formats and sample counts), so
   every scene pipeline works in both halves. Each half ends with `RenderTarget.End`'s explicit barrier, which MoltenVK
   needs between encoders.
3. **Colour copy:** fullscreen-triangle passes like `GlowEffect`
   (`MainframeEngine/Src/Rendering/Post/GlowEffect.cs:14`). The first reads the scene target into mip 0 (`texelFetch`
   at full size, bilinear at half); each further pass halves the previous mip, up to 6 mips. A fragment copy needs no
   `TRANSFER_SRC` usage on the scene target and ports to M11's backends unchanged. Per-mip views and framebuffers live
   in an internal `MipChainTarget`.
4. **Scene pass B** loads colour and depth and draws the `Water` list (sampling set 3), the transparents, the debug
   lines and the legacy `OnRenderMainPass` hook.

`SubViewport` HDR targets get the same split, so the editor shows water as the game does.

**Costs at 1920 × 1080** (2.07 Mpx; × 4 at 4K). Memory is per view, one copy shared by both frames in flight (ordered
by the passes' dependencies, like the scene target):

| Item | Memory | Bandwidth per frame |
|---|---|---|
| Prepass depth (D32) | 8.3 MB (none extra with SSAO on) | 8.3 MB written, plus the opaque vertex work again |
| Pass split | — | ≈ 33 MB colour and 17 MB depth of extra store and load on tile-based GPUs; ≈ 0 on desktop GPUs, where attachments live in memory anyway |
| Colour copy, `Full` (RGBA16F, 6 mips) | 22.1 MB | ≈ 44 MB (read 16.6, write 16.6, mips ≈ 11) |
| Colour copy, `Half` | 5.5 MB | ≈ 24 MB |
| Water sampling | — | up to ≈ 30 MB when water fills the screen |

At 60 fps the `Full` path moves about 5 GB/s at worst: small for a desktop GPU (200+ GB/s), large for a phone
(25–35 GB/s in total).

**Mobile and MoltenVK.** On tile-based GPUs the split is the costly part: it stores and reloads HDR colour and depth
mid-frame and, on frames with water, rules out M12's merged scene + tonemap pass
([mobile.md → rendering](mobile.md#rendering)); those frames take M12's two-pass path. The copy cannot be memoryless.
On MoltenVK each half and each copy pass is its own Metal encoder, kept in order by the explicit barriers above. Per
[checklist item 8](mobile.md#mobile-ready-plumbing-checklist), every new attachment states its load and store intent,
and the prepass depth is the only new stored depth.

**Settings and degradation.** `rendering.sceneTextures` in `project.mfproj` (`Off` | `Half` | `Full`, default `Full`)
with a cost note ([checklist item 9](mobile.md#mobile-ready-plumbing-checklist)). The mobile tier table gains a row:
`Off` on Low and Medium, `Half` on High, `rendering.waterSsr` `Off` on every tier. With `Off` there is no prepass
(unless SSAO), no split and no copy, and water uses [the fallback](#without-scenetextures): no refraction, absorption
from distance only.

### Gameplay queries

Every water body registers with `World3D.Water` when it enters the tree: each `Terrain3D` with a water layer, each
`River3D`, and any game type that implements the interface.

```csharp
public interface IWaterBody3D
{
    Aabb WaterBounds { get; }                                  // world space
    bool TrySample(Vector3 position, out WaterSample sample);  // false when the XZ position is not over this body
}

public readonly record struct WaterSample(float SurfaceHeight, float ColumnDepth, Vector3 Flow);

public sealed class WaterQueries                                // World3D.Water (new)
{
    public bool TrySample(Vector3 position, out WaterSample sample);   // the highest surface wins on overlap
    public float WaterDepthAt(Vector3 position);     // bed-to-surface column depth in metres; 0 when dry
    public float SurfaceHeightAt(Vector3 position);  // float.NaN when dry
    public Vector3 FlowAt(Vector3 position);         // surface velocity in m/s; zero when dry or still
    public float ImmersionAt(Vector3 position);      // surface height − position.Y; ≤ 0 above the water or dry
    public bool IsUnderwater(Vector3 position, float margin = 0.05f);
    public static float WadeSpeedScale(float immersion, float start = 0.3f, float full = 1.2f, float minScale = 0.4f);
}
```

- **Terrain:** `TrySample` uses G8a's `WaterDepthAt` and `HeightAt` (surface = bed + depth); flow is 0 until painted.
  `Terrain3D.WaterDepthAt` itself stays as G8a defines it (terrain layer only).
- **Rivers:** a uniform grid of 4 m cells maps to baked-segment ranges, built at regeneration. A query projects onto
  the candidate segments for `s` and `r`; the point is in the river when `|r| ≤ hw(s)`. Flow uses the mesh's lateral
  profile.
- Main thread only, like physics queries, and allocation-free. A world has a handful of bodies, so the registry is a
  list tested against `WaterBounds` first.

**Wading.** `WadeSpeedScale` eases from 1 at `start` immersion to `minScale` at `full`. A character controller, such as
G8d's `FirstPersonController`:

```csharp
public override void OnPhysicsProcess(float delta)
{
    var water = GetWorld3D()!.Water;
    var scale = WaterQueries.WadeSpeedScale(water.ImmersionAt(GlobalPosition));
    Velocity = _wish * (WalkSpeed * scale) + water.FlowAt(GlobalPosition) * FlowPush;   // FlowPush ≈ 0.3
    MoveAndSlide();
}
```

**Underwater camera.** `IsUnderwater(camera.GlobalPosition)` is the detection; water draws back faces, so the surface
is visible from below. Underwater fog and engine buoyancy are settled in [decisions](#decisions); the samples above are
what a game needs to float a `RigidBody3D` from `OnPhysicsProcess`.

### Audio

`River3D` plays `StreamSound` through one internal `AudioPlayer3D` (`Loop = true`, the river's `Bus`), started only in
games (edit mode is silent).

- Each frame (`OnProcess`) it finds the arc offset closest to the listener (`AudioServer.Listener3D`) through the
  river's grid and moves the player to the centreline there, pushed toward the listener by up to the half width: beside
  a wide river, the near bank is heard.
- The position moves at most 30 m/s, so where two bends are equally near the sound glides instead of jumping.
- Volume follows the local speed: `StreamVolumeDb + clamp(20·log10(speed / 1 m/s), −6, +6)` dB; rapids are louder.
- `FallsSound` loops at falls bases: up to `MaxFallSounds` players, reassigned every 0.25 s to the falls nearest the
  listener, with volume from drop × width.
- It is struct math and property sets on existing players: 0 B per frame (allocation-gated). Doppler stays off.

### Code layout

| Path (new) | Contents |
|---|---|
| `MainframeEngine/Src/Resources/Curve3D.cs` | `Curve3D` and its baking |
| `MainframeEngine/Src/Scene/Nodes3D/Water/` | `River3D`, `RiverBuilder` (ribbon, flow, falls), `RiverCarver`, `RiverGrid`, `WaterQueries`, `IWaterBody3D`, `WaterSample` |
| G8a's terrain folder | `TerrainWaterMesh`, the water settings' `WaterMaterial` |
| `MainframeEngine/Src/Rendering/Resources/WaterMaterial3D.cs` | the material and its GPU parameters |
| `MainframeEngine/Src/Rendering/Water/` | `SceneTextures`, `MipChainTarget`, `WaterTextures` (procedural defaults) |
| `MainframeEngine/Assets/Shaders/Water/` | `Water.vk.vert.slang`, `Water.vk.frag.slang`, `SceneColorDownsample.vk.frag.slang` |
| `MainframeEngine/Assets/Shaders/include/` | `water.slang` (flow, absorption, foam, SSR), `scene_textures.slang` (set 3) |
| `MainframeEngine.Editor/Src/Water/` | `River3DTool`, the River3D inspector section (Carve, Re-carve, Uncarve) |

Shaders compile through the Slang build (ADR 0144); `just shaders` refreshes the `.spv` files and `shaders.lock`.

## Testing

- **Unit (`Tests/MainframeEngine.Tests/Water/`):**
  - `Curve3DTests`: Bézier values against hand-computed ones; a quarter circle's baked length within 0.1 %;
    `SampleBaked` at the ends and past them; closest offset and point; width and depth interpolation; `Points` round
    trip; `Changed` on every setter; sampling allocates nothing; a fixed curve's baked points match a committed hash.
  - `RiverBuilderTests`: section count; UV.u 0 … 1 across, UV.v equal to arc length / `UvLength`; smooth or flat
    normals; `Custom0` flow along the tangent and slower at the banks; the downhill clamp; speed from slope.
  - `RiverFallsTests`: a 1 m step over 0.5 m makes one falls (lip, jet, plunge) that lands at the base; a gentle slope
    makes none.
  - `RiverCarveTests` (a G8a `TerrainData` in memory): channel profile and shoreline; bank continuity; plunge pools;
    `Recarve` twice equals once; `Uncarve` and undo restore bit for bit; a committed hash matches on every OS.
  - `RiverMouthTests`: the ribbon ends at a pond's shoreline at its surface height; flow tapers to 0; the low-mouth
    warning.
  - `WaterQueriesTests`: `HeightAt + WaterDepthAt` equals the surface at random points; rivers inside, outside and at
    the edge; overlaps; `NaN` when dry; `FlowAt`, `ImmersionAt`, `IsUnderwater`, `WadeSpeedScale`; no allocation.
  - `TerrainWaterMeshTests`: a triangle is wet exactly when one of its vertices is; vertices at `h − ShoreDrop`; dry
    chunks have no node; nodes are unowned and unsaved.
  - `WaterMaterial3DTests`: defaults, UBO packing, `.mfres` round trip; `WaterTextures` tile and are deterministic.
  - `RiverAudioTests`: the emitter is at the closest centreline point, clamped to the banks and rate-limited; falls
    players go to the nearest falls; 0 B per frame.
- **Render tests** (goldens for `moltenvk` and `lavapipe`; `--fixed-fps` keeps `frame.clip.z` deterministic):
  `water-pond-faceted` (on today's renderer), `water-pond` (Realistic: refraction, absorption, shore foam, soft edges,
  caustics), `water-river` (a carved stream with a falls into a pond), `water-fallback` (the same with
  `rendering.sceneTextures = Off`), `water-ssr`. Every existing golden stays bit-identical: views without water skip
  the prepass, split and copy.
- **Validation gate:** each scene with no warnings, including a resize with `SceneTextures` on and an editor
  `SubViewport` with water.
- **Allocation gate:** a 200-point river with falls, a pond, a moving camera and listener: 0 B per frame.
- **Benchmarks** (`baseline.json`): `RiverBuilder.Build500m`, `RiverCarver.Carve500m`, `WaterQueries.FlowAt10k`.
- **Editor QA** (`Tests/QA`): add a `River3D` over a terrain, add and drag points, drag a width handle, Carve, Undo,
  Re-carve, save, reload and compare.

## Acceptance

- A pond painted on a Faceted terrain shows a flat translucent palette sheet with a clean shoreline; on a Realistic
  terrain it shows `WaterMaterial3D`. Rendering, collision and `HeightAt` agree on the lowered bed.
- A `River3D` drawn in the editor generates a ribbon, carves its channel as one undoable edit, flows faster on steeper
  ground, forms a falls with foam (and spray once G6.3 exists) and ends cleanly in a pond.
- `WaterMaterial3D` shows flowing ripples, refraction, depth colour, sky reflection, sun glints and shore foam; SSR and
  caustics work when enabled; with `SceneTextures` off it falls back without errors.
- `World3D.Water` answers depth, surface height and flow for ponds and rivers; a character slows while wading.
- The stream sound follows the listener along the river; falls loops play at the falls.
- Frames without water are bit-identical; validation and allocation gates are green; the water pipeline stays within
  16 sampled images and samplers per stage and 4 sets.
- Docs updated as each step ships: a new `docs/design/water.md`, [materials-and-meshes.md](../materials-and-meshes.md)
  (`WaterMaterial3D`, the water phase), [vulkan-renderer.md](../vulkan-renderer.md) and
  [color-pipeline.md](../color-pipeline.md) (`SceneTextures`, the split), [shaders.md](../shaders.md),
  [audio.md](../audio.md), [testing.md](../testing.md), [mobile.md](mobile.md) (the tier row), and a new ADR for
  `SceneTextures` and the scene pass split.

## Task list

Ponds on Faceted first, then `River3D` geometry, then `WaterMaterial3D` after `SceneTextures`.

1. **G8c.1 Pond meshes (Faceted).** `TerrainWaterMesh` (wet triangles, `ShoreDrop`, `Custom0`), the palette sheet,
   `TerrainData.WaterMaterial`; `World3D.Water`, `IWaterBody3D` and `WaterQueries` for terrain water; tests; render
   test `water-pond-faceted`. Needs G8a's water layer and lowering.
2. **G8c.2 `Curve3D`.** Resource, baking, sampling, closest point, `Points` storage, inspector display; tests.
3. **G8c.3 `River3D` geometry.** `RiverBuilder` (ribbon, downhill clamp, flow from slope, falls, pond join),
   `RiverGrid`, river queries, the Faceted look; tests; benchmark.
4. **G8c.4 River editing and carving.** `River3DTool` (points, tangents, width and depth handles, snap, undo),
   `RiverCarver` with carve records, Carve/Re-carve/Uncarve, the `ripple` icon; editor tests; QA step.
5. **G8c.5 River audio.** Stream emitter and falls loops; tests; allocation gate.
6. **G8c.6 `SceneTextures`.** The prepass (G6.6's step), `ScenePassLoad` and the split, the `MipChainTarget` copy,
   per-view lazy creation, `rendering.sceneTextures`, the mobile tier row; validation and "no water, no change" checks.
   Built on the M11 step 1 encoder API, like G6.6 ([decision 1](#decisions)).
7. **G8c.7 `WaterMaterial3D` core.** `ShaderSetId.Water`, the water phase and list, set 2 and set 3 layouts, flow
   normals, absorption and scattering, refraction, Fresnel, IBL reflection, sun specular, foam, soft edges, back faces,
   the fallback, `WaterTextures`; Realistic ponds and rivers switch to it; render tests `water-pond`, `water-river`,
   `water-fallback`. Needs G6.1, G6.2 and G8c.6.
8. **G8c.8 Extras.** Caustics, SSR and `rendering.waterSsr`, falls spray (G6.3), wind drift (G8b's wind); render test
   `water-ssr`.
9. **G8c.9 Docs and hand-off.** `docs/design/water.md`, the doc updates in Acceptance, the ADR; streams and a pond in
   G8d's `Examples/Forest`.

## Decisions

Decided by the user on 2026-10-08, who accepted every default, and recorded in
[ADR 0149](../../../memory/decisions/0149-terrain-trees-water-engine-features.md). Each entry keeps the question it
settled; **Decision:** is what to build.

1. **`SceneTextures` before or after M11 step 1?** It adds a prepass, a pass split and copy passes, the kind of change G6
   parks behind M11 step 1 for SSAO. **Decision:** follow G6's rule. G8c.1–G8c.5 and the fallback look need neither, so
   ponds and streams ship on today's renderer while the split waits. **Superseded (2026-10-09,
   [ADR 0163](../../../memory/decisions/0163-post-processing-stages-prepass-motion-vectors.md)):** Brogan asked for SSAO
   and TAA ahead of M11, so the shared depth prepass exists now ([Post-processing](../post-processing.md)); water's
   `SceneTextures` (the colour copy and pass split) can build on it.
2. **Prepass or depth copy?** With SSAO off, copying pass A's depth (one fullscreen pass) is cheaper than a second
   geometry pass. In a forest of alpha-tested foliage, a prepass followed by an equal-depth main pass (G6's prepass
   reuse question) saves more fragment work than it costs. **Decision:** the prepass, one code path shared with G6.6;
   revisit with G6's prepass-reuse decision.
3. **Auto-carve on release?** It keeps the channel in sync but writes the terrain and an undo step on every drag.
   **Decision:** off; Carve and Re-carve are explicit, and the inspector shows "curve changed since the last carve".
4. **Painted lake flow.** A flow brush in the Water mode writing the layer's G and B channels (TerraBrush's flow tool).
   **Decision:** later, when a game needs moving lake water; `Custom0.yz` already carries flow.
5. **Buoyancy.** An engine `Buoyancy3D` node (sample points, force from immersion, drag toward the flow) or a
   documented sample. **Decision:** a sample in `docs/design/water.md`; a node once two projects need one.
6. **Underwater fog.** **Decision:** not in G8c (ponds and streams are wading depth); if the showcase needs it, G8d's fog
   gets an underwater override driven by `IsUnderwater`.
7. **Animated Faceted water.** Bobbing vertices or stepped palette tints for the low-poly sheet. **Decision:** static;
   it keeps G8c.1 shader-free.
8. **`Curve3D` up vectors.** Godot's `up_vector_enabled` matters for roads and rails, not rivers. **Decision:** keep tilt
   in the data; add up vectors when a road or path node needs them.

## Open ocean

**Status:** draft, for owner review · **Phases:** G8c.10–G8c.12 · **Asked for by:**
[#258](https://github.com/Mainframe-Games/mainframe-engine/issues/258) (Walkaway,
`Mainframe-Games/solarpunk-colonysim#13`; game-pulled, [ADR 0290](../../../memory/decisions/0290-game-pulled-engine-scope.md))
· **Related:** [#259](https://github.com/Mainframe-Games/mainframe-engine/issues/259) (SSR at strategy distances,
proposed separately)

The sections above build ponds and streams; this one adds a sea. It lifts the non-goal "oceans, FFT or Gerstner waves,
vertex displacement" for one water body, `Ocean3D`, and for the `WaterMaterial3D` exports it needs. Rivers and ponds
keep their look: every new export defaults to off.

### Problem

Walkaway draws its sea as one 40 km `PlaneMesh` with `WaterMaterial3D { RefractionEnabled = true,
ScreenSpaceReflections = true, NormalScaleNear = 11, NormalScaleFar = 90, NormalStrength = 0.3 }`, seen from a strategy
camera at 70 m to 2300 m. The lagoon looks right. Beyond it the sea repeats, does not move and has no surf.

**What the code does today**, checked against the issue:

- **Tiling (confirmed).** The ripples are one normal map at two scales (`waterRipples`, `include/water.slang`): the near
  layer, and the far layer rotated 36.87° at 0.6 strength. The built-in map (`WaterTextures.Normal`) is 32 sines with
  whole-period wave vectors, so each layer repeats exactly once per `NormalScaleNear` / `NormalScaleFar`. At 50° vertical
  FOV and 1080p, one pixel spans 8.6 × 10⁻⁴ rad. Looking straight down:

  | Distance | View (h × w) | Pixel | 11 m layer | 90 m layer |
  |---|---|---|---|---|
  | 70 m | 65 × 116 m | 6 cm | 10 repeats across, 183 px each | 1.3 repeats |
  | 260 m | 242 × 431 m | 22 cm | 39 repeats, 49 px each | 4.8 repeats, 400 px each |
  | 2300 m | 2145 × 3813 m | 2.0 m | 5.5 px each: mip-averaged flat | 42 repeats, 45 px each: a grid |

  At every distance one layer is both visible and periodic. Nothing fades a layer out, or brings a larger one in, with
  distance. A mip-averaged layer only flattens the surface: its lost slope does not widen the highlight.
- **Flat sea (confirmed).** `Water.vk.vert` displaces nothing. A sea plane has four vertices.
- **"Shore foam needs `Custom0`" (half right).** With `RefractionEnabled`, `WaterScene.vk.frag` already takes the
  column from the scene copy's depth (`column = P.y − straightBed.y`) and passes it to `waterFoam`. A plain plane does
  get shore foam. Three things hide it on a sea:
  - `ShoreFoamDistance` is 0.15 m of column, a pond value. A reef crest 0.5 m under the surface gets none.
  - The foam is a threshold on the foam texture, `smoothstep(1 − mask, 1.35 − mask, texture)`. Once the 2 m foam
    cells are mip-averaged to their mean (about 9 px per cell at 260 m, under one pixel at 2300 m), any mask below
    1 − that mean gives no foam. The band vanishes with distance.
  - Without refraction the issue is right, and worse. `Water.vk.frag` reads the column from `Custom0.x`, which is 0 on
    a mesh without the stream. The soft edge (`smoothstep(0, SoftEdgeDistance, column)`) then makes the whole plane
    transparent.
- **An unreported artefact.** `waterFoam` adds a bank band where the ribbon's UV.u nears 0 or 1. A `PlaneMesh`'s u runs 0
  to 1 across its X extent. A 40 km plane therefore gets foam strips 2.4 km wide along both X edges, 17.6 km to 20 km
  from its centre. A high camera looking at the horizon can see them.
- **Wind (confirmed available).** `WorldEnvironment.WindDirection`, `WindStrength` (0–4), `WindFrequency`,
  `WindTurbulence` and `WindGusts` reach every shader as `frame.wind` / `frame.windParams`. Water uses them only for
  `WindDrift` (0.05 m/s per unit of strength).
- **Stale premise above.** The Non-goals say the engine has no compute shaders. It has had a public compute API since
  [Compute](../compute.md) (#240), so FFT waves are possible. They are still not recommended here
  ([Open questions](#ocean-open-questions)).
- **A clock limit.** `frame.clip.z` is `Engine._shaderTime`, which wraps every 3600 s (`ShaderTimeRolloverSeconds`).
  Each wave's phase `ωt` jumps at the wrap unless ω is a whole number of turns per hour. The existing ripples avoid
  this only because 3600 / `FlowCycle` is a whole number for the default 1.6 s.

### Goals

- **No visible tiling** at 70 m, 260 m and 2300 m camera distance, 50° FOV (the issue's acceptance), on a plain sea plane
  first, then on `Ocean3D`.
- **Swell** that moves the surface at close range, driven by the world's wind, with the same waves in the normals at
  every distance.
- **Surf foam** on a single sea plane with refraction on: along beaches and over reef crests, and still there at
  2300 m.
- **Queries:** `World3D.Water` answers the sea's wave height, for boats and wading.
- 0 B per frame; frames without ocean features are bit-identical to today's.

### Non-goals

- **Breaking waves:** no geometry that curls, no shoaling or refraction of waves by depth. Surf is a foam effect.
- **Interaction:** no wakes, ripples from objects, or buoyancy node (buoyancy stays a sample, [decision 5](#decisions)).
- **Underwater rendering** beyond what the decisions above already say.
- **Rivers and ponds:** no change to their look. Their goldens must not move.
- **Sky and reflections at distance:** screen-space reflections that reach strategy distances are #259.
- **A new material type.** The ocean is `WaterMaterial3D` with more exports. A second material would duplicate the
  refraction, foam and lighting path.

### Design

Three phases. G8c.10 fixes the issue's look on Walkaway's existing plane, with no new node. G8c.11 adds waves that move
the surface and the node that carries them. G8c.12 lists what waits for a game to ask.

#### The caller's view

G8c.10, on the plane Walkaway already has:

```csharp
var sea = new WaterMaterial3D
{
    RefractionEnabled = true,
    WaveHeight = 1.5f,          // metres, significant height; drives the far normals in G8c.10
    WaveLength = 60f,           // metres, the longest wave
    AntiTiling = true,          // hex-tiled ripple layers
    MacroVariation = 0.35f,     // slow patches of calmer and rougher water
    SurfFoamDepth = 1.2f,       // column (m) under which surf bands run
    RibbonEdgeFoam = false,     // a plane is not a river ribbon
};
```

G8c.11, the same material on a camera-centred grid with real displacement:

```csharp
var ocean = new Ocean3D { Material = sea };     // null Material: the ocean defaults below
sea.WaveDisplacement = true;
Root.AddChild(ocean);                            // the sea level is the node's Y
float h = GetWorld3D()!.Water.SurfaceHeightAt(boat.GlobalPosition);
```

#### New `WaterMaterial3D` exports

| Group | Export (default; ocean default) | Phase | Meaning |
|---|---|---|---|
| Waves | `WaveHeight` (0; 1.5 m) | G8c.10 | significant wave height `Hs` at wind strength 1; 0 = no waves |
| Waves | `WaveLength` (60 m) | G8c.10 | wavelength of the longest of the 12 waves |
| Waves | `WaveChoppiness` (0.6) | G8c.10 | Gerstner steepness of the sum, 0 (round) to 1 (sharp crests, never looping) |
| Waves | `WaveSpread` (60°) | G8c.10 | spread of wave directions around the wind |
| Waves | `WindResponse` (1) | G8c.10 | 1: height × `WindStrength`; 0: wind sets the direction only |
| Waves | `WaveDisplacement` (off; on) | G8c.11 | displace vertices, not only normals |
| Surface | `AntiTiling` (off; on) | G8c.10 | hex-tile both ripple layers |
| Surface | `MacroVariation` (0; 0.35) | G8c.10 | ± fraction of ripple and wave strength varied over 340 m and 1.9 km |
| Foam | `SurfFoamDepth` (0; 1.2 m) | G8c.10 | column under which surf bands run toward the shore; 0 = none |
| Foam | `SurfPeriod` (8 s) | G8c.10 | seconds between bands; G8c.11 ties it to the longest wave's period when 0 |
| Foam | `SurfBands` (3) | G8c.10 | bands across the surf depth |
| Foam | `RibbonEdgeFoam` (on; off) | G8c.10 | the UV.u bank band (rivers want it, planes do not) |

**Packing.** `MaterialParams.From(WaterMaterial3D)` leaves `Pbr.w` and the 64 B foliage block (`Foliage0`–`Foliage3`,
"zero for other materials") unused. The new values go there. The water shaders read them as named helpers in
`include/water.slang`. The UBO does not grow, and set 2 gains no binding. Five floats stay free.

#### G8c.10: a sea that holds up with distance

Everything here is in the fragment shaders `Water.vk.frag` and `WaterScene.vk.frag`, through `include/water.slang` and a
new `include/ocean_waves.slang`. Defaults leave the current path untouched: each step is skipped while its export is
off, so frames without ocean features are bit-identical.

1. **Wave-spectrum normals.** When `WaveHeight > 0`, the surface normal starts from a sum of 12 Gerstner waves
   evaluated per pixel, before the ripple layers are added. The waves follow the wind and never repeat: their
   wavelengths are incommensurate and they point in different directions.
   - Wave `i`: wavelength `λᵢ = WaveLength × 0.72ⁱ` (60 m down to 1.6 m). Direction: the wind's XZ direction turned by
     `WaveSpread / 2 × sᵢ`, with `sᵢ` in −1…1 from a fixed table.
   - Angular speed from deep-water dispersion, `ω = √(g · 2π / λ)`, rounded to a whole number of turns per 3600 s, so
     the clock's wrap is seamless. The rounding moves ω by under 0.2 %.
   - Amplitude `aᵢ ∝ λᵢ` (constant steepness), scaled so `4 · √(Σ aᵢ² / 2) = WaveHeight × lerp(1, WindStrength,
     WindResponse)`.
   - Per-wave steepness `Qᵢ = WaveChoppiness / (kᵢ aᵢ · 12)` (Finch, GPU Gems 1 ch. 1), so crests sharpen but never
     loop.
   - Fixed tables (`sᵢ`, phases `φᵢ`) live in `ocean_waves.slang`, and in `OceanWaves.cs` from G8c.11. The normal is
     the analytic Gerstner normal. No texture is read, so the fragment budget (15 images, ADR 0173) is unchanged.
2. **Footprint filtering.** A wave shorter than about four pixels aliases into sparkle. Each wave's weight is
   `smoothstep(2f, 4f, λᵢ)`, where `f` is the pixel footprint in metres (from `fwidth` of world XZ). The ripple layers
   fade the same way when their repeat falls under 8 pixels.
3. **Lost slope becomes roughness** (Toksvig). The slope variance of what was faded, `Σ (1 − wᵢ²)(kᵢaᵢ)² / 2`, is added
   to `α²`. So are the ripple layers' mip-averaged normals, through the length of the averaged normal before
   `normalize`: `α'² = α² + (1 − |n̄|) / |n̄|`. At 2300 m small waves become a wider, dimmer sun highlight and a softer
   sky reflection, as on a real sea, not a flat mirror.
4. **Hex-tiling** (`AntiTiling`): the terrain splat's hex-tiling (Mikkelsen 2022, `TerrainSplat.vk.frag`
   `fetchLayerHex`, which already rotates normals back per cell) moves into a shared `include/hex_tiling.slang`. Both
   ripple layers use it. Cost: 12 normal-map taps instead of 4 (two layers, two flow phases, three hex taps).
5. **Macro variation:** `waterNoise` at 340 m and 1.9 km (neither a multiple of any layer's repeat) scales the ripple
   strength and wave amplitude by `1 ± MacroVariation`. This breaks up the uniform field, and changes which layer
   dominates from place to place.
6. **Foam that holds with distance.** `waterFoam` keeps its threshold up close. As the foam texture's footprint passes one
   texel per pixel, it blends to the threshold's expected coverage for the mask. The coverage curve is fitted once to
   the built-in foam texture's histogram (`WaterTextures.FoamCoverage`, a 16-entry table baked as constants). Coverage
   over a reef is then about the same at 70 m and 2300 m.
7. **Surf bands** (`SurfFoamDepth > 0`): over columns shallower than `SurfFoamDepth`,
   `b = frac(column / SurfFoamDepth × SurfBands + time / SurfPeriod)`. A narrow band of `b` adds to the foam mask, faded
   by `1 − column / SurfFoamDepth`. Lines of constant `b` move toward shallower water over time, so the bands run up
   the beach and across the reef crest. They use the true column, so they need `RefractionEnabled`. Without it the
   column is `Custom0.x`, and Ocean3D sets that (G8c.11).
8. **`RibbonEdgeFoam`** gates the UV.u bank band in `waterFoam`.

Cost: per water pixel, about 12 `sincos` and 70 ALU operations for the waves, plus 8 extra taps with `AntiTiling`.
Measured in the `ocean` render scene's GPU pass timing (`GpuProfiler`), not guessed. The result goes in the PR.

#### G8c.11: waves that move the surface, `Ocean3D`

**Vertex displacement.** With `WaveDisplacement`, `Water.vk.vert` adds the same 12-wave Gerstner sum to the world
position: `P = x₀ + Σ (Qᵢ aᵢ dᵢ cos θᵢ, aᵢ sin θᵢ)`, with `θᵢ = kᵢ dᵢ·x₀ − ωᵢt + φᵢ`.

- Each wave fades by `smoothstep(4f, 8f, λᵢ)`. The footprint `f` is the vertex's distance × the pixel angle, from
  `frame.projection` and `frame.viewport`. Displacement is a continuous function of position and camera, with no LOD
  steps. The fragment stage carries the waves the vertex stage drops.
- A new varying carries the undisplaced `x₀`. The fragment stage evaluates wave normals and ripples at `x₀`, so the
  ripples ride the waves instead of sliding over them.
- `Waterfall.vk.frag` shares `Water.vk.vert` and must read the varying too, since Slang drops unread fragment inputs
  and the leftover output is a validation warning.
- Water stays out of the depth prepass and the velocity buffer. Its TAA reactivity (ADR 0166) already keeps moving
  water from smearing, so the waves need no motion vectors.
- The time is `frame.clip.z`, the same clock as the flow. ω is rounded as above.

**`Ocean3D`** (`Src/Scene/Nodes3D/Water/Ocean3D.cs`), a `Node3D` and `IWaterBody3D` with
`[EditorIcon("ripple", Family = EditorIconFamily.Space3D)]`:

| Export (default) | Meaning |
|---|---|
| `Material` (null) | null: a shared default `WaterMaterial3D` with the "ocean default" column above and `RefractionEnabled` |
| `BaseSpacing` (0.25 m) | vertex spacing of the finest level |
| `PatchQuads` (32) | quads per patch side |
| `Extent` (20 km) | half size of the grid; the last level stretches to it |
| `FallbackDepth` (50 m) | `Custom0.x` for every vertex: the column the non-refracting look uses |
| `LodBias` (1) | scales which levels are skipped below the camera |

- **Grid:** a geometry clipmap with the GPU Gems 2 ch. 2 layout (Asirvatham & Hoppe). Per level `L` (spacing
  `BaseSpacing × 2ᴸ`) it draws 12 blocks in a ring, plus the ring fix-ups and the L-shaped interior trim. These are
  instances of three patch meshes, each in one `MultiMesh` (`SetInstanceTransform`, `VisibleInstanceCount`) drawn by
  internal, unowned `MultiMeshInstance3D` children. Levels run until the ring reaches `Extent`: 12 levels at the
  defaults, about 300k triangles.
- **Following the camera.** `OnProcess` snaps each level to twice its spacing around `SceneViewport.ActiveCamera3D`'s
  XZ, and rewrites only the instance transforms that moved. The arrays are preallocated, so it costs 0 B. The node's
  `CustomAabb` covers ±`Extent` around the snapped centre, plus the largest amplitude in Y.
- **Skipping levels.** Levels whose spacing is under a quarter of a pixel straight below the camera are skipped (2 at
  2300 m), and the first drawn level fills its centre. Seams between levels are hidden by a skirt on each level's outer
  edge, as `Terrain3D` hides chunk LOD seams. Geomorphing is the fallback if seams pop
  ([open questions](#ocean-open-questions)).
- **Vertex data:** normals up, UV (0.5, 0) (no bank band), `Custom0 = (FallbackDepth, 0, 0, 0)`.
- **Sea level** is the node's global Y. Tilt and scale are ignored, as for rivers.

**Queries.** `Ocean3D` registers with `World3D.Water` like `River3D`.

- `TrySample` answers everywhere inside ±`Extent`. `SurfaceHeight` = sea level + the wave height at the point: the
  horizontal Gerstner shift is inverted by three fixed-point steps `x₀ ← p − D_xz(x₀)`.
- `ColumnDepth` is `FallbackDepth` (the ocean knows no bed), and `Flow` is zero.
- The CPU sum (`OceanWaves`, plain C#, `MathF`) uses the shader's tables and rounding.
- It runs on the clock the frame renders with. That clock becomes public as `SceneTree.ShaderTime`; today it is private
  `Engine._shaderTime`. `HeadlessHost` advances it too, so servers and clients agree.
- Queries return the unfiltered sea. Far from the camera the render drops short waves, so a distant boat can sit a few
  centimetres off the drawn surface, which is below a pixel there.
- "The highest surface wins" (`WaterQueries`) keeps the lagoon's terrain water answering inside the reef, where it
  is higher.

#### G8c.12: later, each only when a game asks

- **Whitecaps** on crests where the Gerstner sum folds (its Jacobian falls below a threshold), as foam.
- **Shallow-water damping:** waves shrink over shallow water. This needs a depth source in the vertex stage: a
  game-baked mask texture over a rectangle, or the terrain's height layer.
- **FFT waves** on the compute API (Tessendorf, three cascades): many more waves at the same per-pixel cost, if 12 are
  not enough. CPU queries would then need a readback or a CPU replica.
- **Per-view grids** for a second camera far from the first (split screen; the editor's viewport while a game camera
  runs).

### Scenarios

G8c.10 (any `WaterMaterial3D`, a plain sea plane):

- Given the existing water scenes and default exports, when they render, then every water golden is unchanged.
  Test: `WaterRenderTests`, `WaterSceneTextureTests` (existing goldens, both drivers).
- Given a 40 km `PlaneMesh` sea with refraction, `WaveHeight` 1.5 m, `AntiTiling` and `MacroVariation` 0.35, when it is
  rendered straight down from 70 m, 260 m and 2300 m at 50° FOV, then the image's normalised luminance autocorrelation
  at the screen offsets of both ripple layers' repeats is below 0.2. Test: `OceanSurfaceHasNoRepeatAtDistance` (render).
- Given the same plane with the issue's settings (today's look), when measured the same way, then the autocorrelation
  at the 90 m repeat at 2300 m exceeds 0.5, so the metric can see tiling. Test: `OceanTilingMetricSeesTodaysRepeat`.
- Given wind toward +X and then toward +Z, when the plane renders straight down, then the dominant crest orientation
  (the structure tensor of luminance) turns by 90° ± 15°. Test: `OceanNormalsFollowWind` (render).
- Given `WindResponse` 1 and `WindStrength` 0, when it renders, then the frame equals one with `WaveHeight` 0.
  Test: `OceanCalmWithoutWind` (render, frames compared).
- Given a sea plane without `Custom0`, refraction on, `SurfFoamDepth` 1.2 m, a beach and a reef crest 0.8 m under the
  surface, when it renders from 70 m, then foam covers part of the beach band and the reef crest, and none of the open
  water deeper than 1.2 m. Test: `OceanSurfFoamOnPlainPlane` (render, region masks).
- Given that scene, when the camera pulls back from 70 m to 2300 m, then the foam coverage over the reef stays within
  ±25 % of its value at 70 m. Test: `OceanFoamCoverageHoldsWithDistance` (render).
- Given a 40 km plane with `RibbonEdgeFoam` off, when it renders toward the plane's X edge, then no foam appears where
  UV.u nears 0 or 1. Test: `OceanPlaneHasNoEdgeBands` (render).
- Given the new exports set, when the material is saved and loaded, then the values round-trip and each setter raises
  `Changed`. Test: `WaterMaterial3DTests.OceanExportsRoundTrip`.
- Given the new exports, when packed, then they land in `Pbr.w` and the foliage block as the shader reads them.
  Test: `WaterMaterial3DTests.OceanPacking`.

G8c.11 (`Ocean3D`, displacement, queries):

- Given `OceanWaves` at `WaveHeight` 1.5 m and wind strength 1, when 10,000 points are sampled over 60 s, then 4 × the
  standard deviation of the height is 1.5 m ± 10 %. Test: `OceanWavesMatchSignificantHeight`.
- Given shader time crossing the 3600 s wrap, when the height is sampled at 3599.99 s and 0.01 s, then it differs no
  more than across any other 20 ms step. Test: `OceanWavesLoopAtShaderClockWrap`.
- Given wind turned by 90°, when the spectrum is built, then its mean direction turns by 90°.
  Test: `OceanWavesFollowWind`.
- Given the tables in `ocean_waves.slang`, when compared with `OceanWaves`, then they are equal (the test parses the
  shader). Test: `OceanWavesTableMatchesShader`.
- Given an `Ocean3D` and a camera 20 m above the sea, when `World3D.Water.SurfaceHeightAt` is asked at 16 screen points,
  then each is within 5 cm of the rendered surface's height read back from the depth. Test:
  `OceanQueriesMatchRenderedSurface` (render).
- Given a camera flying along X 3 m above the sea against a red clear colour, when 120 frames render, then no red pixel
  appears below the horizon (no cracks at level seams or snaps). Test: `OceanGridHasNoCracks` (render).
- Given a camera at 2300 m, when the grid updates, then the two finest levels are not drawn. Test:
  `Ocean3DSkipsLevelsBelowPixelSize`.
- Given a scene with an `Ocean3D`, when it is saved, then its patch children are not in the file. Test:
  `Ocean3DGridIsNotSaved`.
- Given `WaveDisplacement` and `Water.vk.vert`'s new varying, when the waterfall scene renders, then its golden is
  unchanged and validation reports nothing. Test: `water-fall` (existing), validation gate.

### Testing

- **Render scene `ocean`** (host `ocean`, goldens on `moltenvk` and `lavapipe`, `--fixed-fps`): an island terrain with
  a beach, a lagoon and a reef crest 0.8 m deep; a 40 km sea plane (G8c.10) or an `Ocean3D` (G8c.11); sun, procedural
  sky. Goldens at 70 m, 260 m and 2300 m with a 50° FOV camera pitched 50° down (the strategy view), and straight down
  for the metrics above.
- **Allocation gate:** the `ocean` scene with the camera flying over the sea and zooming from 50 m to 3 km: 0 B per
  frame.
- **Validation gate:** the `ocean` scene, the resize case, and a `SubViewport` view.
- **GPU cost:** the ocean pass's time from `GpuProfiler` at 1440p, recorded in each phase's log on the base M5. There is
  no gate until the owner sets a budget.
- **Benchmark:** `OceanWaves.Sample10k` (CPU height queries) in `baseline.json`.

### Human checklist

- [ ] Walkaway's `IslandView` at 70 m, 260 m and 2300 m: no repeating pattern seen. The metric is a proxy.
- [ ] The swell at 50 m reads as an ocean: speed, height and direction against the wind.
- [ ] Surf bands read as surf on the beach and the reef, not as contour lines.
- [ ] Under TAA at 50 m, the waves do not smear or shimmer.
- [ ] At the horizon from 2300 m: the sun's highlight is a soft streak, not a mirror or noise.

### Task list

- [ ] **G8c.10 Distance-stable sea.** Exports and packing; `include/ocean_waves.slang` (normals only); footprint
  filtering; Toksvig roughness; `include/hex_tiling.slang` shared with `TerrainSplat.vk.frag` (its goldens unchanged);
  macro variation; distance-stable foam with `WaterTextures.FoamCoverage`; surf bands; `RibbonEdgeFoam`; `ocean` render
  scene and the G8c.10 scenarios; `just shaders`; `docs/design/water.md`. Walkaway can switch to it on the next release.
- [ ] **G8c.11 Waves and `Ocean3D`.** Displacement and the `x₀` varying (the water, water-scene and waterfall shaders);
  `OceanWaves` with the table test; `SceneTree.ShaderTime` (and `HeadlessHost`); `Ocean3D` with clipmap patches, skirts,
  snapping, level skipping, queries; render, allocation and validation gates; the benchmark; docs (`water.md`,
  `materials-and-meshes.md`, the landing page and README per the features rule).
- [ ] **G8c.12** only on a game's request (above).

### Ocean open questions

For the owner, with the recommended answer first (question 1 is answered):

1. **Gerstner sum or FFT?** Decided (owner, 2026-12-15): a 12-wave Gerstner sum. It is deterministic, has an exact
   CPU replica for queries, needs no compute pass, and the same waves serve normals and displacement. FFT stays in
   G8c.12.
2. **Wind and wave height.** `WindStrength` defaults to 0, so with `WindResponse` 1 a new scene's sea is calm. Should
   `WindResponse` default to 0 (wind sets the direction only), or should `Ocean3D`'s default material use 0?
3. **Hex-tiling cost.** 12 taps instead of 4 on every ocean pixel. Opt-in as proposed, or only the far layer?
4. **Lagoon calm in G8c.11?** Waves on `Ocean3D` pass over the lagoon and reef unchanged until shallow-water damping
   (G8c.12). Is that acceptable for Walkaway's first release with waves, or does damping by a game-baked mask move into
   G8c.11?
5. **Grid per view.** `Ocean3D` follows the viewport's active camera, so other cameras in the same world see that
   camera's grid. Acceptable until a game needs split screen?
6. **Public clock.** `SceneTree.ShaderTime` (read-only, wrapping at 3600 s), or keep the clock private and give
   `Ocean3D` an internal accessor?
7. **Ocean column.** `ColumnDepth` is `FallbackDepth` (50 m). Alternatively a physics ray down to the bed per query,
   which costs more but makes wading on a beach exact.
8. **Distance foam for all water?** The coverage fix (step 6) helps rivers and ponds too, but would change their goldens.
   Recommended: ocean-only now (behind `SurfFoamDepth > 0` or `AntiTiling`), and all water in a separate change.
9. **ADR.** Lifting ADR 0149's ocean non-goal is a decision. On acceptance, ADR 0298 records it with the answers above.

## Related

- [Terrain](terrain.md) (G8a), [Procedural trees](../procedural-trees.md) (G8b), [Forest showcase](https://github.com/Mainframe-Games/mainframe-engine-showcase/blob/main/docs/design/forest.md)
  (G8d), [ADR 0149](../../../memory/decisions/0149-terrain-trees-water-engine-features.md)
- [Rendering features](../rendering-features.md) (G6), [Rendering backend abstraction](rendering-backend-abstraction.md)
  (M11), [Mobile core](mobile.md) (M12), [Editor viewport tools](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md#viewport-tools) (G7)
- [Vulkan renderer](../vulkan-renderer.md), [Color pipeline](../color-pipeline.md), [Sky](../sky.md),
  [Materials & meshes](../materials-and-meshes.md), [Engine lifecycle](../engine-lifecycle.md),
  [Shaders](../shaders.md), [Audio](../audio.md), [Physics](../physics.md)
