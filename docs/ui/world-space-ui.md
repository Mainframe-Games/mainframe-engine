# World-space UI and 3D text

**Milestone:** [Player UI, input and accessibility](../milestones.md#player-ui-input-and-accessibility-) (G11) · **Status:** ✅ G11.1–G11.9 shipped; the
proposal moved here (its changes are in [Changes from the proposal](#changes-from-the-proposal)) · **Decisions:**
[ADR 0200](../../memory/decisions/0200-label3d-first-slice.md) (first `Label3D`),
[ADR 0216](../../memory/decisions/0216-viewport-textures-on-3d-materials.md) (sub-viewport textures on meshes),
[ADR 0251](../../memory/decisions/0251-label3d-on-the-mesh-batcher.md) (labels, layout, fallbacks),
[ADR 0254](../../memory/decisions/0254-markers-as-rows-of-one-document.md) (markers),
[ADR 0252](../../memory/decisions/0252-ui-panels-render-before-the-scene.md) (panels render before the scene),
[ADR 0253](../../memory/decisions/0253-ui-panel-input.md) (panel input),
[ADR 0257](../../memory/decisions/0257-world-ui-owner-answers.md) (the owner's answers: `IgnoreExposure`, occlusion, input
order, panels and post),
[ADR 0258](../../memory/decisions/0258-batched-label3d-renderer.md) (the batched text renderer)

Text and UI in the 3D world: `TextLabel` for signs and tags drawn in the scene, `UiMarker` for nameplates, health bars,
prompts and waypoints drawn on the HUD at a 3D point, `UiPanel` for terminals and in-world menus (a whole RmlUi context
on a quad, clicked with the mouse or a crosshair), and the camera helpers they use. How a game uses [markers](ui-of-entities.md#markers) and
[panels](ui-of-entities.md#panels) is in UI of entities; this page has every setting and how they work.

| | `TextLabel` | `UiMarker` | `UiPanel` |
|---|---|---|---|
| Drawn | in the scene pass, batched (HDR, tonemapped, fog) | after the tonemap, with the HUD (exact colours) | in the scene, from the panel's own texture |
| Hidden by walls | depth test (`NoDepthTest` turns it off) | physics occlusion (optional) | depth test |
| Size | world units (`PixelSize`), or fixed pixels (`FixedSize`) | dp, optional distance scale | world units (`Resolution` × `PixelSize`) |
| Content | plain text, multi-line | any RML row template (one page) | any RML (its own context) |
| Input | none | none | mouse ray, crosshair (quad or mesh) |
| Exposure | applies (opt out: `IgnoreExposure`) | none (after the tonemap) | applies (unshaded: opt out with `IgnoreExposure`) |
| 100 instances | a few draws in all | one document, one list binding | not intended (≤ 8 rendered per frame) |

![The Demo's World UI tab](../images/demo/world_ui.png)

## Camera helpers

`Camera3D` (all with the synced render camera, no TAA jitter):

- `UnprojectPosition(worldPoint)` → framebuffer pixel, top-left origin (Godot's `unproject_position`); a static overload
  takes an `ICamera` and a viewport size, and `Camera3D.Project(viewProjection, point, size)` skips the matrix product for
  code projecting many points.
- `IsPositionBehind(point)` (behind the near plane), `IsPositionInFrustum(point)`.
- `GetFrustum()` (the engine's `Frustum`: `Intersects(Aabb)`, `Contains(point)`, `CopyPlanes`) and
  `GetFrustumPlanes(Span<Plane>)`: six normalised planes, left, right, bottom, top, near, far. **Normals point inwards**
  (Godot's point outwards): a point is inside when every `Plane.DotCoordinate` is ≥ 0.

## Text layout and fallback fonts

- `Font.Fallbacks` (Godot's `fallbacks`): fonts searched in order for a character the face lacks. Their glyphs are
  rasterised into the primary font's atlas pages; kerning applies only between glyphs of one face; lines keep the
  primary font's ascent and descent. `Font.Layout`/`MeasureLine` also take an extra list searched after `Fallbacks`.
- `TextLayout.BreakLines` (internal) breaks text at `\n`/`\r\n` and wraps inside a width with Godot's `AutowrapMode`
  (`Arbitrary`, `Word`, `WordSmart`; greedy, spaces at a break dropped). `Label2D` and `TextLabel` share it; `Label2D`'s
  output is unchanged.
- `LocaleFallbackFonts` (internal) loads the faces the project's `FontFallbackTable` (`Assets/locale/fonts.mfres`) names for
  `Tr.LocaleChain`, the same table the game UI loads into RmlUi ([Localization](../localization/localization.md)). A label uses them when
  its font lacks a glyph, so CJK text shows once the project lists a CJK face.

## Labels

An entity with a [`TextLabel`](labels-of-entities.md) and a place: glyph quads laid out from the font's atlas, rebuilt only when the text, a setting or the locale
changes, and drawn by the batched text renderer (below). Its text is translated with `Tr`. The `LabelStyle`, which many share, has the names of Godot's `Label3D`:
`Font` (null = the engine's Lato Latin), `FontSize`, `PixelSize`, `OutlineSize`, `OutlineColor`,
`OutlineRenderPriority`, `TextRenderPriority`, `HorizontalAlignment`, `VerticalAlignment`, `Offset`, `Width` (500 px),
`Autowrap`, `LineSpacing`, `Uppercase`, `Billboard`, `FixedSize`, `NoDepthTest`, `DoubleSided`, `AlphaCut`
(`Disabled` blends, `Discard` is a depth-writing cutout), `IgnoreExposure` (below).

- **Lines.** The block is as wide as its widest line (or `Width` when wrapping) and is aligned around the entity; each line
  aligns inside the block.
- **`FixedSize`.** The renderer scales the model matrix per view (`Billboard.FixedSize`, after the billboard) so one
  label pixel covers one framebuffer pixel at any distance. Like the billboard, it is CPU-side: the colour pass and picking see the same quad.
- **Picking and the editor.** Labels pick through the object-ID pass (the batched renderer draws their quads with the
  label's id; cutouts discard their holes) and draw in the scene view.

### Batched text renderer

ADR 0258. `Text3DRenderer` (`Src/Rendering/Text/`, one per render server beside the mesh batcher, like the particle
renderer) draws the labels of a world.

- **Glyph runs.** A label keeps a run of glyph quads in label space (outline glyphs first), rebuilt only when it
  changes. Before the frame records (`RenderServer.PrepareFrame`) the renderer syncs the runs
  and gives each atlas page a slot: pages sit in **groups of eight**, one descriptor set per group (a sampler and eight
  images), so glyphs of different pages and fonts share a draw. Pages whose pixels changed re-upload through
  `TextureGpu`.
- **Per view.** Each label is posed on the CPU (`Billboard.Face`, `Billboard.FixedSize`), culled by its bounds and
  `VisibilityRangeBegin/End`, and ordered: cutouts, then blended labels by `TextRenderPriority` and back to front, then
  `NoDepthTest` labels the same way. Inside a label the outline draws first, unless `OutlineRenderPriority` is above
  `TextRenderPriority`. A label record (model matrix, linear colours, object id) goes to a per-frame-slot storage buffer,
  and one 40-byte instance per glyph (rectangle, UVs, record, page) to a per-frame-slot vertex buffer.
- **Draws.** One instanced draw of six vertices per glyph for each run of glyphs with the same pipeline (depth test,
  blend or cutout, cull) and page group: a world of labels in one font is typically one to three draws. The shaders
  (`Text/Text3D.vk.{vert,frag}`, `include/text3d.slang`) build the quad from `SV_VulkanVertexID`, sample the glyph's page
  under a branch per slot (gradients taken first), and match the unshaded mesh path: colour × atlas texel, fogged.
  Blended glyphs use straight alpha without depth writes; cutouts discard below 0.5 and write depth.
- **Order in the frame.** Labels draw last in a view's scene pass, after the blended meshes and blended visuals. They are
  not in the depth prepass.
- **Motion vectors.** With TAA the main view's labels draw once more just before the resolve, in the pass glass uses:
  their depth and their own velocity (`DrawDepthAndVelocity`, `Text/Text3DVelocity.vk.{vert,frag}`), from the pose the
  main view gave each label last frame. A tag that moves against its background (above a walking character, or still
  while the camera follows it) then stays sharp instead of smearing. Blended text writes where its alpha is at least
  0.25, cutouts at their 0.5. A `NoDepthTest` label seen through nearer geometry writes nothing there. Sub-viewports are not covered. Details:
  [Post-processing → TAA](../rendering/post-processing.md#taa).
- **Counters.** `RenderServer.Text3DStats`: labels drawn and culled, glyphs, colour, object-ID and velocity draws,
  resident pages.
  Steady frames allocate 0 B.

### Ignoring exposure

ADR 0257. `LabelStyle.IgnoreExposure` and `UiPanel.IgnoreExposure` (off by default) divide the surface's colour by the
view's **effective exposure**: the frame's exposure (the project's, or a Godot tonemapper's), times auto exposure's
`scale / adapted luminance` while the post tonemap runs it. A sign or terminal then keeps its authored brightness while
the camera adapts; the tonemap (ACES) still applies, so the colour is not exact (markers stay the tool for exact colours).

- Auto exposure copies its 1 × 1 adapted luminance into a per-frame-slot readback buffer, so the CPU knows it a couple of
  frames late (`RenderServer.MainViewExposure`). During a fast adaptation an `IgnoreExposure` surface trails the scene by
  those frames.
- A label multiplies its record's colours by `1 / exposure`. An unshaded panel's emission energy becomes
  `Brightness / exposure`, rewritten only when it moves by more than 0.5 %. Lit panels ignore the flag.

## Markers

A `UiMarker` marks a 3D point, the entity plus `Offset`. The page with a `MarkerBoard` (`Source` = `MarkerBoard.DefaultSource`, `Assets/UI/markers/markers.rml`) draws every
marker of the world as one row of its `markers` list.

- **`UiMarker`:** `Text`/`Subtext` (translated; `LabelTexts` for text a game makes up), `Value` (0–1 bars), `Icon`, `Offset` (metres, 2 m up by default), `Visible`, and its `Style`.
- **`MarkerStyle`**, which many share: `Kind` (the row template: `nameplate`, `health`, `prompt`, `waypoint` in the default document), `ScreenOffset` (dp), `MaxDistance` (0 =
  never hidden) and `FadeDistance`, `ScaleWithDistance` with `ReferenceDistance` and `MinScale`, `Offscreen` (`Hide`,
  `ClampToEdge` with `EdgeMargin` dp), `Occlusion` (`None`, `Physics` with `OcclusionMask`).
- **`MarkerBoard`:** `SortByDistance` (nearer rows on top),
  `OcclusionRaysPerFrame` (16, round robin), `OcclusionFadeSeconds` (0.15), `ContentRefreshSeconds` (0.1).
- **The `markers` model.** Each row has `x`, `y` (layer pixels), `scale`, `opacity`, `visible`, `edge`, `angle`,
  `distance`, `kind`, `text`, `subtext`, `value` and `icon`. A game copies the default document or points `Source` at
  its own; each row must stay a direct child of one parent with RmlUi's `data-for` template after them (see below).
- **Per frame** (just before the layer's context updates): project each marker with the
  camera's view-projection, map the viewport onto the layer, apply distance hide, fade and scale, clamp points that are
  off-screen or behind the camera to the margin rectangle along the line from the centre, and ease the occlusion fade.
  Rows are rebuilt, sorted farthest first and the model dirtied only when content changes (markers added or removed,
  kind, text, value, visibility, edge state, an edge arrow turning more than 2°) or every `ContentRefreshSeconds`; other
  frames set `transform` and `opacity` on the generated row elements from C#, which skips RmlUi re-evaluating every
  row's data views. Steady frames allocate 0 B.
- **Occlusion** (`Physics`): up to `OcclusionRaysPerFrame` rays from the camera to markers, round robin, through
  `DirectSpaceState.RayCast`, excluding the body of the marker's entity or its nearest parent with one (a nameplate is not hidden by
  its own body). A hit fades the marker out over `OcclusionFadeSeconds`.

## Panels

A page with a `UiPanel` and a `LocalTransform` has its own RmlUi context at `Resolution`
pixels, rendered into its own texture before the scene pass, so the scene shows the frame's UI in the same frame (ADR
0252). The entity's `MeshInstance`, which it gets if it has none, shows it on a quad of `Resolution` × `PixelSize` metres facing +Z, or on its own mesh (UV 0–1 maps the panel). It
casts shadows, picks and sorts like any mesh.

- **Settings:** `Resolution` (1024×640), `DpScale` (panel pixels per dp; the player's UI scale does not apply),
  `PixelSize` (0.001 m), `Background` (sRGB; what the document is drawn over), `Transparent` (the document's
  own alpha, alpha-blended), `Shaded` (lit like a sign; default unshaded like a screen), `Brightness` (an unshaded panel's
  emission multiplier: above 1 the glow catches it), `IgnoreExposure` (an unshaded panel keeps its brightness under any
  exposure, [above](#ignoring-exposure)), `UpdateMode` (`Always`, `Once`, `Disabled`), `MaxUpdateDistance`
  (30 m), `InputMode`, `MaxInteractDistance` (4 m), `RequireLineOfSight`, `ClickAction` (`ui_accept`).
- **When it renders:** an `Always` panel renders every frame while it is within `MaxUpdateDistance` of its viewport's
  camera and its bounds are in that camera's frustum. A `Once` panel renders on the next frame, then switches to
  `Disabled`. A panel the pointer is on, or that has focus, renders every frame. At most
  `UiServer.MaxPanelRendersPerFrame` (8) render per frame: owed renders (after a document loads, after a skipped frame)
  first, then the nearest. The others keep their last image. `UiServer.PanelsRenderedLastFrame` counts them.
- **Rendering** (ADR 0252): `UiServer` records each due panel as a segment of the UI command list
  (`VulkanUiRenderer.BeginTarget`), then the screen layers. `IPreSceneRenderer` (`IVulkanContext.AddPreSceneRenderer`,
  run by `RenderServer.RenderOffscreen` before the sub-viewports) replays each segment into the top-left of the shared
  UI layer stack. The stack grows to the largest panel. A resolve pass then composites it over `Background` (or
  un-premultiplies it) into the panel's `R8G8B8A8` image, and blits build its mips. Filters, clip masks, gradients and
  box shadows work as on the HUD. A 1024×640 panel costs about 3.5 MB of texture with mips.
- **Material:** a private `StandardMaterial3D` over `Texture2D.FromGpuSource` (internal: the panel image, borrowed the way
  sub-viewport textures are, sRGB view, clamped). Unshaded panels draw the texture as emission × `Brightness`. Panels
  are scene geometry, so exposure, the tonemap, TAA and glow apply.

### Panel input

ADR 0253. Input goes to the screen layers first (a HUD menu over a terminal wins), then to
panels, then to the game.

- **`Mouse`** (default): the cursor's ray from the viewport's camera, not while the mouse is raw or captured, nor while
  a screen layer has it. **`Crosshair`**: the screen-centre ray, every frame, also while the mouse is raw; `ClickAction`
  (looked up in the tree's input map) presses and releases the left button. `None`: a display.
- The nearest front-facing hit within `MaxInteractDistance` wins. With `RequireLineOfSight`, a physics
  ray must reach it first; it excludes the body of the panel's entity or its nearest parent with one, so a terminal's own body does
  not block it.
- A press on a panel is consumed (the game does not get it) and focuses the panel. The panel keeps the pointer until
  release, and moves follow its plane past the edge. A press elsewhere releases the focus, and so does Escape when no
  text field has it. Keys, text and gamepad navigation go to the focused panel after the screen layers. A text field
  there takes every key. `UiPages.PointedAt` and `UiPages.Focused` read the state.
- **Custom meshes** (G11.9): on a mesh of the entity's own, the ray tests the mesh's triangles in local space (Möller–Trumbore over
  the surfaces' CPU arrays, front faces only) and maps the nearest hit through its UVs (0–1 covers the panel). A held
  pointer that leaves a mesh keeps its last pixel (a quad's pointer follows its plane instead).

## Demo

The `world_ui` tab (UI category), made of [entities](ui-of-entities.md): a street with `TextLabel` signs (a three-line menu, a billboarded market sign, an
autowrapped notice), six walkers with nameplate markers whose bars drain and refill, a `FixedSize` + `NoDepthTest`
debug tag per walker, a "press E" prompt on a crate and a waypoint that clamps to the screen edge. A terminal
(a `UiPage` with a `UiPanel`) near the camera opens the gate across the far street. The `aim` action (Tab) switches it between the
mouse and a crosshair: the camera then aims at it, and the `use` action (E, gamepad A) clicks. The side panel toggles
occlusion, distance scale, the debug tags and a camera orbit. Translated into Spanish and `qps`.

## Testing

- Unit: `SceneViewTests` (rays and where a point is seen), `TextLayoutTests` (newlines, wrap modes equal to `Label2D`'s, fallback glyphs
  sharing the atlas, Latin text unchanged by fallbacks), `TextLabelTests` (lines, alignment, autowrap, uppercase,
  `FixedSize` scale, alpha cut; which labels are batched, outline glyphs first and around the text, glyph runs rebuilt only
  on change, the lit label's mesh and materials), `UiMarkerTests` (projection, fade, scale, edge clamp and angle behind
  the camera, physics occlusion with the own body excluded, sort, the fast path, 0 B over 100
  markers), `UiPanelTests` (rays on rotated and scaled quads and through
  a bent mesh's UVs, mouse clicks and focus, layers first, text and Escape, the crosshair's click action, line of sight, `UpdateMode`/distance/frustum gating, at most 8 renders per frame, emission
  with `IgnoreExposure`, 0 B with a panel updating), `PostExposureTests` (the effective exposure with and without auto
  exposure); Demo `WorldUiSceneTests` (the terminal's button opens the gate,
  Tab switches to the crosshair and `use` clicks with it, the switches are followed).
- Render: `label3d` (ADR 0200's name tags, unchanged by the batched renderer), `label3d-layout` (multi-line, autowrap, a
  Cyrillic fallback through Roboto Mono, alpha cut, two `FixedSize` tags equal on screen), `label3d-batch` (300 labels
  over two fonts and three sizes: the scene checks ≤ 3 draws per page group, nothing on the mesh batcher, a label picked
  through the object-ID pass; 0 B per frame while labels move and the camera orbits), `label3d-exposure` (exposure 4 vs 1:
  the `IgnoreExposure` label and panel keep their exposure-1 colour, the others brighten), `taa-label` (`Label3DTaaTests`:
  blended, cutout and `NoDepthTest` labels sliding over a striped wall under TAA, with a still and a following camera,
  against a 4× supersampled frame: the glyph interiors stay white, no trail, 0 B per frame), `ui-markers` (`#3366cc` bar
  fill exact after the tonemap, an edge waypoint) and `ui-panel3d` (an angled terminal with a gradient, a clip mask and a
  blur, a swatch panel and a sub-viewport monitor; the same-frame check: the swatch turns green in the frame its document
  changes; 0 B per frame with a panel updating).
- Benchmarks: `WorldUiBenchmarks.Markers100Frame` (a tree tick with 100 markers moving on screen, RmlUi update included)
  and `Label3DRebuild`.

## Non-goals

- Shaping beyond kerning, right-to-left text, ligatures (the same limits as canvas text and RmlUi, M9).
- VR-specific UI (laser pointers, curved cylinders as a primitive).
- Screen-space reflections or refraction of panels; panels in sub-viewport worlds beyond the first rendering view.
- Replicating markers or panel state over the network: panels are local UI; games replicate their own data.

## Changes from the proposal

- **Label options.** `TextLayout` breaks lines into strings rather than writing `GlyphQuad`s into a caller span
  (layout runs only when a label changes); `Font.Draw` keeps its single-line path, and `Label2D` and labels in the world share the
  breaking (ADR 0251). `AlphaCut` reuses `SpriteAlphaCut`; `TextRenderPriority` is the text's material priority (Godot's
  `render_priority`, since `VisualInstance3D.RenderPriority` is node order). `VisibilityRangeEnd` is
  `GeometryInstance3D`'s (no 10 % fade). There is no `Fog` toggle: labels always fog.
- **The batched renderer** (ADR 0258) differs from the proposal's `Text3DRenderer`:
  - Labels are posed on the CPU (billboard and `FixedSize` in the model matrix, as ADR 0251 does for meshes), not in the
    vertex shader; the shader only builds the quad.
  - Pages are grouped eight to a descriptor set and picked per glyph, so a draw spans pages and fonts; the proposal's
    "one draw per atlas page" would have broken back-to-front order across fonts.
  - Lit labels and shadow-casting cutouts stay meshes on the mesh batcher (the proposal made labels unshaded and
    shadowless). `World3D` keeps an internal label list instead of a public `World3D.Labels`.
  - The pipelines are built lazily from depth test × blend/cutout × cull (three cull modes for mirrored single-sided
    labels), not a fixed set of eight. Atlas pages upload through `TextureGpu` (a changed page re-creates its GPU image,
    as before) instead of dirty-row uploads.
  - The outline and text order per label follows their two priorities; between labels, `TextRenderPriority` then
    distance.
- **Markers move rows from C#** between content refreshes (ADR 0254, open question 3 measured): the proposal's
  data-bound transform alone re-evaluated every row's views each frame (≈ 1.1 ms for 100). With the fast path 100 markers
  cost ≈ 0.55 ms on a busy machine, above the proposal's 0.3 ms target; re-measure on the quiet baseline machine.
  `ContentRefreshSeconds` is new.
- **Icons:** the host uses `map-pin` too (`map-pins` is not in the icon set); panels use `device-desktop` (the atlas has
  no `device-tv`).
- **Panels (G11.5/G11.6, ADRs 0252/0253):**
  - The stack is not sized once a frame from the panels rendered. It is the maximum of the swapchain and every
    registered panel, so a resize does not recreate it while panels come and go.
  - Panel images are created when the panel is recorded, in `UiServer.Process` before `PrepareFrame`. Materials then
    bind the image the pre-scene pass renders that frame.
  - Owed renders take priority over distance, so a panel never starves for its first image.
  - `Brightness` is the emission energy of an unshaded panel (albedo black, emission = the panel).
  - `MaxInteractDistance` and `RequireLineOfSight` apply to the mouse and crosshair.
  - `UiServer.MaxPanelRendersPerFrame` and `PanelsRenderedLastFrame` are new.
  - Panel textures clamp.
  - `SubViewport.GetTexture()` keeps `FromViewport`; it shares `TextureGpu`'s borrow code with `FromGpuSource`.
  - A held pointer that leaves a custom mesh keeps its last pixel (there is no plane to follow).
- **`IgnoreExposure`** (open question 2, ADR 0257) divides by an exposure the CPU reads back from auto exposure a couple
  of frames late, rather than sampling the adapted luminance in the shader.
- **Not built:** SDF/MSDF text (open question 1 stays coverage bitmaps), depth-buffer marker occlusion (open question 5:
  no), a bundled CJK face (the Demo shows Spanish and `qps`; the fallback golden uses Cyrillic through Roboto Mono), the
  `WorldUiAllocationTests` combined case (each part has its own 0 B test or render test), and the benchmarks' 1 000-label
  prepare and panel update cases. `baseline.json` has no `WorldUiBenchmarks` entries yet (quiet machine only).

## Decided questions

1. **Text technique:** coverage bitmaps at `FontSize`, Godot's default for non-MSDF fonts (ADR 0251).
2. **Exposure:** an opt-in `IgnoreExposure` on labels and unshaded panels, off by default; ACES still applies
   (owner, ADR 0257).
3. **Marker positioning:** measured; data-bound `transform` on content refresh plus `SetProperty` from C# on other frames
   (ADR 0254).
4. **Shim element creation:** not needed; the row model, no native rebuild (ADR 0254).
5. **Depth-buffer marker occlusion:** no; physics rays only (owner, ADR 0257).
6. **Panel input precedence:** screen layers before panels; `InputBeforeUi` nodes still come first (ADR 0253, kept by the
   owner in ADR 0257).
7. **Panels and post:** panels are scene geometry, so TAA, glow, exposure and the tonemap apply (ADR 0252, kept by the
   owner in ADR 0257).

## History

### What shipped (ADR 0200)

A first slice for Buy My Snake Oil's NPC name tags (mainframe-engine#56): `Camera3D.UnprojectPosition` and
`IsPositionBehind`; `Label3D` as an `ArrayMesh` of glyph quads on the mesh batcher (outline surfaces per atlas page, then
text surfaces) with Godot's defaults; `StandardMaterial3D.NoDepthTest`. G11.1–G11.4 (ADR 0251) grew the options on that
mesh, and ADR 0258 moved unshaded labels to the batched renderer.

### What shipped (ADR 0216)

`SubViewport.GetTexture()` on 3D materials, for the Neon example's monitors and TV: any material texture slot takes a
viewport texture. `TextureGpu` borrows the view's colour image and follows it across resizes; colour slots sample through
an sRGB view of the `UNORM` target. A 3D view renders before the scene pass, so the scene shows its current frame; a 2D
view (`Disable3D`) shows the previous frame. G11.5 generalised the borrow path as `Texture2D.FromGpuSource` for panels.

## Related

[Game UI](game-ui.md) (layers, documents, data models), [2D canvas](../2d/canvas.md) (canvas text), [Localization](../localization/localization.md)
(`Atr`, font fallback), [Physics](../physics/physics.md) (queries), [Gizmos → World lines](../rendering/gizmos.md#world-lines-for-games)
(grids and guides as lines in metres), [Editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md), [Demo](../tools/demo.md).
