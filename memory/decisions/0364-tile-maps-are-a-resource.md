# ADR 0364 — Tile maps are a resource

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/2d/tile-maps.md#entities

## Context

A `TileMapLayer` node held its cells, their draw lists and their bodies. Entities need tile maps too, and a component cannot hold cells.

## Decision

- **`TileMap` is a resource** with the cells, their chunks and draw lists, and the methods to paint and to ask. The node has one inside and forwards to it, so there is one implementation, and files of nodes stay as they are.
- **`TileLayer` shows a map at an entity.** `EntityCanvas` takes each chunk, or each row of a sorted map, as one of its rows, beside sprites.
- **Bodies belong to the entity, not to the map.** `EntityBodies2D` keeps them in its slots, so queries, contacts and characters name the entity. It compares version numbers of map and chunks at each step instead of listening, so any number of entities can show a map.
- **`TileShapes`** makes a chunk's shapes for nodes and entities.

## Alternatives

- **An entity for each cell:** hundreds of thousands of entities for a level that hardly changes, and nothing to ask for a cell by its coordinates.
- **An entity for each chunk:** a level would be many entities to move, hide and save, and painting past the edge would have to spawn.
- **Cells in a world resource:** one map for each world, or a table of maps, which `ResourceHandle` already is.
- **A `Shape2D` for tiles with `Body2D`:** one edit would build all shapes of the map again, and physics layers and materials are in the tile set.

## Consequences

- What is painted on a map from a file stays in it until it is unloaded. A level that changes duplicates its map.
- A layer of tiles does not carry who stands on it when it moves, as the node's does not.
- Navigation grids still read the node.
