---
summary: >-
  Issue #310: the volumetric fog's march can start where each ray drops below WorldEnvironment.VolumetricFogStartHeight,
  so a strategy camera high above a ground haze spends its length and steps on the layer, not on empty air.
---

# 2026-12-20: Volumetric fog that starts at a height

Branch `feature/volumetric-fog-start-height`. Small: no plan.

## What changed

- `WorldEnvironment.VolumetricFogStartHeightEnabled` (off) and `VolumetricFogStartHeight` (100 m);
  `VolumetricFogSettings.StartHeight` (null = at the camera), `PackedStartHeight`, `Entry`.
- `VolumetricFogMarch.vk.frag`: the march runs from `fogVolumeEntry` (0 below the height, the distance to it for a
  ray going down, never for a ray going up) for the length, up to the surface; the push block's `height.w`.
- `frame.slang`'s `upscalePad1` slot is `fogStartHeight` (`FrameData.FogStartHeight`, `FrameEnvironment.FogStartHeight`):
  no size change. `fog.slang`'s new `fogAmount` integrates the air before the march's stretch and after it; `applyFog`
  and the particles' additive fade (which had a copy of the old integral) use it; `applySkyFog` skips the march only
  from a camera inside the volume.
- Host scene `volumetric-fog-high` (moltenvk golden; lavapipe from CI), `AStrategyCameraMarchesTheHazeNearTheGround`,
  unit tests for the settings, packing and entry.
- `docs/design/color-pipeline.md` (A start height), `docs/design/post-processing.md`.

## Why there

The issue offered a start height or a start distance. Unreal's volumetric fog has a camera Start Distance (the froxel
grid's near plane); the engine marches per pixel, so a height gives each ray its own entry, and it stays right as a
strategy camera zooms. The march keeps its length from the entry, so the analytic fog's split moved per pixel too.

## Not done

- The air above the start height is fogged analytically in front of the march but composited behind it: the doc says to
  put the height where that air is thin. An exact order would need the volumetric composite to take the near segment.
- The temporal pass still reprojects sky texels at the length from the camera (they have no fog from above the height).

## State changes

None.
