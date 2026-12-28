# Gizmos

## Purpose

The engine's **gizmo draw list** draws what lies over a scene to work on it: lines with a real width in pixels and
anti-aliased edges, solid shaded shapes, and icons rasterised from SVG. Collision shapes, selection boxes, paths and
navigation stay [debug lines](#debug-lines-on-surfaces) (1 pixel). Games draw their own guides, grids and footprints
through the same list as [world lines](#world-lines-for-games). A grid is the analytic style of
[`ReferenceGrid`](scene-grid.md#analytic-style). The dev overlay's screen gizmos (light and axis markers in a game window) are
something else: [Developer overlay → Screen gizmos](../tools/dev-overlay.md#screen-gizmos).

## Key types

| Type | File | Notes |
|---|---|---|
| `GizmoDrawList` | [Rendering/Gizmos/GizmoDrawList.cs](../../MainframeEngine/Src/Rendering/Gizmos/GizmoDrawList.cs) | Immediate-mode list: `Line`/`Polyline`/`Circle` (width in pixels; `Line`/`Polyline` also in metres, `LineWidthUnit`, and optionally ignoring exposure), `Triangle`, `Disc`, `Cone`, `Box`, `Icon`; `SetCamera` for shading and culling; grows, then 0 B |
| `GizmoIconAtlas` | [Rendering/Gizmos/GizmoIconAtlas.cs](../../MainframeEngine/Src/Rendering/Gizmos/GizmoIconAtlas.cs) | RGBA8 straight-alpha sRGB atlas: a white block, then icons in rows (`Add` → index, `UvRect`, `Version`) |
| `GizmoRenderer` (internal) | [Rendering/Gizmos/GizmoRenderer.cs](../../MainframeEngine/Src/Rendering/Gizmos/GizmoRenderer.cs) | One triangle-list pipeline per target (scene pass / after post × depth-tested / on top); atlas at set 1 |
| `SceneViewport.Gizmos` / `OverlayGizmos` | [Scene/SceneViewport.cs](../../MainframeEngine/Src/Scene/SceneViewport.cs) | Depth-tested / always on top; drawn after `DebugLines` / `OverlayLines` and cleared with them |

## The draw list

- **Lines** are one quad each (6 vertices) carrying both ends, a side (±1), the width, its unit (framebuffer pixels or
  metres) and whether the line ignores exposure. The vertex shader (`Shaders/Gizmos/Gizmo.vk.vert`) projects both ends
  (clipped to the near plane), turns a width in metres into pixels at each end's distance, works in the frame of the
  segment from its lexicographically first end, so both ends agree on the sides, and pushes the corners out by half the
  width plus one pixel (`frame.viewport` gives the pixel size). The fragment shader computes the distance to the
  segment with round caps and fades the outer pixel: anti-aliased at any width, no MSAA. A line under a pixel wide stays
  one pixel wide and fades by the width it lost. A polyline's joints overlap, which only shows on translucent lines.
- **Solids** (`Cone`, `Box`, `Disc`, `Triangle`) are tessellated on the CPU. `Cone` and `Box` are shaded on the CPU for
  the camera given to `SetCamera`: a key light from the viewer's upper left (`0.45 + 0.55·n·l` plus a small highlight),
  faces turned away culled, and the silhouette edged with a 1-pixel anti-aliased line (the faces themselves are not
  anti-aliased). Without a depth buffer of their own only convex shapes draw correctly, and shapes overlap in
  submission order: draw far shapes first.
- **Icons** are quads that sample the list's `Atlas`; lines and solids sample its white block, so one pipeline and one
  draw serve everything. Without an atlas the renderer binds a 1×1 white texture.
- **Colours** are sRGB-authored with straight alpha, like debug lines: linearised in the HDR scene pass, written as
  display values after post.
- **2D views** (a canvas): `CanvasFrame.AppendGizmos` turns the list into canvas triangles in target pixels, expanding
  lines on the CPU (1-pixel faded edge, square caps). Icons are not drawn in 2D.

## World lines for games

Issue #305: a builder game draws its grid, road guides and footprints as lines. `DebugLines` are one aliased pixel in
the HDR scene, so they crawl as the camera moves and bloom at night under auto exposure. Games use the gizmo list of
their viewport instead, re-adding the lines every frame:

```csharp
var lines = tree.Root.Gizmos; // depth-tested; OverlayGizmos draws on top
lines.Line(a, b, new Vector4(1f, 1f, 1f, 0.6f), 0.05f, LineWidthUnit.Meters, ignoreExposure: true);
lines.Polyline(roadGuide, guideColour, 3f, LineWidthUnit.Pixels);
```

- **Width in metres** (`LineWidthUnit.Meters`): the line narrows with distance like the world around it. Each end's
  pixel width is `width · projection[1][1] · height / 2w`; it is `1/w`, so linear across the screen and exact along the
  segment when interpolated without perspective. The quad faces the camera (Unreal's thick `DrawLine` with
  `bScreenSpace` off does the same; Godot's 3D lines are one pixel). Orthographic cameras work too (`w` = 1).
- **Far away**: once a line is under a pixel wide it stays one pixel wide and its alpha drops in proportion (Persson's
  "phone-wire AA"), so a far grid line is faint and continuous instead of a dashed, crawling one. The fade is computed
  per fragment from the interpolated half-width, not per vertex.
- **On a surface**: a camera-facing quad lying on a floor would sink its near half into it at a grazing angle. Depth-
  tested lines pull their depth towards the camera by 16 × their half-width in pixels (8 to 64 pixels' footprint,
  `lineDepth` in `Gizmo.vk.frag`), whole down to about 3.6°; a line more than about 7 % of the view depth behind a
  surface stays hidden. Lines lying flat in a surface (decal-like ribbons) are not done.
- **Exposure**: `ignoreExposure: true` divides the line's linear colour by the view's effective exposure (manual × the
  world's × auto, as `LabelStyle.IgnoreExposure` does, ADR 0257; a push constant from `RenderServer.DrawLines`), so the
  tonemap shows the authored colour at noon and at night and glow does not pick it up. After post (ADR 0169) colours
  are display values and exposure does not apply.
- **2D** (a canvas): a width in metres is in the list's own units, scaled by the canvas transform.

`DebugLines` keep their single pixel: they are debug draw for physics and navigation, where a width would only cost.

## Renderer

`RenderServer` draws a 3D view's lists in `DrawLines` (scene pass) or `DrawAfterPost` (a post-processed view, ADR 0169):
`DebugLines`, `Gizmos`, `OverlayLines`, `OverlayGizmos`, in that order, then clears all four
(`SceneViewport.ClearDebugVisuals`, also when the view did not render). Vertex buffers are dynamic `GpuBuffer`s per
frame slot, appended to by every draw of the frame and doubled when a draw does not fit. An atlas is uploaded the first
time a list using it is drawn and again when its `Version` changes; the old texture and descriptor pool go to the
deletion queue. Depth-tested lists test closer-or-equal (`GreaterOrEqual`, reversed depth: ADR 0288) without writing;
lines write the pulled `lineDepth` ([world lines](#world-lines-for-games)) in both paths, solids their own depth in the
scene pass and `afterPostLineDepth` after post. `DrawLines` passes the view's effective exposure, which
exposure-ignoring lines divide by.

## Debug lines on surfaces

Debug lines often lie exactly on a surface: a box collider on its mesh, a floor's outline on the floor. Depth-tested as
they are, they z-fight it, and after post the scene depth is jittered by TAA. `DebugLines.vk.frag` pulls every
depth-tested line towards the camera by 8 pixels' footprint (`kPullPixels`, about 0.9 % of the view depth at 1080p) in
both the scene pass and after post: enough at grazing angles down to about 4°, little enough that a line well behind a
surface stays hidden. Gizmo lines pull by their width ([world lines](#world-lines-for-games)); the grid and gizmo solids
keep `afterPostLineDepth` (4 pixels) after post; the analytic grid pulls itself 2 pixels in both paths.

## Tests

- `GizmoDrawListTests` (unit): a line's vertices, a world line's width, unit and exposure flag, culling and shading of solids, icon UVs, the vertex cap, 0 B refills,
  the atlas packing.
- `GizmoRenderTests` (render, `gizmos` / `gizmos-taa` scenes): lines are their width in pixels with blended edges, the
  cone and box draw shaded, debug lines on a crate and a floor seen at a grazing angle stay visible under TAA, and a frame
  that re-adds everything allocates nothing.
- `WorldLinesTests` (render, `world-lines` scene): a post 0.15 m wide is its width in pixels at 6 m, a line across a
  floor is not half sunk into it, a line along the floor reaches the horizon faint and unbroken, a post that ignores
  exposure keeps its exposure-1 colour at exposure 4 while its neighbour brightens, 0 B per frame.

## Related docs

[Scene grid](scene-grid.md) · [Post-processing → Sub-viewports](post-processing.md#sub-viewports) ·
[Canvas](../2d/canvas.md) · [Shaders](../shaders/shaders.md)
