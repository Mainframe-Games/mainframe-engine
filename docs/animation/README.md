# Animation

Characters and objects animate through `AnimationPlayer`, which plays clips with transform, value, bezier, method,
audio and event tracks. Skinned meshes are pre-skinned on the GPU in a compute pass. Humanoid rigs share one canonical
set of bones, so clips, pose scripts and motion data work on any rig. Walking needs no clips at all:
a [`Walker`](entities.md#walking) plants feet, reacts to pushes and injuries, and can play matched motion from a database.

## Pages

| Page | What it covers |
|---|---|
| [Animation and skinning](animation.md) | Clips, `AnimationPlayer`, skeletons, skinning, humanoid rigs, pose scripts and the `mfe anim` tools, procedural locomotion, hit reactions and motion matching |
| [Characters of entities](entities.md) | `Rig`, `Skeleton`, `Skinned` and `BoneAttachment` components, poses in systems, clips with `Animator`, IK with `BoneIk`, walking without clips with `Walker` |

## Planned

Proposals for work that is not built yet, or that records how a shipped feature was designed.

- [Procedural character animation](../proposals/procedural-animation.md): the plan behind clip-free walking, reactions and motion matching
- [Animation graph](../proposals/animation-graph.md): state machines, blend spaces and layers
- [Animation authoring](../proposals/animation-authoring.md): how clips are made from pose scripts with `mfe`
- [2D skeletal animation](../proposals/skeleton-2d.md): engine-owned 2D rigs and clips

## Related

- [Physics joints and ragdolls](../physics/physics-joints.md): ragdolls and physically driven bones
- [Spine](../2d/spine.md): 2D skeletal animation with the Spine runtime
