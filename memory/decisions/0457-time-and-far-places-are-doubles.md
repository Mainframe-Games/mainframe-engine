# ADR 0457 — Time and far places are doubles, transforms stay floats in cells

- **Date:** 2026-12-29
- **Status:** accepted
- **Docs:** docs/engine/double-precision.md

## Context

The owner asked for double precision in the engine: the delta time a double, and vectors of doubles. The engine review of the same day found clocks that were sums of floats: after some days they step by a whole frame, and a long day of `DayCycle` stood still at high frame rates.

## Decision

- **Time is a double in every API a game sees**: `ScheduleTime`, `GameTime`, `EngineOptions.FixedDeltaTime`, timers, `Countdown`, `DayCycle`, `IFixedStepServer`. There is a game clock (`ScheduleTime.Elapsed`, `Tick`), so games need not add up their own.
- **`Vector2D` and `Vector3D`** are types of the engine that components, scenes, replication and edit mode know. `WorldPosition` converts to and from `Vector3D`.
- **`Vector3 * double` is a `Vector3`**, so `velocity * time.Value.Delta` compiles as it did.
- **Transforms stay floats inside a `WorldCell`** ([ADR 0323](0323-world-coordinates.md)), as do physics, animation, particles and the GPU.
- **Change ticks of the ECS are 64 bits**, so they do not wrap.

## Ruled out

- **Transforms of doubles.** They double the memory that the propagation, culling and upload read, and the GPU needs floats near the camera anyway. A cell and an offset reach farther than a game needs, to micrometres.
- **Jolt in double precision.** It is another native build, slower, and physics already simulates around the player's cell.
- **A game clock of integer ticks.** Frames are not of equal length; `Tick` is there for what must count steps.

## Consequences

- Code that puts the delta into a `float` does not compile until it has a cast ([MF2015](../../docs/upgrade/2.0/patterns.md#MF2015)).
- A tween of a double still goes through floats.

## Revisit when

- A multiplayer game has players far apart on one server, which needs more than one place where physics is exact.
