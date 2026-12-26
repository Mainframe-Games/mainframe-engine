# ADR 0453 — The game puts things on a tile as it is made, and holes are shapes

- **Date:** 2026-12-26
- **Status:** accepted
- **Docs:** docs/worlds/terrain-worlds.md, docs/worlds/terrain.md, docs/proposals/terrain-generation.md

## Context

The new world of the Forest showcase (#683, #684) is 8 km of generated land (ADR 0452). It needs about a million trees, which are far too many for cell files, seen up to some kilometres away. It also needs caves, and a height grid has ground everywhere.

## Decision

- **One hook, `TerrainWorld.Populate`**, called on a worker for every tile and every stand-in, with the finished ground and a small world to spawn into. Rules for where a tree grows belong to the game (ADR 0290). A list of tree rules in the engine was the other choice: it would have needed rules for rocks and clutter next.
- **Stand-ins get their things too**, thinner and flat, and hide them together with their mesh. So a forest does not end where the tiles do.
- **A layer has a colour for far away** (`TerrainLayer.FarColor`): the floor of a forest is brown and the forest is green.
- **A hole is a rectangle or an ellipse in the resource, not an image.** A few numbers work for a terrain and for a land whose tiles are made in play, and need no file of their own. It takes whole quads away, so its edge is jagged and wants rocks over it.
- **A chunk with a hole always shows its finest level.** Coarser grids would each need a hole of their own shape, for a handful of chunks in a world.

## Consequences

- What a game puts on a tile has to come from the place in the world alone, or it changes when the player comes back.
- Heights stay known in a hole. Whoever asks for the ground to stand on asks `IsHole` too, or asks physics.
- `TreeSpecies` gives its variants under a lock, because several workers ask at once.
