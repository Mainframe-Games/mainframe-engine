# Characters of entities

## Purpose

A character without nodes is an entity with a [`Skeleton`](#a-skeleton), and entities for its meshes and what it carries.
([ADR 0355](../../memory/decisions/0355-skeletons-of-entities.md); [the ECS](../engine/ecs.md))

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

## Drawing

A skinned mesh is bent on the GPU before the frame's passes, like that of a node ([skinning](animation.md)). Its shadow, its motion vectors, its outline and picking all see the pose, and it is culled by the bounds of the pose.

- Each skinned entity has vertices of its own, so it is not batched with others that look alike.
- Palettes are built on the job workers. A character whose pose did not change for two frames is not skinned again.
- Without a living skeleton, a mesh stays as it was last bent.

## In scene files

All of it can be in a [scene of entities](../assets/entity-scenes.md). The `Rig` is a resource like others; bone names are text. `mfe scene upgrade` turns `Skeleton3D`, skinned `MeshInstance3D`s and `BoneAttachment3D` into these components.

## Tests

`SkeletonEntityTests.cs` (poses, attachments, 0 B with workers), `EntityMeshesTests.ASkinnedMeshIsBoundedByItsPose`, and the render tests `EntityLightingTests` with `skinned-crowd`: the picture, the motion TAA follows and the
allocations of twelve characters, compared with the nodes'.

## Known limits

- Clips, IK and procedural walking are still for nodes: only code moves the bones of an entity so far.
- A model file (`.glb`) does not load as entities yet.
