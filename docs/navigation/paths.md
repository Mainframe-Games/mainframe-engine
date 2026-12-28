# Paths (curves, followers, moving platforms)

**Status:** G13 is complete. The 3D paths shipped first
([ADR 0215](../../memory/decisions/0215-path3d-and-pathfollow3d-first-slice.md)), then 2D paths and the 2D curve tool
([ADR 0242](../../memory/decisions/0242-path2d-and-the-curve-tool.md)), then moving platforms, the 3D curve tool, the
closest-point grid and the Forest's rails ([ADR 0243](../../memory/decisions/0243-moving-platforms-and-the-3d-curve-tool.md)).
This doc replaces the proposal; "Changes from the proposal" at the end lists where the build differs.

Every moving-along-a-line feature (camera rails, patrols, lifts, conveyors, traffic) uses these followers instead of
hand-written splines. Out of scope: mesh generation along a path (a [`River`](../worlds/water.md#rivers) is the one ribbon generator), a 1D value
`Curve` (G6.3), spline types other than cubic Bézier (Catmull-Rom input becomes Bézier through `SetSmoothPoints`),
navigation along paths (`AStar3D` covers waypoint graphs) and network prediction of followers beyond replicating
`Progress`.

## Overview

| Type | File | Role |
|---|---|---|
| `Curve3D` | `MainframeEngine/Src/Resources/Curve3D.cs` | Bézier resource baked to equal arc length; `Closed`, tangents, up vectors |
| `Curve2D` | `MainframeEngine/Src/Resources/Curve2D.cs` | 2D Bézier resource in pixels (Godot's API), same bake |
| `PathFollower3D`, `PathFollower2D`, `PathFollowers` | `MainframeEngine/Src/Ecs/Paths/PathFollowers.cs` | Followers of a curve, in 3D and 2D, and their systems |
| `CurveBaker` (internal) | `MainframeEngine/Src/Resources/CurveBaker.cs` | The bake both curves share: adaptive subdivision, equal-arc resampling, tangents |
| `PathMotion` (internal) | `MainframeEngine/Src/Scene/Paths/PathMotion.cs` | The followers' shared wrap, clamp, loop and ping-pong rules |
| `CurveTerrainFit` | `MainframeEngine/Src/Scene/Paths/CurveTerrainFit.cs` | Puts a curve's points on a terrain (Fit to Ground, `Rivers.FitToTerrain`) |

A follower is an entity with the curve. Its children ride along:

```csharp
PathFollowers.AddSystems(tree.Schedules); // once
var lane = new Curve3D { UpVectorEnabled = true };
lane.SetSmoothPoints([new(0, 40, 0), new(200, 45, 0), new(200, 40, 200), new(0, 50, 200)], closed: true);
var car = world.Spawn(LocalTransform.Identity, default(GlobalTransform),
    new PathFollower3D(ResourceHandle.Of(lane), speed: 18f) { RotationMode = PathRotationMode.Oriented });
world.Spawn(LocalTransform.Identity, default(GlobalTransform), new Parent(car), new MeshInstance(body));
```

## `Curve3D` additions

- **`Closed`** adds the segment from the last point back to the first (`SegmentCount` = point count). The seam is an
  ordinary segment: sampling, tangents and cubic interpolation are continuous across it. `Sample(index, t)` accepts
  the seam index.
- **Tangents** are baked per point (central differences, wrapped across a closed seam). `SampleBakedTangent` blends
  between them, and `SampleBakedWithRotation` uses them, so rotation is smooth between baked points.
- **`UpVectorEnabled`** (default off, unlike Godot, so rivers bake as before) bakes rotation-minimising up vectors by
  double reflection. `SampleBakedUpVector(offset, applyTilt)` never flips on a vertical climb or a loop. On a closed
  curve the leftover twist is spread along the length so the frame matches at the seam.
- **`WrapOffset(offset)`**: modulo the length when closed, else clamped.
- **`SetSmoothPoints(points, closed, tension = 0.5)`**: a smooth Bézier through the points (Catmull-Rom converted to
  handles). This is the easy way to author lanes and rails in code.
- **`Reverse()`**: the points in the opposite order with `in`/`out` swapped and tilt negated; the shape is unchanged.
- Determinism: open curves bake bit-identically on every CPU (`Curve3DTests.FixedCurveBakesToACommittedHash`). Closed
  up vectors use `MathF.Sin`/`Cos` for the seam correction and are not covered by that guarantee.
- The bake is `CurveBaker`'s, shared with `Curve2D`: each curve writes its segments' absolute control points into the
  baker's scratch and keeps its own extra per-point data (tilt, width, depth, up vectors) from the baked curve
  parameters. Moving it out of `Curve3D` left the committed hash unchanged.

### Closest-point queries

`GetClosestOffset` and `GetClosestPoint` project the point on the baked segments. On curves of 32 segments or more, the
first query after a bake buckets the segments into a uniform grid (cell = max(4 × step, length / 256), at most 64 k
cells, `int[]` arrays reused across bakes), and each query walks rings of cells outward from the point until no cell
left can hold a closer segment. A point far from the curve searches all segments instead, as soon as the cells would be
more than those. The answer is the full scan's, ties included (the lower offset wins):
`ClosestPointTests` checks 8 000 random queries against a scan. `GetClosestOffset(point, hintOffset, window)` searches
only the segments within `window` of `hintOffset` (wrapping on a closed curve), for a walker that moves a little each
frame. On a 10 km rail baked every 0.2 m (`PathBenchmarks`), a grid query takes about 0.7 µs and a hinted one about
0.5 µs, where the scan took 72 µs. Queries allocate nothing.

## `Curve2D`

Godot's `Curve2D` in pixels: `AddPoint`, `Get/SetPointPosition/In/Out`, `RemovePoint`, `ClearPoints`, `Sample`,
`SampleBaked`, `SampleBakedWithRotation` (a `Transform2D`: `+X` along the tangent, `+Y` 90° clockwise on screen),
`GetBakedLength`, `GetBakedPoints`, `GetBakedDistances`, `GetClosestOffset`, `GetClosestPoint`, `BakeInterval`
(default 5 px), plus `Closed`, `SegmentCount`, `SampleBakedTangent`, `WrapOffset`, `SetSmoothPoints` and `Reverse` as in
`Curve3D`, and the same grid and hinted closest queries. Storage is one exported `float[]`, 6 floats per point
(position, in, out); no tilt. It bakes through `CurveBaker` with z = 0, so it is as deterministic as `Curve3D`
(`Curve2DTests.FixedCurveBakesToACommittedHash`).

## `PathFollower3D`

([ADR 0336](../../memory/decisions/0336-path-followers-and-resource-handles.md))

| Field | Default | Meaning |
|---|---|---|
| `Curve` | | A `ResourceHandle` of the curve; it stays in memory until `ResourceHandle.Release(curve)`, and followers of a released curve stand still |
| `Progress` | 0 | Metres along the curve; wraps when `Loop` (or the curve is closed), else clamps |
| `Speed` | 0 | Metres per second |
| `Offset` | 0 | Offsets along the follower's local X and Y |
| `RotationMode` | `XYZ` | `None` (position only), `Y` (yaw), `XY` (yaw + pitch), `XYZ` (+ tilt), `Oriented` (baked up vectors + tilt; needs `UpVectorEnabled`, else as `XYZ`) |
| `Cubic` | true | Catmull-Rom between baked points |
| `Loop` | true | Wrap past the ends |
| `PingPong` | false | Without `Loop`, turn back at the ends |
| `Tilt` | true | Roll with the curve's tilt |
| `FixedStep` | false | Move in `FixedUpdate`, before physics steps, instead of in `Update` |

`Event` is the outcome of the last step: `Looped`, `EndReached` (stopped at an end, or turned there with `PingPong`):

```csharp
[System(Schedule.Update), After(typeof(PathFollowers), "Follow3D")]
static void Arrive(in PathFollower3D follower, ref Train train) =>
    train.Arrived |= follower.Event == PathStepEvent.EndReached;
```

- The curve is relative to the entity's `Parent`, or to the world without one.
- Forward is `-Z`, the engine's forward, so Godot's `use_model_front` does not exist. The follower's scale is kept.
- `PathFollower2D` is the same along a `Curve2D`, in pixels, with `Rotates` instead of the rotation modes.
- No allocation per frame.

## Patrols

A patrol is a follower used as a "carrot": put its `Progress` a little past the walker's closest offset
(`curve.GetClosestOffset(walker) + lookAhead`, or the hinted query near last frame's
offset) and steer the walker toward it. The walker joins the route from wherever it is and resumes after a detour. The
Demo's `Guard2D` and `Guard3D` are this recipe; with G3's agents the carrot becomes
`PathAgent2D.Target`.

## Uses

- **Camera rails:** a closed `Curve3D` with `UpVectorEnabled`, a `PathFollower3D` (`Oriented`, `Speed`) on the entity of the `CameraView`, or a
  camera that looks ahead along the curve. The Forest's fly-over and benchmark fly `Curve3D` rails (below).
- **Tweens and keyframes:** `Progress` is a plain float: a system writes it, or a value track of an [`Animator`](../animation/entities.md#values).
- **Moving platforms:** a `PathFollower3D` with `FixedStep` on a kinematic `Body3D` with its colliders; it carries the characters on it.
- **Networking:** followers are a pure function of the curve and `Progress`; replicate `Progress` and clients reproduce
  the pose exactly (curves bake identically on every CPU). `Speed`-driven followers in the physics callback agree after
  the same number of steps.

## Moving platforms (G13.5)

A platform is an entity with a kinematic `Body3D` or `Body2D`. The game moves its place in `FixedUpdate`, or a follower with `FixedStep` does; each move reaches the simulation within
the step as a velocity, so it pushes rigid bodies. (1.x: `AnimatableBody3D`, `AnimatableBody2D`.)

A [`Character3D`](../physics/physics.md#characters-of-entities) and a `Character2D` ride what they stand on:

- **Carrying.** After its own slide, a character moves by where its floor's rigid motion takes it in the
  coming step: exact for a kinematic body that was moved already in this step
  (rotation included, so a turntable carries a rider in a circle with no outward drift), else from the body's last
  step (dynamic bodies: their current velocities). Moving after the slide keeps a descending lift from fighting the
  recovery pass.
- **`PlatformFloorLayers`** (all by default): only floors on these layers carry. Walls never do.
- **`PlatformOnLeave`** (`AddVelocity`, `AddUpwardVelocity`, `DoNothing`): what the velocity keeps of the platform's
  when the character leaves it, by jumping or walking off.
- **`PlatformVelocity`**: how fast the floor moved in the last step. `Floor` is its entity.

`EntityCharacters3DTests` and `EntityCharacters2DTests` have a lift, a turntable and each `PlatformOnLeave`.

## Demo and the Forest

- `paths_2d` (Paths 2D, [Demo](../tools/demo.md)): cars lapping a closed track at their own speeds, a lift that ping-pongs along
  an open arc and a guard (`Guard2D`) walking a patrol route by the carrot recipe. All are entities; a `Road` (a
  `CanvasDrawing`) draws each curve.
- `paths_3d` (Paths 3D, in the Physics category): a dummy (`Rider`: WASD walks, Space or the panel's Jump jumps)
  on a lift that ping-pongs up to a landing, a ferry between two pads, a turntable (`Turntable`, a
  kinematic body that a system turns), a guard (`Guard3D`) on a patrol route with the hinted query, and a closed
  camera rail the panel can ride. `Dotted` shows each curve.
- The Forest ([Forest](https://github.com/Mainframe-Games/mainframe-engine-showcase/blob/main/docs/tools/forest.md)): the fly-over (`ForestCameras`) is a closed `Curve3D` through the benchmark's
  points sampled by arc length, still lifted 1.5 m clear of the ground and water per baked point; the benchmark
  (`ForestBenchmark`) flies an open `Curve3D` through the same points at a steady speed. Their own Catmull-Rom loops
  and arc-length tables are gone.

## Tests

`Tests/MainframeEngine.Tests/Paths/`: `PathCurveTests` (closed seam, `WrapOffset`, smooth points, tangent continuity,
up vectors on a loop and at a closed seam, `Reverse`, serialization, 0 B), `PathFollowerTests` (placement, loop and
clamp, offsets, every rotation mode, tilt, `Speed` with loop, stop and ping-pong, the physics callback, curve changes,
serialization, 0 B with 16 followers), `Curve2DTests` (Godot's API, closed curves, tangents and rotation, smooth points,
`Reverse`, closest points, serialization, a committed bake hash, 0 B), `PathFollowerTests` too (the same follower cases
in 2D), `PathFollowerTests` (#369: a curve changed under 5,000 followers, released
handles, 0 B), `ClosestPointTests` (grid against scan, hinted, 0 B) and `MovingPlatformTests`. `Demo.Tests/Paths2DSceneTests` and `Paths3DSceneTests` check laps, lifts
and the guards' laps. `PathBenchmarks` times the queries, 1 000 and 10 000 followers, and 10 000 as entities.

## Changes from the proposal

- **Platforms carry by displacement, not velocity.** The rider moves by the platform's exact rigid motion for the
  step after its slide (the proposal moved it by `v + ω × r` before the slide), so turntables do not fling riders
  outward and lifts do not fight recovery.
- **Closed up-vector seams** spread the twist evenly; no seam-tilt option (open question 6). Followers in the physics
  callback are not interpolated themselves; put visuals under the body (open question 3). `Closed` rivers stay
  rejected (open question 5). `UpVectorEnabled` stays off on the resource and on for curves the editor creates (open
  question 1); the follower extensions stay on the follower (open question 2).
- **Benchmarks** were not added to `baseline.json` at first: it is recorded only on the quiet reference machine. They
  joined it in the 2026-12-16 re-record.
- **Demo.** Both `paths_2d` and `paths_3d` ship; the 3D scene's rider walks with the existing `move_*` actions and
  jumps with Space or the panel, since the Demo has no jump action.
