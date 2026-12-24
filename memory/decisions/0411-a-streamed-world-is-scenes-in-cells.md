# ADR 0411 — A streamed world is scenes in cells

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/engine/world-streaming.md, docs/proposals/engine-scaling.md

## Context

Streaming in cells is firm 2.0 scope (ADR 0318, #445). The proposal had cells as prefabs in the pack, a staging world and a budgeted merge.

## Decision

- **A cell is an ordinary `.mfscene`** beside a `.mfres` that lists the cells. The loader, the format's upgrades, hot reload and the pack already handle it, and a diff shows what changed.
- **`WorldCell` (64 m) is not the streaming cell.** The first is a matter of float precision and fixed; the second depends on how dense a game's world is, and is chosen per world.
- **`Split` makes cells from a level**, so a level is made as before. What refers to each other stays together, because an `Entity` cannot name something that is not loaded.
- **No staging world is merged.** A worker cuts the cell into prefabs of about 256 entities, and spawning those is a block copy already.
- **Late beats missing, but not by much:** a cell within the radius that is not there comes in one frame, whatever that costs. The budget holds for what comes ahead of time.
- **A far cell is a scene too**, of one entity with one mesh, streamed with a larger radius by the same code. `Split` makes it, not the export: a tool of the game can look at it, and a run from the
  project shows what an export shows.
- **Stand-ins are made by welding on a grid first.** The simplifier only collapses edges, so it cannot join a wall's separate pieces. Each side is simplified on its own, because the two faces of a
  welded wall share their edges, which the simplifier would leave alone.
- **State is the game's.** A cell comes back as its file says; an event a frame before it goes lets the game save what it wants. The engine cannot know which changes matter.
- **Handles of a file's resources are counted once per file**, and dropped when the cell goes. They were never dropped before, which only a streamed world notices.

## Consequences

- What more than one cell uses must be in a file of its own, or each cell has a copy: `Split` sees to that.
- An entity larger than a cell belongs in the level.
- Runs with a fixed frame time load on the main thread, so they say nothing about hitches.
- A streamed landscape is several terrains, one for each cell, and not one that is cut up: tiles that share a material and join at their edges were there already (ADR 0296).
