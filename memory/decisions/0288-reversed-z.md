# ADR 0288 — Reversed-Z depth for every main view, with no opt-out

- **Date:** 2026-12-05
- **Status:** accepted
- **Docs:** docs/design/coordinate-conventions.md#depth, memory/plans/2026-12-05-reversed-z.md; supersedes item 3 of
  [ADR 0004](0004-renderer-stabilization-defaults.md)

## Context

[ADR 0004](0004-renderer-stabilization-defaults.md) item 3 kept the plain System.Numerics projection (depth 0 at the
near plane, 1 at the far plane, cleared to 1, tested with `Less`) and deferred reversed-Z "for M3/M4 when large scenes
exist". Large scenes exist now. solarpunk-colonysim's crowd spike looks over a 3 km city from 70 m up (camera near
0.3 m, far 9 km): window glass and trim modelled 2–6 cm in front of the walls z-fight from about 300 m out, and the
pattern changes as the camera moves, so whole facades flicker. The same still frame with the near plane at 3 m is clean
(about 5 % of the pixels differ between the two, almost all of them windows). The owner has seen the same flicker in the
Demo.

The cause is the depth mapping. With standard depth in a float buffer, depth runs `1 − near/d` for d ≫ near: everything
past a few metres crowds just below 1, where a 32-bit float's step is 2^-24. Two surfaces at distance d separate only if
they are more than about `2^-24 · d² / near` apart: 2 cm at 300 m and 20 cm at 1 km with a 0.3 m near plane, and 25×
worse with the 0.05 m near plane a first-person camera wants. Reversing the mapping (1 at the near plane, 0 at the far
plane) puts the crowded values near 0, where a float's exponent gives them steps that shrink with them; the error then
grows with d rather than d², about 0.1 mm at 1 km.

## Decision

Every camera that renders into a main or sub-viewport depth buffer uses reversed depth: its projection maps the near
plane to 1 and the far plane to 0, depth is cleared to 0, and depth tests use `Greater` / `GreaterOrEqual` (`Equal`
stays `Equal`). This covers perspective and orthographic cameras (`Camera3D`, `Camera2D`, the editor's cameras), so
there is one convention.

There is no setting to keep standard depth. Code never spells the convention out: C# goes through `DepthConvention`
(the clear value, the compare ops, the bias direction) and shaders through `include/depth.slang` (the near and far
values, the sky test, the nearer of two depths, linear depth). Game surface shaders get `linearDepth(fragCoord.z)` from
`mainframe.spatial`.

Shadow maps keep standard depth: their own projections, clears, comparison sampler and bias, and nothing samples them
as main-view depth.

## Ruled out

- **A project setting (`depth: Standard | Reversed`).** It buys nothing a game would want: reversed-Z costs the same
  memory, bandwidth and passes, and the helpers hide the convention from shader code. It would cost a second path in
  every depth-reading shader and every compare-op site, a second set of render goldens (or an untested mode that rots),
  and pipelines the editor would rebuild per project because they bake the compare op in.
- **A larger near plane per game.** It helps linearly where reversed-Z helps quadratically, and it clips what comes
  close to the camera (a street-level camera among pedestrians, a first-person view).
- **A logarithmic depth written from the fragment shader.** It turns off early depth testing for every surface and
  needs every shader that writes depth to cooperate.
- **Reversing shadow maps too.** Directional cascades are orthographic, where depth is already linear and the mapping
  makes no difference; spot and point shadows are short-range. Not worth touching the shadow system for.

## Consequences

- Distant layered geometry (windows, trim, decals on walls, roads on terrain) stops fighting; small near planes become
  safe.
- A game surface shader that compared `fragCoord.z` (or a sampled depth) with a literal reads the opposite meaning. The
  helpers and the release notes say so; the engine's own examples are moved to the helpers.
- The depth formats ADR 0285 falls back to on some devices (D24, D16) are fixed point, where reversed-Z gains nothing
  (and loses nothing). ADR 0285's note that D16 "needs a tighter near/far or reversed Z" stands only for its first
  half: on a unorm format only a tighter near/far helps.
- Infinite-far projections become possible (a later change: `Frustum` and `ShadowMath.SliceSphere` assume a finite
  far plane).
- GPU-driven rendering's depth pyramid (phase 4) builds with `max` where it would have used `min`.

## Revisit when

- A target can only offer a fixed-point depth format for the main view and its precision becomes the problem: then the
  answer is near/far or a format, not the convention.
