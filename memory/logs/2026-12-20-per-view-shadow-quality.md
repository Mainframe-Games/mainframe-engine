---
summary: >-
  Issue #303: a light setting the shadow quality caps (resolution, cascades, PCSS angular size, contact shadows) is now
  logged once per light, and Camera3D.ShadowQualityLimit lowers the shadow quality of the view the shadow pass draws for
  (never above the project's level).
---

# 2026-12-20: Per-view shadow quality, and a log line when a quality level caps a light

Branch `feature/per-view-shadow-quality`. Medium work done without a plan file: the issue names the hook.

## Cause

`rendering.shadows` sets the `ShadowSystem`'s limits for the whole project and the planner applied them silently, so a
game on `Medium` that set `ShadowCascades = 4` and `LightAngularDistance = 2` saw no change and no reason. The only way
to lower the cost for a far camera was to set `RenderServer.ShadowQuality` itself, which also overrode the player's
settings-menu choice.

## What changed

- `ShadowPlanner` checks each shadowed light against its limits (`CapsOf`, `ReportCaps`) and logs one warning per new
  cap, remembered on the light (`Light.LoggedShadowCaps`, the internal `ShadowCaps` flags). Integers only per frame; the
  string is built once, when the warning is logged.
- `Camera3D.ShadowQualityLimit` (exported, default `High`, `Off` refused). `RenderServer.RenderShadows` applies
  `ViewShadowQuality(ShadowQuality, camera)`, the lower of the two, and calls `ShadowSystem.Apply` only when that level
  changes (`_appliedShadowQuality`), so hand-set shadow settings survive as before.
- Tests: `ShadowQualityCapTests` (the issue's sun under `Medium`, once-per-light, spot and point resolution, the log
  text, the view level, `Off` refused).
- `docs/design/shadow-system.md` (Quality levels, Known issues).

## Why this shape

Unreal's shadow scalability is global (no per-camera level); HDRP's per-camera frame settings can only turn off what the
pipeline asset allows. A limit that only lowers keeps the player's choice as the ceiling, which `ShadowQualityOverride`
(the issue's name) would not have; the name says what it does. The distance-based curve the issue offers as an
alternative is left to the game (set the camera's limit from its distance, with a margin): the per-view limit is the
smaller hook and the curve is one line of game code on top of it.

## State changes

None.
