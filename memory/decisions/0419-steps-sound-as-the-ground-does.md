# ADR 0419 — Steps sound as the ground does

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/audio/impacts.md#footsteps

## Context

#406 has the feet of walkers sound: an impact on hard ground, grains on soft ground, by the `PhysicsMaterial` of the ground. Bodies of entities have no `PhysicsMaterial` any more, and the layers of a terrain have had a `Tag` for footsteps since ADR 0156.

## Decision

- **The ground has a tag and the walker the sounds.** `SurfaceTag` on a body, `TerrainLayer.Tag` on a terrain, `StepSounds` for a kind of feet. So boots and bare feet differ on the same floor, and a floor needs no sound of its own.
- **The first surface is for all ground without one.** A forgotten tag is heard and not silent.
- **`FootPlanted` stays as it is.** The audio server casts a short ray for each step to find the ground. That is one ray for each step, only for walkers with `Footsteps`, and `PlayStep` works the same for a character with animation clips.
- **How hard a step is comes from the weight and the speed**: a tenth of the body stops with the foot, at 0.3 m/s and more the faster it goes. The physics knows nothing of a foot of a kinematic character.

## Consequences

- A step on a body that moves away within the frame can miss it, and then sounds as the first surface.
- Characters without a `Walker` need a call of the game.
