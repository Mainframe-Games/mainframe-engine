---
summary: >-
  Issue #311: LightProbeVolume.Invalidate(Aabb) re-bakes only the probes near changed geometry on the job workers, a
  per-frame batch at a time, for static and relightable volumes (ADR 0310), so a builder's new towers block the sky
  and bounce light.
---

# 2026-12-20: Incremental light-probe re-bake

Branch `claude/light-probe-incremental-bake-a75000`. Medium: [plan](../plans/2026-12-20-light-probe-incremental-bake.md),
[ADR 0310](../decisions/0310-incremental-probe-rebake.md).

## What changed

- `LightProbeVolume.Invalidate(Aabb)`, `RebakeProbesPerFrame` (64), `IsRebaking`, `Rebaked`, `RebakeRegion`; the
  volume captures the scene on its next process, builds the bake scene on a task and drives `ProbeRebaker`.
- `ProbeRebaker` (new, `IJobChunk`): marked probes, the bake's passes on the work set in batches on the shared workers,
  neighbour fix-up, the bake's blur as 27 weights, publish through `LightProbeData.WriteProbe`; relightable bakes
  re-record hits (`ProbeBaker.RecordProbe`, extracted from `Record`) and swap in a new `ProbeRelightData`.
- `LightProbeVolume.TakeRelitSlices` became `TakeDirtySlices(…, out visibility)`; the render server uploads whole z
  slices for the re-bake, and `Texture3DGpu.UploadRegion` uploads whole slices straight from the texels.
- `ProbeRebakeTests` (7), `probes --count 8/9` render runs (`ATowerPlacedAfterTheBakeDarkensTheFloorBesideIt`,
  `ReBakingAfterATowerAllocatesNothingPerFrame`); lighting.md "Re-baking changed geometry", jobs.md.

## Why there

The issue names `Invalidate(Aabb)` plus a per-frame budget: the bake already has every pass per probe and the relight
already has the slice upload, so the re-bake is those passes over a subset. Lumen and DDGI both update budgeted subsets
and converge by reading the current probes, which is what the bounce passes do here.

## Dead ends

- The first allocation run allocated 45 KB in one frame: `UploadRegion` grows its staging array the first time a
  region is larger than any before (the relight warms it up in its own runs). Whole slices are contiguous in the
  texels, so they now upload without the staging copy.
- Marking a probe already in the work set overwrote its work state (one state array); marks got their own array.

## Not done

- No lavapipe or moltenvk golden for the new render runs: they check themselves (darkening, prediction, 0 B).
- `just test-render` (full) waits for phase 2, per the shared-GPU rule.

## State changes

- Lighting: `LightProbeVolume.Invalidate(Aabb)` re-bakes the probes near changed geometry over frames (#311, ADR 0310).
