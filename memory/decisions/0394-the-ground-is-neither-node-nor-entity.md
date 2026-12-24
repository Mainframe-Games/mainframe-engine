# ADR 0394 — The ground is neither a node nor an entity, and both can show it

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/worlds/terrain.md#terrains-of-entities

## Context

`Terrain3D` was the terrain: its meshes, levels of detail, collision, queries and edits were members of the node, its chunks and foliage tiles child nodes, and materials pointed at it. The node tree goes in phase 7 (#380, #381), and games of systems need terrain before that.
Both kinds must look the same meanwhile.

## Decision

- **`TerrainGround` is the terrain**, a plain object made from a `TerrainData`. Whoever shows it is its host, and hears of changed levels, water, collision and heights. `TerrainFoliage` is made the same way. `Terrain3D` is one host, `Terrains`, a service of the world, the other.
- **The component `Terrain` has settings and two resources, and no state.** `Terrains` keeps the ground by slot, as for characters and particles. It is a resource, so systems ask it from their parameters and the schedule sees who edits.
- **The renderer knows terrains by `TerrainData`**, not by node. Two terrains with the same data share their maps.
- **Chunks, water and foliage tiles are entities** with the components that every mesh, body and multimesh has. Culling, shadows, physics and picking need no code for terrain. They have the internal tag `Generated`, and `Prefab.Capture` leaves them out.
- **Edits leave notes.** A system may edit while no entity can be spawned, so a host only remembers what changed, and the service follows it at the next sync: before the fixed steps, before `PostUpdate`, and once the camera is known.
- **Nothing is made on demand.** `Of` gives null until the first sync, because systems on several threads may ask at once.
- **Neighbours are found by place**, since a link between two components could disagree with where they stand.
- **Scattered objects are not attached**: physics makes an attached dynamic body follow its parent.

## Alternatives

- **One big component with managed state**: components are unmanaged, and the ground is one object, not rows of a column.
- **Drawing chunks by a renderer of its own**, without entities: less memory, but culling, shadow casters, decals, probes and picking again for terrain alone.
- **An entity per chunk whose mesh changes with the level**: fewer entities, but each switch would then look for a batch and the GPU buffers of the hidden levels would go, which they do not for nodes.

## Consequences

- When the node goes, `Terrain3D` and `TerrainFoliage3D` are deleted and nothing else.
- Four entities per chunk: 256 for the Forest's 256 m.
- `ITerrainObject` is for nodes; entities have `ScatteredObject`.
- Rivers still carve a `Terrain3D`; they come next.
