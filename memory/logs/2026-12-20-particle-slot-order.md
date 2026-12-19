---
summary: >-
  CampfireIsDeterministic failed about 2 runs in 3 on main (129 pixels, one level each). Cause: GPU emitters that do not
  sort (additive, opaque, cutout) appended their instances through an atomic counter, so they drew in a different order
  each run, and additive blending in another order rounds differently. They now draw in slot order, dead slots as
  zero-scale instances, with the count from InterlockedMax. EmitParticle's free-slot list still depends on atomic order.
---

# 2026-12-20: GPU particles draw in slot order

Branch `fix/campfire-determinism`. Found while shipping #324: `ParticleTests.CampfireIsDeterministic` failed on plain
`main` too.

## Cause

- The two captures differed in 129 pixels, by at most 1 of 255, all inside the fire. The smoke was not the cause: it
  sorts, its keys go in by slot, and a bitonic network gives the same result for the same input.
- The flames and embers are additive and do not sort. `ParticleInstances.vk.comp` appended their instances with
  `InterlockedAdd`, so the instance order followed thread scheduling. `a + b + c` in the RGBA16F scene target rounds
  differently from `a + c + b`. The design doc said blending hides the order. That holds for the colour you see, not
  for the bits.

## How other engines do it

- Niagara's GPU simulation compacts through an atomic instance counter (`AcquireIndex`), and its Determinism option is
  for CPU simulation only. A web search found nothing on GPU draw order, so this point is from memory of the engine
  source and was not checked again here.
- Godot 4 (`particles_copy.glsl`) and Cascade's GPU particles draw every slot in slot order. Godot gives inactive
  particles a zero transform. That is the model taken here. This point is also from memory of the source.

## Fix

- Slot *i* writes `instances[i]`. A dead slot writes a zero instance: scale 0, so every vertex lands on one point and
  no fragment is drawn. The draw count is `InterlockedMax(slot + 1)`, which does not depend on thread order. Dead slots
  below the last live one cost vertex work only. The million-particle scene has every slot alive, so it costs the same.
- The `particles-gpu-emit` self-check now skips the zero-scale instances. It reads the drawn instances, which now
  include dead slots between live ones.
- Before the fix: 2 of 3 runs failed. After: 10 of 10 passed, and the 15 particle render tests passed.

## Open

- `EmitParticle` takes slots from a free list filled with `InterlockedAdd` (`ParticleSimulate.vk.comp`), so the slot a
  hand-emitted particle gets, and its place in the draw order, depends on thread order. No test covers this yet. A
  deterministic free list needs a stable compaction (a prefix sum over the dead slots).

## State changes

None.
