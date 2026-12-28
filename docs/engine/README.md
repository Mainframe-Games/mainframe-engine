# Engine core

A game is a project (`project.mfproj`) with components and systems that `GameHost` runs. Its entities live in one [world](ecs.md),
which the engine's scene tree ticks, and reach engine systems (rendering, physics, audio, UI) through servers. Each frame runs
fixed-step physics, then the systems, then rendering. Heavy work runs on a job system with dedicated worker threads.

## Pages

| Page | What it covers |
|---|---|
| [Architecture overview](architecture-overview.md) | Layers, assemblies, where each part of the repository lives, dependencies and who owns what |
| [Key patterns](key-patterns.md) | How games use the engine and how engine code is written: game projects, frame order, per-frame resources, UI |
| [Engine lifecycle](engine-lifecycle.md) | Startup, the frame loop and shutdown |
| [Scene tree](scene-graph-and-nodes.md) | `SceneTree`: the frame step by step, scene changes, timers, tweens, input and servers |
| [Projects and GameHost](project-and-gamehost.md) | `project.mfproj`, `GameHost` and its flags, the editor link and code reload |
| [Jobs](jobs.md) | The job system: scheduling, dependencies and worker threads |
| [ECS](ecs.md) | The data-oriented core for 2.0: worlds, entities, archetype chunks, queries, commands, systems and schedules (what is built so far) |
| [Transforms in the ECS](transforms.md) | `LocalTransform`, `GlobalTransform` and `Parent`, the hierarchy index and the parallel propagation |
| [Double precision](double-precision.md) | Time in doubles, the game clock, `Vector2D` and `Vector3D`, `WorldPosition` in doubles, and what stays a float |
| [What is near a place](nearby-entities.md) | `NearbyEntities`: which entities are within a distance, in a box or the nearest, for thousands of askers a step |
| [World streaming](world-streaming.md) | Worlds in cells that load near the camera and go again: `StreamedCells`, `StreamingSource`, `WorldStreaming` |
| [ECS comparison](ecs-comparison.md) | How the ECS measured against Friflo.Engine.ECS and Arch, and why 2.0 keeps its own |
| [Making games with the engine alone](making-games-without-the-editor.md) | Creating, running, debugging and exporting a game with the engine alone |
| [Repository split](repo-split.md) | Why the showcase games live in their own repository |

## Planned

Proposals for work that is not built yet, or that records how a shipped feature was designed.

- [Editor phase-out](../proposals/editor-phase-out.md): the plan for the editor's Game, Music and Video modes
- [Project icons](../proposals/project-icons.md): icons in the Project Manager
- [ECS migration](../proposals/ecs-migration.md): moving the engine from the node tree to a data-oriented ECS in 2.0
- [Engine scaling](../proposals/engine-scaling.md): Jobs v2, world cells, GPU culling, the pipelined frame and streaming beside the ECS
- [World coordinates](../proposals/world-coordinates.md): cells, offsets and the render origin for worlds of any size

## Related

- [Getting started](../getting-started.md): install, build and make a first game
- [Scene and resource serialization](../assets/scene-serialization.md): how scenes are saved and loaded
