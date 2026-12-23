# ADR 0351 — A game of systems gets its camera, environment, input and start from the world

- **Date:** 2026-12-24
- **Status:** accepted
- **Docs:** docs/rendering/camera-and-environment-of-entities.md, docs/engine/project-and-gamehost.md#a-game-of-systems, docs/proposals/ecs-migration.md

## Context

With meshes ([ADR 0350](0350-meshes-of-entities.md)) and lights ([ADR 0340](0340-lights-decals-and-probes-of-entities.md)) an entity can be drawn, but a game without nodes (issue #374) could not
be looked at, had no sky, could not read the keyboard from a system, and had nowhere to add its systems but a node.

## Decision

- **A camera is a component, `CameraView`**, on an entity with a transform. The enabled one with the highest `Priority` is used. A `Camera3D` in the root viewport comes first, so a scene that is half ported
  behaves as before. The engine reads either through one internal interface, `IViewCamera`, so terrain, water, audio, markers and panels need no second path.
- **The environment is a world resource, `SceneEnvironment`**, because a world has one. It holds the settings and the sky's GPU objects that were in the `WorldEnvironment` node, which now has one and passes
  its properties through: scenes, code and files stay as they are.
- **`InputState` is a world resource as it is.** Its queries only read once the action table is built, which the tree does before each schedule. A new `MouseMode` from a system waits for the
  main thread, which owns the cursor.
- **`GameExit` is how a system quits.** The tree looks at it after each schedule.
- **`GameHost.Run(args, setup, assemblies)`** calls the game once with its world and schedules, before the first frame. A generated class adds its own systems (`AddSystems`), so the setup is a
  list of calls in the order the game wants, and works with NativeAOT.

## Alternatives

- **Find all `[System]` classes by themselves**: shorter, but tests, tools and menus could not choose what runs, and the order would hide in the generator.
- **A camera resource**: simpler still, but a camera wants a transform and a parent, which entities have.
- **A second environment type for systems** next to the node's: two copies of 36 settings to keep alike until nodes go.

## Consequences

- `CameraView` is for the tree's root viewport. Sub-viewports and 2D cameras still need nodes.
- A `DayNightCycle` moves the sky of a `WorldEnvironment` node only.
