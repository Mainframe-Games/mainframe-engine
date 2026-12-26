# ADR 0446 — Land is generated on the CPU, with exact maths, from a list of steps

- **Date:** 2026-12-26
- **Status:** accepted
- **Docs:** docs/worlds/terrain-generation.md, docs/proposals/terrain-generation.md

## Context

The owner wants landscapes like those of QuadSpinner Gaea, made by the engine itself and not by a package or another tool (milestone 20, an exception to ADR 0290). This is step T0 (#676): shapes, and a first erosion.

## Decision

- **A recipe is a list of steps, not a graph.** It runs from first to last and is an ordinary `.mfres`, which people and agents edit as text. A step has an amount and patches, which covers most of what a graph's masks are used for.
- **The CPU, on the background lane of the jobs.** GPUs round differently from each other, and a game server has none.
- **Only operations that IEEE 754 defines exactly decide a height**: `+ − × ÷ √`, `Floor` and integers. Waves are a polynomial of our own. No fused multiply-add. Each row writes only itself, so the workers cannot change the result.
- **`GullyErosion` is written from the published article** by Rune Skovbo Johansen, not from its code, which is MPL-2.0. The article is credited in the source and the notices.
- **The terrain keeps a hash of what the generator wrote** (`TerrainData.GeneratedHash`, over the 16-bit heights). `mfe terrain generate` refuses to replace anything else without `--force`. There is no merging of hand work and generated land.
- **The colours of `mfe terrain render` belong to the picture.** They are never written: surfaces are T1's, with rules in the recipe.

## Consequences

- A change that alters the land raises `TerrainGenerator.Version`, and the hashes in `TerrainGeneratorTests` are recorded again.
- A step that looks further than its neighbours (the simulation, T2) cannot run on a tile alone. T4 solves that with a coarse map.
- Pits stay until T2: a filter that looks at single points cannot know where water runs.
