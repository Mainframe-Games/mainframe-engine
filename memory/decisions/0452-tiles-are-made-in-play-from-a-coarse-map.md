# ADR 0452 — The tiles of a large land are made in play, from a coarse map of all of it

- **Date:** 2026-12-26
- **Status:** accepted
- **Docs:** docs/worlds/terrain-worlds.md, docs/engine/world-streaming.md, docs/proposals/terrain-generation.md

## Context

Step T4 (#680) wants land of 8 km that is flown over without a seam or a hitch. Rivers and valleys need all of the land at once (ADR 0447), and 8 km with a point every metre are 67 million points. Written out as terrains, they would be gigabytes of files.

## Decision

- **A coarse map of the whole land, and tiles from it.** The steps that need everything run once, with a point every 4 m. The steps after them run for each tile with a point every metre. The map is about 13 MB for 8 km and ships with the game.
- **Tiles are made while the game runs, as the cells of `StreamedCells`**, on the workers that would read a file otherwise. There is one streaming system, not two, and what stands on the land comes from cell files as before.
- **A point is worked out from its place in the whole land**, never from its place in the tile. Two tiles then agree on their edge bit for bit, with no pass that joins them.
- **Channels of rivers are cut into the tiles and not into the map**, which has too few points for them.
- **Tiles do not use the job workers.** They did at first, and frames waited for jobs behind them. Each tile is now made by one thread from start to end.
- **The physics shapes are made with the tile.** Before, the first body that asked waited: up to 70 ms in the frame a row of tiles came in. This holds for every terrain that a cell or a scene brings.

## Consequences

- A tile cannot be edited by hand, because it is made again every time.
- The rules of ADR 0446 now matter in play as well: a step that is not exact shows as a seam.
- A recipe's order means more: what comes after the last step that needs the whole land is fine detail.
