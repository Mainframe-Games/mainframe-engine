# 2D canvas

## Purpose

What games draw in 2D goes on the canvas: pictures, tile maps, drawings, particles, text and [Spine](spine.md). Games use it through
components, which [Sprites of entities](sprites-of-entities.md) describes. This page is about what is below them: how a frame of it is put together,
its shaders, lights, post-processing, text and polygons. Blending, modulation and tessellation are those of Godot 4.7 with `hdr_2d` off, so a
game ported from Godot draws the same pixels. ADRs [0110 Y-down](../../memory/decisions/0110-y-down-2d.md),
[0111 canvas renderer](../../memory/decisions/0111-canvas-renderer.md).

The canvas items of 1.x (`CanvasItem`, `Sprite2D`, `CanvasLayer` and the others) are gone in 2.0; the [upgrade guide](../upgrade/2.0/patterns.md) says what each became.

| Piece | Where | What |
|---|---|---|
| Components | [Rendering/Canvas/Entities/](../../MainframeEngine/Src/Rendering/Canvas/Entities/) | `Sprite`, `Drawing`, `TileLayer` and the others; `EntityCanvas` culls, sorts and writes them |
| Commands | `CanvasDrawList`, `CanvasPrimitives` | vertices and indices of a `CanvasDrawing`, a tile chunk or a label; Godot's tessellation (64-segment circles, polyline strips with clamped joints, feathered antialiasing, ear-clipping triangulation) |
| Server | `CanvasServer` (`IFrameServer`) | puts the layers of the window and of 2D views into one `CanvasFrame` |
| Renderer | `VulkanCanvasRenderer` (`IOverlayRenderer`) | draws the frame into an RGBA8 UNORM layer (gamma space), composites it after the tonemap, below the game UI |
| Materials | `CanvasItemMaterial`, `ShaderMaterial` + `Shader` | blend mode (mix, add, sub, mul, premultiplied, disabled) and light mode; canvas shaders |
| Shaders | [Assets/Shaders/Canvas/](../../MainframeEngine/Assets/Shaders/Canvas/), `include/canvas.slang` | default vertex/fragment stages; push constants mirror Godot's world/canvas/screen transforms and canvas modulation |

## Model

- **2D is Y-down** (ADR 0110). `Transform2D` maths is Godot's.
- **Layers.** What is drawn is on a `DrawOrder.Layer`. The camera moves layer 0 (`SceneViewport.CanvasTransform`), the others stay on the screen; the stretch is for all.
- **Order** in a layer: [What is in front](sprites-of-entities.md#what-is-in-front).
- **Tint.** `CanvasProfile.Modulate` multiplies every fragment of layer 0 after the entity's colour and before lights, except for unshaded materials.
- **Culling:** what misses the drawn area, by its transformed bounds, is not written.
- **Textures** are sampled raw (UNORM, gamma space), straight alpha, with the `Filter` and `Repeat` of a `CanvasLook`
  (default linear, no repeat); `DrawTextureRect(tile: true)` forces repeat for that rect.

## Canvas shaders

What is on the canvas can be drawn with **canvas surface shaders** (ADR 0237; the pipeline is ADR 0113's): `.slang` files whose first
statement is `import mainframe.canvas;`, loaded as `Shader` resources (`Shader.Load`, the `.slang` importer) and drawn
through a `ShaderMaterial`. The contract, parameters and building are the spatial ones ([Shaders → Surface
shaders](../shaders/shaders.md#surface-shaders)); what differs:

```slang
import mainframe.canvas;

[blend(Blend.Add)]
struct Material
{
    [color] float4 tints[2];
    float stripes = 6.0;
    [filter(Filter.Nearest), repeat(Repeat.Disabled)] Sampler2D mask;
};

void fragment(inout CanvasFragment s, Material m)
{
    float band = step(0.5, frac(s.uv.x * m.stripes));
    s.color = lerp(m.tints[0], m.tints[1], band) * m.mask.Sample(s.uv).a;
}
```

- **Built-ins.** `CanvasVertex`: `vertex` (local space; write it to move the vertex), `uv`, `color` (that of the
  sprite or drawing), `modelMatrix` (its canvas-space transform), `canvasMatrix` (camera × stretch), `screenMatrix`, `time`,
  `texturePixelSize`, `instanceCustom` (zero), `instanceId`, `vertexId`. `CanvasFragment`: `color` (on entry the vertex
  colour × the drawn texture at `uv`; the output), `uv`, `vertex` (screen pixels), `fragCoord`, `screenUv`,
  `screenPixelSize`, `texturePixelSize`, `time`, `texture` (the drawn one, a `Sampler2D`). Matrices are the C#
  values: `mul(float4(v.vertex, 0.0, 1.0), v.modelMatrix)`.
- **Parameters**: one std140 block at set 1 binding 0, textures at set 1 bindings 1… (the drawn texture is set 0, the 2D
  lights set 2). `[color]` vectors are kept as written (Godot's non-HDR canvas), and `[range]` is not enforced.
- **Render modes**: `[blend(Blend.Mix|Add|Sub|Mul|PremulAlpha|Disabled)]`, `[unshaded]` (no canvas modulation or lights)
  and `[lightOnly]`.
- **Varyings** start at location 2 (0 is uv + position, 1 the colour); integers are flat.
- What has a shader with `vertex()` keeps local vertices (`modelMatrix` = its canvas-space transform,
  `canvasMatrix` = camera × stretch) and is drawn alone; the rest is batched pre-transformed.

SPIR-V is built ahead of time and committed next to the source (`x.slang.vert.spv`, `.frag.spv`, `.layout.json`,
`.mfspvlock`): `just canvas-shaders <folders>` / `just canvas-shaders-check`. The fragment stage compiles first, and the vertex
stage then writes only the inputs that stage kept (Slang drops unread fragment inputs, and an unread vertex output is a
validation warning; `SpirvInputs`). `ShaderMaterial.SetShaderParameter(name, value)` sets parameters (vectors as
`System.Numerics`, colours as `Vector4`, arrays, `Texture2D` for textures). Runtime-updated textures
(`Texture2D.FromPixels` + `SetPixels`) re-upload when their version changes: into the same GPU image when the size is
unchanged (`GpuTexture.Update2D`, ADR 0241), so a texture updated every frame (a video preview) keeps its descriptor
sets and allocates nothing (render test `CanvasTextureUpdatesInPlace`). The same `Shader`/`ShaderMaterial` carry
spatial surface shaders to 3D meshes ([Shaders → Surface shaders](../shaders/shaders.md#surface-shaders), ADR 0205); `mf-shaders`
builds both kinds.

## Camera and stretch

- **The camera** is a [`CameraView2D`](sprites-of-entities.md#camera). `EntityCamera2D` writes `SceneViewport.CanvasTransform` once a frame, after the transforms, with the
  maths of Godot's `Camera2D` (`CameraScroll2D`). Without one the canvas transform stays as a game has set it.
- **Content scale** (Godot's window stretch) is computed by `ContentScale.Compute` (a port of
  `Window::_update_viewport_size`) on the root viewport each frame (`SceneViewport.SetSize`): `canvas_items` mode draws
  the canvas at the window's resolution from a base size, `Expand`/`Keep`/`KeepWidth`/`KeepHeight`/`Ignore`, fractional
  or integer scale, letterbox margins. `SceneViewport.GetVisibleRect()` is the visible area in canvas units;
  `StretchTransform` multiplies every canvas (layers included). Project file: `window.stretchMode` (`canvas_items`),
  `window.stretchAspect`, `window.stretchScale`, `window.stretchScaleMode`; base size = `window.width/height`.
  `rendering.canvasClearColor` sets `CanvasServer.ClearColor`. `window.contentScale: 1` makes `width/height` pixels on
  every display as in Godot (`EngineOptions.ContentScale`; a 1920×1080 window is 960×540 pt on a 2× screen), so a
  Godot-sized canvas draws at scale 1 and frame captures match Godot's.

## Frame

1. `Tree.Tick` (process), then frame servers: `CanvasServer.Process` builds `CanvasFrame` (vertices in
   target pixels, pre-transformed and pre-modulated; one batch per run of equal texture, sampler, material, blend,
   primitive and canvas modulate) and uploads new textures (`VulkanCanvasRenderer.PrepareTextures`, so the uploads are
   recorded at the next frame's start).
2. `BeginOverlayPass`: `RecordOffscreen` writes the frame's geometry into per-frame-slot dynamic buffers and draws the
   batches into the canvas layer, cleared to `CanvasServer.ClearColor` (opaque: a 2D game; null: transparent over the
   3D scene). After the tonemap `RecordOverlay` composites the layer premultiplied (Godot's mix blend into a
   transparent target is premultiplied by construction), then the screen gizmos, the game UI and the dev overlay draw (`OverlayOrder`).

## Debug lines

A 2D sub-viewport (`Disable3D`) and, since G3a, a root viewport without a 3D camera (a 2D game) hand their `DebugLines`
and `OverlayLines` (and gizmo lists, `Gizmos`/`OverlayGizmos`: lines expanded to their width on the CPU, [Gizmos](../rendering/gizmos.md))
to the canvas: `CanvasServer` appends them (z ignored, through the stretch and canvas transforms) after
the viewport's layers and clears them, so collision shapes and navigation draw over the sprites. Views with a 3D
camera keep drawing them in the 3D scene pass ([Navigation](../navigation/navigation.md)).

## Known issues

- Not yet: shader `light()`, `SCREEN_TEXTURE`/back buffer, 2D light shadows/normal maps/`DirectionalLight2D`, font oversampling and shaping beyond kerning,
  the `viewport` stretch mode (treated as `canvas_items`), nine-patch, meshes/multimeshes, pixel snapping.
- 1 px lines (width −1) on exact integer coordinates rasterise on whichever side the GPU picks, as in Godot.

## 2D sub-viewports (ADR 0116)

An [`OffscreenView`](../rendering/camera-and-environment-of-entities.md#views-into-a-texture) can show 2D: the canvas server
draws it into an RGBA8 target before the main canvas (one `CanvasPass` of the frame each; nested views first),
cleared to transparent black with `TransparentBg` (else the canvas clear colour). `GetTexture()` returns a `Texture2D`
backed by that target for sprites and draw calls. `UpdateMode.Once` draws on the next frame then keeps the image;
`Disabled` keeps it. A target unused for 600 frames, or whose view is gone, is released.

The texture also works on 3D materials (ADR 0216, [materials-and-meshes.md](../rendering/materials-and-meshes.md#offscreen-views-subviewport)):
the target is created `MUTABLE_FORMAT` so colour slots sample it through an sRGB view. The scene pass runs before the
canvas passes, so a material shows the image drawn the frame before: the one target is sampled, then overwritten, in
submission order (the canvas pass's incoming dependency waits for the fragment reads; its outgoing one and the barrier
after it make the new image visible to the next frame), so no second target or copy is needed. Sampling from a material
counts as use, so a disabled view's image stays while a screen shows it. The target holds premultiplied colour: give a
view shown on a mesh an opaque clear colour.

## Particles

A [`ParticleEmitter2D`](sprites-of-entities.md#particles) with a `ParticleEffect2D` runs on the simulation of the 3D emitters, `ParticleSimulation3D`, in the
XY plane (pixels, Y down; gravity as authored; ADRs 0187, 0303). It reads every member of the shared `ParticleProcessMaterial` except `Flatness`:
sphere emission in a disc or on a circle, ring, spread around the direction's angle, damping, spin, curves, initial ramp, hue variation and
turbulence. See [Particles → 2D on the same kernels](../rendering/particles-3d.md#2d-on-the-same-kernels). Each particle draws its texture centred on
it, turned by its angle, at its scale. Random streams differ from Godot's.

- **`Gpu`** (the default): the compute kernels simulate it, and the canvas draws it in one `vkCmdDrawIndirect` from
  the instance buffer (`Canvas/CanvasParticle.vk.vert`): no quads are built on the CPU. Particles draw in slot order,
  unsorted, whatever the blend: slot i is instance i, a dead slot a zero-scale instance. `LiveCount` and
  `Finished` come from a readback, `MaxFramesInFlight` frames late. Inert without a render server (headless).
- **`Cpu`**: simulated on the CPU, drawn as one batch of CPU-built quads, readable through `SceneTree.GetParticles` (canvas
  position and velocity, z = 0), and simulated headless too.

A canvas `ShaderMaterial` without a `vertex()` function draws GPU particles with its fragment function; one with a
`vertex()` function draws them with the default shader, since its vertex stage does not run on GPU particles.

## Lights (ADR 0117)

A [`CanvasLight`](sprites-of-entities.md#lights) has the formula of Godot's `PointLight2D`: its texture, centred on the entity plus `Offset` and scaled by `Scale`,
adds `texture × Color × Energy × the colour of what is lit` after the canvas modulation, so it shows through a night
tint. It lights what is on its own layer, shares a bit with its `LightMask` and has a z in
`ZMin..ZMax`; unshaded materials are not lit. Lights whose texture rect misses the drawn area are culled.
Up to 32 lights per frame (`CanvasFrame.MaxLights`, `limits.json` `MAX_CANVAS_LIGHTS`) in one per-frame-slot block,
sharing up to 8 distinct textures (`MAX_CANVAS_LIGHT_TEXTURES`, one sampler slot per texture; ADR 0186); each batch's
push constants carry the bits of the lights that reach it. No shadows or normal maps.
`Gradient` and `GradientTexture2D` (linear, radial, square, conic fills; Godot's sampling) generate light and sweep
textures in code or in a scene.

## Post-processing (ADR 0185)

The [`CanvasProfile`](sprites-of-entities.md#the-look-of-the-canvas) of the `SceneEnvironment` post-processes the canvas (Godot does this with a `WorldEnvironment` in
the Canvas background mode). The main pass draws the layers up to
`MaxLayer` into the canvas layer as before; then glow (a soft-knee bright-pass and a 13-tap down / tent up chain from
half size, up to five levels, wider levels weighted by `GlowSpread`), the adjustments (brightness, contrast,
saturation), lift/gamma/gain, tint, vignette, chromatic aberration and grain (`CanvasPost.vk.frag.slang`) write a second
target, the layers above `MaxLayer` draw on top of it with a load pass, and the composite shows it. Everything runs
in gamma space on the RGBA8 layer (Godot's `hdr_2d` off): glow picks the pixels above a gamma-space luma threshold,
so emissive art is art that is bright after the canvas modulation. The game UI and the dev overlay are never touched.
`CanvasPostMath` mirrors the colour maths on the CPU. With no profile (or `Enabled` false) nothing changes.

## Text (ADR 0118)

`Font` (a `.ttf` resource; `Font.FromFile`/`FromData`) and `CanvasDrawing.DrawString` / `DrawStringOutline` (Godot's
parameters: baseline position, `HorizontalAlignment` in a width, size, modulate; outline size as Godot's). Glyphs are
read and rasterised in managed code (`TrueTypeFont`, `GlyphRasterizer`: TrueType outlines, GPOS/kern pair kerning,
exact-area coverage, outlines grown by `size / 4` px at 4× supersampling) into shared atlas pages per size and outline.
Metrics follow FreeType's rounding. Unhinted, whole-pixel pen positions, no oversampling under a scaled canvas.
Glyph placement is `Font.Layout` (one line into `GlyphQuad`s: pixel rectangle, atlas page and region), shared by
`DrawString` and `TextLabel` ([ADR 0200](../../memory/decisions/0200-label3d-first-slice.md)). `Font.Fallbacks` supply
characters the face lacks (into the same atlas pages), and `TextLayout` breaks the lines of a `TextLabel`
(newlines and Godot's autowrap modes; [World-space UI](../ui/world-space-ui.md#text-layout-and-fallback-fonts)). `Font.RenderLine(text,
size, outlineRadius, padding)` rasterises one line on the CPU into a `TextBitmap` (coverage bytes, baseline row, pen
origin) with no atlas or GPU: the editor's video titles are drawn from it, so a headless run makes the same pixels.

## Polygons and bones (ADR 0202)

- **`PolygonDrawing`** has the rules of Godot's `Polygon2D`: its points (`Polygon`, plus `Offset`) are indexed triangles (`DrawTriangles`).
  - Without `Polygons`, the outline is ear-clipped (`CanvasPrimitives.Triangulate`, Godot's) and the last
    `InternalVertexCount` points are left out. With `Polygons`, each index list is triangulated on its own, internal
    vertices included.
  - `UV` is in texture pixels: `S·(R·uv + TextureOffset)` divided by the texture size, where R is `TextureRotation` and S
    is `TextureScale`. Without UVs, the points are used.
  - `VertexColors` gives a colour per point, else `Color` is used.
- **Skinning** ([bones of entities](sprites-of-entities.md#bones)) runs on the CPU, with Godot's GPU maths (`PolygonSkin`). Every vertex keeps its four heaviest bones, weights
  normalised; unweighted vertices stay put. In the space of the skeleton a vertex moves by Σ wᵢ (boneᵢ · restᵢ⁻¹).
- `DrawTriangles` writes vertices straight into the draw list (`CanvasDrawList.AddVertices` from spans).

## Groups and clips (ADRs 0119, 0398)

A [`SpriteGroup`](sprites-of-entities.md#groups) is drawn before the pass of its view, on a transparent target the size of the pass (`EnsureGroupTarget`), and then in
its place as one quad that samples that target (premultiplied and unshaded, since what is in it is already tinted and lit). The quad is what the parts cover, grown by
`Margin`. The group's colour multiplies the picture as in Godot's default shader for canvas groups: two overlapping opaque squares at half the colour's alpha are one even grey.
With `Clips`, the entity itself is drawn as usual and its parts with the `Atop` blend (`DST_ALPHA` × source, alpha kept), so they show only where it has drawn. A group in a group is
drawn as parts of the outer one.
