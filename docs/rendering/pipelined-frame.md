# Pipelined frame

## Purpose

With `rendering.pipelinedFrames` a frame is recorded, submitted and presented on a thread of its own while the main thread already simulates the next one
(issue [#443](https://github.com/Mainframe-Games/mainframe-engine/issues/443), phase S5 of the [engine scaling](../proposals/engine-scaling.md) proposal,
[ADR 0437](../../memory/decisions/0437-a-frame-is-recorded-beside-the-next-update.md)). A game that waits for its processor then takes as long per frame as the slower of the two halves, not as both together.

```jsonc
"rendering": { "pipelinedFrames": true }   // project.mfproj; off by default
```

`Engine.PipelinedFrames` is the same while the game runs, and `EngineOptions.PipelinedFrames` for a subclass of `Engine`. The pictures and the simulation are the same as without it.

## How it works

```mermaid
sequenceDiagram
    participant M as Main thread
    participant R as Render thread
    M->>M: events, fixed steps, Update (N)
    M->>M: PostUpdate, PrepareFrame (N)
    M->>R: start frame N
    par
        R->>R: record, submit, present N
    and
        M->>M: events, fixed steps, Update (N+1)
    end
    M->>R: join
    M->>M: PostUpdate, PrepareFrame (N+1)
```

- **`PrepareFrame` stays on the main thread.** It takes what is drawn from the entities (the [render world](render-world.md)), culls it and creates GPU resources. The recording reads what it left, and no component.
- **`RenderLane` is the thread.** It takes one frame at a time: `Start` hands it over, `Finish` waits for it on the main thread and rethrows what it failed with.
- **`RenderLane.Join()` goes before every change to something a recording reads.** It waits until the frame is recorded, and costs one read of a field when none is. The engine calls it itself, at the latest after the `Update`
  schedule. So only the first part of a frame overlaps: events, the fixed steps and `Update`, where games do their work.
- **The wait goes before the input.** When the recording takes longer than the update, the main thread would wait in the middle of its frame, with input that grows old. `RenderLane.Pace` waits for that long before the
  events are taken instead, by the times of the last eight frames. Input is then as fresh as without the render thread, for the mouse as for all else, and a game has nothing to do for it.
- **Jobs of both threads share the workers.** The render thread has an index of its own (`Jobs.ThreadSlots` counts it).

## What waits earlier

These are safe at any time. In a fixed step or in `Update`, the first of them in a frame waits for the recording, so a game that does one every frame gains less:

- the resources `SceneEnvironment`, `DebugLines`, `SpineFigures`, `LabelTexts`, `Terrains` and `LightProbeBakes`: ask the world for them each time, and do not keep what they lead to from one frame to the next;
- `ServerRegistry.Render`, and `Get` of the render and canvas servers;
- changes to a `ShaderMaterial`, a `CanvasItemMaterial`, the pixels of a texture, a `ComputePass`, an `OffscreenView` or a global shader parameter;
- a GPU object through `IVulkanContext` (`Allocator`, `Uploads`, `Pipelines`, …);
- handlers of `SceneTree.ProcessFrame` and `PhysicsFrame`, deferred calls, timers that end and running tweens, since they may do anything.

Put what does so every frame into `PostUpdate`: it runs after the join anyway. Components, physics, navigation and sound never wait. The scope `Wait (render thread)` in the [profiler](../tools/profiler.md) shows where the main thread waits, below the
system that asked.

A frame is recorded on the main thread as before when it needs that thread: while a scene loads, a tool is open or the game is held, while a video is recorded, with rendering on demand, after the window's size changed, and while a compute readback
is under way (its callback is the game's).

## What it gains

At most the time of the recording (`Record frame` without its waits), and only while the processor is the limit. On the M5 (2026-12-25, `Examples/Scale`'s city, 554,400 static instances and 100,000 moving entities, Release, p50):

| | Serial | Pipelined |
| --- | --- | --- |
| Wall time with 8 ms of game code in `Update`, small window | 11.05 ms | 10.23 ms |
| Main thread's work, 2560x1440 | 3.52 ms | 3.08 ms |

The city as it is, and with 4 ms of game code, runs at the display's 120 Hz either way. A game with many draws that no job shares gains more, one limited by its GPU nothing. That is why it is off by default.

## Measuring

- `Engine.LastFrameCpuMilliseconds` is the main thread's work without its waits, `LastFrameRecordMilliseconds` the recording without its waits.
- For the engine's own tests, `Engine.OverlappedFrameCount` counts the frames that were recorded beside an update, and `Engine.EarlyJoinCount` those of them whose update waited before its end.
- The counter `Render thread` and the scope `Record frame` are in the profiler, and what the thread allocates counts for `--fail-on alloc`.

## Tests

- `RENDER_PIPELINED=1` runs any render test with it. The scenes of the tests change their entities before the join, so a `Join` that is missing shows as another picture. `RENDER_JOB_WORKERS=<n>` sets the workers.
- `PipelinedFrameMatchesSerialFrame` compares the pictures byte by byte, and the hash of the world, with 0, 1 and 9 workers. `PipelinedFramesAllocateNothing` counts the bytes of all threads.
- `RenderLaneTests` cover the thread by itself.

## Adding to a renderer

What a recording reads is either written in `PrepareFrame`, or has a `RenderLane.Join()` before every write. A `Join` on the render thread, in its jobs or on a loader's thread does nothing. Do not ask the window for anything while recording: only the main
thread may.
