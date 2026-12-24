# Materials & Meshes

## Purpose

How geometry is described and drawn: `Mesh` resources (explicit `ArrayMesh`es and generated primitives),
`StandardMaterial3D`, `Texture2D`, and the nodes that place them (`MeshInstance3D`, `Sprite3D`). The render
server never draws these one by one. Every frame it culls them, sorts them, and draws each run of equal
pipeline + material + mesh as **one instanced draw**. A shared, state-hashed pipeline cache means a thousand
materials with the same fixed-function state cost one `VkPipeline`. The same machinery renders shadow casters,
the object-ID picking pass and offscreen `SubViewport`s.

Before M3, every `ShapeBase` (`Box3d`, `Quad`) built its own pipeline, descriptor pool and UBOs. It uploaded the
1200-byte lights UBO per object and drew a flat colour. Those types are gone: old scenes load them as
`MeshInstance3D`s (see [Compatibility](#compatibility)).

Decisions: [ADR 0013 Assimp for import](../../memory/decisions/0013-assimp-for-model-import.md),
[0014 Blinn-Phong now, PBR later](../../memory/decisions/0014-blinn-phong-now-pbr-later.md),
[0015 instanced batching](../../memory/decisions/0015-instanced-batching-instance-buffer.md),
[0016 normal maps without tangents](../../memory/decisions/0016-normal-maps-without-tangents.md),
[0017 on-demand object-ID pass](../../memory/decisions/0017-on-demand-object-id-pass.md),
[0018 removed node types](../../memory/decisions/0018-removed-node-types-upgrade.md),
[0019 one sampler per material](../../memory/decisions/0019-one-sampler-per-material.md),
[0150 PBR shading and sky image-based lighting](../../memory/decisions/0150-pbr-shading-and-sky-ibl.md),
[0151 vertex streams, MultiMesh, visibility ranges and foliage wind](../../memory/decisions/0151-vertex-streams-multimesh-visibility-foliage-wind.md),
[0158 Tree3D, tree materials and TreeScatter](../../memory/decisions/0158-tree3d-tree-materials-treescatter.md),
[0205 spatial shaders](../../memory/decisions/0205-spatial-shaders.md).

## Key types

| Type | File | Role |
|---|---|---|
| `Mesh`, `MeshSurface`, `ArrayMesh` | [Rendering/Resources/Mesh.cs](../../MainframeEngine/Src/Rendering/Resources/Mesh.cs) | Geometry: surfaces (submeshes) with positions, normals, UVs, indices and a default material; `Bounds` (AABB); `Version` |
| `PrimitiveMesh`, `BoxMesh`, `PlaneMesh`, `QuadMesh`, `SphereMesh`, `CylinderMesh`, `CapsuleMesh` | [PrimitiveMeshes.cs](../../MainframeEngine/Src/Rendering/Resources/PrimitiveMeshes.cs) | Generated on first use from a few exported parameters (Godot names and defaults); `FlipFaces`, `Material` |
| `MeshGeometry`, `MeshBuilder` | [MeshGeometry.cs](../../MainframeEngine/Src/Rendering/Resources/MeshGeometry.cs) | Smooth normals; consistent triangle winding for the generators |
| `Material`, `StandardMaterial3D`, `MaterialRenderState`, `AlphaMode`, `CullMode`, `ShadingMode` | [Material.cs](../../MainframeEngine/Src/Rendering/Resources/Material.cs) | Surface shading; the state that selects a pipeline |
| `FoliageMaterial3D`, `FoliageBackFace` | [FoliageMaterial3D.cs](../../MainframeEngine/Src/Rendering/Resources/FoliageMaterial3D.cs) | Leaves, grass, bark: vertex wind, cutout, translucency (ADR 0151) |
| `WaterMaterial3D`, `WaterTextures` | [WaterMaterial3D.cs](../../MainframeEngine/Src/Rendering/Resources/WaterMaterial3D.cs) | Rivers, ponds and the open ocean: flow ripples, reflection, absorption, foam; Gerstner waves, hex-tiled ripples and surf (ADRs 0159, 0298, [water.md](../worlds/water.md#watermaterial3d)) |
| `ShaderMaterial` + `Shader`, `ShaderParameter` | [Rendering/Canvas/ShaderMaterial.cs](../../MainframeEngine/Src/Rendering/Canvas/ShaderMaterial.cs) | A spatial surface shader with per-material parameters (ADRs 0205, 0237, [below](#shadermaterial-spatial-shaders-adr-0205)) |
| `TerrainMaterial3D`, `TerrainSurface` | [TerrainMaterial3D.cs](../../MainframeEngine/Src/Rendering/Resources/TerrainMaterial3D.cs) | The Faceted terrain's look: flat palette colours per surface cell on exact face normals, two-tone bands, a user-channel tint (G8a.4, [Terrain](../worlds/terrain.md#faceted-look)) |
| `TerrainSplatMaterial3D`, `TerrainLayer` | [TerrainSplatMaterial3D.cs](../../MainframeEngine/Src/Rendering/Resources/TerrainSplatMaterial3D.cs), [TerrainLayer.cs](../../MainframeEngine/Src/Rendering/Resources/TerrainLayer.cs) | The Realistic terrain's look: up to 12 splat-weighted PBR layers in texture arrays, its own set 2 and pipeline layout (ADR 0156, [Terrain](../worlds/terrain.md#terrainsplatmaterial3d)) |
| `Texture2D`, `TextureImportSettings` | [Texture2D.cs](../../MainframeEngine/Src/Rendering/Resources/Texture2D.cs) | Images; import settings from `.mfmeta` (see [Asset pipeline](../assets/asset-pipeline.md)) |
| `OrmPacker` | [OrmPacker.cs](../../MainframeEngine/Src/Rendering/Resources/OrmPacker.cs) | Separate occlusion/roughness/metallic maps → one linear ORM texture (ADR 0158) |
| `Texture2DArray`, `Texture2DArrayGpu` (internal) | [Texture2DArray.cs](../../MainframeEngine/Src/Rendering/Resources/Texture2DArray.cs) | Layers of one size on a `2D_ARRAY` image (ADR 0151) |
| `MultiMesh` | [MultiMesh.cs](../../MainframeEngine/Src/Rendering/Resources/MultiMesh.cs) | Many transforms of one mesh (ADR 0151) |
| `GeometryInstance3D`, `MeshInstance3D`, `Sprite3D` | [Scene/Nodes3D/GeometryInstance3D.cs](../../MainframeEngine/Src/Scene/Nodes3D/GeometryInstance3D.cs) | Nodes; `MaterialOverride`, `CastShadows`, `ObjectId`, `VisibilityRangeBegin/End` (+ margins, fade mode), `CustomAabb` |
| `MultiMeshInstance3D`, `MultiMeshGpu` (internal) | [MultiMeshInstance3D.cs](../../MainframeEngine/Src/Scene/Nodes3D/MultiMeshInstance3D.cs), [MultiMeshGpu.cs](../../MainframeEngine/Src/Rendering/Meshes/MultiMeshGpu.cs) | Draws a `MultiMesh` from a persistent instance buffer |
| `MeshVertex`, `MeshVertexExt`, `MeshInstanceData`, `VertexLayouts` | [Rendering/Meshes/MeshVertex.cs](../../MainframeEngine/Src/Rendering/Meshes/MeshVertex.cs) | 32-byte vertex; 20-byte second stream; 84-byte instance (G6.5's decal mask); vertex input layouts |
| `Aabb`, `Frustum` | [Aabb.cs](../../MainframeEngine/Src/Rendering/Meshes/Aabb.cs) | Bounds, transformed bounds, frustum culling |
| `PipelineKey`, `PipelineStateCache`, `ShaderSetId` | [PipelineStateCache.cs](../../MainframeEngine/Src/Rendering/Meshes/PipelineStateCache.cs) | State-hash cache of mesh pipelines |
| `DrawSortKey`, `DrawList<T>` | [DrawList.cs](../../MainframeEngine/Src/Rendering/Meshes/DrawList.cs) | 64-bit sort keys; reusable sorted lists |
| `MeshRenderer` (internal) | [MeshRenderer.cs](../../MainframeEngine/Src/Rendering/Meshes/MeshRenderer.cs) | GPU copies (ref-counted), culling, sorting, instance writes, draws, shadow casters |
| `MeshGpu`, `MaterialGpu`, `TextureGpu` (internal) | [MeshGpuResources.cs](../../MainframeEngine/Src/Rendering/Meshes/MeshGpuResources.cs) | Per-resource GPU state |
| `InstanceBuffer`, `MaterialDescriptorAllocator` (internal) | [InstanceBuffer.cs](../../MainframeEngine/Src/Rendering/Meshes/InstanceBuffer.cs) | Per-frame-slot instance ring; material set pools |
| `PickResult`, `PickHandle`, `ObjectIdPicker` | [ObjectIdPicker.cs](../../MainframeEngine/Src/Rendering/Meshes/ObjectIdPicker.cs) | GPU picking |
| `SubViewport`, `SubViewportCompositor` | [Scene/SubViewport.cs](../../MainframeEngine/Src/Scene/SubViewport.cs), [SubViewportCompositor.cs](../../MainframeEngine/Src/Rendering/Meshes/SubViewportCompositor.cs) | Offscreen views |

## Resources

### Meshes

A `Mesh` has one or more `MeshSurface`s. Each surface is an indexed triangle list (counter-clockwise front faces)
with:

- position, normal and UV arrays, one entry per vertex;
- an optional default `Material`.

Missing normals are generated smooth (area-weighted) at upload, and missing UVs are zero. `Validate()` reports bad
data, and a mesh that fails validation is logged and skipped.

Version tracking:

- `Mesh.Version` changes on any edit, including edits to an `ArrayMesh`'s surfaces. The renderer then re-uploads
  the mesh on the next frame.
- After editing a surface's arrays in place, call `MeshSurface.NotifyChanged()`.

Primitive meshes serialize only their parameters. They regenerate when a parameter changes. All primitives use
these conventions:

- Y is up and front faces are counter-clockwise.
- The UV origin is top-left, matching Vulkan image rows and glTF.
- Shapes are centred on the origin.

| Primitive | Parameters (defaults) | Vertices |
|---|---|---|
| `BoxMesh` | `Size` (1,1,1) | 24 (one UV square per face) |
| `PlaneMesh` | `Size` (2,2) in XZ facing +Y, `SubdivideWidth/Depth` | (w+2)(d+2) |
| `QuadMesh` | `Size` (1,1) in XY facing +Z, `CenterOffset` | 4 |
| `SphereMesh` | `Radius` 0.5, `Height` 1 (ellipsoid when ≠ 2r), `RadialSegments` 64, `Rings` 32, `IsHemisphere` | (rings+1)(radial+1) |
| `CylinderMesh` | `TopRadius`/`BottomRadius` 0.5, `Height` 2, `RadialSegments` 64, `Rings` 4, `CapTop/CapBottom` | side grid + caps |
| `CapsuleMesh` | `Radius` 0.5, `Height` 2 (caps included), `RadialSegments` 64, `Rings` 8 per hemisphere | 2(rings+1)(radial+1) |

The generators add triangles through `MeshBuilder`, which orients each triangle to agree with its vertex normals.
The unit tests check the winding, outward normals, counts and bounds of every primitive.

### Vertex streams (ADR 0151)

A surface can carry two optional per-vertex arrays (Godot's `ARRAY_COLOR` and `ARRAY_CUSTOM0`). Both serialize like
the other arrays (JSON float arrays in `.mfscene`/`.mfres`) and must be empty or one per position (`Validate`).

| Array | Meaning | Missing |
|---|---|---|
| `Colors` (`Vector4[]`, RGBA 0..1, authored in sRGB) | Lit materials multiply their albedo by it (alpha too) | opaque white |
| `Custom0` (`Vector4[]`) | Free data. Foliage reads x = wind weight (0 at the trunk base, 1 at the tips), y = branch level / 4 (1 = leaf), z = wind phase 0..1, w = ambient occlusion | zero |
| `Custom1`, `Custom2` (`Vector4[]`, ADR 0172) | The hierarchical wind's pivots: xyz = the object-space base of the vertex's level-1 (`Custom1`) and level-2 (`Custom2`) branch, w = its stiffness (0 = no pivot data, the simple wind; ≥ 1 000 rigid) | zero |

- A mesh with a stream on any surface uploads a **second vertex buffer** covering all its vertices:
  `MeshVertexExt`, 20 bytes per vertex (RGBA8 unorm colour, then float4 custom0), bound at **binding 2**. Surfaces
  without streams get the defaults in it. A mesh drawn with a material that always reads it (`FoliageMaterial3D`)
  gets the buffer on demand (`MeshGpu.EnsureStreams`), filled with defaults.
- **The wind stream** (ADR 0172): `Custom1` and `Custom2` upload as a third vertex buffer, `MeshVertexWind` (two RGBA16F,
  16 bytes per vertex), at **binding 4**, locations 14 and 15. Only the foliage pipelines (colour, prepass and both
  casters) declare it, and they always bind it: a mesh without the arrays gets zeros on demand, which keep the old wind.
- `MeshVertex` stays 32 bytes and `PrimitiveMesh`es never have streams. Shadow casters read binding 0 only, except
  the foliage casters.
- Lit surfaces with a stream draw with `VertexLayoutId.MeshInstancedExt` (part of `PipelineKey`):
  `Mesh/MeshExt.vk.vert` passes the colour (sRGB → linear) at location 3, and `Mesh.vk.frag` multiplies the albedo by
  it when **specialization constant 1** (`kVertexColor`) is set. Every other pipeline sets it to 0, and
  `Mesh.vk.vert`/`MeshOutline.vk.vert` write a constant white that is never read, so surfaces without streams shade
  bit-exactly as before. Outlines and the ID pass never read the stream.

### StandardMaterial3D

The shading is PBR by default (`ShadingMode.Pbr`, [ADR 0150](../../memory/decisions/0150-pbr-shading-and-sky-ibl.md):
Cook-Torrance GGX + Lambert, ambient and reflections from the sky, see [Lighting](lighting.md#pbr); the default since
[ADR 0255](../../memory/decisions/0255-pbr-is-the-default-shading.md), as Godot's), Blinn-Phong
([ADR 0014](../../memory/decisions/0014-blinn-phong-now-pbr-later.md)) or unshaded. `StandardMaterial3D.Default`, the
material of surfaces without one, is PBR too. `StandardMaterial3D` is serialized version 2: a version 1 material (written
when Blinn-Phong was the default) without a `ShadingMode` loads as `BlinnPhong`, and the next save writes it. Like every
colour in the engine, colours are authored in sRGB and converted to linear when packed.

| Group | Properties |
|---|---|
| Albedo | `AlbedoColor` (alpha too), `AlbedoTexture` (× colour) |
| Normal map | `NormalTexture` (tangent space, OpenGL/glTF convention: +Y up), `NormalScale` |
| Specular | `Specular` (strength, default 0.3), `Shininess` (exponent, default 32): the old shape shader's values; Blinn-Phong only |
| PBR | `Metallic` (0), `Roughness` (perceptual, 1), `AmbientOcclusion` (1), `OrmTexture` (linear: R occlusion, G roughness, B metallic, glTF's and Godot's ORM packing; multiplies the three values); `ShadingMode.Pbr` only |
| Emission | `EmissionColor`, `EmissionEnergy` (can exceed 1: HDR), `EmissionTexture` |
| Transparency | `Transparency`: `Opaque`, `Cutout` (discard below `AlphaCutoff`), `Blend` (straight alpha, back to front, no depth write in the scene pass, casts no shadow; with TAA it writes its depth and motion vectors just before the resolve unless `OutputDepthAndVelocity` is off, ADR 0305); `NoDepthTest` (Godot's `no_depth_test`: drawn in the transparent pass with no depth test or writes; the object-ID pass still depth-tests it; ADR 0200) |
| Rendering | `ShadingMode` (`BlinnPhong`, `Unshaded`, `Pbr`), `CullMode` (`Back`, `Front`, `Disabled`), `DoubleSided` (cull nothing, back faces lit with the flipped normal), `RenderPriority` (transparent order) |
| UV | `UvScale`, `UvOffset` |
| Particles (ADR 0206) | `BlendMode` (`Mix`, `Add`), `VertexColorUseAsAlbedo`, `BillboardMode` (`Disabled`, `Enabled`, `FixedY`, `Particles`): honoured by [`GpuParticles3D`](particles-3d.md) draw passes only; mesh surfaces always mix and are not billboarded |

Each property setter bumps `Material.Version`. On the next frame the renderer:

- re-uploads the parameter UBO;
- rewrites the descriptor set if a texture changed;
- re-resolves the pipelines if `RenderState` changed.

`StandardMaterial3D.Default` (white, lit, opaque) is used when a surface has no material. Other `Material`
subclasses (apart from `OutlineMaterial3D`, `FoliageMaterial3D`, `WaterMaterial3D`, `TerrainSplatMaterial3D`, `TerrainMaterial3D` and a spatial
`ShaderMaterial`, below) are not supported by the renderer yet: they draw with the default material and log a warning once.

### Next passes and OutlineMaterial3D (ADR 0132)

- **`Material.NextPass`** (Godot's `next_pass`): a material drawn after this one over the same surfaces. Chains are
  followed for up to `Material.MaxPassChain` (8) materials, so a cycle stops there. Changing any `NextPass` bumps
  `Material.ChainGeneration`, which makes nodes re-resolve their chains.
- **`OutlineMaterial3D`**: Godot's common inverted-hull outline shader as a built-in material.
  - Properties: `Color` (sRGB) and `Width` (render-target pixels).
  - Front faces are culled and it is unshaded and blended, like the Godot shader, which writes `ALPHA`. It casts no
    shadow.
  - `Mesh/MeshOutline.vk.vert` pushes each vertex along its clip-space normal by `Width` pixels, using Godot's
    formula (the model-view 3×3, not the normal matrix). The surface drawn before it hides everything but the rim.
  - Hard-edged meshes show gaps at their corners: each face's vertices move along that face's own normal. Godot's
    shader does the same.

### FoliageMaterial3D (ADR 0151)

A built-in material for leaves, grass and bark, following the `OutlineMaterial3D` pattern: its own shader set
(`ShaderSetId.MeshFoliage`: `Foliage/Foliage.vk.vert` + `.frag`), the `StandardMaterial3D` set-2 layout, and always the
`MeshInstancedExt` vertex layout.

| Group | Properties |
|---|---|
| Albedo | `AlbedoColor`, `AlbedoTexture` (× colour × vertex colour) |
| Normal map | `NormalTexture`, `NormalScale` |
| Alpha | `AlphaCutout` (default on; off for bark), `AlphaCutoff` (0.5), `AlphaDither` (default off; on for `TreeMaterials`' leaves): under TAA the cutout is dithered across a derivative-wide edge and TAA resolves it to smooth coverage (ADR 0166, `include/alpha_dither.slang`, `pbr.w`); without TAA the plain test |
| Lighting | `BackFace` (`Flip` the normal, `Keep` it for custom canopy normals, `Cull`), `Translucency` (0..1, default 0.5), `ShadingMode` (`BlinnPhong`, `Unshaded`, `Pbr`), `Roughness` (0.8), `OrmTexture` (PBR only: multiplies the roughness, metallic 0 and the vertex AO; tree bark, ADR 0158) |
| Wind | `WindStrength` (scales the world's wind, 1), `WindBranchBend` (1), `WindTrunkSway` (1; the hierarchical wind only, ADR 0172) |
| ADR 0172: translucency | `TranslucencyColor` (white), `TranslucencyScatter` (4), `ThicknessTexture` (linear, in the emission slot: R thickness, G AO; a cluster atlas's): with it the back-light is thickness-driven wrap transmission |
| ADR 0172: alpha | `AlphaAntialiasingMode` (Godot's: `Off`, `AlphaToCoverage` = the dither above with an edge of `AlphaAntialiasingEdge`, 0.3), `ShadowDensity` (1: the share of the cutout cast into directional and spot shadow maps) |
| ADR 0172: bark | `MossCoverage` (0), `MossColor`, `MossPatchSize`; `DetailScale` (0 = off), `DetailStrength`: the normal map again at a finer tiling (UDN) |
| ADR 0172: levels | `InstanceVisibility`, `InstanceVisibilityBegin`/`End`/`Margin`: a per-instance visibility range (instanced tree levels) |

- **Wind** (`include/wind.slang`, `windOffset`): the world's wind from `WorldEnvironment` (`frame.wind`,
  `frame.windParams`) and the time `frame.clip.z`. `Engine` sets `FrameContext.Time` to the summed tree deltas,
  wrapped every hour, so `--fixed-fps` runs are deterministic (frame N is N / 60 s in the render tests).
  - **Flutter**, a port of Ez Tree's leaf shader: `0.5 sin(ωt + o) + 0.3 sin(2ωt + 1.3o) + 0.2 sin(5ωt + 1.5o)`, with
    `o = 2π · simplex3(worldPos / noise scale)` (ashima webgl-noise) and ω = 2π · `WindFrequency`. It moves leaves
    only (`Custom0.y` ≥ 0.999), more towards the tip (`1 − uv.v`), along the wind plus a turbulence share sideways:
    up to `kLeafFlutter` = 0.12 m per unit of strength.
  - **Branch bend** (not in Ez Tree): a lean downwind of up to `kBranchBend` = 0.35 m × `Custom0.x²`, oscillating
    slowly (0.37 ω) with the phase `Custom0.z`.
  - **Gusts** (G8e.5, [ADR 0278](../../memory/decisions/0278-gusts-on-the-simple-wind.md)): with
    `WorldEnvironment.WindGusts` > 0 (`frame.windParams.w`; 0 by default) the strength is scaled by
    `1 + WindGusts · windGust(worldPos)`, the slow simplex field (features of about 60 m) rolling downwind that the
    hierarchical trees gust with (± 40 % at their instance origin), so grass and the treetops gust together. The Forest
    uses 0.4.
  - The noise is sampled in world space, so instances of one mesh sway out of step. Normals are not bent.
- **Fragment**: cutout against `AlphaCutoff`, the back-face mode, then `foliageLight(...)` (`shadeLightsBlinnPhong`
  with a highlight derived from `Roughness`, the ambient term darkened by `Custom0.w`; a w of 0 means no AO data)
  plus `foliageTranslucency(...)`: the first directional light shining through the leaf where it hits the other side,
  brighter towards the light, shadowed like the light. `foliageLight` is the one place to switch to PBR.
- **Parameters** share the material block (`include/foliage.slang`), 160 bytes since ADR 0172: `emission` =
  (translucency, wind strength, branch bend, trunk sway), `params` = (specular, shininess, cutoff — 0 when not cut out,
  normal scale), `flags.z` = back-face mode + 1, `pbr.w` = the dither edge (0 off, 1 `AlphaDither`, 2 × edge
  `AlphaToCoverage`), and four foliage vectors: `foliage0` = (scatter, translucency colour), `foliage1` = the
  per-instance range (begin, end, margin, on), `foliage2` = (moss coverage, detail tiling, detail strength, 1 / moss
  patch size), `foliage3` = (moss colour, shadow density). Every default packs to the old look.
- **Per-instance visibility range** (ADR 0172): the vertex stages measure the instance origin's distance to the camera
  and collapse instances outside [begin − margin, end + margin) before any wind math; inside the margins the colour pass
  and the prepass discard against complementary dither thresholds (`distanceFadeKeeps`: IGN under TAA, Bayer without),
  so two levels cross-fade; casters switch hard at the range ends (outside coarse passes). The material then counts as a
  cutout.
- **Prepass** (ADR 0163/0172): `Foliage/FoliageDepth.vk.vert` + `.frag` (wind now and a frame ago, the same cutout and
  bands); prepassed foliage then draws under `EQUAL` without discards, like every prepassed cutout. The foliage and
  impostor colour and prepass vertex shaders get an invariant position (`SpirvInvariance`, applied by
  `ShaderModuleCache` at load: `OpDecorate Position Invariant`), since the long wind otherwise rounds differently in the
  two modules and `EQUAL` dropped whole cards.
- **Shadows**: foliage casters always bind the material (set 1 of the cutout layouts) and run
  `Shadows/Shadow2DFoliageInstanced` / `ShadowPointFoliageInstanced`, which call the same `windOffset`. The caster
  layouts cannot see `frame`, so the renderer pushes the wind, wind parameters and time (48 bytes) at push-constant
  offset 0 before the first foliage run of a pass (the instanced casters never read that range; point casters keep
  the light at offset 64). Opaque foliage (bark) has a cutoff of 0, so the alpha test never discards. Directional and
  spot casters use `Shadows/ShadowFoliageCutout.vk.frag` (ADR 0172): the cutout, then `ShadowDensity` below 1 keeps that
  share of the texels by a stable 4 × 4 Bayer pattern on the shadow map (`include/shadow_density.slang`), which the
  PCF/PCSS kernel reads as a partial shadow. Since ADR 0172 the push block is 64 bytes: the camera position (per-instance
  ranges) and, for directional passes, whether the pass is coarse and the direction towards the light.

### ImpostorMaterial3D (ADR 0172)

Draws a `TreeImpostor` ([procedural-trees.md](../worlds/procedural-trees.md#impostors-and-per-instance-levels)): its own shader
set (`ShaderSetId.MeshImpostor`: `Impostor/Impostor.vk.vert` + `.frag`, `VertexLayouts.ImpostorAttributes`: the corner
UV and the model rows), the `StandardMaterial3D` set-2 layout (albedo atlas, normal + depth atlas, the detail atlas in
the emission slot), a prepass set (`MeshDepthImpostor`) and a directional caster (`Shadow2DImpostorInstanced` +
`ShadowImpostorCutout`, facing the baked view nearest the light). Exports: the atlases, `Frames`, `Hemi`, `Center`,
`Radius`, `DitherViews`, `AlbedoColor`, `AlphaCutoff`, `AlphaAntialiasingMode`/`Edge`, `Translucency` (colour, scatter),
`LeafRoughness`, `BarkRoughness`, `ShadowDensity` (packed in `emission.y`) and the per-instance range. Cut out,
double-sided. `TreeImpostor.CreateMaterial()` makes one per use.

### Terrain blend (ADR 0175)

`StandardMaterial3D.TerrainBlend` (0–1, default 0) and `TerrainBlendHeight` (0.3 m) make a PBR surface take on the terrain
below it near the ground, the way Unreal's runtime virtual texture blends boulders and logs into the landscape: within
the height above the world's `Terrain3D.MacroTexture` ground (its macro texture, [Terrain](../worlds/terrain.md#macro-texture-adr-0175)),
`Mesh/Mesh.vk.frag` blends albedo, roughness and (85 %) the normal towards the macro texel below and fades metallic,
with an edge broken by two octaves of 3D value noise (±60 % of the height) and raised a third on faces that look up
(`include/terrain_macro.slang`: `terrainMacroSample`, `terrainBlendFactor`). Off (0), outside the terrain or without a
macro texture in the world nothing changes; the test is uniform, the macro lookups use the gradients taken first. Packed
in `MaterialParams.TerrainBlend` (x strength, y height). Instanced `MultiMesh` props blend too (the Forest's twigs and
pebbles).

### Per-instance colour variation (ADR 0175)

`FoliageMaterial3D` and `ImpostorMaterial3D` have `InstanceValueJitter` and `InstanceHueJitter` (0–0.5, default 0):
each instance's albedo is scaled by 1 ± value and shifted warmer (towards olive and yellow) or cooler (blue-green) by up
to hue, from a PCG hash of the instance transform's translation quantised to 1/16 m (`InstanceVariation` in C#,
`include/instance_variation.slang`: `instanceTint`). Nothing is stored per instance: `Foliage.vk.vert` multiplies it into
the vertex colour, `Impostor.vk.vert` passes it flat to the fragment, so a tree's mesh levels and its impostor agree.
`TreeScatter.InstanceValueJitter` / `InstanceHueJitter` put it on the scatter's own copies of its materials. Packed in
`MaterialParams.Variation`; the block is 192 bytes (`variation`, `terrainBlend` after the foliage block).

### Binding budget (ADR 0172, 0175)

Foliage, impostors and their prepasses and casters bind nothing new: the colour pipelines use the mesh pipeline layout
(set 0's eight images, set 1's three, set 2's four: 15 sampled images and 12 samplers in the fragment stage, ADRs 0285, 0297), the wind stream
is a vertex buffer, the thickness and impostor detail maps use the emission slot, and moss and detail normals reuse the
normal map. The limit that binds on MoltenVK is the **sampler** count (`maxPerStageDescriptorSamplers` 16; sampled
images are 256 per stage on Apple GPUs, `vulkaninfo`): ADR 0175's terrain macro texture (set 0 binding 7) is a sampled
image without a sampler, as is the water scene copy's fp32 depth (ADR 0298); ADR 0297's cloud field (binding 12) is a
combined image sampler, so the water-scene layout is at 19 images and 15 samplers; the terrain splat set, whose splat maps
are the layers of one array, is at 18 images (with ADR 0301's height array) and 15 samplers.

### WaterMaterial3D (ADR 0159)

The built-in water material (`ShaderSetId.MeshWater`: `Water/Water.vk.vert` + `.frag`, always `MeshInstancedExt`; it
reads `Custom0` = column depth, flow, foam). Blended: it goes to the transparent list and casts no
shadow. It writes depth (#486), but last: its colour pipeline writes none, and `MeshRenderer.DrawDepthAfterBlended` draws
it again after the view's blended meshes, particles and labels with a depth-only pipeline (`PipelineKey.DepthOnly`: no
fragment stage, no colour writes), so blended things under the surface are not cut by it
([Water](../worlds/water.md)). It reuses the `StandardMaterial3D` set-2 layout (`MaterialParams.From(WaterMaterial3D)`; the albedo slot holds
the foam mask, the normal slot the ripple normals, both built in when null: `WaterTextures`). The open-ocean exports
(ADR 0298: waves, hex-tiled ripples, macro variation, surf) fill the block's foliage slots, which water never used, and
with `WaveDisplacement` the vertex stage moves the surface by the waves and passes the rest XZ to the fragment stage
(a varying every water fragment shader reads). `Ocean3D` draws it on a camera-centred clipmap of `MultiMesh` patches.
The shading, exports and packing are in [water.md](../worlds/water.md#watermaterial3d) and [Open ocean](../worlds/water.md#open-ocean).

### TerrainSplatMaterial3D (ADR 0156)

The Realistic terrain's material; the shading and properties are in [Terrain](../worlds/terrain.md#terrainsplatmaterial3d). In
the mesh renderer it is the one material with **its own set 2**, kept to two contained changes:

- `MeshRenderer.TerrainSplat.cs` (a partial of `MeshRenderer`) owns a second set layout (b0 `TerrainSplatParams` UBO,
  432 B; b1 layer sampler: linear, repeat, anisotropic, mipmapped; b2 map sampler: linear, clamp; b3–b5 the albedo,
  normal and ORM `Texture2DArray`s; b6 the terrain's splat maps as one `Texture2DArray`, two layers or three with
  layers 8–11, `TerrainData.GetSplatArray`; b7 the height array: BC4 for block-compressed layers, else the RGBA8 albedo
  array again, whose alpha the shader reads, ADR 0301), a second pipeline layout
  (`Frame.CreatePipelineLayout(shadows, [splat layout])`, so sets 0 and 1 and the push range are identical to the mesh
  layout's and stay bound) and its own `MaterialDescriptorAllocator` (pools sized per layout). `PrepareMaterial`
  calls `PrepareSplat` for splat materials: re-pack the arrays when `TerrainLayerPacker.ContentStamp` (layer
  textures and their versions, the size) changes (block-compressed packs run on the thread pool and the old arrays
  stay bound until they are ready, [Texture compression](../assets/texture-compression.md#terrain-arrays)), follow the terrain's weight-map array (a `Texture2DArrayGpu`, new
  when the data hands out a new array),
  upload the parameters on a material version change, rewrite the set when an image moved. ADR 0296: terrain chunks
  acquire their splat material as (material, terrain), so each terrain sharing one material has its own `MaterialGpu`,
  `TerrainSplatGpu` (weight maps, set) and draws; the packed arrays and the parameter UBO are one `TerrainSplatArrays`
  per material, prepared once a frame and reference-counted by those entries.
- `ShaderSetId.MeshTerrainSplat` (`Mesh/Mesh.vk.vert` + `Terrain/TerrainSplat.vk.frag`, `MeshInstanced` layout): the
  pipeline factory picks the splat pipeline layout for it, and `DrawList` binds `MaterialGpu.Splat.Set` with that
  layout for its colour draws. The material also keeps an ordinary default set 2, which the object-ID pass binds with
  the shared layout; shadow casters are opaque and bind no material. Draws sort by pipeline first, so the layout
  switch happens once per list.

### ShaderMaterial: spatial shaders (ADR 0205)

A `ShaderMaterial` whose `Shader` is a spatial surface shader (`import mainframe.spatial;`, ADR 0237) draws with that
shader's own SPIR-V in every pass: the colour pass, the depth prepass and velocity, both shadow casters and the object-ID
pass (the contract, built-ins and passes are in [Shaders → Surface shaders](../shaders/shaders.md#surface-shaders)). `MeshRenderer.Spatial.cs` (a partial, like the terrain splat's)
keeps it apart from the built-in materials:

- **Per shader** (`SpatialShaderGpu`, created on first use, kept until the renderer is disposed): a set layout (b0 the
  uniform block, b1…n combined image samplers, then b(n+1) the globals block when the shader has `struct Globals`; vertex
  and fragment stages), the globals block itself (a device-local UBO rewritten from `GlobalShaderParameters.Write` when
  `RenderServer`'s global values change, ADR 0308; every material set of the shader binds it), a pipeline layout from
  `Frame.CreatePipelineLayout(shadows, [that layout])` (sets 0 and 1 and the push range equal the mesh layout's, so they
  stay bound), two caster layouts (`ShadowSystem.CreateMaterialCasterLayout`: set 0 the light matrix, set 1 this set, the
  cutout layouts' push range), a `MaterialDescriptorAllocator` and its caster pipelines (`ShadowSystem.BuildCasterPipeline`,
  per point/cull/mirrored). Its dense id is `PipelineKey.UserShader`.
- **Per material** (`MaterialGpu.Spatial`): the std140 block in a device-local UBO (written from `Shader.WriteUniformBlock`
  on a version change: the parameters over the shader's defaults, `[color]` vectors to linear), a `TextureGpu` per
  texture (sRGB for `[color]`) with a shared sampler per filter/address mode (`[filter]`/`[repeat]` override the texture's), and its
  set. The material also keeps the default set 2 (unused). `MaterialGpu.ColorShaders` is `MeshSpatial`; its prepass set
  `MeshDepthSpatial`, its ID set `MeshObjectIdSpatial` (`MaterialGpu.IdShaders`).
- **Pipelines** key by (`MeshSpatial`/`MeshDepthSpatial`/`MeshObjectIdSpatial`, the material's state, `UserShader`) in the
  shared cache; always `MeshInstancedExt` (the second stream is ensured, for color and custom0); the vertex attributes are
  the `VertexLayouts.SpatialAttributes` the compiled vertex stage reads (`SpirvInputs`). Blend: `Blend.Add` →
  `BlendMode.Additive`, `Blend.PremulAlpha` → `Premultiplied`, else `Alpha`. Next passes and overlays get a depth bias of
  −2 (constant) and −1 (slope) towards the camera.
- **Draws** bind the material's own set with its shader's layout in the colour, prepass and ID passes; casters bind it as
  set 1 and receive the foliage casters' push block (time, camera). Every spatial surface casts through its own caster
  (`ShadowCasterItem.Spatial`), opaque ones too, since `vertex()` may move it.
- **State** (`ShaderMaterial.RenderState` = the shader's): the `[alpha]` mode, the cull mode, `DepthDraw`
  (`MaterialRenderState.DepthDraw`: `DepthDraw.Always` writes depth even when blended, `DepthDraw.Never` never, and is
  not prepassed) and `[noDepthTest]`.
- **Saved** as `ShaderParameters` (`ShaderParameter` records in `.mfres`/`.mfscene`: `{"name", "value"}` with a number, bool,
  vector array or `{"res"}`, or `{"name", "array"}`).

A shader without SPIR-V or a layout file (never built) draws with the default material and a warning, like an unsupported
material.

### Texture2D

Images load through `ResourceLoader` with their `.mfmeta` import settings (see
[Asset pipeline](../assets/asset-pipeline.md#textures)). A texture's colour space can depend on its usage. With
`colorSpace: auto`, the renderer uploads it once per colour space its users need:

- `R8G8B8A8_SRGB` for albedo and emission slots;
- `R8G8B8A8_UNORM` for normal maps.

With `.mfmeta` `compression` (ADR 0301) the upload is block-compressed by slot instead (`TextureSlot`: albedo, normal,
data, canvas; BC7 sRGB, BC5, BC7 UNORM, RGBA8 for `auto`), and `.ktx2` files upload their stored levels; the
renderer keys uploads by texture, colour space and slot. Shaders read normal maps with `unpackNormal` (z rebuilt from
x and y), so BC5 and RGBA8 normals read alike. See [Texture compression](../assets/texture-compression.md).

`ImportSettings` set `Srgb` or `Linear` force one space. Uploads go through the upload queue, and when
`Mipmaps` is set the mip chain is generated on the GPU by blits. With `PreserveAlphaCoverage` (ADR 0172, `.mfmeta`
`preserveAlphaCoverage`, `alphaCoverageCutoff`) the chain is built on the CPU instead (`MipChain`: box filter, colour
in linear light for sRGB, each level's alpha scaled so the share of texels passing the cutoff matches level 0's; Castaño
2010) and uploaded with the image (`GpuTexture` provided mips), so cut-out leaves keep their density in the distance. Each upload gets its own sampler: filter, wrap,
and anisotropy, clamped to `IVulkanContext.MaxSamplerAnisotropy`. The renderer enables `samplerAnisotropy` when the
device has it.

Textures created in code (`FromPixels`, `FromEncoded`) are not saved with scenes. Only file-backed textures
persist, as references.

### Texture2DArray (ADR 0151)

Layers of RGBA8 images of one size, sampled as one texture (Godot's `Texture2DArray`), for the terrain's splat
layers (wave 2):

- built with `Texture2DArray.FromImages(IReadOnlyList<Texture2D>)` (decoded; every image must be the size of the
  first), `FromImages(width, height, IReadOnlyList<byte[]>)` or `new Texture2DArray(width, height, layers, rgba)`;
- `GetLayerPixels`, `SetLayerPixels` (bumps `Version`: the whole array re-uploads), `ImportSettings` (colour space
  with `Auto` = sRGB for colour use, mipmaps, filter, wrap, anisotropy);
- on the GPU: `GpuTexture.Create2DArray` (one image, `ArrayLayers` = layers, a `2D_ARRAY` view, mips blitted for every
  layer). `Texture2DArrayGpu` is the `TextureGpu`-shaped helper (`Update()` uploads on a version change) that the
  material binding it owns: `TerrainSplatMaterial3D`'s three layer arrays and the terrain's splat-map array;
- runtime-only: the pixels are not saved with scenes;
- block-compressed (ADR 0301): `new Texture2DArray(CompressedImage, settings)` holds a stored mip chain
  (`Texture2DArray.Levels`) that uploads as is (`GpuTexture.CreateFromLevels`, decoded on the CPU when the device lacks
  the format); its layers cannot be read or replaced as RGBA8. The terrain packs these
  ([Texture compression → Terrain arrays](../assets/texture-compression.md#terrain-arrays)).

## Nodes

| Node | Draws | Notes |
|---|---|---|
| `GeometryInstance3D` | — | Base: `MaterialOverride` (all surfaces), `MaterialOverlay` (drawn over every surface, with its next passes), batched by the server (never calls `Draw`), `ObjectId` = `NodeId` |
| `MeshInstance3D` | `Mesh` | Primitives, imported models, procedural meshes |
| `Sprite3D` | a `QuadMesh` sized `Texture` px × `PixelSize` | `Modulate`, `Shaded` (default unshaded), `DoubleSided` (default true), `AlphaCut` (`Disabled` = blend, `Discard` = cutout), `Offset`, `Billboard` (`Disabled`/`Enabled`/`FixedY`; see [Billboards](#billboards-adr-0199)), `FlipH`/`FlipV` (UV flips) |
| `MultiMeshInstance3D` | every instance of its `Multimesh` | One render item; see [MultiMesh](#multimesh-adr-0151) |

Every `GeometryInstance3D` has Godot's **visibility range** (`VisibilityRangeBegin`, `VisibilityRangeEnd`, 0 =
unbounded): the instance draws, in the main pass and the shadow passes, only while the distance from the view's
camera to the centre of its world AABB is in [begin, end). `VisibilityRangeFadeMode.Self` with
`VisibilityRangeBeginMargin`/`EndMargin` dithers the instance in and out over a band of ± the margin around each end
([Rendering features: visibility-range fade](rendering-features.md#visibility-range-fade-309)). The counter
`MeshDrawStats.OutOfRange` counts the skipped instances.

`GeometryInstance3D.CustomAabb` (Godot's `custom_aabb`, runtime only) replaces the node's local bounds — the mesh's, or a
multimesh's over all its instances — for frustum culling, shadow-caster culling and the visibility range. Levels of
detail of one object have different bounds, so their range distances would differ and, near a switch, two levels (or
none) would draw; `Tree3D` and `TreeScatter` give every level the union of their bounds (ADR 0158).

### MultiMesh (ADR 0151)

`MultiMesh` (a resource) holds one `Mesh` and many transforms; `MultiMeshInstance3D.Multimesh` draws it:

- `InstanceCount` (resizing resets every transform to identity), `VisibleInstanceCount` (-1 = all; draws the first
  n), `SetInstanceTransform`/`GetInstanceTransform`, the bulk `SetTransforms(ReadOnlySpan<Transform3D>, start)`, and
  `Transforms` (serialized). `GetAabb()` is the mesh's bounds under every drawn transform, cached per version, or
  `CustomAabb` when set.
- A `MultiMeshInstance3D` is **one render item**: frustum-culled by the world AABB of all its instances, one draw
  item per surface (never merged with other items), one instanced draw per surface with `instanceCount` = the drawn
  instances, materials resolved as for `MeshInstance3D`.
- Its instances live in a **persistent device-local buffer** (`MultiMeshGpu`) in the 84-byte `MeshInstanceData`
  layout, in world space (instance transform × node transform) with the node's object id. It is rebuilt only when
  the multimesh's version, the node's transform or the mesh's bounds change. With the same multimesh and instance
  count the buffer is rewritten in place through the upload queue (0 B; the copy is recorded after earlier frames'
  reads); otherwise a new buffer replaces the old one, which the deletion queue frees after frames in flight. A static multimesh costs one comparison per frame. A
  moving node re-uploads every frame it moves. The buffer belongs to the node: two nodes sharing a `MultiMesh` have
  one each.
- Shadow casters draw the same buffer instanced (one run per surface per pass); the object-ID pass writes the node's
  id for every instance, so picking selects the node.
- **Motion vectors** (#300, Unreal's per-instance previous transforms): with `MultiMesh.KeepPreviousTransforms` (saved,
  off by default), a rebuild in the frame right after the last update writes the other buffer of a pair and binds last
  frame's at binding 3, so instances moved every frame (crowds, traffic) and a moving node write their own motion and
  stay sharp under TAA. A frame without a rebuild binds the instances again (zero velocity); a multimesh not updated
  in the frame before, or whose instance count changed, moves without a trail. Reusing an instance index for an
  unrelated object draws one frame of wrong motion. Off, instances are drawn as still. The pair costs a second buffer
  once the multimesh moves.
- **Changing only `VisibleInstanceCount` uploads nothing** (ADR 0157): the buffer holds every instance, and
  `MultiMesh` keeps an internal content version (mesh, count, transforms) apart from `Version`, so the renderer only
  moves its draw count and bounds — per-frame thinning (terrain foliage) is 0 B. `CustomAabb` (runtime only, empty by
  default) replaces the computed bounds, so such changes do not walk the instances either.
- **GPU instances** (GPU-driven rendering phase 2): `MultiMesh.GpuInstances` (a `GpuInstanceSource`, runtime only)
  draws a list of `MeshInstanceData` and a count that a compute pass writes, with one indirect draw per surface in
  every pass, instead of the transforms; see [Compute → GPU instance sources](../shaders/compute.md#gpu-instance-sources).
- Instances with a negative-determinant transform are not drawn mirrored (only the node's transform picks the
  winding). No per-instance colour yet.
- **Custom data** (ADR 0205, Godot's `use_custom_data`): with `UseCustomData`, each instance has a `Vector4`
  (`SetInstanceCustomData`, `CustomData`, saved) that spatial shaders read as `INSTANCE_CUSTOM`. It travels in
  `MeshInstanceData`'s padding as four halves (offset 68), with the instance index (`INSTANCE_ID`, offset 76); plain
  instances carry zeros. The 80-byte layout is unchanged.

A node's material for surface *i* is resolved in this order: `MaterialOverride`, then the mesh surface's material,
then `StandardMaterial3D.Default`.

GPU references are resolved when the node is first drawn, and again when the following change:

- its mesh object, or the mesh's upload generation;
- its override or overlay;
- any material's next pass (`Material.ChainGeneration`);
- a subclass stamp (Sprite3D).

**Extra passes** (`GeometryInstance3D.GpuExtraPasses`) are resolved with the materials:

1. each surface material's next-pass chain;
2. then the overlay and its chain, over every surface.

An extra pass becomes a draw item in the opaque or transparent list, chosen by its own material's state. Its pipeline
tests depth closer-or-equal (`DepthConvention.CloserOrEqual`, `GreaterOrEqual` under reversed depth, ADR 0288), so it lands exactly on the surface drawn before it. Extra passes cast no shadow, and the
object-ID pass skips them.

The references are released when the node is freed, or at server shutdown.

## Frame

```mermaid
flowchart LR
    P["RenderServer.PrepareFrame (before BeginFrame)<br/>sync node → MeshGpu/MaterialGpu (uploads join the frame)<br/>cull vs camera frustum · build keys · sort"] --> S["RenderShadows<br/>cull casters per pass · write their instances · one instanced draw per run per pass"]
    S --> O["RenderOffscreen<br/>SubViewports (HDR pass → ID pass → tonemap)<br/>root object-ID pass when picks are pending"]
    O --> D["RenderPrepass (when a post effect needs it, ADR 0163)<br/>opaque/cutout runs → scene depth + velocity"]
    D --> M["RenderMain (scene pass)<br/>sky · visuals with priority &lt; 0 · opaque/cutout runs · other visuals · transparent back to front"]
```

### Build (`MeshRenderer.Prepare`, once per view per frame)

For every `GeometryInstance3D` in the world that is visible in the tree and has a mesh. Most are taken from the
[render world](render-world.md), which reads only changed nodes and culls on all cores into batches of equal draws; the steps
below are the same, but one draw item stands for the whole batch. Skinned meshes, sprites, multimeshes, blended materials and
fading instances go through them one by one:

1. **Sync**: compare against the node's resolved references. When they differ, acquire the new `MeshGpu` and
   `MaterialGpu`s and release the old ones (reference-counted, shared across nodes). Each mesh and material is then
   refreshed at most once per frame: re-upload on a version change, rewrite the material set if one of its textures
   was re-uploaded.
2. **Shadow casters**, main view only (batched instances have none: each pass finds them in the render world): one entry per surface whose material casts shadows, with its world bounds, at the
   level of detail the camera picked. The key is (cull mode, mirrored, cutout material, mesh, surface, level). Casters are not culled against the camera but
   against each shadow pass (see [Shadow system](shadow-system.md#caster-culling)).
3. **Cull**: transform the mesh `Aabb` by the model matrix (Arvo's method), then test it against the camera
   `Frustum` (planes from the view-projection, Vulkan's [0, 1] depth).
4. **Keys**: one draw item per surface (`DrawSortKey`).
   - **Opaque/cutout**: `[pipeline 12 bits][material 20][mesh 17][surface 12][lod 3]` (G6.4: the level of detail
     picked by projected error, [Rendering features → LOD](rendering-features.md#levels-of-detail-g64)).
   - **Transparent**: `[render priority 8][inverted view depth 32][pipeline 12][material 12]`. This sorts
     back to front within a priority.
5. **Sort**: sort `(key, index)` pairs with `Span.Sort`. Only keys and indices move. The `DrawList`s grow and are
   reused, so a steady-state build allocates nothing.

The per-instance mirrored flag (negative determinant) selects a pipeline whose front face is clockwise. This keeps
culling and `gl_FrontFacing` right under negative scale.

### Record

- **Preparation epoch**: `PrepareFrame` starts a new epoch, so a frame that `BeginFrame` skipped (swapchain
  recreation) never leaves stale lists for the next frame.
- **Instances**: when the frame starts recording, every view's opaque and transparent instances are written to the frame
  slot's `InstanceBuffer`, in sorted order, by the job workers ([Render world](render-world.md#writing-instances)). Each instance is an 84-byte `MeshInstanceData`: the model matrix, the
  object id and the decal mask ([Rendering features → Decals](rendering-features.md#decals-g65)).
  - The `InstanceBuffer` is persistently mapped and bump-allocated from zero each frame.
  - If a frame needs more room, it switches to a buffer twice the size. The old buffer stays valid for the draws
    already recorded from it, through the deletion queue.
  - The ID pass and the colour pass share the same instances.
  - A prepassed view (ADR 0163, [Post-processing](post-processing.md#depth-prepass)) appends a block of its
    instances' previous model matrices, bound at vertex binding 3 with the offset that
    lines up the instance indices.
- **Draws**:
  - Set 0 (frame) and set 1 (shadows) are bound once; set 2 (the material) whenever the material changes.
  - Each run of equal (pipeline, material, mesh, surface) becomes one `vkCmdDrawIndexed` with
    `instanceCount = run length` and `firstInstance = base + index`.
  - Mesh vertex and index buffers (and the second stream at binding 2, when the mesh has one) are bound when the mesh
    changes, and the instance buffer once at binding 1. A multimesh item binds its own instance buffer and draws all
    its instances from 0; the view's buffer is rebound for the next run.
- **Depth prepass** (ADR 0163): `DrawPrepass` draws the opaque list's surfaces of `MaterialGpu.Prepassable` materials
  (lit, foliage, terrain splat; not next passes, outlines or water) with the material's `MeshDepth`/`MeshDepthFoliage`
  pipeline into the prepass render pass; multimeshes bind their own instances at binding 1 and, at binding 3, last
  frame's when they have them (a GPU source's, a moved multimesh's with `KeepPreviousTransforms`), else their own again. After it, the colour
  pass draws those surfaces with their `Prepassed` pipeline variant.
- **Shadows**: per shadow pass, `CullShadowCasters` keeps the casters inside the light's frustum (and range) and
  writes their instances; `DrawShadowCasters` records one draw per run of equal (cull, mirrored, cutout material,
  mesh surface). `ShadowSystem.GetInstancedCasterPipeline(point, cull, mirrored, cutout)` builds the pipelines:
  positions at binding 0, the model matrix at binding 1; cutout casters also read the UV and alpha-test against
  their material (set 1 of the cutout layout). See [Shadow system](shadow-system.md#caster-culling).

### Pipelines (`PipelineStateCache`)

`PipelineKey` = (shader set, vertex layout, alpha mode, effective cull, mirrored, depth write, render pass, extra pass,
prepassed).
`PipelineKey.ForMaterial` derives it from a material's `MaterialRenderState`:

- double-sided resolves to `Disabled`;
- blend turns depth writes off;
- for the ID shaders, blend counts as opaque and depth writes are always on.

`GetOrCreate` creates a pipeline on the first request through the persisted `VkPipelineCache`. Each pipeline gets
a dense id for the sort keys, and the pipelines live until disposal. Lookups don't allocate. Each `MaterialGpu`
caches its entries (the 16 shader sets × [surface, extra pass] × [normal, mirrored] × [no stream, stream] ×
[normal, prepassed]), so steady-state frames don't even hash. `PipelineKey.UserShader` (ADR 0205) separates the pipelines
of different spatial shaders with equal state; it is 0 for every built-in shader set.

`PipelineKey.ExtraPass` marks next-pass and overlay pipelines, whose depth compare is closer-or-equal instead of closer (`GreaterOrEqual` / `Greater`: depth is reversed, ADR 0288). Their overlay depth bias is positive (`DepthConvention.TowardsCamera`).
`PipelineKey.Prepassed` (ADR 0163) marks a colour pipeline drawn after the depth prepass: no depth writes,
closer-or-equal, and cutouts compare EQUAL with specialization constant 0 = opaque (no `discard`).

| Shader set | Shaders | Render pass |
|---|---|---|
| `MeshLit` | `Mesh/Mesh.vk.vert` + `Mesh/Mesh.vk.frag` (alpha mode = specialization constant 0) | the scene pass; offscreen HDR targets are render-pass compatible |
| `MeshObjectId` | `Mesh/Mesh.vk.vert` + `Mesh/MeshId.vk.frag` | a prototype of the object-ID target pass (all ID targets are compatible) |
| `MeshOutline` | `Mesh/MeshOutline.vk.vert` + `Mesh/Mesh.vk.frag` (`OutlineMaterial3D` in colour passes) | the scene pass |
| `MeshFoliage` | `Foliage/Foliage.vk.vert` + `Foliage/Foliage.vk.frag` (`FoliageMaterial3D`; always `MeshInstancedExt`) | the scene pass |
| `MeshWater` | `Water/Water.vk.vert` + `Water/Water.vk.frag` (`WaterMaterial3D`; always `MeshInstancedExt`) | the scene pass |
| `MeshTerrainSplat` | `Mesh/Mesh.vk.vert` + `Terrain/TerrainSplat.vk.frag` (`TerrainSplatMaterial3D`; its own pipeline layout) | the scene pass |
| `MeshTerrainFaceted` | `Mesh/Mesh.vk.vert` + `Terrain/TerrainFaceted.vk.frag` (`TerrainMaterial3D`; the shared layout: albedo slot = surface map, normal slot = palette, emission slot = user map) | the scene pass |
| `MeshDepth` | `Mesh/MeshDepth.vk.vert` (`MeshDepthExt.vk.vert` with streams) + `Mesh/MeshDepth.vk.frag` (velocity, cutout test; ADR 0163) | the depth prepass |
| `MeshDepthFoliage` | `Foliage/FoliageDepth.vk.vert` (wind now and a frame ago) + `Mesh/MeshDepth.vk.frag` | the depth prepass |
| `MeshSpatial`, `MeshDepthSpatial`, `MeshObjectIdSpatial` | a spatial shader's `x.slang.{vert,frag}.spv`, `.depth.*`, `.id.*` (ADR 0205; its own pipeline layout) | the scene pass, the depth prepass, the object-ID pass |

`MeshLit` with `VertexLayoutId.MeshInstancedExt` uses `Mesh/MeshExt.vk.vert` and sets specialization constant 1
(vertex colour) of `Mesh.vk.frag`.

### Descriptor sets

| Set | Contents | Owner |
|---|---|---|
| 0 | b0 camera (`FrameData`, 576 B), b1 lights UBO, b2 radiance cube array (the sky, then the [reflection probes](reflection-probes.md), ADR 0307), b3 irradiance cube, b4 BRDF LUT (the sky's image-based lighting, [Sky](sky.md#image-based-lighting)), b5 screen-space ambient occlusion (white 1×1 without SSAO, [Post-processing](post-processing.md#ambient-occlusion-binding)), b6 light probe volume, b7 terrain macro texture, b8 the view's decal UBO, b9 the decal atlas ([Rendering features → Decals](rendering-features.md#decals-g65)) | `FrameContext` (per frame slot and view) |
| 1 | shadow uniforms + maps (`ShadowSystem` or the fallback) | shadows |
| 2 | material: b0 parameters UBO (96 B, device-local), b1 one `sampler`, b2–b5 albedo/normal/emission/ORM `texture2D` (1×1 fallbacks; the ORM one is linear white) | `MaterialGpu` |
| 2 (spatial shader) | b0 the shader's std140 uniform block, b1…n (≤ 4) combined image samplers, vertex + fragment stages (ADR 0205) | `SpatialMaterialGpu` (`MaterialGpu.Spatial`) |
| 2 (terrain splat) | b0 `TerrainSplatParams` (432 B), b1–b2 layer and map `sampler`s, b3–b5 albedo/normal/ORM `texture2DArray`, b6 the splat maps `texture2DArray` (2 or 3 layers; a 1×1×1 zero fallback: layer 0 everywhere) | `TerrainSplatGpu` (`MaterialGpu.Splat`) |
| binding 1 (vertex) | per-instance model matrix, object id, `INSTANCE_CUSTOM`, `INSTANCE_ID`, decal mask (location 10) | `InstanceBuffer`, or a `MultiMeshGpu` |
| binding 2 (vertex) | the second stream: RGBA8 colour + float4 custom0 | `MeshGpu.Streams` |
| binding 3 (vertex, prepass) | last frame's `MeshInstanceData` (motion vectors) | the view's instance allocation, a `MultiMeshGpu`, or a GPU source's `PreviousInstances` |

The material set uses a single `sampler` with separate `texture2D`s. Before M4 the shadow set held 15 samplers and this kept the
fragment stage within MoltenVK's limit of 16 samplers
([ADR 0019](../../memory/decisions/0019-one-sampler-per-material.md)). The fragment stage now uses 16 images and 14
samplers (shadows 6 images and 7 samplers, material 1 sampler + 4 images, set 0's six combined: sky lighting 3, ambient
occlusion, probe volume, decal atlas), within the G6 budget of 16 and 4 sets
([Rendering features → Binding budget](rendering-features.md#binding-budget)); the terrain splat set gives 16 images and
15 samplers (2 samplers + 4 images instead of 1 + 4). The sampler is that of the material's
first texture. A material's set is never updated in place, because frames in flight may still bind it. Instead, a
new set is written, and the old one is freed by `MaterialDescriptorAllocator` once its frame has completed. The
allocator's pools are freeable and their live counts are exact.

## Shaders

- `Mesh.vk.vert` builds the model matrix from the instance attributes (the C# rows are the rows of the Slang matrix: row-major layout, `mul(v, M)`). The
  normal matrix is the **cofactor** of the upper 3×3, multiplied by the sign of the determinant: it handles
  non-uniform scale and mirroring without an inverse.
- `include/material.slang` holds the material set, the UV transform, albedo and emission lookups, and
  `materialNormal`. That function reconstructs a tangent frame from screen-space derivatives of position and UV,
  solving dP/du and dP/dv with the 2×2 inverse of the UV Jacobian. No vertex tangents are needed, and mirrored UVs
  and the flipped viewport keep their handedness ([ADR 0016](../../memory/decisions/0016-normal-maps-without-tangents.md)).
- `Mesh.vk.frag` takes these steps in order:
  1. Cutout `discard` (only in cutout pipelines).
  2. Flips the normal on back faces of double-sided materials.
  3. Lights, by `flags.y`: `shadeLightsBlinnPhong` with the material's specular and shininess; `shadeLightsPbr` with
     a `PbrSurface` from the albedo, `materialOrm` (values × the ORM texture, `SampleGrad` like the other maps) and the
     mapped normal; or unshaded.
  4. Adds emission.
  5. Fog: `applyFog(color, worldPos)` (`include/fog.slang`; a no-op while the world's fog is off), opaque and blended.
  6. Writes alpha only for blend pipelines.
- `MeshId.vk.frag` writes the object id as `uint` and keeps the cutout discard.
- `lights.slang`: `shadeLights` (Spine) = `shadeLightsBlinnPhong(…, 0.3, 32)`. `counts.w = 1` disables shadow-map
  sampling for a view (offscreen worlds).

## Picking (object IDs)

`RenderServer.PickAsync(x, y)` returns a `Task<PickResult>` (`ObjectId`, `Node`, `Hit`) for a pixel of the main
view: framebuffer pixels, origin top-left. `RequestPick` and `TryGetPickResult` are the polling form, and
`SubViewport.PickAsync`/`RequestPick` pick within an offscreen view. `SubViewport.RequestPickRegion(x, y, w, h)` and
`TryGetPickRegionResult(handle, nodes)` return the distinct nodes a rectangle shows (the editor's box selection): one
region per frame slot is copied with one `vkCmdCopyImageToBuffer` into a transient readback `GpuBuffer` sized w × h ids,
scanned and released (deletion queue) once the frame's fence has signalled.

1. Each viewport has an `ObjectIdPicker`. The first frame with requests renders an **object-ID pass** into an
   `R32_UINT` + depth `RenderTarget` the size of the view. The pass draws the view's mesh draws with the
   `MeshObjectId` pipelines, and id 0 means nothing.
2. Up to 64 requested pixels are copied into the frame slot's readback buffer, after an explicit
   colour-write → transfer-read barrier (`RenderTarget.End`; MoltenVK does not honour the pass's outgoing dependency
   between encoders). A `TRANSFER → HOST` barrier makes them visible to the CPU after the fence.
3. `PrepareFrame` completes the requests once `DeletionQueue.CompletedFrame` passes that frame, about two frames
   later. It resolves each id through `SceneTree.Find(NodeId)`.

The frame never waits. Tasks complete on the render thread, at the start of `PrepareFrame`, after every result has
been gathered: continuations run inline on the main thread and may pick again or change the tree. The root view
renders the ID pass only on frames with pending picks. A `SubViewport` renders it every frame when `ObjectIds` is
set, for editor hover. A view whose colour updates are disabled still answers picks: the frame renders only its ID
pass. A view without a camera answers every pick with a miss.

## Offscreen views (`SubViewport`)

`SubViewport` is a `SceneViewport` node, so its children live in its own `World3D`, with its own cameras, lights
and environment. While it is inside a tree with `UpdateMode != Disabled` (`Once` renders a single frame), the
render server renders it after the shadow pass and before the main pass. It uses frame view *k* of the
`FrameContext`: own camera, lights and extent.

| Target | Format | Use |
|---|---|---|
| `SceneImage` (+ `DepthImage`) | `R16G16B16A16_SFLOAT` + scene depth format (sampleable) | HDR colour; render-pass compatible with the main scene pass, so every scene pipeline (sky, grid, Spine, meshes) draws into it |
| `ColorImage` | `R8G8B8A8_UNORM` (`MUTABLE_FORMAT`) | tonemapped (exposure, ACES) and sRGB-encoded by `SubViewportCompositor`, ready for UI; publish its render target once with `UiServer.RegisterTexture(name, viewport.ColorTarget!)` and show it as `<img src="engine://name"/>`; on 3D materials through `GetTexture()` (below) |
| `ObjectIdImage` | `R32_UINT` + depth | picking (`ObjectIds` or pending picks) |

Entities have [`OffscreenView`](camera-and-environment-of-entities.md#views-into-a-texture)s, which are drawn by the same code: a `SubViewport` outside of the tree
(`DrawnFor`) that shows the root's `World3D` or one of its own. In the root's, the sky, the reflection probes and the render origin are those of the frame.

**On 2D sprites.** The canvas samples `Presented` as it is, sRGB values with straight alpha, so a 3D view is a texture for `Sprite2D`s and `Sprite`s too (ADR 0399).

**On 3D materials (ADR 0216).** `GetTexture()` works in any material texture slot (albedo, emission, normal, ORM,
particle materials, spatial shader samplers), Godot's `material.albedo_texture = $SubViewport.get_texture()`:
- `TextureGpu` borrows the view's image instead of uploading pixels (`GpuTexture.Borrow`). Colour slots sample it through
  an `R8G8B8A8_SRGB` view (`GpuImage.ViewAs`), so the sRGB-encoded values decode to linear like an sRGB texture; data
  slots and samplers without `source_color` sample the stored values. Its sampler follows the texture's import settings.
- A 3D view shows this frame: views render before the scene pass, and materials bind `SubViewportTargets.Presented`,
  the LDR image of the view's last finished render. A 2D view (`Disable3D`) shows the previous frame
  ([canvas.md](../2d/canvas.md#2d-sub-viewports-adr-0116)). Before a view's first frame the slot is empty.
- A resize gives the view a new image; each material notices it the next time it is prepared and writes a new set, the
  old one going through the deletion queue. Steady frames allocate nothing.
- The same borrow code serves `Texture2D.FromGpuSource` (internal, G11.5): a texture over an engine-owned
  `R8G8B8A8_UNORM` image with mips (a `UiPanel3D`'s), sampled through an sRGB view with a sampler over its mips. Like
  viewport textures, it has no CPU pixels (`DecodePixels` throws; decals skip both, and the canvas skips it).

**Transparent background and readback (ADR 0136).**
- `TransparentBg` clears the HDR target to transparent black, and the tonemap keeps the scene's alpha (push-constant
  bit 1; every other view stays opaque). The result is objects over a transparent background.
- `CaptureImage(Action<FrameCapture>)` copies `ColorImage` (sRGB-encoded RGBA8) to a readback buffer after the view's
  next render (`SubViewportCapture`, like the object-ID picker's readback). The image arrives on the main thread once
  the frame's fence has signalled, which takes a frame or two.
- Godot's `get_texture().get_image()`; used for item icons. The LDR image gains `TRANSFER_SRC` usage.

There is one set of shadow maps. It belongs to the main world, so offscreen worlds are lit without shadows
(`counts.w`) — unless the main world has no visuals and a rendering `SubViewport` sets `Shadows`: the first such view
then gets the shadow maps for its own world and camera (the editor's view). Up to
`FrameContext.MaxViews - 1` (7) offscreen views render per frame.

## Compatibility

`Box3d` and `Quad` were removed. `RemovedNodeTypes` upgrades their scene entries when a scene loads:

- `Box3d` becomes a `MeshInstance3D` with a `BoxMesh` and a `StandardMaterial3D` with its `Color`.
- `Quad` becomes a `MeshInstance3D` with a back-facing `QuadMesh` (`FlipFaces`, which matches the old −Z quad)
  and a material with `CullMode.Disabled`.

The remaining properties (transform, `CastShadows`, …) apply as usual, and saving writes the new types. Games can
register upgrades for their own retired types.

## Performance

Measured on an Apple M5 with MoltenVK:

- **10 000 `MeshInstance3D`s**, one mesh and one material, with a shadow-casting sun:
  - 2 colour draws (the boxes and the floor) and up to 2 shadow draws per cascade.
  - 8.3 ms per frame (≈120 fps, the display rate with VSync off) in both Debug and Release, with validation off.
  - **0 B** of managed allocation per frame (render test `TenThousandInstancesAllocateNothingPerFrame`).
- **CPU side** ([baseline.json](../../Tests/MainframeEngine.Benchmarks/baseline.json)), for 10k instances:
  - culling and batching: see [Render world → Cost](render-world.md#cost);
  - `WriteInstances10k` ≈ 0.05 ms;
  - 0 B allocated.

## Testing

- **Unit tests** ([Tests/…/Rendering/Meshes](../../Tests/MainframeEngine.Tests/Rendering/Meshes/),
  [Scene/MeshSerializationTests.cs](../../Tests/MainframeEngine.Tests/Scene/MeshSerializationTests.cs),
  [Scene/ModelImportTests.cs](../../Tests/MainframeEngine.Tests/Scene/ModelImportTests.cs)):
  - the primitive generators;
  - `Aabb` and `Frustum`;
  - material state, keys and hashing;
  - pipeline-cache hits (with a fake factory) and allocation-free lookups;
  - sort order and allocation-free sorting;
  - `.mfscene`/`.mfres` round trips of meshes, materials and textures (with `.mfmeta` settings), vertex streams,
    `FoliageMaterial3D`, multimeshes and visibility ranges;
  - vertex-stream packing and defaults, foliage state and parameters, `MultiMesh` (`MultiMeshTests`), visibility
    ranges, `Texture2DArray` (CPU side);
  - removed-type upgrades, and missing types keeping their resources;
  - the glTF import.
- **Render tests** (MoltenVK goldens):
  - `materials`: textured, cutout, normal map, emissive, mirrored, blend;
  - `gltf`: the imported model, also mirrored;
  - `instances`: 1 000 boxes in 2 draws, self-checked;
  - `pbr`: a grid of PBR spheres (metallic 1 / 0.5 / 0 × roughness 0 … 1) under the procedural sky with sky lighting,
    self-checked (the sky was captured; bakes per frame); the same scene with a turning sun is an allocation gate;
  - `fog`: distance + height fog with sun scatter, and the sky fading into it;
  - `picking`: picks in the main view and a `SubViewport`, self-checked, with the view shown through a `UiDocument` `<img src="engine://picking-preview"/>`;
  - the 10k allocation gate and the 10k frame-time test (< 16.7 ms enforced in Release);
  - ADR 0151 ([ForestFeatureTests.cs](../../Tests/MainframeEngine.RenderTests/ForestFeatureTests.cs)):
    `vertex-colors` (a hue panel, a corner-coloured box, a custom0-only panel matching a plain one, vertex alpha cut
    out); `multimesh` (1 000 boxes in one draw, a partial multimesh, a hidden and a shown visibility range, a pick of
    an instance, a mipmapped `Texture2DArray` upload; self-checked); `foliage-wind` (cut-out leaf cards in one
    multimesh and a stream-less bark column at t = 1.5 s, a sun and a point light with swaying shadows; the still
    run must differ); allocation gates for 50 000 multimesh instances and the foliage scene; 50 000 instances cost
    the CPU no more than one (within 1 ms, Release).
  - The pre-M3 `lit-shapes`, `multi-light` and `spine` goldens still match after the port to `MeshInstance3D`.
  - ADR 0205 ([SpatialShaderTests.cs](../../Tests/MainframeEngine.RenderTests/SpatialShaderTests.cs)): `spatial-shaders` and
    `spatial-shaders-taa` (a procedural world-space ground, multimesh stalks swaying by `TIME` and `INSTANCE_CUSTOM` with
    swaying shadows, a dissolve cutout from a `.mfres` with cut shadows, a rim next pass and overlay; picks through a
    vanished dissolve; the stalks must move between frames 30 and 50), and an allocation gate.
  - Issue #262 ([SpatialCullTests.cs](../../Tests/MainframeEngine.RenderTests/SpatialCullTests.cs)): `spatial-cull` and
    `spatial-cull-taa` (back faces of an opaque `Cull.Disabled` spatial shader, as an override and as a surface's own
    material, drawn with and without the depth prepass, picked and casting shadows; a single-sided control culled in all).

## Levels of detail and decals (G6.4, G6.5)

`MeshSurface.Lods` holds coarser levels (`MeshLod`: index-only or with their own geometry) appended after the surfaces in
`MeshGpu`'s buffers; `MeshRenderer.Prepare` picks one per instance and view by projected error
(`GeometryInstance3D.LodBias`, `rendering.meshLodThreshold`), shadows use the same level, and authored `<name>_LODn`
nodes merge on import. `Decal` nodes project albedo, normal, ORM and emission onto opaque `StandardMaterial3D` and
terrain surfaces before lighting: each view keeps the 32 nearest decals in a UBO and atlas at set 0 bindings 8 and 9, and
every instance carries a mask of the decals its bounds touch. Both are documented in
[Rendering features](rendering-features.md#levels-of-detail-g64). Render tests: `lod`, `decals`.

## Billboards (ADR 0199)

`Sprite3D.Billboard` turns the sprite toward the camera: `Enabled` faces it fully, `FixedY` turns about world Y only and
stays upright (Godot's `billboard` and `BILLBOARD_FIXED_Y`, with `billboard_keep_scale`). The node's position and the
lengths of its basis (its scale) are kept, and its rotation is ignored.

It is done on the CPU. `MeshRenderer.Prepare` replaces a billboarded node's model matrix with
`Billboard.Face(model, mode, view)` for each view it prepares, before culling. The draw and caster items carry that
matrix, and every instance writer uses it. So the colour pass, depth prepass, motion vectors (`MotionHistory` stores
the billboarded matrix), object-ID picking and shadow casters see the same quad, with no shader or pipeline changes.
Shadows come from the casters of the view that collects them (the main view), so a billboard's shadow is the quad as
the main camera sees it. This is Godot's behaviour (`MAIN_CAM_INV_VIEW_MATRIX`), and a lit sprite's normal faces the
camera. `FixedY` looking straight down takes its facing from the camera's right vector. `FlipH`/`FlipV` set the
private material's `UvScale`/`UvOffset`, so cutout shadows and picking flip too. Render test: `sprite-billboard`.
`SpineModel.Billboard` shares `Billboard.Face` (ADR 0204, [Spine → Billboards](../2d/spine.md#billboards)).

## Skinned meshes (ADR 0207)

A surface with `Joints`/`Weights` drawn by a `MeshInstance3D` whose `Skeleton` resolves is pre-skinned on the GPU each
frame: `MeshRenderer.Prepare` swaps the node's shared `MeshGpu` for a per-instance view whose vertices are that frame
slot's output of `Skinning/Skin.vk.comp`, culls it with its posed bounds, and queues it for
`RenderServer.SkinMeshes()` (after `BeginFrame`, before shadows). The lit, outline, object-ID, shadow and sub-viewport
pipelines draw the view like any mesh; the prepass uses `MeshDepthSkinned` for the previous pose. Details:
[Animation and skinning](../animation/animation.md#gpu-skinning-compute-pre-skinning). Render tests: `skinned`, `skinned-crowd`.

## Known issues

- Blended surfaces cast no shadow (cutout materials cast alpha-tested shadows since M4).
- No morph targets, generated LODs for skinned surfaces (G6.4, ADR 0256) or GPU-driven culling (shadow casters are
  culled per pass on the CPU); skinned instances are not instanced together.
- Materials built in code under the old Blinn-Phong default (before ADR 0255) turn PBR: no file records their version.
  No `MetallicSpecular`, per-channel texture selection or `AoLightAffect` yet (G6.1).
- Decals reach only opaque `StandardMaterial3D` and terrain surfaces, not `MultiMesh` instances, foliage, water or spatial
  shaders; at most 32 per view.
- Billboards are a node feature (`Sprite3D.Billboard`); `StandardMaterial3D` has no `BillboardMode` yet, so a `MeshInstance3D`
  can't billboard (an entity's `MeshInstance` can, with a [`FacesCamera`](render-world.md#billboards)), and there is no `Particles` mode.
- Only `StandardMaterial3D`, `OutlineMaterial3D`, `FoliageMaterial3D`, `WaterMaterial3D`, `TerrainSplatMaterial3D`, `TerrainMaterial3D` and spatial
  `ShaderMaterial`s are rendered. Spatial surface shaders have no `light()`, instance parameters or more than 4 textures yet (ADRs 0205, 0237).
- Foliage wind does not bend normals, and the object-ID pass draws foliage unswayed.
- The visibility-range fade covers single `StandardMaterial3D`/`OutlineMaterial3D` instances only; multimeshes, foliage,
  terrain, water, impostors and spatial shaders switch at the outer edges of the bands, and margins do nothing with
  `VisibilityRangeFadeMode.Disabled` (no hysteresis).
- Spine, the grid and the sky do not appear in the object-ID pass.
- Each `Sprite3D` owns its quad mesh and material, so sprites are not batched together. To batch many, share a
  `MeshInstance3D` with a `QuadMesh` and one material.
- Entries upgraded from removed types (`Box3d`/`Quad`) skip `[SerializedMigration]`s of their replacement type.
- Offscreen views have no shadows while the main world draws anything (one set of shadow maps; `SubViewport.Shadows`).
- Mesh data in `.mfscene`/`.mfres` is JSON arrays (ADR 0011). Imported models are not re-serialized: scenes
  reference the model file.

## Related docs

[GPU resources](gpu-resources.md) · [Asset pipeline](../assets/asset-pipeline.md) · [Shaders](../shaders/shaders.md) ·
[Shadow system](shadow-system.md) · [Color pipeline](color-pipeline.md) ·
[Scene graph & nodes](../engine/scene-graph-and-nodes.md) · [Scene serialization](../assets/scene-serialization.md) ·
[Testing](../tools/testing.md)
