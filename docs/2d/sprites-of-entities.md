# Sprites of entities

## Purpose

2D games of systems: pictures, their order, frame animations and the camera without nodes. An entity with a `Sprite` and a `LocalTransform2D` is drawn on the canvas, in pixels with Y down.
([ADR 0362](../../memory/decisions/0362-sprites-and-the-2d-camera-of-entities.md); the rules are the ones of the [2D canvas](canvas.md))

```csharp
var sheet = ResourceHandle.Of(ResourceLoader.Load<Texture2D>("Assets/Tiles/props.png"));
world.Spawn(
    new LocalTransform2D(new Vector2(320, 180)),
    new Sprite(sheet) { Region = new Rect2(32, 0, 16, 16) },
    new DrawOrder { Sort = DepthSort.ByY });
```

| Component | What it has |
|---|---|
| `Sprite` | the texture and its region, offset, colour, mirroring, `Visible` |
| `DrawOrder` | `Layer`, `Z`, `Order` and `Sort`; without one all are 0 |
| `CanvasLook` | a material, the light mask, filter and repeat, where they are not the usual ones |
| `SpriteAnimator` | which animation of a `SpriteFrames` plays on the sprite |
| `CameraView2D` | the camera |

`Sprite.From(node)` and `CameraView2D.From(node)` take the settings of a node over, and `mfe scene upgrade` whole scenes.

## What is in front

Compared one after the other: `Layer`, `Z`, `Order`, and then the height for those that ask for it. What is equal in all of them is drawn in an order that stays the same from frame to frame but means nothing.

- **Layer 0** is the world that the camera shows. The others stay on the screen: from 1 on in front, below 0 behind.
- **`DepthSort.ByY`**: what is further down is in front, as in a game seen from above.
- **`DepthSort.WithParent`**: a part, such as a hat or a shadow, goes in front or behind other things together with its `Parent`. Its `Order` is among the parts, and below 0 it is behind the parent.

Nodes and entities on a layer share its z. Within one z the nodes come first.

## Animation

```csharp
[System]
private static void Animate(ref SpriteAnimator animator, ref Sprite sprite, in BodyVelocity2D velocity)
{
    animator.Animation = velocity.Linear.X == 0f ? s_idle : s_run;
    sprite.FlipH = velocity.Linear.X < 0f;
}
```

Another name starts that animation; the same one goes on. `Play` starts one again that is at its end, a negative `Speed` plays backwards, `Paused` holds it, and a write to `Frame` goes there. The engine sets the sprite's texture and region
from the [`SpriteFrames`](animated-sprites.md), once a frame, before `PostUpdate`. `SpriteAnimationFinished` and `SpriteAnimationLooped` are events.

## Camera

`CameraView2D` has what `Camera2D` has: zoom, offset, limits, smoothing, margins to move in. Give it to the player, or to an entity of its own that a system moves. The one with the highest `Priority` that is `Enabled` is seen, and a
change of camera is a cut. A `Camera2D` in the tree goes before all of them.

`CanvasView` is the world resource that says what is seen. It is from the frame before:

```csharp
[System]
private static void Aim(ref Turret turret, in GlobalTransform2D place, Res<InputState> input, Res<CanvasView> view) =>
    turret.Direction = view.Value.ToCanvas(input.Value.MousePosition) - place.Value.Origin;
```

`Seen` is the part of the world on the screen, for spawning just outside of it. `ScreenSize` is the size of the other layers.

## How it is drawn

`EntityCanvas` goes over the chunks on the workers once a frame, keeps what is on the screen, sorts it with a radix sort and has the workers write the vertices into the `CanvasFrame` that nodes use too. Sprites after each other with the
same texture, look and lights are one draw, so a sheet for all of a crowd is worth it. A `CanvasModulate` and the `PointLight2D`s of the tree work on them. A `ShaderMaterial` works as on a node, but one with a vertex function costs a
draw for each sprite. `CameraScroll2D` and `SpriteClock` have the maths of camera and animation, for nodes and entities.

`SpriteBenchmarks`: a frame of 10,000 moving sprites sorted by height, as entities and as nodes, and of 100,000 with a tenth on the screen. All allocate nothing.

## Tests

`SpriteTests.cs`: the vertices of the node, the order with parts and among nodes, layers, culling, batches, 20,000 on the workers, cameras and animations step by step beside the node's, `CanvasView`, a scene file, 0 B.
`NodeSceneConverterTests` has the converter, and `EntityLightingTests.AConvertedCanvasLooksTheSame` compares pictures with the nodes'.

## Known limits

- Colour, visibility, z and material are an entity's own. It does not take them from its `Parent`, as a node does; the converter works them out.
- Only the canvas of the tree's root viewport shows entities. No picture is clipped by another one, and a layer does not follow the camera at its own pace.
- Drawn shapes, tile maps, labels, particles and lights in 2D are still nodes.
