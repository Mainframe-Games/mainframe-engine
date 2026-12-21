# Plan: Anti-aliased world-space lines with a width (#305)

**Status:** done
**Docs:** [Gizmos](../../docs/rendering/gizmos.md#world-lines-for-games)
**Started:** 2026-12-20

## Goal

A game draws its grid, road guides and footprints as anti-aliased lines with a width in metres or pixels, that do not
crawl when the camera moves and, when asked, do not brighten with auto exposure at night (issue #305, from
solarpunk-colonysim#32).

## Research

- Unreal: `FPrimitiveDrawInterface::DrawLine(Start, End, Color, DepthPriority, Thickness, DepthBias, bScreenSpace)`;
  `FBatchedElements` draws a thick line as a camera-facing quad, its thickness in world units unless `bScreenSpace`.
  A depth bias keeps lines lying on surfaces visible.
- Godot 4: 3D lines (`PRIMITIVE_LINES`) are one pixel; wide 3D lines are user-built quads (`ImmediateMesh`).
- Thin geometry far away: Persson's "phone-wire AA" keeps a line at least one pixel wide and scales its alpha by the
  width it lost, so a far wire fades instead of breaking into dashes.
- The engine already has the issue's "screen-space anti-aliased line shader": `GizmoDrawList` lines (width in pixels,
  round caps, a faded outer pixel), drawn for every `SceneViewport` in game and editor alike. The smallest hook is to
  extend those, not to give `DebugLines` (the 1-pixel line list of physics and navigation debug draw) a second path.

## Not in scope

- `DebugLines.Width`: debug draw stays 1 pixel; games use `SceneViewport.Gizmos`.
- Mitred joints for translucent polylines (joints overlap, as before).
- Lines lying flat in a surface (decal-like ribbons): world lines face the camera, like Unreal's.

## Steps

- [x] 1. `GizmoDrawList.Line`/`Polyline` overloads with `LineWidthUnit` (`Pixels`, `Meters`) and `ignoreExposure`; the
  vertex's line parameters become a `Vector4` (side, width, unit, flags). Verified by: unit tests on the encoding.
- [x] 2. `Gizmo.vk.vert`: a metre width becomes pixels per end from the projection (`projection[1][1] · height / 2w`);
  under half a pixel each side, the line stays one pixel wide and its alpha drops in proportion. `Gizmo.vk.frag`: lines
  pull their depth towards the camera by 16 × their half-width in pixels (8 to 64), so a wide line on a floor is not
  half hidden; `ignoreExposure` lines divide by the view's exposure (a push constant, ADR 0257). Verified by:
  `just shaders-check`.
- [x] 3. `GizmoRenderer.Draw` takes the view's exposure; `RenderServer.DrawLines` passes it. `CanvasFrame.AppendGizmos`
  scales a metre width by the canvas transform. Verified by: `just build`.
- [x] 4. Render test scene `gizmos-world` and `WorldLinesTests`: a metre line's width in pixels, a far receding line
  without gaps, exposure ignored against an exposure-1 run, 0 B per frame. Verified by:
  `just test-render-filter WorldLines` and `just test-render-filter Gizmo`.
- [x] 5. Docs (`docs/rendering/gizmos.md`), log. Verified by: `just format-check`, `just test`.

## Done when

- `GetViewport().Gizmos.Line(a, b, color, 0.05f, LineWidthUnit.Meters)` draws a line 5 cm wide in pixels at its distance.
- A grid of such lines far away shows continuous faint lines, not dashes.
- `ignoreExposure: true` lines keep their exposure-1 colour at exposure 4.
- The gates exit 0.
