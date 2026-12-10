---
summary: >-
  CI's render-test shards rebalanced on the last run's per-class timings: shard 3 ran 710 s of tests against ~408 s for
  the other two; PostProcessingTests moves to shard 1, ForestMiniTests and WaterSceneTextureTests to shard 2.
---

# 2026-12-10: Render-test shards rebalanced

Branch `fix/render-test-shards`. Small fix, no plan.

## What changed

- `.github/workflows/ci.yml`, `render-tests` matrix: shard 1 also runs `PostProcessingTests`; shard 2 also runs
  `ForestMiniTests` and `WaterSceneTextureTests`; shard 3's exclusion filter names all nine classes. The comment's
  timing reads ~510 s of tests per shard.

## Decisions

- Moved whole classes from the catch-all shard, keeping the three-shard layout: shard 3 still runs any class the others
  do not name, so a new class is never skipped.
- Timings come from the console logger lines of CI run 48467835930 (summed per class): shard 1 409 s (TreeTests 315,
  TerrainRenderTests 94), shard 2 407 s, shard 3 710 s (PostProcessingTests 105, ForestMiniTests 72,
  WaterSceneTextureTests 40, the rest under 55 each). Expected after: ~514 / ~519 / ~493 s.
- The forest classes stay together in shard 2.

## Dead ends

- None.

## Verified

- The three filters, evaluated against `dotnet test --list-tests` (256 tests), put every test in exactly one shard:
  37 / 60 / 159.
- The workflow parses; `actionlint` and `just workflow-check` pass.

## Not verified

- Real shard times: only this PR's CI run shows them.

## State changes

- None.

## Next

- Rebalance again when a shard grows well past the others (the log lines give per-class times).
