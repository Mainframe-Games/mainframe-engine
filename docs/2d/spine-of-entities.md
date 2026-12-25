# Spine characters of entities

## Purpose

A Spine skeleton without a node, animated on all cores: in the 3D world, lit and with a shadow, or on the [2D canvas](#on-the-2d-canvas). An entity with a `SpineFigure` and a place shows it.
([ADR 0370](../../memory/decisions/0370-spine-figures-of-entities.md), [ADR 0398](../../memory/decisions/0398-the-smaller-nodes-as-entities.md); exports, vertices, shadows and billboards are those of [`SpineNode`](spine.md))

```csharp
var guard = ResourceHandle.Of(new SpineModel { Folder = "Assets/Models/Spine/Guard", Scale = 0.005f, Billboard = BillboardMode.FixedY });
world.Spawn(place, new SpineFigure(guard, "idle") { Blend = 0.2f });

[System]
private static void Move(ref SpineFigure figure, in BodyVelocity3D velocity)
{
    figure.Clip = velocity.Linear.LengthSquared() > 0.1f ? s_walk : s_idle; // another name starts that clip; the same one goes on
    figure.Flipped = velocity.Linear.X < 0f;
}

private static readonly StringName s_walk = "walk", s_idle = "idle";
```

`SpineModel` is what figures share: the folder of the export, how large it is, whether it faces the camera, its shadow. Change it, and every figure with it changes. The skeleton data and the atlas pages are in memory once for each folder,
until ten seconds or so after its last figure is gone.

## What it plays

`SpineFigure` works as an [`Animator`](../animation/entities.md#clips) does:

| | |
|---|---|
| `Clip`, `Blend` | What plays. Writing another name starts it, mixed in over `Blend` seconds |
| `Loops`, `Next` | Whether it starts over; what to go on with, in a loop, when it does not and has ended |
| `Speed`, `Paused` | A negative speed plays backwards, without events |
| `Play`, `Restart`, `Seek` | `Play` sets the above in one call. A clip at its end starts again with `Play` or `Restart` |
| `Position`, `Finished` | Where it is |
| `Skin`, `Color`, `Flipped`, `Visible` | How it looks. A hidden one plays on |

A `ClipEvent` comes for each event of the clip, such as a `footstep`, and a `ClipFinished` when one that does not loop has ended.

## More of Spine

The world resource `SpineFigures` has the skeleton and the animation state of an entity, for all that the component does not say:

```csharp
[System(Schedule.PostUpdate)]
private static void Aim(Entity entity, in Gunner gunner, Res<SpineFigures> figures)
{
    if (figures.Value.SkeletonOf(entity) is not { } skeleton)
        return; // spawned since the last frame
    skeleton.FindBone("gun").Pose.Rotation = gunner.Angle; // after the clips, before the vertices
}
```

`StateOf(entity)` plays clips on more tracks (`SetAnimation(1, "aim", true)`) and has the mix times. Track 0 belongs to the component. The listeners of a state are called on a job worker.

## On the 2D canvas

With a `LocalTransform2D` instead, the figure is on the canvas as a [`SpineSprite`](spine.md) is, among the [sprites](sprites-of-entities.md#what-is-in-front) and with their `DrawOrder` and `CanvasLook`. `Scale` is in pixels per unit of the skeleton:

```csharp
var hero = ResourceHandle.Of(new SpineModel { Folder = "Assets/Models/Spine/Hero", Scale = 0.5f });
world.Spawn(new LocalTransform2D(new Vector2(640, 500)), new SpineFigure(hero, "idle"));
```

A `SpineModel` can have a `SpineSkeletonDataResource` as its `Data` instead of a folder, with the atlas, the skeleton and the mix times that it names. `SpineFigures.PlaceOnCanvas(entity, "hand")` says where a bone is, for what is held in it.

## How it is drawn

Clips go on just before `Schedule.PostUpdate`. Once the transforms are final, each skeleton is posed and its vertices are made. Both run on the job workers, one skeleton independent of the other. `SpineRenderer` draws them as it does for a node, with the
`SpineAtlasTextures` that figures of one folder share. A view draws the figures in its frustum, the far ones first, as their edges blend.

## Tests

`SpineFigureTests.cs`: the vertices of the node over 100 frames, clips, mixes, skins, events, pausing, bones turned by a system, shared exports, 0 B a frame for 60 figures on the workers, a converted scene, and on the canvas the vertices of a `SpineSprite`. The render tests
`EntityLightingTests` with `spine-shadow`, `spine-shadow-omni`, `spine-shadow-spot` and `spine-billboard` compare the picture with the nodes', and `canvas-parts` has one on the canvas.

## Known limits

- Each figure is a draw per atlas page, and casts into every shadow map, as nodes do.
- An export is loaded when its first figure appears, on the main thread. Spawn a hidden one early to have it ready.
- On the canvas every slot is blended as usual: Spine's additive, multiply and screen slots are not drawn as such, as with a `SpineSprite`.
- A figure on the canvas goes on once a frame. What a `SpineSprite` does with `UpdateMode` is done with `Paused` and `Seek`.
