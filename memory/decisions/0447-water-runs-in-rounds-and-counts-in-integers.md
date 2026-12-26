# ADR 0447 — The water of terrain generation runs in rounds and counts in integers

- **Date:** 2026-12-26
- **Status:** accepted
- **Docs:** docs/worlds/terrain-generation.md, docs/proposals/terrain-generation.md

## Context

Step T2 (#678) simulates rain on the land. SimpleHydrology, which it follows, lets one drop run after another, each on the land the last one left. That is slow on one thread, and on several the result depends on who came first. ADR 0446 asks for the same bytes on every machine, with any number of workers.

## Decision

- **Drops run in rounds, one for every 32 points.** All drops of a round read the land as it was before the round. What they dig and drop goes into arrays of integers with atomic adds. Integer sums do not depend on the order, sums of floats do.
- **A round changes a point by a quarter of a cell at most**, because many drops through one place all saw the same land and would dig too deep together. Soil is therefore not conserved exactly.
- **Rivers keep their way out open.** Every sixth round the land is flooded from its outlets (`TerrainDrainage`, a priority flood) and dams in a river are cut through. Without that the valleys fill up into flat plains.
- **Coarse grids first.** Each size of river gets a grid of its own, twice as fine as the last. One grid alone gives valleys of one width, side by side like a comb.
- **`ValleyErosion` varies the way of the water from round to round**, and bends what a coarse grid found. Water that may only go to the steepest of eight neighbours draws straight lines at 45°.
- **The credit for SimpleHydrology (MIT) is in the notices.** No code was copied.

## Consequences

- Water needs the whole map. A recipe with these steps cannot make tiles one by one; T4 makes the coarse map once and takes tiles from it.
- 2049² points of `alps` take about 14 s on four cores of a cloud machine. The budget on the M5 is not measured yet.
- All land above the sea drains, which T3 needs for its rivers and lakes.
