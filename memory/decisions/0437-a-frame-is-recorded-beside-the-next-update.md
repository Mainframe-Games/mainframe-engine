# ADR 0437 — A frame is recorded beside the next update, and what a recording reads waits for it

- **Date:** 2026-12-25
- **Status:** accepted
- **Docs:** docs/rendering/pipelined-frame.md

## Context

The main thread ran the simulation, then prepared the frame, then recorded it. Phase S5 of the scaling proposal (#443) wants the recording beside the next simulation. Since the ECS, the renderer reads its own copy of what is drawn (ADR 0325), but not of
everything: materials, textures, the environment, terrain and the UI's list are objects that a game may change at any time.

## Decision

- **One render thread, one frame** (`RenderLane`). It runs the whole recording, from `BeginFrame` to the present. `PrepareFrame` stays on the main thread.
- **A write waits, not a read.** `RenderLane.Join()` goes before every change to what a recording reads; it costs one volatile read when nothing is recorded. The tree joins after the `Update` schedule at the latest, so what the engine itself writes for a
  frame, all of it later, needs nothing. A resource of the world that leads to such objects joins when a system asks for it.
- **The wait goes before the input** (`Pace`). The proposal wanted a late camera update: read the input again after the join and turn the camera with it. That helps the mouse only, needs an interface that every camera of a game uses, and does not go with a
  replay. Waiting before the events are taken gives all input the age it has without the render thread.
- **Off by default** (`rendering.pipelinedFrames`). It gains nothing where the GPU or the display is the limit, and a game that breaks the rules on kept objects would see it.

## Ruled out

- **Two copies of the render world** and of all materials and settings: memory and copying each frame for objects that hardly ever change.
- **Forbidding changes outside `PostUpdate`:** every game would have to be looked through, and a mistake shows as a rare wrong frame.
- **Preparing on the render thread too:** it reads the entities, so the simulation could not go on.
