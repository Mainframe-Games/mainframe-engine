# Physics joints and ragdolls

Bodies are held together by joints: entities with a `BodyJoint3D` (Jolt) or `BodyJoint2D` (Box2D), with limits, motors, springs and breaking. A ragdoll is bodies with joints
that move the bones of a skeleton, limp or driven. Decisions: [ADR 0201](../../memory/decisions/0201-2d-joints-on-box2d.md) (2D),
[ADR 0344](../../memory/decisions/0344-3d-joints-on-jolt.md) (the 3D constraint), [ADR 0369](../../memory/decisions/0369-a-joint-is-an-entity-of-its-own.md) (a joint is an entity),
[ADR 0212](../../memory/decisions/0212-ragdolls-and-physical-bones.md) and [ADR 0235](../../memory/decisions/0235-active-ragdolls-in-solver-pose-drives.md) (ragdolls). Bodies and spaces are in [Physics](physics.md). The joint nodes of
1.x are gone in 2.0; the [table](#joints-of-entities) says what each became.

## Code

| File | Contents |
|---|---|
| [`Physics/JointComponents.cs`](../../MainframeEngine/Src/Physics/JointComponents.cs), [`3D/Entities/JointComponents3D.cs`](../../MainframeEngine/Src/Physics/3D/Entities/JointComponents3D.cs), [`2D/Entities/JointComponents2D.cs`](../../MainframeEngine/Src/Physics/2D/Entities/JointComponents2D.cs) | The components, and what a joint of each kind is in Jolt |
| [`3D/Entities/EntityJoints3D.cs`](../../MainframeEngine/Src/Physics/3D/Entities/EntityJoints3D.cs), [`2D/Entities/EntityJoints2D.cs`](../../MainframeEngine/Src/Physics/2D/Entities/EntityJoints2D.cs) | Joining before a step, breaking and `JointState` after it |
| [`Native/Jolt/shim/joints.cpp`](../../Native/Jolt/shim/joints.cpp), [`Physics/3D/Jolt/JoltWorld.Joints.cs`](../../MainframeEngine/Src/Physics/3D/Jolt/JoltWorld.Joints.cs) | The one constraint behind all of them in 3D, and the pull of an active ragdoll ([below](#the-constraint)) |
| [`2D/JointMaker2D.cs`](../../MainframeEngine/Src/Physics/2D/JointMaker2D.cs) | Makes and changes Box2D's joints |
| [`3D/JointShapes3D.cs`](../../MainframeEngine/Src/Physics/3D/JointShapes3D.cs), [`2D/JointShapes2D.cs`](../../MainframeEngine/Src/Physics/2D/JointShapes2D.cs) | The debug draw |
| [`3D/Entities/EntityRagdolls3D.cs`](../../MainframeEngine/Src/Physics/3D/Entities/EntityRagdolls3D.cs), [`Physics/Ragdoll/`](../../MainframeEngine/Src/Physics/Ragdoll/) | The bodies, joints and drives of ragdolls; the pose that they and the clips make |

Every Jolt and Box2D call stays in `Src/Physics` (the pinned-version rule in [Physics → Libraries](physics.md#libraries)).

## Joints of entities

[Bodies of entities](physics.md#bodies-of-entities) are joined by a `BodyJoint3D` or `BodyJoint2D` ([ADR 0369](../../memory/decisions/0369-a-joint-is-an-entity-of-its-own.md)). It is
on an entity of its own, whose place is the anchor and the axes:

```csharp
// A door on its post: 0 to 90 degrees, with a closer.
world.Spawn(new LocalTransform(hingeAt, uprightZ), new BodyJoint3D(post, door, JointKind3D.Hinge)
{
    Axis = JointAxis.Between(0f, MathF.PI / 2f).WithSpring(frequency: 1f, damping: 1f),
    BreakForce = 5000f,
});
```

`default` for a body is the world. `Kind` says how it holds them, and `Axis` what the one way they can move is like:

| Kind | `Axis` is | Node of 1.x |
|---|---|---|
| `Pin` | In 2D the angle; nothing in 3D | `PinJoint3D`, `PinJoint2D` |
| `Hinge` | The angle about Z | `HingeJoint3D` |
| `Slider` | The way along X (`SliderTurns`: and turning about it) | `SliderJoint3D`, `SliderJoint2D` |
| `Cone` | Nothing: `Swing` and `Twist` are its limits, in radians | `ConeTwistJoint3D` |
| `Distance`, in 2D `Spring` | The length to `AnchorB`, a rope without a spring and an elastic band with one | `DistanceJoint3D`, `DampedSpringJoint2D` |
| `Weld` | Nothing. In 2D a `JointPull2D` beside it makes it give way | `WeldJoint3D`, `WeldJoint2D` |
| `Axes` | Nothing: a `JointAxes3D` beside it has a `JointAxis` for each of the six | `Generic6DofJoint3D` |
| `Groove` (2D) | `Upper` is the length of the groove along Y, `AnchorB` where the body starts in it | `GrooveJoint2D` |
| `Wheel` (2D) | The suspension along X; its motor turns the wheel | `WheelJoint2D` |
| `Pull` (2D) | Nothing: a `JointPull2D` beside it is what pulls | `MotorJoint2D` |

- **When.** It is made before the first step that has both bodies, and in 3D one of them dynamic. The place of the joint counts then, in the bodies as they are. Afterwards it moves with
  them, wherever the entity goes. A new `A`, `B` or `AnchorB` takes the place again.
- **Changes** count at the next step, and wake the bodies. `Enabled = false` lets go; `true` pulls the bodies back to where they were joined.
- **Breaking.** Over `BreakForce` or `BreakTorque` it lets go, `Broken` is set and a `JointBroke` event is sent. Set `Broken` to false to join them again where they are now.
- **`JointState`** beside it says whether it holds, its angle or length, the force and torque of the last step. Without one, nothing is measured.
- **Its end.** It lets go when its entity is despawned, or a body of it. A joint without a body waits for another one. To have it go with a body, give it that body as `Parent`.
- **Its bodies** pass through each other unless `BodiesCollide`.
- A `Prefab` or a scene holds joints with their bodies, and each copy joins its own.

The joints of a `Ragdoll` are part of it, not entities.

### Limits, motors and springs

- **Angles** are in radians, body B relative to A, right-handed about the axis, measured from where they were joined.
- **A motor** drives towards its speed with at most `MotorMax` (N or N·m; in 2D px units). A maximum of 0 is off.
- **Springs** are a frequency and a damping ratio everywhere: soft rows in the solver, stable at any stiffness and independent of the masses. In 3D the frequency is
  clamped to a quarter of the tick rate. In 2D `Stiffness` and `Damping` say how hard the joint itself holds; in 3D it is rigid.
- **Breaking** counts force and torque in N and N·m in 3D, kg·px/s² and kg·px²/s² in 2D, without what motors use to turn.

### Six axes

- **Linear axes** are measured along frame A's axes at B's anchor; **angular** ones are the relative rotation's XYZ Euler angles (`Rx·Ry·Rz`; Y in
  −90°…90°, because the axes grow near ±90°: gimbal lock).
- **Limits** are speculative: a limited axis only stops the body from crossing its nearer limit in this step.
- **Breaking** counts the linear rows and drives as force, and the angular rows and springs as torque (not motors).

### Pulls in 2D

A `Pull` brings body B onto its target as soon as it is there. `JointPull2D.Offset` (px) and `Angle` move the target from where the bodies were joined, along the axes of the joint.
With velocities of 0 the velocity part is friction: exactly `VelocityMaxForce` / mass (top-down ground friction is a pull to the world). `Velocity` is in
world axes. For a target that moves (the Demo's lift), set the velocity to the target's too: the
spring alone trails it (a 4 Hz spring trails a target moving at 140 px/s by about 10 px).

## In the space

- **Frames** are the joint's pose (and its second anchor) in each body's local space, taken as soon as both
  bodies are present and kept, even for a joint that is disabled or waits for a dynamic
  body. So a joint that is made again joins its bodies as authored and measures its limits from there, wherever the bodies are.
- **A body that goes** lets go of its joints first. A 3D joint between two bodies that are not dynamic is not made
  until one of them is. A body that changes its mode keeps its joints.
- **Bodies that pass through each other** (3D): each body has a list of those it does not meet; the contacts of a pair end when it gets on it. A ragdoll shares
  one exclusion group instead. 2D sets Box2D's `collideConnected`.
- **Breaking.** 3D: after the step, joints with a threshold divide their last substep's linear
  impulses and angular ones (without angular motors) by the substep length. 2D: Box2D's thresholds and `b2World_GetJointEvents`. `JointBroke` events come in the order in which the joints were made.

## Debug draw

`PhysicsServer3D/2D.DebugDrawEnabled` draws shapes and joints; `DebugDrawJoints` draws joints only (the Demo panels'
Joints toggle). Each type draws its anchors (a line between them when they separate) and its shape: a hinge's axis,
limit arc and current angle; a slider's track, limit ticks and position; a cone-twist's swing cone and twist arc; a
spring's zigzag; a weld's box; the 2D equivalents. Amber, red when stretched (more than 5 cm/5 px, or past a distance
joint's maximum), grey when pending, disabled or broken. Lines follow the bodies' interpolated poses.

The debug draw of a pull puts anchor A at the target, with a cross and the target's +X, so the line to body B's anchor (red over 5 px) shows how far off it is. Six axes draw
the frame's three axes, a track with ticks per limited linear axis, and an arc with its ends and the current angle per limited angular axis (about X from Y towards Z, about Y from Z
towards X, about Z from X towards Y), red when a locked or limited axis is more than 5 cm or 5° past what it allows.

The dev overlay's Physics panel shows joints (those that hold) and joints broken per second. The editor's warnings, buttons and limit handles
were for the joint nodes of 1.x and are gone with them.

## Ragdolls

A [`Ragdoll`](../animation/entities.md#ragdolls) on a skeleton of entities has a body per bone ([ADR 0212](../../memory/decisions/0212-ragdolls-and-physical-bones.md),
[ADR 0371](../../memory/decisions/0371-each-bone-of-a-ragdoll-is-a-body.md)): what it can do is there. How it holds together:

- **`Ragdoll.Build`** makes a body per bone at least 5 cm long: a capsule from the bone to its first child, radius 20 % of the length, centred halfway
  with its axis along the bone, and a 45°/30° cone at the bone with its twist axis along it. Every body weighs 1 kg: equal masses
  keep a chain of joints stiff (ADR 0212). The limits are generic; hinges for knees and elbows are yours to set.
- **Drives and holds** ([ADR 0235](../../memory/decisions/0235-active-ragdolls-in-solver-pose-drives.md)) are pulls in the solver: a drive turns a falling bone
  towards its clip against the body above, a hold draws a body to where the clip has it. Targets are the clips' pose, not the one the bodies
  made, so the bodies never chase themselves.
- **Stiffness:** a drive's is its body's inertia × (2π·frequency)², a hold's its body's mass × (2π·frequency)², and a
  spine drive or pelvis hold carries the whole body: hence the 30 Hz and 15 Hz defaults. A driven body is kept awake, and one whose drive stops falls.
- **Substeps:** one is enough: pushed with 40 N·s, the Demo character's chest staggers 19 cm and is back within 3 cm 1.5 s later.
- **Limits:** the generic cones don't reach every animated pose: the Demo's upper arms stay about 29° off.
- **The Demo** (Animation 3D): holds on the pelvis and the head (a spine drive alone lets the tall upper body sag),
  and Active (fades both strengths in over 0.3 s), Push (40 N·s to the chest) and Let go (fades them out: it falls).
- **A body of separate parts** falls the same way once it has a `Rig` with a bone per part and a `Skeleton`, or as plain bodies with
  [joints](#joints-of-entities), without drives.

## Networking and determinism

Joints are server-side state like bodies: the server simulates and replicates poses through the game's `[Replicated]`
members; clients may run cosmetic ragdolls. The same build gives the same results on every platform and any number
of threads ([Physics › Jolt](physics.md#jolt)).

## Performance and allocation

Memory is taken when joints are made; per step, breaking, readback and debug draw iterate pre-sized lists.
On an M5, one thread (`JointBenchmarks`): a chain of 100 pins 104 µs, 100 six-DOF joints 101 µs, 50 rigid ragdolls of 11 parts (500 joints) 479 µs,
20 passive skeleton characters 348 µs (measured before their ragdolls became entities), all without allocating.

## Tests

- **Unit** ([`Tests/MainframeEngine.Tests/Physics/`](../../Tests/MainframeEngine.Tests/Physics/)): `Joints3DTests`
  (pendulum period within 2 %, anchors within 1 cm under load, hinge limits, motor speed and torque, slider range, cone and twist spans, rope slack, spring period, a welded
  cantilever; the six axes: all locked, a free one, a lower limit, a square range from two limits, angular limits, a motor, a spring, a live change; a
  scene of 900 that steps the same with and without workers), `EntityJoints3DTests` and `EntityJoints2DTests` (waiting, breaking and joining again,
  letting go, live changes, despawned and changed bodies, prefabs, every 2D kind, the debug draw, and 0 B a step), `BoneDriveTests` (a target rotation reached, a hold against gravity, the
  torque cap, mass independence, a turned body A, stopping), `EntityRagdollTests` ([tests](../animation/entities.md#tests)), `JointMathTests`
  (Euler round trips, angles between rotations), and `JointAllocationTests` (370 3D joints, 50 of them with six axes).
- **Render test** `physics-joints`: a hinged bridge, a cone-twist mannequin and a broken weld with the joint debug
  draw, frame 90 .
- **Demo** (`PhysicsJointsSceneTests`): the bridge holds, the sign's weld breaks and resets, the mannequin falls and
  stands, the gimbal tilts within its limits and springs back level, the active character (`ActiveRagdollSceneTests`,
  one substep) stands with its pelvis and head within 5 and 10 cm, staggers more than 10 cm when pushed and is back within
  5 cm in 1.5 s, falls when let go, and moves one arm alone, the drawer stops at 0.4 m and soft-closes, the chain
  hangs, the car drives and turns, the lift follows its target within 10 px carrying its crates, the skinned character
  ragdolls with its joints holding.

## The constraint

`EntityJoints3D` keeps the frames, breaking and exclusion; `mfjolt` solves ([ADR 0344](../../memory/decisions/0344-3d-joints-on-jolt.md)).

- **One constraint for every type.** A joint describes three linear and three angular axes (`BodyJoint3D.Describe`), each free, limited or locked,
  with a motor and a spring. `Native/Jolt/shim/joints.cpp` solves them: locked axes together with Jolt's own parts, the rest as rows. The cone of
  a `Cone` and the length of a `Distance` are two flags.
- **Drives and holds** of a ragdoll are one `mfjolt_pull`: soft springs on all three axes at once, with one maximum for the whole force and one for
  the torque. They are stable at any frequency and are not clamped.
- **Chains.** Bodies in a joint get up to 10 position steps in place of 2; an anchor within 0.5 mm of its partner is left alone. Eight 5 kg links
  swinging on each other stay within 1 cm.
- `JointState` is read from the bodies' poses.

## Related

[Physics](physics.md) · [Animation](../animation/animation.md) · [Editor](https://github.com/Mainframe-Games/mainframe-editor/blob/main/docs/design/editor.md) · [Demo](../tools/demo.md) · [Testing](../tools/testing.md) ·
[Scene graph and nodes](../engine/scene-graph-and-nodes.md) · [Networking](../networking/networking.md)
