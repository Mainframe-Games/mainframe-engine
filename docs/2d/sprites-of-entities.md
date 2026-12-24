# Sprites of entities

## Purpose

2D games of systems: pictures, their order, frame animations, drawings, particles, text, lights and the camera without nodes. An entity with a `Sprite` and a `LocalTransform2D` is drawn on the canvas, in pixels with Y down.
([ADR 0362](../../memory/decisions/0362-sprites-and-the-2d-camera-of-entities.md), [ADR 0363](../../memory/decisions/0363-drawings-labels-and-lights-on-the-canvas.md); the rules are the ones of the [2D canvas](canvas.md))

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
| `Drawing` | a `CanvasDrawing`: shapes, textures and text drawn by code |
| `TextLabel` | text, with a `LabelStyle` |
| `TileLayer` | a [tile map](tile-maps.md#entities) |
| `ParticleEmitter2D` | particles, with a `ParticleEffect2D` |
| `SpriteGroup` | [one picture](#groups) of an entity and all below it, or cut to its shape |
| `CanvasBone`, `CanvasSkin` | [bones](#bones), and a drawing that bends with them |
| `SpineFigure` | a [Spine skeleton](spine-of-entities.md#on-the-2d-canvas) |
| `CanvasLight` | a light |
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

## Drawings

A `CanvasDrawing` has the `Draw…` methods that a node has in `OnDraw`. Call them on a new one and give it to as many entities as show it:

```csharp
var dot = new CanvasDrawing();
dot.DrawCircle(Vector2.Zero, 6f, Colors.Gold, antialiased: true);
world.Spawn(place, new Drawing(ResourceHandle.Of(dot)));
```

A drawing that changes or is to be in a scene file is a class, whose exported properties the file holds. `OnDraw` runs when it is first shown and after `QueueRedraw`:

```csharp
public sealed class Gauge : CanvasDrawing
{
    [Export] public float Filled { get; set; } = 1f;

    protected override void OnDraw() => DrawRect(new Rect2(0, 0, 40f * Filled, 4), Colors.Lime);
}
```

This is also the way to bring over a node with an `OnDraw`: the method stays as it is. `PolygonDrawing` is the one of a `Polygon2D`. `Drawing.Color` tints and fades a drawing without drawing it again.

## Groups

([ADR 0398](../../memory/decisions/0398-the-smaller-nodes-as-entities.md)) A `SpriteGroup` draws its entity and all that is below it into one picture, and that onto the canvas. Fading the group does not show where its parts overlap:

```csharp
var ghost = world.Spawn(place, default(GlobalTransform2D), new SpriteGroup { Color = new Color(1f, 1f, 1f, 0.4f) });
world.Spawn(new LocalTransform2D(hat), default(GlobalTransform2D), new Parent(ghost), new Sprite(sheet) { Region = s_hat });
```

- **Cut to a shape.** With `new SpriteGroup(clips: true)`, what is below the entity shows only where the entity's own sprite or drawing is: a health bar in a rounded frame, a view through a window.
- **Order.** The picture is where the `DrawOrder` of the group says. The orders of the parts count among themselves.
- **`Visible = false`** hides all that is below it, which is otherwise each entity's own matter.
- Each group is a picture of the size of the window and a pass. A group in a group is parts of the outer one, and 255 are drawn at once.

## Bones

A polygon bends with bones, which are entities. A bone names its skeleton, its number and where it is when nothing is bent; the polygon has a weight per bone and point:

```csharp
var arm = new PolygonDrawing { Texture = sleeve, Polygon = outline, UV = outline, BoneWeights = [upper, lower] };
var skeleton = world.Spawn(place, default(GlobalTransform2D));
var shoulder = world.Spawn(LocalTransform2D.Identity, default(GlobalTransform2D), new Parent(skeleton), new CanvasBone(skeleton, 0, Transform2D.Identity));
var elbow = world.Spawn(new LocalTransform2D(at), default(GlobalTransform2D), new Parent(shoulder), new CanvasBone(skeleton, 1, Transform2D.FromTrs(at, 0f, Vector2.One)));
world.Spawn(place, default(GlobalTransform2D), new Drawing(ResourceHandle.Of<CanvasDrawing>(arm)), new CanvasSkin(skeleton));
```

- Any entity with a place can be a bone, so a soft body is a polygon whose bones are the `Body2D`s themselves. Nodes needed a `RemoteTransform2D` for that.
- Many entities can share a drawing, each with a skeleton of its own.
- As on a `Polygon2D`, the four heaviest weights of a point count, and they are made to sum to one. `PolygonSkin` has that for both.
- For characters drawn in Spine there is the [`SpineFigure`](spine-of-entities.md#on-the-2d-canvas).

## Text

A [`TextLabel`](../ui/labels-of-entities.md) at an entity with a `LocalTransform2D` is on the canvas, in pixels. Its `LabelStyle` can have a shadow there. `Offset` has Y down, and what is only for the 3D world (billboards, depth, exposure) is not used.

## Particles

([ADR 0365](../../memory/decisions/0365-particles-on-the-canvas-of-entities.md)) A `ParticleEffect2D` has the settings of a [`GpuParticles2D`](canvas.md#particles), for any number of entities:

```csharp
var sparks = ResourceHandle.Of(new ParticleEffect2D { Texture = dot, ProcessMaterial = material, Amount = 40, OneShot = true, Explosiveness = 1f });
var burst = world.Spawn(new LocalTransform2D(at), new ParticleEmitter2D(sparks));
```

`Emitting`, `Restart()`, `LiveCount`, `Finished`, `Seed` and what happens on a despawn are as [in 3D](../rendering/particles-3d.md#emitters-as-entities). `Color` tints and fades all of its particles.
On the GPU, which is the default, the particles are drawn while the effect's `VisibilityRect` is on the screen. On the CPU they are culled by where they are, and `SceneTree.GetParticles` reads them.

## Lights

`CanvasLight` adds the picture of its texture to what is under it, takes it away or mixes it in. It lights one `Layer`, there what shares a bit with its `LightMask` and has a `Z` in its range, nodes too. 32 are drawn in a frame, with at most 8 different textures.

## The look of the canvas

`SceneEnvironment.Canvas` is a `CanvasProfile`: `Modulate` tints layer 0 before the lights, for night, and the rest is the post-processing of a `CanvasEnvironment`, up to `MaxLayer`. A scene file has it with its environment.

```csharp
world.SetResource(new SceneEnvironment { Canvas = new CanvasProfile { Modulate = new Color(0.4f, 0.45f, 0.7f), GlowIntensity = 0.5f } });
```

## Camera

`CameraView2D` has what `Camera2D` has: zoom, offset, limits, smoothing, margins to move in. Give it to the player, or to an entity of its own that a system moves. The one with the highest `Priority` that is `Enabled` is seen, and a
change of camera is a cut. A `Camera2D` in the tree goes before all of them.
Without a camera for 3D, the 3D world is seen through it too, as through a `Camera2D`: along +Z, one unit as large as a pixel, with Y down.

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
draw for each sprite. Drawings and labels keep their vertices and are copied; only a new text is laid out again. `CameraScroll2D` and `SpriteClock` have the maths of camera and animation, for nodes and entities.

`SpriteBenchmarks`: a frame of 10,000 moving sprites sorted by height, as entities and as nodes, and of 100,000 with a tenth on the screen. All allocate nothing.

## Tests

`SpriteTests.cs`: the vertices of the node, the order with parts and among nodes, layers, culling, batches, 20,000 on the workers, cameras and animations step by step beside the node's, `CanvasView`, a scene file, 0 B.
`CanvasDrawingTests.cs`: drawings, polygons, labels and lights against the nodes, when `OnDraw` runs, the look, a scene file, 0 B.
`ParticleEmitter2DTests.cs`: particles and quads of the node, order, one-shot effects, workers, a scene file, 0 B.
`SpriteGroupTests.cs`: groups and clips against the node's, order, groups in groups, hidden and empty ones, 0 B. `CanvasBonesTests.cs`: bent polygons against the node's, shared drawings, 0 B.
`NodeSceneConverterTests` has the converter, and `EntityLightingTests.AConvertedCanvasLooksTheSame` compares pictures with the nodes'.

## Known limits

- Colour, visibility, z and material are an entity's own. It does not take them from its `Parent`, as a node does; the converter works them out.
- Only the canvas of the tree's root viewport shows entities. A layer does not follow the camera at its own pace.
- Several labels, drawings or lights need an entity each. An entity with a tile map, a sprite, a drawing, an emitter and a label shows them in that order.
- `CanvasProfile.Modulate` is for layer 0 only.
- An emitter is sorted as a whole, by where its entity is.
