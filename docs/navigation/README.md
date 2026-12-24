# Navigation

Characters find their way on grids or navigation meshes, in 2D and 3D. Maps are baked from physics shapes, tile maps
or level geometry, and can be rebuilt while the game runs. Agents follow paths and steer around each other, and path
queries run on worker threads. Paths are a separate tool: curves that nodes follow, for rails, patrols and moving
platforms.

## Pages

| Page | What it covers |
|---|---|
| [Navigation](navigation.md) | Grid A*, point graphs, 2D and 3D navigation meshes, ground and agents as entities, baking, avoidance and async queries |
| [Paths](paths.md) | `Path3D`, `Path2D` and their followers, curves and moving platforms |
