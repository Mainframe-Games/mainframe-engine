# Characters of entities

## Purpose

A character without nodes is an entity with a [`Skeleton`](#a-skeleton), and entities for its meshes and what it carries.
([ADR 0355](../../memory/decisions/0355-skeletons-of-entities.md); [the ECS](../engine/ecs.md))

## From a model

`ResourceLoader.Load<EntityScene>("Assets/Models/hero.glb")` has all of what follows: the skeleton, the skinned meshes, and an `Animator` with the clips on its root ([Models](../assets/entity-scenes.md#models)).

## A skeleton

```csharp
var bones = ResourceHandle.Of(rig); // a Rig: names, parents and rests, shared by all of its kind
var hero = world.Spawn(new LocalTransform(position), default(GlobalTransform), new Skeleton(bones));

world.Spawn(new LocalTransform(Vector3.Zero), default(GlobalTransform), new Parent(hero),
    new MeshInstance(body), new Skinned(hero, skin));                        // bends with the bones
var hand = world.Spawn(new LocalTransform(Vector3.Zero), default(GlobalTransform), new Parent(hero),
    new BoneAttachment("Hand.R"));                                           // stands on a bone
world.Spawn(new LocalTransform(grip), default(GlobalTransform), new Parent(hand), new MeshInstance(hammer));
```

| | What it is | The node |
|---|---|---|
| `Rig` | A resource: the bones. `Rig.From(skeleton3D)` takes those of a node | `Skeleton3D`'s exports |
| `Skeleton` | Gives the entity bones, in the space of its transform | `Skeleton3D` |
| `Skinned` | Has the entity's `MeshInstance` follow a skeleton. The joints map to bones by the names in a `Skin`, or by number without one | `MeshInstance3D.Skeleton`, `Skin` |
| `BoneAttachment` | Keeps the entity on a bone of its `Parent`. Its `LocalTransform` is written every frame, so offset a child of it | `BoneAttachment3D` |

Bones are not entities. A pose is an object with arrays, one per entity, which the world keeps.

## Poses

The world resource `Skeletons` has them. A system may write the poses of its own entities from many chunks at once:

```csharp
[System(Schedule.Update)]
private static void Nod(Entity entity, in Nodding nodding, Res<Skeletons> skeletons, Res<ScheduleTime> time)
{
    if (skeletons.Value.PoseOf(entity) is not { } pose)
        return; // spawned by a command of this schedule: it has one from the next on
    pose.SetRotation(nodding.Neck, Quaternion.CreateFromAxisAngle(Vector3.UnitX, nodding.AngleAt(time.Value)));
}
```

- `SkeletonPose` has each bone's position, rotation and scale relative to its parent bone, `GlobalOf(bone)` in the space of the skeleton, and `FindBone(name)`. Look a bone up once and keep the number; `BonesVersion` says when it is out of date.
- The pose starts at the rests, stays as it is until somebody writes it, and is gone with the entity. A copy of the entity starts at the rests.
- Where the bones are is worked out at the end of `Schedule.PostUpdate`, on the job workers, just before the transforms. So what stands on a bone, and everything below it, is right in the same frame.

## Clips

An `Animator` plays the clips of an `AnimationLibrary`, those that an `AnimationPlayer` plays, on the skeleton of its entity
([ADR 0356](../../memory/decisions/0356-animators-play-the-clip-a-component-names.md)):

```csharp
world.Spawn(new LocalTransform(position), default(GlobalTransform), new Skeleton(bones), new Animator(clips, "idle") { Blend = 0.2f });

[System]
private static void Move(ref Animator animator, in BodyVelocity3D velocity) =>
    animator.Clip = velocity.Linear.LengthSquared() > 0.1f ? s_walk : s_idle; // another name starts that clip; the same one goes on

private static readonly StringName s_walk = "walk", s_idle = "idle";
```

| | |
|---|---|
| `Clip`, `Blend` | What plays. Writing another name starts it, over a crossfade of `Blend` seconds; one that starts during a crossfade goes from the mix as it is |
| `Speed`, `Paused` | A negative speed plays backwards. A paused one leaves the bones to others |
| `Next` | The clip to go on with when one that does not loop has ended |
| `Play`, `Restart`, `Seek` | `Play` sets the above in one call. A clip at its end starts again with `Play` or `Restart` |
| `Position`, `Finished` | Where it is |
| `RootBone` | The bone whose movement along the ground and turning are not in the pose but in `RootPosition` and `RootYaw`, for a system to move the entity with. `RootVertical` takes the height too |
| `FixedStep` | Goes on in each fixed step, before `Schedule.FixedUpdate`. For root motion that moves a body |
| `Skeleton` | Another entity whose bones it moves. One animator per skeleton |

- Animators go on just before `Schedule.PostUpdate`: `Update` picks the clip, `PostUpdate` can change the pose that came out. They stand still while the tree is paused.
- A clip shows its first frame in the frame it starts in.
- Each works on its own on the job workers, so a crowd costs the same per character however it is spread.

**Events** come as events of the world, in the order of the entities: `ClipEvent` for each key of an `EventTrack` that was passed (not of a clip that is on its way out), `ClipFinished` when a clip that does not loop has ended.

```csharp
[System(Schedule.PostUpdate)]
private static void Step(EventReader<ClipEvent> events, Commands commands)
{
    foreach (ref readonly var e in events)
        if (e.Name == s_step) …
}
```

**Root motion** moves a body in the fixed step that the animator went on in:

```csharp
world.Get<Animator>(guard) = new Animator(clips, "walk") { RootBone = "Hips", FixedStep = true }; // with a Character3D

[System(Schedule.FixedUpdate)]
private static void Go(ref LocalTransform place, ref BodyVelocity3D velocity, in Animator animator, Res<ScheduleTime> time)
{
    var motion = Vector3.Transform(animator.RootPosition, place.Rotation) / time.Value.Delta;
    velocity.Linear = motion with { Y = velocity.Linear.Y - 9.81f * time.Value.Delta };
    place.Rotation *= Quaternion.CreateFromAxisAngle(Vector3.UnitY, animator.RootYaw);
}
```

**Tracks without a bone** move an entity with an `AnimationTarget`: the lid of a chest, the wheels of a cart. It names the animator's entity and the track's path, and the clip writes its `LocalTransform`.

```csharp
world.Spawn(new LocalTransform(Vector3.Zero), default(GlobalTransform), new Parent(chest), new AnimationTarget(chest, "Lid"));
```

A library can hold others: with one named `moves` in `AnimationLibrary.Libraries`, its clip `roll` is `moves/roll`.

### Values

The other tracks need an `AnimationTarget` too, and no place
([ADR 0400](../../memory/decisions/0400-clips-set-fields-of-components.md)):

```csharp
flicker.AddTrack(new ValueTrack { Path = "Lamp", Property = "OmniLightSource.Energy", Times = [0f, 0.1f, 0.2f], Values = [4f, 1f, 4f] });
world.Spawn(new LocalTransform(over), default(GlobalTransform), new OmniLightSource(), new AnimationTarget(door, "Lamp"));
```

| Track | What it does |
|---|---|
| `ValueTrack`, `BezierTrack` | Writes a field of a `[Component]`, the game's own as well: `Component.Field`, or `Field` where one component of the entity has it. `Color:a` or `Offset:x` is one float of it. Numbers, vectors, colours and rotations go from key to key; bools, integers and enums flip at the keys |
| `MethodTrack` | Sends a `ClipEvent` with the method's name, the `Target` entity and the `Arguments` as JSON. A system does what the method did |
| `AudioTrack` | Gives the target's `AudioEmitter3D`, `AudioEmitter2D` or `AudioEmitter` the sound and plays it from the key's offset. It plays to its end, also when the clip does not |

- `Position`, `RotationDegrees` and, in 2D, `SkewDegrees` are the place under the names that nodes have. In 2D there are no transform tracks: a clip moves a sprite with `Position` and `RotationDegrees`.
- A crossfade mixes values like bones, and flips switches half way. A value that only the clip on its way out had goes back to what it was when the crossfade started.
- A clip writes only what its tracks name; a system may write the rest. A value that stays the same is not written, so its chunk does not count as changed.
- The entity needs the component when the clip starts. A track without one, or with a field that several have, is left out, and the log says why.
- A field inside a struct in a component, such as `Shadow` of a light, cannot be named.

## IK

A `BoneIk` has three bones reach for a goal after the clips and all systems: a foot that stays on a stair, a hand on a rail
([ADR 0358](../../memory/decisions/0358-each-limb-is-an-entity.md)). Each limb is an entity, and without a `Target` it is the goal itself:

```csharp
var foot = world.Spawn(new LocalTransform(step), new BoneIk(hero, "Hip.L", "Knee.L", "Foot.L") { TurnsEnd = true });
world.Get<LocalTransform>(foot).Translation = nextStep;      // from a system, in any schedule
world.Get<BoneIk>(foot).Influence = 0.5f;                    // half way from the clip's pose
```

- `Target` names another entity as the goal, `Pole` one that the knee or elbow points to. They are read where they stand in this frame, also when they are attached to something that moved.
- `Distance` is how far the end was from the goal, for a limb that is too short.
- Limbs of a skeleton are solved in the order of their entities, all skeletons at once on the job workers. A pose and goals that did not change are not solved again.
- The solver is that of [`TwoBoneIk3D`](animation.md). A chain of entities instead of bones cannot be solved.

## Walking

A `Walker` walks a humanoid skeleton without clips: feet that plant on slopes and stairs, limps, stumbles
([ADR 0359](../../memory/decisions/0359-one-walker-for-nodes-and-entities.md)). It is the walker of [`ProceduralLocomotion3D`](animation.md#procedural-locomotion-g1g), step for step.
It goes on the entity that moves. With a `Character3D` there, a system says where to, and the walker steers:

```csharp
var guard = world.Spawn(new LocalTransform(position), default(GlobalTransform), new Body3D(BodyMode.Kinematic), new Collider3D(capsule, middle), default(BodyVelocity3D));
world.Add(guard, new Character3D());
var bones = world.Spawn(new LocalTransform(Vector3.Zero), default(GlobalTransform), new Parent(guard), new Skeleton(rig));
world.Add(guard, new Walker(bones) { Style = "sneak" });

[System]
private static void Patrol(ref Walker walker, in Route route)
{
    if (!walker.GoesToTarget)
        walker.GoTo(route.Next);
}
```

| | |
|---|---|
| `Style`, `Speed` | `walk`, `run`, `sneak`, `limp` or one of the settings' `Styles`; in m/s, 0 for the style's own |
| `Direction`, `GoTo`, `Stop`, `Facing` | Where to walk; `Facing` turns it while it stands |
| `LooksAt`, `LookWeight` | What the head turns to |
| `Parts`, `Weight` | What it writes. With `Legs \| Pelvis`, an `Animator` on the skeleton keeps the arms: clips go first, the walker writes over them, `BoneIk` comes last |
| `Steers` | Off, or without a `Character3D`, a system moves the entity and the feet follow |
| `Settings` | A `WalkerSettings` resource for all of a kind: styles, [motion matching](animation.md), how far from the camera the detail goes down. Null has the defaults |
| `CurrentSpeed`, `Phase`, `IsMoving`, `IsStaggering`, `Detail` | How it goes, as of the last frame |

- It steers after `Schedule.FixedUpdate`: the horizontal part of `BodyVelocity3D` and the turn are its, gravity stays the game's. The body must not have a `Parent`.
- The feet step before `Schedule.PostUpdate`, all walkers together on the job workers.
- `FootPlanted`, `GaitChanged`, `WalkerStopped`, `WalkerArrived`, `WalkerBlocked`, `WalkerFell` and `WalkerGotUp` are events of the world, in the order of the entities.
- The world resource `Walkers` has the rest: `ApplyImpulse` shoves one, `Injure` hurts a leg, `TryGetFoot` tells where a foot is, `RigOf` gives the skeleton as a humanoid, `MatchedFrameOf` the frame that motion matching plays. They answer once the entity has walked a frame.
- A skeleton it cannot use is said once in the log, and the entity stands still. `WalkerSettings.Map` names the bones when their names do not tell.

### Hits and falls

`Walkers.ApplyImpulse` is a hit at a place. The feet step after it, and one on a leg hurts it. With a [`Ragdoll`](#ragdolls) on the skeleton there is more ([ADR 0372](../../memory/decisions/0372-a-walker-falls-with-the-ragdoll-of-its-skeleton.md)):

```csharp
world.Add(bones, new Ragdoll { DriveStrength = 1f, HoldStrength = 1f });
foreach (var body in Ragdoll.Build(world, bones))
{
    ref var set = ref world.Get<Body3D>(body);
    (set.Layer, set.Mask) = (CollisionLayers.Layer(2), CollisionLayers.Layer(1)); // not what the capsule of the character touches
}

[System]
private static void Hit(EventReader<Punch> punches, ResMut<Walkers> walkers)
{
    foreach (ref readonly var punch in punches)
        walkers.Value.ApplyImpulse(punch.Who, punch.Impulse, punch.At);
}
```

- `ApplyImpulse` takes the entity that a ray hit, whether that is the walker's or a body of its ragdoll.
- A hit above the hips moves those bodies for `ReactionTime` seconds while the legs walk on. Without drives the upper body only hangs.
- A shove that no step can catch knocks it down (`WalkerFell`, `IsDown`). It lies, turns the entity to where it lies, and gets up from its back or its face (`WalkerGotUp`). Until then it does not steer.
- The bodies must be on a layer that the character neither collides with nor stands on.
- `UsesRagdoll` off, it only staggers, and the ragdoll is a system's. Take the `Walker` away from a character that should stay down.
- Those that are hit, fall or get up are worked out on the main thread, all others on the workers.

### Robots

A body of separate parts has no skeleton. Mark its joints with a `WalkerJoint`, and they are turned like bones:

```csharp
world.Add(pelvis, new WalkerJoint(robot, HumanoidBone.Hips));
world.Add(hip, new WalkerJoint(robot, HumanoidBone.LeftUpperLeg));
world.Add(knee, new WalkerJoint(robot, HumanoidBone.LeftLowerLeg)); // and so on; without a foot, the leg ends at WalkerSettings.LegEnd
```

The hips and both legs are needed. How the joints stand when the walker begins is their rest, and entities between two joints stay the game's.

## Ragdolls

A `Ragdoll` on a skeleton lets bodies move its bones ([ADR 0371](../../memory/decisions/0371-each-bone-of-a-ragdoll-is-a-body.md)). Each body is an entity with a `RagdollBone`; `Build` makes them, a capsule for each bone:

```csharp
var bodies = Ragdoll.Build(world, bones); // in code that sets a character up; the bodies can also be in a scene file

[System]
private static void Die(in Health health, ref Ragdoll ragdoll) => ragdoll.Simulated = health.Value <= 0; // falls, moving on as the clips moved it
```

| | |
|---|---|
| `Ragdoll.Simulated` | All bones fall. `RagdollBone.Simulated` lets one: an arm that hangs from a character that walks on |
| `Influence` | How much of the simulated bones' pose is their bodies', 1 to start with. Fade it to 0 to get up into a clip |
| `DriveStrength`, `HoldStrength` | Turn falling bones towards their clips, and hold the pelvis where the clips have it. With both at 1 a character that is hit sways and goes on; fade them and it goes limp. `Drive…` and `Hold…` say how stiff they are and how much they can carry |
| `RagdollBone.Joint`, `Swing`, `Twist`, `Lower`, `Upper` | What joins a body to the one above: a cone, a hinge for knees and elbows, a slider, a pin or nothing. Limits are measured from the skeleton at rest |
| `RagdollBone.DriveError`, `HoldError` | How far a simulated bone is from its clip. A pelvis far off has lost its balance |

- Until they fall, the bodies are kinematic and go where the bones are: they push what they touch, and a ray that hits one gives its entity.
- The ragdoll writes the `Mode` of a `Body3D`. Everything else about it is yours: mass, layers, friction, `ReportsContacts`. To shove a bone, `PhysicsSpace3D.ApplyImpulse(body, …)`.
- Bodies of one ragdoll never touch each other. They have no `Parent`, and are despawned with the skeleton.
- Bones follow their bodies after the clips and all systems, before `BoneIk`. Bones without a body stand to the one above as the clips have them.
- Drives need at least 2 physics substeps, or a stack of bones sags.

A system cannot call `Build`, which spawns at once. It spawns what `BodiesOf` gives, changed as it likes:

```csharp
[System]
[Without(typeof(Ragdoll))]
private static void GiveRagdoll(Entity entity, in Skeleton skeleton, Commands commands)
{
    commands.Add(entity, new Ragdoll { DriveStrength = 1f, HoldStrength = 1f });
    foreach (var body in Ragdoll.BodiesOf(skeleton.Rig.Value!, entity))
        commands.Add(commands.Spawn(body.Place, new Body3D(BodyMode.Kinematic) { Layer = s_ragdolls }, body.Shape, body.Bone), new BodyVelocity3D());
}
```

## Drawing

A skinned mesh is bent on the GPU before the frame's passes, like that of a node ([skinning](animation.md)). Its shadow, its motion vectors, its outline and picking all see the pose, and it is culled by the bounds of the pose.

- Each skinned entity has vertices of its own, so it is not batched with others that look alike.
- Palettes are built on the job workers. A character whose pose did not change for two frames is not skinned again.
- Without a living skeleton, a mesh stays as it was last bent.

## In scene files

All of it can be in a [scene of entities](../assets/entity-scenes.md). The `Rig` is a resource like others; bone names are text. `mfe scene upgrade` turns `Skeleton3D`, skinned `MeshInstance3D`s and `BoneAttachment3D` into these components.
A `TwoBoneIk3D` on bones becomes a `BoneIk`. An `AnimationPlayer` becomes an `Animator` on the entity of its parent node, and the nodes its clips move become targets. Its `Autoplay` is the `Clip`, and several libraries go into one. A `ProceduralLocomotion3D` becomes a `Walker` on its body, with `WalkerJoint`s when it has joints instead of a skeleton, and falls when it has a `Simulator`. A `PhysicalBoneSimulator3D` becomes a `Ragdoll` on the skeleton, and each `PhysicalBone3D` a body with a `RagdollBone`. Tracks that an animator does not play, and `BlendTimes`, are reported.

## Tests

`SkeletonEntityTests.cs` (poses, attachments, 0 B with workers), `EntityMeshesTests.ASkinnedMeshIsBoundedByItsPose`, and the render tests `EntityLightingTests` with `skinned-crowd`: the picture, the motion TAA follows and the
allocations of twelve characters, compared with the nodes'. `BoneIkTests.cs` does the same for a leg and `TwoBoneIk3D`, and `AnimatorTests.cs` compares each bone with an `AnimationPlayer`'s over seven seconds of starts, crossfades and ends; the benchmark `EntityPoses10k` is `SkeletonPoses10k` with entities.
`EntityRagdollTests.cs` has an arm of nodes and the same converted fall side by side, limp and driven: no bone is more than 2 mm apart in 90 frames. It also has partial falls, holds, limbs that come off, and 0 B.
`WalkerTests.cs` has a node and an entity walk, run and turn over a kerb side by side for 700 frames, as a skeleton and as a robot: no joint is more than 1 mm apart. `LocomotionCrowdBenchmarks.EntityFrame1k` is `Frame1k` with entities.
`WalkerFallTests.cs` has hits, falls to the front and the back and getting up, with the checks of the node's `ProceduralReactionTests`: no visible pop, both feet planted at the end, 0 B.

## Known limits

- A goal on a `BoneAttachment` is where the bone was a frame ago.
- An animator plays one clip, or two during a crossfade; there are no layers and no blend trees, as in an `AnimationPlayer`.
