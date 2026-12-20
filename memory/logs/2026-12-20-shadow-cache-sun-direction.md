---
summary: >-
  #302: a day–night cycle that turned the sun every frame dropped the staggered shadow cache every frame. Each cached
  cascade now keeps the direction it rendered with and is reused while the light has turned by no more than
  ShadowSystem.CacheDirectionToleranceDegrees (default 0, today's behaviour).
---

# 2026-12-20: the staggered shadow cache survives a slowly turning sun

Branch `claude/shadow-cache-sun-direction-3dfebe`. Small fix, no plan.

## Cause

`ShadowPlanner.CacheMatches` compared the cached light direction exactly and cleared every cascade on any difference,
so a `DayNightCycle` moving the sun each frame made the Shadows pass cost what it does uncached (Sol City at 10×,
solarpunk-colonysim#29).

## What changed

- The direction left `CacheMatches`; `CachedCascade` keeps the direction each cascade rendered with, and a cascade is
  reused only while `ShadowCacheSchedule.WithinTurn(rendered, current, tolerance)` holds. With tolerance 0 that is the
  exact comparison, so nothing changes by default.
- `ShadowPlanner.CacheDirectionToleranceDegrees` / `ShadowSystem.CacheDirectionToleranceDegrees` (clamped 0–180).
- `WithinTurn` measures the angle with `atan2(|a × b|, a · b)`: a float dot product only resolves about 0.02° near 1.
- Tests: `ASunTurningWithinTheToleranceKeepsTheSchedule` (0.01°/frame with 0.05°: at most two cascades a frame; a
  0.1° turn re-renders all four; the default still re-renders on the small turn), `TheTurnToleranceIsAnAngle`.

## Why there

Unreal's virtual shadow maps invalidate every directional page on any light rotation (forum reports for a moving time of
day); Fortnite turns directional caching off (`r.Shadow.Virtual.Cache.ForceInvalidateDirectional`), and the usual
workaround is to step the sun, as the game does. Checking
per cascade instead of per cache keeps the staggered schedule: each cascade still re-renders on time with the current
direction, so its error is bounded by the sun's turn over its interval, and only a cascade past the tolerance renders
early. The far shadow already had its own fixed 0.1° (`FarShadowTurnDegrees`) and is unchanged.

The default stays 0 as the issue asked (no visual change for existing games); a game with a moving sun opts in.

## State changes

None.
