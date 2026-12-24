# Physics

## Purpose

Godot-style physics nodes on two libraries: **Jolt** for 3D ([ADR 0313](../../memory/decisions/0313-jolt-for-3d-physics.md),
[0347](../../memory/decisions/0347-jolt-is-the-3d-physics.md); Jitter2 until 2.0) and **Box2D.NET** (a C# port of Box2D v3) for 2D. Both run on the scene tree's fixed timestep with interpolated rendering,
collision layers and masks, contact/area signals, raycast and shape-cast queries, a character controller
(`MoveAndSlide`) and collision-shape debug drawing. Nodes and queries look the same in 2D and 3D; everything
library-specific stays inside the physics servers.

## Libraries

| | 3D | 2D |
|---|---|---|
| Library | [Jolt Physics](https://github.com/jrouwe/JoltPhysics) **5.7.0**, a submodule built into the engine's own shim `mfjolt` ([Natives](../export/natives.md)) | [`Box2D.NET`](https://www.nuget.org/packages/Box2D.NET) **3.1.654** (ikpil's port of Box2D v3.1) |
| Licence | MIT | MIT |
| Native code | `mfjolt`, per platform | none (pure C#) |
| Precision | `float` | `float` |
| Threading | the engine's [job workers](../engine/jobs.md) | single-threaded |
| Determinism | the same on every platform and for any number of workers | deterministic on one machine/build |

Box2D.NET is pinned in `Directory.Packages.props`; read the pinned version's API (the NuGet package lags its repo).
Physics is single precision ([ADR 0020](../../memory/decisions/0020-physics-precision-and-determinism.md)).

## Key types

| Type | File | Notes |
|---|---|---|
| `PhysicsServer3D`, `PhysicsSpace3D`, `PhysicsDirectSpaceState3D` | [Physics/3D/](../../MainframeEngine/Src/Physics/3D/) | one Jolt world per `World3D`; the calls to Jolt are in `Jolt/` |
| `PhysicsServer2D`, `PhysicsSpace2D`, `PhysicsDirectSpaceState2D` | [Physics/2D/](../../MainframeEngine/Src/Physics/2D/) | one Box2D world per `World2D` |
| `CollisionObject3D` → `StaticBody3D` (→ `AnimatableBody3D`), `RigidBody3D`, `CharacterBody3D`, `Area3D`; `CollisionShape3D` | [Physics/3D/](../../MainframeEngine/Src/Physics/3D/) | `PhysicsBody3D` is the base of the colliding ones |
| `CollisionObject2D` → `StaticBody2D` (→ `AnimatableBody2D`), `RigidBody2D`, `CharacterBody2D`, `Area2D`; `CollisionShape2D` | [Physics/2D/](../../MainframeEngine/Src/Physics/2D/) | pixels |
| `Shape3D`: `BoxShape3D`, `SphereShape3D`, `CapsuleShape3D`, `CylinderShape3D`, `ConvexPolygonShape3D`, `ConcavePolygonShape3D`, `HeightMapShape3D` | [Physics/3D/Shapes3D.cs](../../MainframeEngine/Src/Physics/3D/Shapes3D.cs) | `Resource`s |
| `Shape2D`: `RectangleShape2D`, `CircleShape2D`, `CapsuleShape2D`, `ConvexPolygonShape2D`, `SegmentShape2D`, `ConcavePolygonShape2D` | [Physics/2D/Shapes2D.cs](../../MainframeEngine/Src/Physics/2D/Shapes2D.cs) | `Resource`s |
| `PhysicsMaterial`, `PhysicsSettings3D`/`2D`, `CollisionLayers`, `AxisLock`, `RigidBodyMode`, `FreezeMode` | [Physics/](../../MainframeEngine/Src/Physics/) | |
| `DebugLines`, `DebugLinesRenderer` | [Rendering/Debug/](../../MainframeEngine/Src/Rendering/Debug/) | per-viewport line batch + line-list pipeline |

## Node model

```mermaid
classDiagram
    class CollisionObject3D {
        <<abstract>>
        +uint CollisionLayer
        +uint CollisionMask
        +bool PhysicsInterpolation
        +PhysicsSpace3D? Space
    }
    class StaticBody3D { +PhysicsMaterial? PhysicsMaterial }
    class RigidBody3D {
        +RigidBodyMode Mode
        +bool Freeze
        +FreezeMode FreezeMode
        +float Mass, GravityScale, LinearDamp, AngularDamp
        +Vector3 LinearVelocity, AngularVelocity
        +bool ContactMonitor, Ccd, CanSleep, Sleeping
        +AxisLock AxisLocks
        +ApplyForce / ApplyImpulse / ApplyTorque / Teleport
        +event BodyEntered, BodyExited, SleepingStateChanged
    }
    class CharacterBody3D {
        +Vector3 Velocity, UpDirection
        +float FloorMaxAngle, FloorSnapLength, MaxStepHeight, SafeMargin
        +bool FloorStopOnSlope
        +MoveAndSlide() bool
        +ApplyRootMotion(AnimationPlayer)
        +IsOnFloor() / IsOnWall() / IsOnCeiling()
        +GetSlideCollision(i)
    }
    class Area3D {
        +bool Monitoring, Monitorable
        +event BodyEntered, BodyExited
        +event AreaEntered, AreaExited
        +GetOverlappingBodies(List)
        +GetOverlappingAreas(List)
    }
    class CollisionShape3D { +Shape3D? Shape +bool Disabled }
    CollisionObject3D <|-- PhysicsBody3D
    PhysicsBody3D <|-- StaticBody3D
    PhysicsBody3D <|-- RigidBody3D
    PhysicsBody3D <|-- CharacterBody3D
    CollisionObject3D <|-- Area3D
    CollisionObject3D o-- CollisionShape3D : direct children
```

The 2D side mirrors this in pixels (`Vector2`, rotation in radians, angular velocity a `float`). All bodies derive
from `Node3D`/`Node2D`; every property above is `[Export]`ed (scene files) and the signals are `[Signal]`s.

- **Shapes** are `Resource`s: shareable between bodies and saved inline or as `.mfres`. Changing a shape property,
  a `CollisionShape*` child's transform, `Disabled`, or the body's global scale rebuilds that body's shapes at the
  next step. Scale is baked into the library shapes.
- **Concave shapes** (`ConcavePolygonShape3D`, `HeightMapShape3D`, `SegmentShape2D`, `ConcavePolygonShape2D`) have
  no volume: static and kinematic bodies only (a dynamic body logs an error once and ignores them).
  `HeightMapShape3D` has `MapWidth × MapDepth` samples on a 1-unit grid centred on the origin; scale the shape node for
  other cell sizes. It is a height field in [Jolt](#jolt).
- **Mass**: `RigidBody*.Mass` (kg) with inertia from the shapes (the shapes' mass properties scaled to the mass).
- **Damping** is per second (Godot): a 3D body keeps `e^(−d·dt)` of its velocity in a step; Box2D takes it directly.
- **Continuous detection** (`RigidBody3D.Ccd`) is Jolt's linear cast: a fast body is swept along its motion.
- **Gravity scale** is native in both libraries.
- **Friction** of a contact is the larger of the two bodies' in 3D.

### Shape resources → library shapes

| Resource (3D) | Jolt | Resource (2D, px) | Box2D.NET |
|---|---|---|---|
| `BoxShape3D(Size)` | box | `RectangleShape2D(Size)` | polygon from the 4 transformed corners |
| `SphereShape3D(Radius)` | sphere | `CircleShape2D(Radius)` | `b2CreateCircleShape` |
| `CapsuleShape3D(Radius, Height)` | capsule (Y axis) | `CapsuleShape2D(Radius, Height)` | `b2CreateCapsuleShape` (Y axis) |
| `CylinderShape3D(Radius, Height)` | cylinder (Y axis) | — | — |
| `ConvexPolygonShape3D(Points)` | convex hull (at most 256 points on it) | `ConvexPolygonShape2D(Points)` | `b2ComputeHull` + `b2MakePolygon` (≤ 8 points) |
| `ConcavePolygonShape3D(Faces)` | triangle mesh | `ConcavePolygonShape2D(Segments)` / `SegmentShape2D` | one `b2CreateSegmentShape` per segment |
| `HeightMapShape3D` | height field | — | — |

A body with several `CollisionShape3D` children, or one away from its origin, is a compound; scale goes into the shape. Edges are sharp (a convex
radius of 0, [ADR 0343](../../memory/decisions/0343-3d-physics-on-jolt.md)).
In 2D the transform is applied to the geometry before it is handed to Box2D.

## Bodies of entities

Entities of the tree's [ECS world](../engine/ecs.md) can have bodies too, in 3D ([ADR 0348](../../memory/decisions/0348-bodies-of-entities.md)) and in 2D (see [below](#bodies-of-entities-in-2d)). They are in the space of the
tree's root, together with the nodes' bodies, and the two touch each other.

```csharp
var cube = new BoxShape3D();                        // one resource for all of them
var crate = tree.World.Spawn(new LocalTransform(place), default(GlobalTransform),
    new Body3D(mass: 20f), new Collider3D(cube), default(BodyVelocity3D));
var ground = tree.World.Spawn(LocalTransform.Identity, new Body3D(BodyMode.Static), new Collider3D(terrainShape));

[System(Schedule.FixedUpdate)]
static void Wind(ref BodyVelocity3D velocity, in Body3D body, Res<ScheduleTime> time) =>
    velocity.Linear += new Vector3(2f, 0f, 0f) * time.Value.Delta;
```

| Component | What |
|---|---|
| `Body3D` | Mode (`Static`, `Kinematic`, `Dynamic`), mass, damping, gravity scale, friction, bounce, layer and mask, locked axes, `Continuous`, `CanSleep` |
| `Collider3D` | A `Shape3D`, with an offset and a rotation. Its size follows the scale of the entity |
| `BodyVelocity3D` | Linear and angular velocity, and `Sleeping`. Optional; without it a body is not drawn smoothly between steps |

- **Writing.** Write a component and the next fixed step takes it up. A new `LocalTransform` puts a dynamic or static body there; a kinematic one moves there within the step
  and pushes what is in the way. A kinematic body whose transform is left alone moves by its velocity. Move kinematic bodies in `FixedUpdate`.
- **Reading.** After the step, `LocalTransform` and `BodyVelocity3D` are the body's. `GlobalTransform` is between the last two steps, for drawing.
- **Attached bodies.** With a `Parent`, a body goes where its parent goes, a dynamic one too: a crate in a hand. Remove the `Parent`, and set the
  `LocalTransform` to where it is in the world, to let it fall. A body that only got its parent this frame is in the simulation from the next one on.
- **Queries.** `RayHit3D.Entity` and `ShapeCastHit3D.Entity` name the entity; `Collider` is null then. `IntersectShape` also fills a `List<Entity>`. `RayCast` and `ShapeCast`
  take an entity to skip. They see entities as of the last step. A system asks through `ResMut<PhysicsDirectSpaceState3D>` ([Input](../engine/ecs.md#input)).
- **Pushes.** `PhysicsSpace3D.ApplyImpulse` and `ApplyForce` take an entity, from the main thread. A system changes the velocity instead.
- **Several shapes.** A collider holds one shape, which may be a `CompoundShape3D`: shapes and the place of each, turned and scaled. `new Collider3D(new CompoundShape3D([top, leg, leg], places))`.
  A ray names the entity and not the part. A dynamic body cannot have a concave part. `CompoundShape2D` is the same in 2D.
- **Shapes.** After changing a property of a shared shape resource, write the `Collider3D` of the entities that use it.
- **Cells.** An entity with a [`WorldCell`](../engine/transforms.md#cells) has its body where the cell is. The simulation is single precision, so all bodies of one space should
  be within some kilometres of `World3D.OriginCell`.

### Characters of entities

With a `Character3D`, an entity moves with collision response, by the rules and defaults of [`CharacterBody3D`](#characterbody-moveandslide): both run the same code
(`CharacterMover3D`).

```csharp
var capsule = new CapsuleShape3D { Radius = 0.3f, Height = 1.8f };
var guard = tree.World.Spawn(new LocalTransform(place), default(GlobalTransform), new Body3D(BodyMode.Kinematic), new Collider3D(capsule));
tree.World.Add(guard, default(BodyVelocity3D));
tree.World.Add(guard, new Character3D { MaxStepHeight = 0.3f });

[System(Schedule.FixedUpdate)]
static void Walk(ref BodyVelocity3D velocity, in Character3D character, in Orders orders, Res<ScheduleTime> time)
{
    var fall = character.OnFloor && orders.Jump ? 5f : velocity.Linear.Y - 9.81f * time.Value.Delta;
    velocity.Linear = new Vector3(orders.Direction.X * 3f, fall, orders.Direction.Y * 3f);
}
```

There is no call to move it. The step after `FixedUpdate` moves every character by its velocity, on all cores, then lets its body follow in the simulation. Afterwards
the velocity has lost what went into a surface, and `OnFloor`, `OnWall`, `OnCeiling`, `FloorNormal`, `Floor` and `PlatformVelocity` say what it touched. Each character sees the
others where they were after the last step, so the result does not depend on their order. A `LocalTransform` written by the game is a jump to that place.

A character stands on and is carried by bodies of both nodes and entities. A `CharacterBody3D` is carried by entities too.

### Bodies of entities in 2D

`Body2D`, `Collider2D`, `BodyVelocity2D` and `Character2D` are the same for `LocalTransform2D` and Box2D, in pixels ([ADR 0349](../../memory/decisions/0349-2d-bodies-of-entities.md)).
What differs:

```csharp
var tile = new RectangleShape2D { Size = new Vector2(50) };
var crate = tree.World.Spawn(new LocalTransform2D(place), default(GlobalTransform2D),
    new Body2D(mass: 5f), new Collider2D(tile), default(BodyVelocity2D));
```

- A `Mass` of 0 takes the mass from the shape's area, at 1 kg/m² (`PixelsPerMeter` pixels are a metre). `Continuous` only matters between moving bodies: static ones always stop a fast body.
- `Skew` and `WorldCell` do not count: a body is where its translation and rotation say, with the shape scaled.
- `Character2D` follows `CharacterBody2D`, with its two modes: `MotionMode.Grounded` and `Floating`. It has no steps to climb. `CharacterMover2D` is the shared code.
- `PhysicsSpace2D` and its `DirectSpaceState` have the same calls for entities, in px, px/s and kg·px/s.
- Box2D steps on one core. The characters and the writing back use all.

### Contacts and triggers of entities

What entities touch comes as [events](../engine/ecs.md#events), sent after each step ([ADR 0353](../../memory/decisions/0353-contacts-of-entities-as-events.md)):

```csharp
commands.Spawn(new LocalTransform(muzzle), default(GlobalTransform), new Body3D(mass: 0.1f) { Continuous = true, ReportsContacts = true },
    new Collider3D(bullet), new BodyVelocity3D { Linear = direction * 80f }, new Bullet { Damage = 10 });
commands.Spawn(new LocalTransform(place), new Trigger3D(mask: Layers.Player), new Collider3D(pickupZone));

[System]
static void Hits(EventReader<ContactBegan> contacts, Commands commands) { foreach (ref readonly var contact in contacts) ... }
```

| Event | When | Which entities |
|---|---|---|
| `ContactBegan`, `ContactEnded` | `Other` started or stopped touching `Body` | bodies with `ReportsContacts = true`; when both have it, each gets an event of its own |
| `TriggerEntered`, `TriggerExited` | the body of `Other` came into or left the `Trigger` | entities with a `Trigger3D` or `Trigger2D`, a collider and a local transform |

- The events are the same in 2D and 3D. `Other` is the entity with the body; for the body of a node it is the node's entity (`SceneTree.NodeOf`).
- A trigger is not a body: nothing collides with it, and it notices bodies on the layers of its `Mask`, static ones too. With a `Parent` it goes where that goes, and it notices the parent's body unless the mask
  leaves it out. Other triggers and the areas of nodes are not noticed.
- A despawned entity ends its contacts at the next step, so either entity of an ended pair may be gone: check `World.IsAlive`.
- Events come in the same order on every run: what ended first, then what began, by entity.
- Each reporting body and each trigger costs a look-up per step, so set `ReportsContacts` on what needs it: the bullet, not the wall.

### Cost and limits

Joints: [Joints of entities](physics-joints.md#joints-of-entities).

What they cost: only bodies that were awake, and chunks that somebody wrote, are looked at (`Step1kEntityBodies3D`, `Step50kStillEntityBodies3D`, `Walk1kCharacterEntities`,
`Step1kEntityBodies2D`, `Walk1kCharacterEntities2D`).

Not there yet: the areas and contact signals of nodes do not report entities, contact events have no point or impulse, and characters do not list each hit, as `GetSlideCollision` does.

## Servers and spaces

```mermaid
flowchart LR
    subgraph Engine
        PS3["PhysicsServer3D<br/>(IFixedStepServer, IFrameServer)"]
        PS2["PhysicsServer2D"]
    end
    PS3 --> S3["PhysicsSpace3D per World3D<br/>Jolt world"]
    PS2 --> S2["PhysicsSpace2D per World2D<br/>Box2D world (b2WorldId)"]
    N3["CollisionObject3D nodes"] -- "OnEnterTree: AddObject / OnExitTree: RemoveObject" --> S3
    N2["CollisionObject2D nodes"] --> S2
    S3 -- "after each step: poses, contacts, overlaps, sleep → signals" --> N3
    S2 --> N2
```

- `Engine.OnLoad` registers `PhysicsServer3D(EngineOptions.Physics3D)` and `PhysicsServer2D(EngineOptions.Physics2D)`
  after the render server. Trees without them (tools, tests) get a default server from `PhysicsServer3D.For(tree)`
  when the first body enters.
- A space is created for a viewport's `World3D`/`World2D` when the first collision object enters it and lives until the
  server is disposed. `World3D.PhysicsSpace`/`World2D.PhysicsSpace` point at it.
- **Body type mapping**: `StaticBody` → static; `RigidBody` → dynamic or kinematic (`Mode`), or, while `Freeze` is set,
  static or kinematic by `FreezeMode` (Godot's `freeze`/`freeze_mode`; default static); `CharacterBody` →
  kinematic (moved by the engine); `Area3D` → no Jolt body (overlaps are queried, see below); `Area2D` → a
  kinematic body with sensor shapes that never sleeps.
- **Settings** (`PhysicsSettings3D`): `Gravity` (−9.81 Y), `SubstepCount` (1 collision step), `VelocitySteps` (10) and
  `PositionSteps` (2) of the solver, `AllowDeactivation`; bodies with joints always get at least 10 position steps. (`PhysicsSettings2D`):
  `Gravity` (+980 px/s² Y: 2D is Y-down, ADR 0110), **`PixelsPerMeter` (100)**, `SubstepCount` (4), `AllowSleep`, `EnableContinuous`.
- **Units**: 3D is metres. Box2D is tuned for 0.1–10 m objects, so 2D nodes work in pixels and the space converts
  with `PixelsPerMeter` (fixed per space) at its boundary — positions, velocities, forces (kg·px/s²), torques and
  query results.
- `PhysicsSpace3D` keeps the nodes' side (records, pending changes, interpolation, signals); every call for bodies, contacts, joints and queries goes
  through `JoltBackend3D`, and only [`Physics/3D/Jolt/`](../../MainframeEngine/Src/Physics/3D/Jolt/) calls [Jolt](#jolt). Box2D calls live in `PhysicsSpace2D`.

## Fixed timestep and interpolation

![Fixed-step timeline](../images/physics-fixed-step.svg)

The scene tree owns the clock ([Scene graph & nodes](../engine/scene-graph-and-nodes.md#the-frame-scenetreetick)): up to 5
steps of 1/60 s per frame, frame deltas clamped to 0.25 s. In edit mode (the editor) nothing steps, except the spaces of a
sub-viewport whose `Simulation` is `Running` (the editor's Simulate: the servers step and interpolate only those spaces;
[Scene graph & nodes](../engine/scene-graph-and-nodes.md#simulation-in-edit-mode)). Physics servers are `IFixedStepServer`s:

```
frame (not paused):
  if a step will run:  BeforeFixedSteps()      restore moving bodies from the render pose to the physics pose
  per step:            node.OnPhysicsProcess(dt)   (tree order; bodies show their physics pose)
                       FixedStep(dt):  push node changes → step → pull poses → contacts/areas/sleep → signals
  always:              AfterFixedSteps(alpha)  write lerp(prev, curr, alpha) / slerp into moving bodies
  then OnProcess, deferred calls, transform sync, frame servers (debug draw)
```

- Interpolation is done **on the node transform** (Unity-style): outside the fixed steps a dynamic, kinematic or
  character body's transform is its interpolated render pose (so visual children just follow); inside
  `OnPhysicsProcess` it is the physics pose. `PhysicsInterpolation = false` keeps the physics pose
  ([ADR 0024](../../memory/decisions/0024-physics-interpolation-on-node-transforms.md)). At a whole-step frame
  (`alpha = 0`) the render pose is the previous step's pose.
- Pose writes from the server do not count as user moves. User moves are detected with a Node3D/Node2D hook
  (`OnGlobalTransformInvalidated`, also fired when an ancestor moves) and pushed before the next step (or before a
  query): static bodies and areas move, dynamic bodies are teleported (velocity kept, interpolation restarted), and
  kinematic/character bodies get the velocity that reaches the new pose in one step (a velocity in Jolt, Box2D
  `b2Body_SetTargetTransform`), so they push what they touch instead of tunnelling into it.
- A dynamic body (3D or 2D) under a node that moves (a ragdoll part or a prop below a character that is turned every frame)
  is carried: while its node shows an interpolated pose, an ancestor's move is applied to the physics pose, not to
  the pose shown, so the body keeps its own motion (issue #487). Writing the body's own transform still teleports it.
- `RigidBody*.Teleport(transform)` moves the body now and restarts interpolation from there.
- While the tree is paused nothing steps or interpolates.

## Collision layers and masks

32-bit `CollisionLayer`/`CollisionMask`, Godot semantics: two bodies collide if
`(A.layer & B.mask) != 0 || (B.layer & A.mask) != 0` (either one scanning the other's layer is enough); an area
detects a body when `(area.mask & body.layer) != 0`, and another area when it is `Monitoring`, the other is
`Monitorable` and `(area.mask & other.layer) != 0`
([ADR 0021](../../memory/decisions/0021-collision-layer-semantics.md), [ADR 0198](../../memory/decisions/0198-areas-detect-areas.md)).

- **Jolt**: the pair of a body's layer and mask is an entry of a table, whose index is Jolt's object layer; two entries may touch by the OR rule.
  Changing a layer or mask ends the contacts it no longer allows and wakes what the body touched.
- **Box2D**: its built-in test is an AND (`(A.category & B.mask) && (B.category & A.mask)`), so every shape passes it
  (`maskBits = ~0`) and carries `layer | mask << 32` in `categoryBits`; a custom filter callback
  (`enableCustomFiltering` on every shape) applies the OR rule, the one-way area rule and "no area-area" (sensors never pair; area overlaps are queried, below). Queries use
  `maskBits = collisionMask`, which matches the layer in the low 32 bits. `b2Shape_SetFilter` re-runs pairing when a
  layer changes.

## Contacts, areas and signals

Signals are computed after each step and **dispatched on the main thread after it**, so user code never runs inside
a solver ([ADR 0022](../../memory/decisions/0022-physics-signal-dispatch.md)):

| Signal | 3D | 2D |
|---|---|---|
| `RigidBody.BodyEntered/BodyExited` (`ContactMonitor = true`) | the bodies touching it after the step, listed for bodies with a monitor only | `b2Body_GetContactData` (touching contacts with manifold points) |
| `Area.BodyEntered/BodyExited` | per area: an overlap query with its shape (sees static, rigid and character bodies) | `b2Shape_GetSensorData` of the area's sensor shapes |
| `Area.AreaEntered/AreaExited` (`Monitoring` on this area, `Monitorable` on the other) | per monitoring area: every other area's bounds (areas have no body, so the broad phase does not know them), then shape against shape | `b2World_OverlapShape` per sensor shape, keeping area shapes (Box2D queries test exactly and do see sensors; sensor events don't) |
| `RigidBody.SleepingStateChanged` | the body falls asleep or wakes | `b2Body_IsAwake` changes |

- Current overlaps are diffed against the previous step's (per-receiver dictionaries stamped with the step), so
  events never depend on library begin/end callbacks (which miss bodies that are removed). Contacts that begin and end within one step are not reported.
- **Order**: all exits (contact exits, then a body leaving an area, then an area leaving an area) before all enters
  (in the same order), then sleep changes;
  within each group by the receiver's creation order, then the other body's. A body leaving one area for another in
  one step gets `exit` before `enter`.
- **Freezing** (`RigidBody*.Freeze`) changes the body's type in place (`b2Body_SetType`, Jolt's motion type), so contacts
  and joints stay. Freezing and unfreezing zero both velocities, so a body let go starts at rest rather than with the
  speed that reached its last kinematic target. A body that stops being simulated shows its physics pose at once, not
  the interpolated pose a step behind. One that is simulated again interpolates from where it is.
- **Disabled nodes** (ADR 0130): a body or area whose resolved `ProcessMode` is `Disabled` is out of the space —
  it neither moves, collides, signals nor shows up in queries (Godot's default `DisableMode.Remove`). It joins again,
  at its node's transform and with the velocity it had, when it is enabled; leaving counts as a removal below.
- **Removal**: when a body leaves the tree (freed or removed), every area containing it and every monitoring body
  touching it gets `BodyExited` immediately (an area leaving gives `AreaExited` to the areas that saw it, which Godot
  does not do for a freed area) — unless that pair's `BodyEntered` was still queued in the same dispatch,
  in which case neither is reported. Queued events of removed bodies are skipped, so `Free()`/`QueueFree()` inside a
  signal handler or `OnPhysicsProcess` is safe.

## Joints and ragdolls

[Physics joints and ragdolls](physics-joints.md) (ADR 0201, 0211, 0212): `PinJoint3D`, `HingeJoint3D`,
`SliderJoint3D`, `ConeTwistJoint3D`, `DistanceJoint3D`, `WeldJoint3D` and `Generic6DofJoint3D` over the engine's own constraint in Jolt's solver (ADR 0344) and `PinJoint2D`,
`DampedSpringJoint2D`, `SliderJoint2D`, `GrooveJoint2D`, `WeldJoint2D`, `WheelJoint2D`, `MotorJoint2D` over Box2D joints, with limits,
motors, springs, breaking (`Broken`, `Rebuild()`), collision exclusion and debug draw. Joints are created at the space's
flush after their bodies, keep their authored frames when bodies leave and return or switch Dynamic ↔ Kinematic, and
wait (3D) while neither body is dynamic. `Ragdoll3D` turns its rigid-body children into a ragdoll; `PhysicalBone3D`
bodies under a `PhysicalBoneSimulator3D` ragdoll a `Skeleton3D`, and can be active ragdolls (drives and holds towards
the animation, ADR 0235). A 2D lattice of 121 bodies and 431 pins at 120 Hz
with 4 substeps settles under 0.1 px of separation and steps in about 0.27 ms in a Debug build (ADR 0201).

## Queries

`World3D.DirectSpaceState` / `World2D.DirectSpaceState` (also `PhysicsSpace*.DirectSpaceState`):

```csharp
var space = GetWorld3D()!.DirectSpaceState;
if (space.RayCast(from, to, out RayHit3D hit, collisionMask: CollisionLayers.Layer(1), exclude: this))
    Log.Info($"hit {hit.Collider.Name} at {hit.Position}, n={hit.Normal}, shape {hit.Shape?.Name}");
space.ShapeCast(new SphereShape3D { Radius = 0.5f }, from, motion, out ShapeCastHit3D cast);
space.IntersectShape(shape, transform, results);   // List<CollisionObject3D>, each body once
space.IntersectPoint(point, results);
```

- In 2D the collider is a `Node2D` (G2b, ADR 0225; Godot's `get_collider()` is an `Object`): a collision object, or a
  [`TileMapLayer`](../2d/tile-maps.md#physics-one-static-body-per-chunk) for tiles (one static body per chunk, no
  `CollisionShape2D`: `Shape` is null; `GetCoordsForCollision` finds the cell). `IntersectShape`/`IntersectPoint` fill a
  `List<Node2D>`, `KinematicCollision2D.Collider` is a `Node2D` too.
- Results report the body, the `CollisionShape*` hit, the position, the surface normal (zero when the query starts
  inside a shape) and the fraction along the motion. `RayCast(..., hitFromInside: false)` skips convex shapes that
  contain the ray's origin instead (Godot's default for `intersect_ray`; ADR 0131).
- Queries see the bodies as of the last step plus node moves made since (pending static/dynamic moves are pushed
  first; kinematic and character moves apply at the next step, and wait in a list of their own that a query does not go
  through, so a query costs the same however many characters moved before it). Areas are never reported. Shape queries use the shape
  at scale 1; concave shapes cannot be query shapes. Queries are for the main thread and for systems, one at a time, and allocation-free; the engine's own walkers cast rays from job workers,
  after the main thread has handed on what changed (`FlushForQuery`).
- 3D queries go to `mfjolt`, one call each; Box2D queries through
  `b2World_CastRay/CastShape/OverlapShape/OverlapAABB` with static callbacks (the space is the context object).
  Box2D.NET 3.1 ray casts do hit sensors, so the callbacks skip area shapes.
- Navigation bakes its grids through these queries only (G3a, [Navigation](../navigation/navigation.md#navigationgrid2d-and-navigationgriddata)):
  one 2D `IntersectShape` per cell with a reused rectangle, static bodies only, so physics library calls stay here.

### `RayCast3D` node

Godot's `RayCast3D` (ADR 0131): a `Node3D` casting from its origin to `TargetPosition` (local) once per physics step in
its own `OnPhysicsProcess` (so in tree order, after the nodes before it moved; subclasses call the base), or now with
`ForceRaycastUpdate()`. Godot's names and defaults: `Enabled`, `TargetPosition` (0, −1, 0), `CollisionMask`,
`ExcludeParent` (true), `CollideWithBodies`, `CollideWithAreas` (stored only: areas are never reported),
`HitFromInside` (false); results `IsColliding()`, `GetCollider()`, `GetColliderShape()`, `GetCollisionPoint()`,
`GetCollisionNormal()`. Only the parent can be excluded (no exception list yet).

## `CharacterBody` (`MoveAndSlide`)

Neither library ships a character controller, so it is the engine's. Call `MoveAndSlide()` from
`OnPhysicsProcess` after updating `Velocity`; it uses the tree's physics step as `dt`:

1. **Recover**: find everything within two `SafeMargin`s (Jolt's collide query with that much separation;
   Box2D manifold functions, which report penetration and nearby contacts) and push the body back out
   to one margin. Those contacts count (a body resting on the floor is a contact within the margin), so floor
   detection doesn't flicker. Up to 4 passes while anything was pushed.
2. **Slide** (up to `MaxSlides`): sweep every shape of the body along the remaining motion extended by the margin
   (Jolt's shape cast, Box2D `b2World_CastShape`), move to the contact minus the margin, classify the normal, remove
   the velocity going into the surface and project the remaining motion onto it. When the sweep reports "already
   touching" (no normal), the normal comes from a distance/penetration query.
3. **Classify** each contact against `UpDirection` and `FloorMaxAngle` (45°): floor, ceiling (within the same angle of
   down) or wall. `IsOnFloor/Wall/Ceiling`, `GetFloorNormal`, `GetWallNormal`, `GetSlideCollision(i)` (up to 16),
   `GetPositionDelta`, `GetRealVelocity`.
4. **Stop on slope**: standing on a floor with no sideways intent (only gravity) doesn't slide down it
   (`FloorStopOnSlope`).
5. **Snap**: if the body was on the floor, is no longer, and isn't moving up, it is pulled down up to
   `FloorSnapLength` (0.1 m / 1 px) onto floor geometry — sticks to slopes and small steps down (3D: up to
   `MaxStepHeight` when that is longer, so it walks down stairs).

**Steps (3D, G1g.2b):** `CharacterBody3D.MaxStepHeight` (default 0: off) climbs a step up to that height, as Unreal's
`StepUp`/`MaxStepHeight` and Jolt's `WalkStairs` do. When a slide on (or just off) the floor hits a wall that is not a
ceiling, the body is swept up (as far as the space above allows), forward by what is left of the move (at least 2 cm),
and down; it stays there if that lands on walkable floor no higher than `MaxStepHeight` above the floor it left, and
otherwise slides as before. Landing on a step's edge (the capsule's round bottom touching the nosing) counts as
floor when walkable ground is found 5 cm further on, away from the body (Unreal's perching): such contacts never flicker
the body off the floor. A steep slope is not a step: stepping leaves it as it was.
6. On the floor, vertical velocity gained by sliding along it is dropped (walking up a slope and stopping doesn't
   launch the body); a jump (upward `Velocity`) is kept.
7. **Settle (3D, ADR 0128)**: when a sweep or the snap found the floor, the body is moved onto exactly one margin from
   it by its distance (sweeps stop a little short). A body resting or walking on
   the floor then holds its height to the float (Godot's 1 mm `safe_margin` gives the same resting height as Godot).

8. **Ride a moving floor (G13.5, [Paths → Moving platforms](../navigation/paths.md#moving-platforms-g135))**: on a floor that is a
   kinematic or dynamic body on one of `PlatformFloorLayers`, the body moves by where that floor's rigid motion takes
   it in the coming step (exact for an `AnimatableBody*` whose node already moved, turning included);
   `GetPlatformVelocity()` reports it. Leaving a platform adds its velocity to `Velocity` as `PlatformOnLeave` says
   (`AddVelocity`, `AddUpwardVelocity`, `DoNothing`).

The final position is written to the node, which turns into a kinematic move of the body for this step, so dynamic
bodies in its way are pushed (the body collides with what its layer meets, even outside its own mask).

**Kinematic bodies moved by their node** (`AnimatableBody*`, kinematic `RigidBody*`): the move becomes a velocity for
the step, and the body record keeps it (`StepVelocity`), so `LinearVelocity` / `GetStepVelocity()` report the real
speed of a lift on a path; setting `LinearVelocity` takes over again. An `AnimationPlayer` moves one with a transform
track and `CallbackModeProcess = Physics` (the editor warns otherwise; [Animation and skinning](../animation/animation.md#animationplayer)).

**Root motion** ([ADR 0210](../../memory/decisions/0210-root-motion.md),
[Animation → Root motion](../animation/animation.md#root-motion)): `CharacterBody3D.ApplyRootMotion(player)`, called before
`MoveAndSlide()`, sets `Velocity` from the `AnimationPlayer`'s last root motion (turned into world space by the skeleton's
global basis, divided by the physics step; only the horizontal part unless the player's `RootMotionVertical`, so gravity
the game adds still applies) and turns the body by the motion's yaw about the skeleton's up axis. The player runs in
the `Physics` callback mode so there is one motion per step; collisions still stop and slide the body as usual.

**Margins** ([ADR 0025](../../memory/decisions/0025-character-controller-margins.md)): `CharacterBody3D.SafeMargin` defaults to **1 cm**,
`CharacterBody2D.SafeMargin` to 1 px (1 cm at 100 px/m).

## Debug drawing

- `PhysicsServer3D/2D.DebugDrawEnabled` (or `EngineOptions.DebugCollisionShapes`) draws every enabled collision shape
  each frame (after interpolation, so lines match what is rendered) into the viewport's
  `SceneViewport.DebugLines`. Colours: static green, dynamic orange, sleeping grey, kinematic/character blue,
  areas cyan. 2D shapes are drawn in the z = 0 plane in pixels (where `Camera2D` looks). Tile map layers' chunk shapes
  draw too (unless `CollisionVisibilityMode.ForceHide`; `ForceShow` draws them with debug drawing off). The Demo's Physics panels have a toggle.
- `DebugLines` is an immediate-mode batch of coloured segments (boxes, circles, spheres, capsules, cylinders,
  triangle lists, 2D polygons); the render server draws a viewport's batch after its visuals and clears it every
  frame (also when nothing could be drawn). At most 2¹⁸ lines per frame; more are dropped (`DroppedLines`).
- `DebugLinesRenderer` draws the batch in the HDR scene pass with its own line-list pipeline
  (`Shaders/Debug/DebugLines`, built through `PipelineBuilder`/the pipeline cache): camera from the shared set 0
  (`FrameContext`), depth-tested but not depth-writing, alpha-blended. Line colours are sRGB-authored and converted to
  linear in the fragment shader (no distance fade, unlike the scene grid), then tonemapped with the scene. Vertex
  buffers are dynamic `GpuBuffer`s from `IVulkanContext.Allocator`, keyed by frame slot; a slot's buffer doubles when a
  frame has more lines (the old one goes to the deletion queue). The pipeline and buffers are released through the
  deletion queue when the render server is disposed.

## Terrain collision

A [`Terrain3D`](../worlds/terrain.md) collides through ordinary nodes, so no Jolt code leaves `Src/Physics`: one internal,
unsaved `StaticBody3D` per chunk (at the chunk origin, `CollisionLayer`/`CollisionMask` from the `TerrainData`) with a
`CollisionShape3D` holding a `ConcavePolygonShape3D` whose `Faces` are the chunk's LOD 0 render triangles, copied from
its mesh (bit-for-bit the drawn surface; `HeightMapShape3D` is not used — its origin and diagonal differ). A height or
water edit rewrites the faces in place and reassigns them; the body rebuilds at the next step (inside a `TerrainEdit`,
at `End()`). `CollisionMode.All` builds every chunk; `NearBodies` is still a stub that does the same; `None` builds no
bodies. Physics rays and `Terrain3D.Raycast` agree; a `CharacterBody3D` rests its safe margin (1 cm) above the
surface. The job workers make the chunks' meshes from the moment they enter the tree: the forest's 256 m at 0.5 m
(524k triangles) is ready 24 ms after it enters, first step included (Apple M5; Jitter2 took 637 ms).

## Performance

- **3D: zero managed allocations** in steady-state physics frames (≈ 500 bodies, contact monitors, areas,
  characters, debug draw and every query kind, single- and multi-threaded) — unit-tested, and the render-test
  allocation gate's showcase scene steps a crate stack . Per-step work is O(moving bodies + monitors + areas), plus a bounds test per (monitoring area, area) pair in 3D; sleeping
  bodies cost no pose writes.
- **2D**: the engine's code allocates nothing, but Box2D.NET 3.1.654 allocates inside `b2World_Step` (a
  `B2StepContext` and solver arrays per step, ~350 B + per-island; [ADR 0023](../../memory/decisions/0023-box2d-step-allocations.md)).
  The 2D allocation test subtracts what the library allocated inside its steps and requires the rest to be zero.
- Benchmarks ([baseline.json](../../Tests/MainframeEngine.Benchmarks/baseline.json), Apple M5): one step of 1 000 awake
  boxes resting on a floor: 3D 0.18 ms (0 B), 2D ≈ 0.92 ms (352 B, Box2D's own). 10 000 rays one after the other: 2.0 ms in 3D (0 B);
  in one `CastRays` call on the workers 0.54 ms. `JoltBenchmarks` has a heap of 10 000 bodies (9 ms) and a city of 100 000 static and 5 000 awake ones (0.95 ms).

## Threading

- Steps run inside the scene tree's fixed-step loop: 3D on the main thread and one job worker for every 300 bodies that are awake (fewer cost more to
  wake than they save), Box2D on the main thread alone (no task callbacks).
- The threads of a step do not sleep between its jobs ([ADR 0404](../../memory/decisions/0404-a-step-without-sleeping.md)): each, the caller included, takes
  jobs from one queue and looks for the next one for 50 µs before it sleeps. The solver takes small islands in batches of 16 contacts and constraints.
- Bodies, queries and nodes are main-thread only. Box2D keeps its worlds in a process-wide table, so 2D worlds must not
  be created or destroyed concurrently (the unit tests that use them share a non-parallel collection).

## Jolt

- `JoltBackend3D` ([ADR 0343](../../memory/decisions/0343-3d-physics-on-jolt.md)) is what `PhysicsSpace3D` runs on. Poses and velocities are copied out once
  after each step, for the bodies that were awake, so reading one calls nothing.
- `JoltShapes` turns `Shape3D` resources into Jolt shapes. The scale of a `CollisionShape3D` goes into the shape; a primitive that its scale turns into
  something else (an uneven sphere, a sheared box) becomes the hull of its points. Bodies that use one resource at one scale share the shape.
- Large shapes are made on the job workers ([ADR 0346](../../memory/decisions/0346-large-shapes-built-on-the-workers.md)): when a static or kinematic
  body with a `ConcavePolygonShape3D` or `HeightMapShape3D` of 256 triangles or heights and more enters a space, or the shape changes, a background job
  starts on it, and the first step or query waits only for what is left. Code that rewrites a `Faces` array in place first calls `JoltBuild?.Finish()`,
  as `Terrain3D` does. A terrain of 524k triangles, from entering to the end of the first step, takes 24 ms on the M5 (`TerrainCollisionBenchmarks`).
- A `HeightMapShape3D` is a Jolt height field, a quarter turn around because Jolt splits its cells along the other diagonal. Jolt keeps a height to
  1/255 of what the 2 × 2 samples around it span. Maps with a side under 4 samples or over four times the other, and mirrored ones, stay triangle meshes.
- `JoltWorld` is the world below the nodes ([ADR 0341](../../memory/decisions/0341-mfjolt-native-shim.md)): bodies added and removed in batches, `Step`,
  `ReadActive` (the poses of the bodies that are awake), `MoveKinematic`, `CastRays`.
- Joints and ragdolls: [Physics joints › The constraint](physics-joints.md#the-constraint).
- A step runs on the caller and the engine's job workers. Its result does not depend on how many there are, or on the platform.
- `StateHash` is equal for equal simulations.
- `PhysicsSettings3D.MaxWorkers` (internal) limits the workers for tests and measurements.

## Testing

Unit tests in [`Tests/MainframeEngine.Tests/Physics/`](../../Tests/MainframeEngine.Tests/Physics/): gravity, rest and
sleep; layer/mask semantics (incl. runtime changes on resting bodies); gravity scale and axis locks; contact, area,
area-vs-area and sleep signals (ordering, main thread, removal and `QueueFree` mid-dispatch); joints and ragdolls
([Physics joints → Tests](physics-joints.md#tests)); queries (rays, shape casts, overlaps,
concave/height-map shapes, every shape type with scale); `MoveAndSlide` (floor, walls, 30° slopes, steep slopes,
ceilings, snap down a 5 cm step, stairs up and down with `MaxStepHeight`, a step too high stays a wall, recovery,
pushing crates); interpolation (exact lerp, physics pose in
`OnPhysicsProcess`, teleport, pause); serialization round-trips of every body and shape; server lifecycle; debug
draw; the fixed-step hooks; allocation gates (3D and 2D). Render tests: `physics` (frames 30 and 150),
`physics-debug` (collision shapes) and `physics-joints` goldens and a determinism check . See
[Testing](../tools/testing.md).

## Known issues

- Area-vs-area detection is a pairwise pass in 3D (O(monitoring areas × areas) bounds tests per step), fine for dozens
  of areas; there is no per-shape `area_shape_entered`.
- No soft bodies or vehicles (beyond `WheelJoint2D`) ([Physics joints](physics-joints.md)); no
  per-shape signals (`body_shape_entered`).
- Contacts that begin and end within one step aren't reported; `ContactMonitor` reports touching bodies, not impulses.
- Queries ignore a query shape's scale and never report areas; 2D has no height field, and chain shapes aren't used.
- Kinematic/character moves made outside `OnPhysicsProcess` reach queries only after the next step.
- Resting bodies settle up to 2 cm into what they rest on (Jolt's penetration slop); Godot's margin is about a millimetre.
- `MoveAndSlide` climbs steps only in 3D with `MaxStepHeight` set (2D snaps down only), and has no
  constant-speed-on-slopes option.
- `DebugLinesRenderer` draws one batch per frame (one viewport); editor views will need per-call buffer offsets.
- Spaces of sub-viewports are released once the viewport left the tree and has no bodies.
- No physics-aware replication yet (M5): bodies simulate wherever they run, so a networked game simulates on the
  server and replicates poses through its own `[Replicated]` members; clients should freeze or not simulate their
  copies. Client-side prediction for `CharacterBody` is a later concern ([Networking](../networking/networking.md)).
- The [Editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md) draws collision shapes in its edit-mode worlds; shape handles and "create collision from mesh"
  are [open items](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/future/editor.md).

## Related docs

[Milestones](../milestones.md) · [Scene graph & nodes](../engine/scene-graph-and-nodes.md) ·
[Scene serialization](../assets/scene-serialization.md) · [Testing](../tools/testing.md) · [Editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md) ·
[Networking](../networking/networking.md) · [Water](../worlds/water.md) (`World3D.Water`: depth, surface and flow queries for wading characters)

`CharacterBody2D.MotionMode = Floating` (Godot's `motion_mode` 1, top-down games) runs Godot's floating slide instead:
every hit is a wall, `Velocity` is never changed by collisions, and hits within `WallMinSlideAngleDegrees` (15°) of
head-on stop the motion instead of sliding.
