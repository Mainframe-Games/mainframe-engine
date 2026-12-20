---
summary: >-
  Issue #298: a refracting sea of the ocean's default material mirrored only the sky, never the island. Its SSR faded by
  the roughness the water is lit with, which an ocean widens far away by the slope variance filtering drops (about 0.5
  beyond 150 m from a camera 30 m up), past the 0.3-0.6 fade. Water's SSR now fades by the material's own roughness; the
  widened one only blurs the reflected colour.
---

# 2026-12-20: water's SSR fades by the material's roughness, not the ocean's filtered one

Branch `fix/water-ssr-ocean-roughness`. Small fix, no plan.

## Cause

The trace ran and hit (the issue's GPU zones were opaque SSR's; water traces inline in the scene pass). `waterSurface`
adds the slope variance of the waves and ripples a pixel cannot show to α² (Toksvig, ADR 0298's ocean); with the
default near and far ripple scales (3 m, 11 m) both layers are filtered away beyond about 150 m from a camera 30 m up,
which alone puts the roughness at about 0.48, and the 0.8 m waves add more. `sceneReflection` faded its confidence by
that roughness over 0.3 … 0.6, so a distant sea kept about a quarter of the hit and three quarters of the sky's radiance.
`Roughness` 0.02 and `NormalStrength` 0.5 hardly moved it, as the issue found. A calm `WaterMaterial3D` (no ocean
export) was not affected, which is why `water-ssr-far` passed.

Found by reproducing the issue in `water-ssr-far` (`--count 5`): TAA/TAAU, opaque SSR, the physical sky and clouds each
changed nothing; a lit (not glowing) tower in place of the emissive one showed it; a debug output of the lit roughness,
the SSR confidence and N·V showed the confidence near 0 under the tower.

## What changed

- `include/water_scene.slang` `sceneReflection` takes a `fadeRoughness` beside the lit roughness; `WaterScene.vk.frag`
  passes the material's `Roughness` (clamped to 0.02 … 1 as `waterSurface` does). The colour's level stays
  `1 + 4 · roughness` with the lit roughness, so the filtered variance still blurs the reflection.
- `water-ssr-far --count 5` (the lagoon: the issue's material, camera, physical sky, sun and opaque SSR, the tower lit
  red), `WaterSsrFarTests.TheLagoonMirrorsTheShore`: the mirror image's redness at 5, 15 and 25 m is 35, 23, 11 before
  and about 108, 90, 73 after (SSR off: −57, −62, −65).
- `docs/design/water.md`, `docs/design/screen-space-reflections.md`.

## Why there

Unreal fades SSR by the G-buffer roughness, the material's, and forces water's Lumen reflections to a mirror; the
filtered slope variance is a statement about the lobe's width, which the reflected colour's blur already stands for,
not about whether the scene is there to reflect. Falling back to the sky, which the probes or the island do not
occlude here, was the larger error.

## Not done

- The rough distant sea's specular is still dim at grazing angles (the split-sum at roughness ~0.5): the sky and the
  island are both dimmed alike. Not this issue.

## State changes

None.
