---
summary: >-
  Issue #305: games draw anti-aliased world lines (grids, road guides, footprints) through their viewport's
  GizmoDrawList, with a width in metres or pixels, a one-pixel fade far away instead of dashes, a depth pull so lines on
  a floor stay whole, and an opt-out from the view's exposure.
---

# 2026-12-20: Anti-aliased world-space lines with a width

Branch `feature/world-space-lines`. Medium: [plan](../plans/2026-12-20-world-space-lines.md).

## What changed

- `GizmoDrawList.Line`/`Polyline` overloads take a `LineWidthUnit` (`Pixels`, `Meters`) and `ignoreExposure`; the
  vertex's line parameters are a `Vector4` (64-byte vertex).
- `Gizmo.vk.vert` turns a metre width into pixels per end (`projection[1][1] · height / 2w`); `Gizmo.vk.frag` keeps a
  line under a pixel one pixel wide and fades it (per fragment), pulls line depth by 16 × the half-width (8–64 pixels'
  footprint), and divides exposure-ignoring lines by the view's exposure (a push constant from `RenderServer.DrawLines`).
- `CanvasFrame.AppendGizmos` scales a metre width by the canvas transform.
- Host scene `world-lines`, `WorldLinesTests` (width, floor, fade, exposure, 0 B), a `GizmoDrawListTests` case.
- `docs/design/gizmos.md` "World lines for games"; README and landing World-space UI rows.

## Why there

The issue asked for `DebugLines.Width` plus a screen-space anti-aliased line shader. The gizmo list already is that
shader and is drawn for every viewport, game or editor; widening debug draw would have added a second path. Unreal's
thick `DrawLine` (`bScreenSpace` off) is the same camera-facing quad in world units.

## Dead ends

- The first fade multiplied the vertex alpha: one end of a long line near the camera is fully opaque, so the
  perspective-interpolated alpha stayed high far away (the capture showed a bright far line). The fade moved to the
  fragment shader, from the noperspective half-width, which is exact.

## State changes

None.
