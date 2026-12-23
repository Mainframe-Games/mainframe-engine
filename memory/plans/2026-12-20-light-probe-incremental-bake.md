# Plan: Incremental light-probe re-bake when geometry changes (#311)

**Status:** done
**Docs:** [Lighting](../../docs/rendering/lighting.md#re-baking-changed-geometry)
**Started:** 2026-12-20

## Goal

A builder game calls `LightProbeVolume.Invalidate(Aabb)` when it places a building, and the probes near it re-bake in
the background over a few frames, so the street between towers darkens (issue #311, from solarpunk-colonysim#38). The
game's volume is relightable (ADR 0300), so that path must work too.

## Research

See ADR 0310: Unreal's volumetric lightmap is static, Lumen's surface cache and DDGI update budgeted subsets each frame
and converge by reading the current lighting. The engine already has every pass (`ProbeBaker`), the job system, and a
slice upload path (`TakeRelitSlices`, `Texture3DGpu.UploadRegion`).

## Steps

1. `ProbeBaker`: per-probe `Visibility`/`Bounce` internal, `RecordProbe` extracted from `Record`. Check: probe tests pass.
2. `LightProbeData.WriteProbe`: one probe's coefficients into the data and texels.
3. `ProbeRebaker` (IJobChunk): mark, begin with a scene, batches per frame, fix-up, blurred publish, relight swap.
   Check: `ProbeRebakeTests` (interior visibility equals a full bake, outside unchanged, budget, relight hits equal a
   full relightable bake).
4. `LightProbeVolume.Invalidate`, `RebakeProbesPerFrame`, `IsRebaking`, `Rebaked`, `RebakeRegion`; render server uploads
   whole slices when visibility changed. Check: tree tests (static and relit).
5. Render tests: `probes --count 8` (tower after the bake, self-checked) and `--count 9` (0 B while re-baking).
6. Docs: lighting.md, jobs.md; ADR 0310; log.

## Done when

- [x] `ProbeRebakeTests` pass; the probe and relight tests still pass.
- [x] `just test-render-filter LightProbe` passes, the re-bake allocation run at 0 B.
- [x] build, Release build, test, format-check, shaders-check pass.

## Not in scope

- Detecting changed geometry in the engine.
- An incremental bake scene (the whole scene is rebuilt per work set, on a task).
- Updating `BakeHash` after a re-bake.
