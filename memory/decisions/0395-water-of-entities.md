# ADR 0395 — Rivers, seas and spray are components, and water is asked in one place

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/worlds/water.md#water-of-entities

## Context

`River3D`, `Ocean3D` and `SprayCards3D` held their meshes, settings and answers themselves (ADRs 0159, 0173, 0298). Before the node tree goes (#380) entities need all three, with the same look, and rivers have to carve the terrains of entities (ADR 0394).

## Decision

- **As for terrain, the thing is taken out of the node**: `RiverWater`, `OceanSurface` and `SprayMesh` know neither nodes nor entities, and `RiverChannel` carves any `TerrainGround`. The nodes and the services `Rivers`, `Oceans` and `Sprays` show them.
- **Three components, `River`, `Ocean` and `SprayCards`**, with the nodes' properties as fields.
- **`WaterQueries` is the one place to ask**, a resource of the world with every body of water in it. There is no query on `Rivers` for "is there water here", since the answer may be a pond or the sea.
- **Carving is a call and not a field.** It changes the terrain's data for good, so it must not happen because a scene was loaded. The id of the carve is a field, which a scene saves.
- **Carving needs the world to itself**, because it writes the component and may have to make a river and a terrain that were spawned just before.
- **The grid of the sea moves when the camera of the frame is known**, not at the end of `Update` as for the node, so it does not lag a frame behind a camera that `PostUpdate` moves.

## Consequences

- The default materials of rivers, falls and spray are shared by all that have none, where each river had its own.
- Rivers are few, so each that changes is built again on the main thread, as before.
