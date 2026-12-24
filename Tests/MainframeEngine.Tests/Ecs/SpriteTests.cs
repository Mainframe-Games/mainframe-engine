using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Scene;
using Silk.NET.Vulkan;

namespace MainframeEngine.Tests.Ecs;

/// <summary>Sprites, their animations and the 2D camera of entities (ADR 0362, docs/2d/sprites-of-entities.md), beside the nodes they stand in for.</summary>
public sealed class SpriteTests : IDisposable
{
    private readonly SceneTree _tree = new(new ServerRegistry());
    private readonly CanvasServer _server;
    private readonly Texture2D _texture = Texture2D.FromPixels(16, 8, new byte[16 * 8 * 4]);
    private Vector2 _size = new(400, 300);

    public SpriteTests()
    {
        _server = new CanvasServer(_tree, () => _size);
        _tree.Root.SetSize(_size); // as the engine does before the tree's tick
    }

    public void Dispose()
    {
        _server.Dispose();
        _tree.Shutdown();
    }

    private void Step(float delta = 1f / 60f)
    {
        var time = new GameTime { DeltaTime = delta };
        _tree.Tick(time);
        _server.Process(time);
    }

    // The colour's red says which sprite it is, as the vertices have nothing else of it.
    private Entity Add(int number, Vector2 at, DrawOrder order = default, Entity parent = default)
    {
        var sprite = new Sprite(ResourceHandle.Of(_texture)) { Color = new Color(number / 255f, 0f, 0f) };
        var entity = _tree.World.Spawn(new LocalTransform2D(at), default(GlobalTransform2D), sprite, order);
        if (!parent.IsNull)
            _tree.World.Add(entity, new Parent(parent));
        return entity;
    }

    private int[] Drawn()
    {
        Step();
        var numbers = new List<int>();
        foreach (var batch in _server.Frame.Batches)
        {
            for (var i = 0; i < batch.IndexCount; i += 6)
                numbers.Add((int)MathF.Round(_server.Frame.Vertices[(int)_server.Frame.Indices[batch.FirstIndex + i]].Color.X * 255f));
        }

        return [.. numbers];
    }

    [Fact]
    public void ASpriteHasTheVerticesOfTheNode()
    {
        var node = new Sprite2D
        {
            Texture = _texture,
            Position = new Vector2(100, 80),
            RotationDegrees = 30f,
            Scale = new Vector2(2f, -3f),
            Offset = new Vector2(4, 5),
            Hframes = 4,
            Vframes = 2,
            Frame = 6,
            FlipH = true,
            Modulate = new Vector4(0.5f, 1f, 1f, 1f),
            SelfModulate = new Vector4(1f, 0.25f, 1f, 0.5f),
        };
        _tree.ChangeScene(node);
        Step();
        var expected = _server.Frame.Vertices.ToArray();
        var indices = _server.Frame.Indices.ToArray();
        Assert.Equal(4, expected.Length);
        node.Visible = false;

        var entity = _tree.World.Spawn(new LocalTransform2D(node.Position, node.Rotation, node.Scale), Sprite.From(node) with { Visible = true });
        Step();
        Assert.Equal(indices, _server.Frame.Indices.ToArray());
        var actual = _server.Frame.Vertices;
        Assert.Equal(4, actual.Length);
        for (var i = 0; i < 4; i++)
        {
            Assert.True(Vector2.Distance(expected[i].Position, actual[i].Position) < 1e-3f, $"{expected[i].Position} {actual[i].Position}");
            Assert.True(Vector2.Distance(expected[i].Uv, actual[i].Uv) < 1e-6f, $"{expected[i].Uv} {actual[i].Uv}");
            Assert.True(Vector4.Distance(expected[i].Color, actual[i].Color) < 1e-6f);
        }

        _tree.World.Get<Sprite>(entity).Visible = false;
        Step();
        Assert.Equal(0, _server.Frame.VertexCount);
    }

    [Fact]
    public void ASpriteIsInTheMiddleOfItsEntityAndFlippingItKeepsItsPlace()
    {
        var entity = _tree.World.Spawn(new LocalTransform2D(new Vector2(100, 80)), new Sprite(ResourceHandle.Of(_texture)) { Region = new Rect2(4, 0, 8, 4) });
        (Vector2 Low, Vector2 High, Vector2 UvAtLow) Quad()
        {
            Step();
            var quad = _server.Frame.Vertices.ToArray();
            Assert.Equal(4, quad.Length);
            var low = quad.MinBy(v => v.Position.X + v.Position.Y);
            return (low.Position, quad.MaxBy(v => v.Position.X + v.Position.Y).Position, low.Uv);
        }

        Assert.Equal((new Vector2(96, 78), new Vector2(104, 82), new Vector2(0.25f, 0f)), Quad());
        _tree.World.Get<Sprite>(entity).FlipH = true;
        Assert.Equal((new Vector2(96, 78), new Vector2(104, 82), new Vector2(0.75f, 0f)), Quad());
        _tree.World.Get<Sprite>(entity).FlipV = true;
        Assert.Equal((new Vector2(96, 78), new Vector2(104, 82), new Vector2(0.75f, 0.5f)), Quad());
        _tree.World.Set(entity, new Sprite(ResourceHandle.Of(_texture)) { Centered = false, Offset = new Vector2(3, 4) });
        _tree.World.Get<LocalTransform2D>(entity).Scale = new Vector2(2f);
        Assert.Equal((new Vector2(106, 88), new Vector2(138, 104), Vector2.Zero), Quad());
    }

    [Fact]
    public void LayerThenZThenOrderSayWhatIsInFront()
    {
        Add(1, new Vector2(10, 10), new DrawOrder(5));
        Add(2, new Vector2(10, 10), new DrawOrder { Layer = 1, Z = -5 });
        Add(3, new Vector2(10, 10), new DrawOrder { Order = 2 });
        Add(4, new Vector2(10, 10), new DrawOrder { Order = -1 });
        Add(5, new Vector2(10, 10), new DrawOrder(-300));
        Add(6, new Vector2(10, 10), new DrawOrder { Layer = -1, Z = 100 });
        Add(7, new Vector2(10, 10));
        Assert.Equal([6, 5, 4, 7, 3, 1, 2], Drawn());
    }

    [Fact]
    public void ByHeightWhatIsLowerIsInFrontWithItsParts()
    {
        var byY = new DrawOrder { Sort = DepthSort.ByY };
        var low = Add(1, new Vector2(10, 100), byY);
        Add(2, new Vector2(10, -4), byY);
        var middle = Add(3, new Vector2(10, 50), byY);
        Add(4, new Vector2(0, -40), new DrawOrder { Sort = DepthSort.WithParent }, low); // a hat
        var shadow = Add(5, new Vector2(0, 90), new DrawOrder { Sort = DepthSort.WithParent, Order = -1 }, middle);
        Add(6, new Vector2(0, 0), new DrawOrder { Sort = DepthSort.WithParent, Order = 1 }, low);
        Add(7, new Vector2(0, 0), new DrawOrder { Sort = DepthSort.WithParent, Order = -2 }, shadow); // a part of a part
        Assert.Equal([2, 7, 5, 3, 1, 4, 6], Drawn());

        _tree.World.Get<LocalTransform2D>(middle).Translation.Y = 101;
        Assert.Equal([2, 1, 4, 6, 7, 5, 3], Drawn());
    }

    [Fact]
    public void NodesAndSpritesShareLayersAndZ()
    {
        var root = new Node2D();
        foreach (var (red, z) in new[] { (10, -1), (11, 0), (12, 1) })
            root.AddChild(new Sprite2D { Texture = _texture, Position = new Vector2(20, 20), ZIndex = z, Modulate = new Vector4(red / 255f, 0f, 0f, 1f) });
        var hud = new CanvasLayer { Layer = 1 };
        hud.AddChild(new Sprite2D { Texture = _texture, Position = new Vector2(20, 20), Modulate = new Vector4(13 / 255f, 0f, 0f, 1f) });
        root.AddChild(hud);
        _tree.ChangeScene(root);
        Add(1, new Vector2(20, 20), new DrawOrder(-1));
        Add(2, new Vector2(20, 20));
        Add(3, new Vector2(20, 20), new DrawOrder(2));
        Add(4, new Vector2(20, 20), new DrawOrder { Layer = 1 });
        Add(5, new Vector2(20, 20), new DrawOrder { Layer = 2 });
        Assert.Equal([10, 1, 11, 2, 12, 3, 13, 4, 5], Drawn());
    }

    [Fact]
    public void OnlyWhatIsSeenIsDrawnAndLayersStayOnTheScreen()
    {
        Add(1, new Vector2(1000, 1000));
        Add(2, new Vector2(20, 20));
        Add(3, new Vector2(20, 20), new DrawOrder { Layer = 1 });
        _tree.World.Get<Sprite>(Add(4, new Vector2(20, 20))).Color.A = 0f;
        Assert.Equal([2, 3], Drawn());

        _tree.World.Spawn(new LocalTransform2D(new Vector2(1000, 1000)), new CameraView2D());
        Assert.Equal([1, 3], Drawn());
        var middle = (_server.Frame.Vertices[0].Position + _server.Frame.Vertices[2].Position) / 2f;
        Assert.Equal(_size / 2f, middle);
    }

    [Fact]
    public void WhatLooksTheSameIsOneDraw()
    {
        var other = Texture2D.FromPixels(4, 4, new byte[64]);
        var glow = new CanvasItemMaterial { BlendMode = CanvasBlendMode.Add };
        for (var i = 0; i < 50; i++)
            Add(i, new Vector2(20 + i, 20), new DrawOrder(i));
        _tree.World.Get<Sprite>(Add(50, new Vector2(20, 20), new DrawOrder(50))).Texture = ResourceHandle.Of(other);
        _tree.World.Add(Add(51, new Vector2(20, 20), new DrawOrder(51)), new CanvasLook { Material = ResourceHandle.Of<Material>(glow), Filter = CanvasTextureFilter.Nearest });
        Step();
        var batches = _server.Frame.Batches;
        Assert.Equal([300, 6, 6], batches.Select(batch => batch.IndexCount));
        Assert.Equal([_texture, other, _texture], batches.Select(batch => batch.Texture));
        Assert.Equal((CanvasBlendMode.Add, CanvasSampler.NearestClamp), (batches[2].Blend, batches[2].Sampler));
    }

    [Fact]
    public void ManySpritesAreSortedAndWrittenOnTheWorkers()
    {
        const int count = 20_000;
        _size = new Vector2(4000, 4000);
        var random = new Random(3);
        for (var i = 0; i < count; i++)
            Add(i % 200, new Vector2(random.Next(4000), random.Next(4000)), new DrawOrder(random.Next(-2, 3)) { Sort = DepthSort.ByY });
        Step();
        var vertices = _server.Frame.Vertices;
        Assert.Equal(count * 4, vertices.Length);
        var drops = 0;
        for (var i = 4; i < vertices.Length; i += 4)
            drops += vertices[i].Position.Y < vertices[i - 4].Position.Y ? 1 : 0;
        Assert.Equal(4, drops); // between the five of z

        var bytes = AllocationGate.SmallestWindow(() => Step());
        Assert.Equal(0, bytes);
    }

    // The camera

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void TheViewIsTheOneOfACamera2D(int settings)
    {
        var node = settings switch
        {
            0 => new Camera2D { Zoom = new Vector2(2f), Offset = new Vector2(3, 4) },
            1 => new Camera2D { PositionSmoothingEnabled = true, PositionSmoothingSpeed = 6f, LimitLeft = -50, LimitBottom = 220, LimitSmoothed = true },
            2 => new Camera2D { DragHorizontalEnabled = true, DragVerticalEnabled = true, DragLeftMargin = 0.4f, DragBottomMargin = 0.1f, LimitRight = 900 },
            // A node without position smoothing also turns on whenever it is moved, so more than once a frame.
            _ => new Camera2D { PositionSmoothingEnabled = true, IgnoreRotation = false, RotationSmoothingEnabled = true, RotationSmoothingSpeed = 3f, AnchorMode = Camera2DAnchorMode.FixedTopLeft },
        };
        using var other = new SceneTreeWithCanvas(_size);
        _tree.ChangeScene(node);
        var camera = other.Tree.World.Spawn(new LocalTransform2D(Vector2.Zero), CameraView2D.From(node));
        other.Step(); // the node started when it entered the tree
        for (var frame = 0; frame < 30; frame++)
        {
            var at = new Vector2(frame * 40f, MathF.Sin(frame) * 200f);
            (node.Position, node.Rotation) = (at, frame * 0.1f);
            other.Tree.World.Set(camera, new LocalTransform2D(at, frame * 0.1f, Vector2.One));
            Step();
            other.Step();
            var (expected, actual) = (_tree.Root.CanvasTransform, other.Tree.Root.CanvasTransform);
            Assert.True(Vector2.Distance(expected.X, actual.X) + Vector2.Distance(expected.Y, actual.Y) < 1e-4f && Vector2.Distance(expected.Origin, actual.Origin) < 0.05f,
                $"frame {frame}: {expected} {actual}");

            // A 3D world without a 3D camera is seen from there too.
            var extent = new Extent2D((uint)_size.X, (uint)_size.Y);
            var (seen, seenByEntity) = (RenderServer.GetRenderCamera(_tree.Root, extent)!, RenderServer.GetRenderCamera(other.Tree.Root, extent)!);
            Assert.Equal(seen.ProjectionMatrix, seenByEntity.ProjectionMatrix);
            Assert.True(Vector3.Distance(seen.Position, seenByEntity.Position) < 0.05f, $"frame {frame}: {seen.Position} {seenByEntity.Position}");
        }
    }

    // Where a place on the canvas is in the window.
    private Vector2 Seen(Vector2 at)
    {
        var seen = _tree.Root.CanvasTransform.TransformPoint(at);
        return new Vector2(MathF.Round(seen.X, 2), MathF.Round(seen.Y, 2));
    }

    [Fact]
    public void TheCameraIsInTheMiddleAndItsZoomAndOffsetMoveWhatIsAroundIt()
    {
        var world = _tree.World;
        var camera = world.Spawn(new LocalTransform2D(new Vector2(100, 50)), new CameraView2D());
        Step();
        Assert.Equal((_size / 2f, _size / 2f + new Vector2(10, 0)), (Seen(new Vector2(100, 50)), Seen(new Vector2(110, 50))));
        world.Get<CameraView2D>(camera).Zoom = new Vector2(2f);
        Step();
        Assert.Equal((_size / 2f, _size / 2f + new Vector2(20, 0)), (Seen(new Vector2(100, 50)), Seen(new Vector2(110, 50))));
        world.Get<CameraView2D>(camera).Offset = new Vector2(5, 0);
        Step();
        Assert.Equal(_size / 2f - new Vector2(10, 0), Seen(new Vector2(100, 50)));
        world.Set(camera, new CameraView2D { AnchorMode = Camera2DAnchorMode.FixedTopLeft });
        Step();
        Assert.Equal(Vector2.Zero, Seen(new Vector2(100, 50)));
    }

    [Fact]
    public void TheViewStopsAtTheLimitsAndIsInTheMiddleOfTooSmallOnes()
    {
        var world = _tree.World;
        var camera = world.Spawn(new LocalTransform2D(), new CameraView2D { LimitMin = Vector2.Zero, LimitMax = new Vector2(1000, 200) });
        Step();
        Assert.Equal(new Vector2(0, 50), Seen(Vector2.Zero)); // 200 high, in the middle of 300
        world.Get<LocalTransform2D>(camera).Translation.X = 5000;
        Step();
        Assert.Equal(new Vector2(400, 50), Seen(new Vector2(1000, 0)));
        world.Get<CameraView2D>(camera).Offset = new Vector2(7, 0); // a shake goes over them
        Step();
        Assert.Equal(new Vector2(393, 50), Seen(new Vector2(1000, 0)));
    }

    [Fact]
    public void SmoothingGoesAPartOfTheWayInAFrameAndMarginsLetTheEntityMove()
    {
        var world = _tree.World;
        var camera = world.Spawn(new LocalTransform2D(), new CameraView2D { Smoothing = 8f });
        Step(0.05f);
        world.Get<LocalTransform2D>(camera).Translation.X = 100;
        Step(0.05f); // 8 * 0.05 of the way
        Assert.Equal(_size / 2f, Seen(new Vector2(40, 0)));
        Step(0.05f);
        Assert.Equal(_size / 2f, Seen(new Vector2(64, 0)));

        world.Set(camera, new CameraView2D { DragHorizontal = true, DragMin = new Vector2(0.5f), DragMax = new Vector2(0.25f) });
        foreach (var (at, middle) in new[] { (0f, 100f), (160f, 110f), (120f, 110f), (10f, 110f), (0f, 100f) }) // 100 to the left, 50 to the right
        {
            world.Get<LocalTransform2D>(camera).Translation.X = at;
            Step();
            Assert.Equal(_size / 2f, Seen(new Vector2(middle, 0)));
        }
    }

    [Fact]
    public void TheHighestPriorityIsSeenAndWithoutACameraTheCanvasIsWhereItWas()
    {
        var world = _tree.World;
        var first = world.Spawn(new LocalTransform2D(new Vector2(500, 0)), new CameraView2D());
        Step();
        Assert.Equal(_size / 2f, _tree.Root.CanvasTransform.TransformPoint(new Vector2(500, 0)));
        var second = world.Spawn(new LocalTransform2D(new Vector2(-70, 0)), new CameraView2D { Priority = 1, Smoothing = 1f });
        Step();
        Assert.Equal(_size / 2f, _tree.Root.CanvasTransform.TransformPoint(new Vector2(-70, 0))); // a cut
        world.Get<CameraView2D>(second).Enabled = false;
        world.Despawn(first);
        Step();
        Assert.Equal(Transform2D.Identity, _tree.Root.CanvasTransform);
        Assert.Null(RenderServer.GetRenderCamera(_tree.Root, new Extent2D(200, 100)));
    }

    [Fact]
    public void CanvasViewGoesFromTheWindowToTheCanvas()
    {
        Assert.Equal(new Vector2(3, 4), _tree.World.Resource<CanvasView>().ToCanvas(new Vector2(3, 4))); // before the first frame
        _tree.World.Spawn(new LocalTransform2D(new Vector2(500, 100)), new CameraView2D { Zoom = new Vector2(2f) });
        Step();
        Step();
        var view = _tree.World.Resource<CanvasView>();
        Assert.Equal(_size, view.ScreenSize);
        Assert.Equal(new Vector2(500, 100), view.ToCanvas(_size / 2f));
        Assert.Equal(new Rect2(400, 25, 200, 150), view.Seen);
        Assert.Equal(_size / 2f, view.ToWindow.TransformPoint(new Vector2(500, 100)));
    }

    // Animations

    private SpriteFrames Frames()
    {
        var frames = new SpriteFrames();
        var grid = SpriteSheetGrid.FromCounts(new Vector2I(16, 8), 4, 2);
        var run = frames.AddAnimation("run");
        run.Speed = 10f;
        run.AddFrames(_texture, grid, [new(0, 0), new(1, 0), new(2, 0), new(3, 0)]);
        run.Frames = [.. run.Frames.Select((frame, i) => frame with { Duration = 1f + i * 0.5f })];
        var jump = frames.AddAnimation("jump");
        jump.Speed = 10f;
        jump.Loop = false;
        jump.AddFrames(_texture, grid, [new(0, 1), new(1, 1), new(2, 1)]);
        return frames;
    }

    [Theory]
    [InlineData("run", 1f)]
    [InlineData("run", -2f)]
    [InlineData("jump", 1f)]
    [InlineData("jump", -0.5f)]
    public void AnAnimationKeepsTimeWithTheNode(string animation, float speed)
    {
        var frames = Frames();
        var node = new AnimatedSprite2D { SpriteFrames = frames };
        _tree.Root.AddChild(node);
        node.Play(animation, speed, fromEnd: speed < 0f);
        var (looped, finished) = (0, 0);
        node.AnimationLooped += () => looped++;
        node.AnimationFinished += () => finished++;
        var world = _tree.World;
        var entity = world.Spawn(new LocalTransform2D(), new Sprite(), new SpriteAnimator(ResourceHandle.Of(frames), animation) { Speed = speed });
        var loops = world.ReadEvents<SpriteAnimationLooped>();
        var ends = world.ReadEvents<SpriteAnimationFinished>();
        var random = new Random(5);
        for (var i = 0; i < 60; i++)
        {
            Step(i == 30 ? 0.24f : random.NextSingle() * 0.08f);
            var animator = world.Read<SpriteAnimator>(entity);
            Assert.Equal(node.Frame, animator.Frame);
            Assert.Equal(node.FrameProgress, animator.Progress, 4);
            Assert.Equal(node.IsPlaying(), !animator.Finished);
            var sprite = world.Read<Sprite>(entity);
            frames.GetAnimation(animation)!.TryGetFrame(node.Frame, out _, out var region);
            Assert.Equal((_texture, region), (sprite.Texture.Value, sprite.Region));
            foreach (var one in loops.Read())
            {
                Assert.Equal((entity, (StringName)animation), (one.Entity, one.Animation));
                looped--;
            }

            foreach (var one in ends.Read())
                finished--;
        }

        Assert.Equal((0, 0), (looped, finished));
    }

    private (int Frame, float Progress) Playing(Entity entity)
    {
        var animator = _tree.World.Read<SpriteAnimator>(entity);
        return (animator.Frame, MathF.Round(animator.Progress, 3));
    }

    private Entity Play(string animation, float speed = 1f) =>
        _tree.World.Spawn(new LocalTransform2D(), new Sprite(), new SpriteAnimator(ResourceHandle.Of(Frames()), animation) { Speed = speed });

    [Fact]
    public void FramesLastAsLongAsTheySayAndALongTickGoesOverSeveral()
    {
        var run = Play("run"); // 10 a second, that last 1, 1.5, 2 and 2.5 of it
        var loops = _tree.World.ReadEvents<SpriteAnimationLooped>();
        var shown = new int[4];
        for (var i = 0; i < 700; i++)
        {
            Step(0.01f);
            shown[Playing(run).Frame]++;
        }

        int[] expected = [100, 150, 200, 250];
        for (var i = 0; i < 4; i++)
            Assert.InRange(shown[i], expected[i] - 10, expected[i] + 10);
        Assert.InRange(loops.Read().Length, 9, 10);

        var jump = Play("jump", 5f);
        Step(0.05f);
        Assert.Equal((2, 0.5f), Playing(jump));
        _tree.World.Get<SpriteAnimator>(jump).Speed = 0f;
        Step(0.05f);
        Assert.Equal((2, 0.5f), Playing(jump));
    }

    [Fact]
    public void OneThatDoesNotLoopStaysOnItsLastFrameAndBackwardsOnItsFirst()
    {
        var jump = Play("jump");
        var back = Play("jump", -1f);
        var ends = _tree.World.ReadEvents<SpriteAnimationFinished>();
        Step(0.05f);
        Assert.Equal(((0, 0.5f), (2, 0.5f)), (Playing(jump), Playing(back)));
        Assert.Equal(new Rect2(8, 4, 4, 4), _tree.World.Read<Sprite>(back).Region);
        for (var i = 0; i < 10; i++)
            Step(0.05f);
        Assert.Equal(((2, 1f), (0, 0f)), (Playing(jump), Playing(back)));
        Assert.Equal(2, ends.Read().Length); // once each
        Assert.True(_tree.World.Read<SpriteAnimator>(jump).Finished && _tree.World.Read<SpriteAnimator>(back).Finished);
    }

    [Fact]
    public void AFrameThatASystemSetsStartsThereAndOnesThatAreNotThereAreNotShown()
    {
        var world = _tree.World;
        var run = Play("run");
        Step(0.05f);
        world.Get<SpriteAnimator>(run).Frame = 9; // the last
        Step(0f);
        Assert.Equal((3, 0f), Playing(run));
        (world.Get<SpriteAnimator>(run).Frame, world.Get<SpriteAnimator>(run).Speed) = (2, -1f);
        Step(0.05f);
        Assert.Equal((2, 0.75f), Playing(run)); // from its end

        var none = Play("nope");
        Step(1f);
        Assert.Equal(new Sprite(), world.Read<Sprite>(none));
        world.Get<SpriteAnimator>(none).Play("jump");
        Step(0.05f);
        Assert.Equal((0, 0.5f), Playing(none));
    }

    [Fact]
    public void AnotherNameStartsPlayStartsAgainAndAPausedOneShowsItsFrame()
    {
        var world = _tree.World;
        var entity = world.Spawn(new LocalTransform2D(), new Sprite(), new SpriteAnimator(ResourceHandle.Of(Frames()), "jump"));
        for (var i = 0; i < 5; i++)
            Step(0.1f);
        Assert.True(world.Read<SpriteAnimator>(entity) is { Finished: true, Frame: 2 });

        world.Get<SpriteAnimator>(entity).Animation = "run";
        Step(0.05f);
        Assert.True(world.Read<SpriteAnimator>(entity) is { Finished: false, Frame: 0, Progress: > 0.4f });
        world.Get<SpriteAnimator>(entity).Play("run"); // goes on
        Step(0f);
        Assert.True(world.Read<SpriteAnimator>(entity).Progress > 0.4f);
        world.Get<SpriteAnimator>(entity).Play("jump");
        for (var i = 0; i < 5; i++)
            Step(0.1f);
        world.Get<SpriteAnimator>(entity).Play("jump"); // from its end
        Step(0f);
        Assert.True(world.Read<SpriteAnimator>(entity) is { Finished: false, Frame: 0 });

        ref var animator = ref world.Get<SpriteAnimator>(entity);
        (animator.Paused, animator.Frame) = (true, 1);
        Step(1f);
        Assert.Equal(1, world.Read<SpriteAnimator>(entity).Frame);
        Assert.Equal(new Rect2(4, 4, 4, 4), world.Read<Sprite>(entity).Region);

        // One that a scene has standing still shows what it says.
        var still = world.Spawn(new LocalTransform2D(), new Sprite(), new SpriteAnimator(ResourceHandle.Of(Frames()), "run") { Paused = true, Frame = 3 });
        Step(1f);
        Assert.Equal(new Rect2(12, 0, 4, 4), world.Read<Sprite>(still).Region);
    }

    [Fact]
    public void AnimationsAndTheCameraAllocateNothing()
    {
        var frames = ResourceHandle.Of(Frames());
        for (var i = 0; i < 500; i++)
            _tree.World.Spawn(new LocalTransform2D(new Vector2(i, i)), new Sprite(), new SpriteAnimator(frames, "run"));
        _tree.World.Spawn(new LocalTransform2D(), new CameraView2D { Smoothing = 5f });
        for (var i = 0; i < 100; i++)
            Step();
        Assert.Equal(0, AllocationGate.SmallestWindow(() => Step()));
    }

    // Scenes

    [Fact]
    public void ASceneOfSpritesIsReadBack()
    {
        using var world = new World();
        var entity = world.Spawn(new LocalTransform2D(new Vector2(3, 4)), new Sprite { Region = new Rect2(1, 2, 3, 4), Offset = new Vector2(5, 6), FlipV = true, Color = new Color(1f, 0.5f, 0.25f, 0.5f) },
            new DrawOrder(7) { Layer = 2, Sort = DepthSort.ByY }, new CanvasLook { Filter = CanvasTextureFilter.Nearest, LightMask = 6 });
        world.Add(entity, new CameraView2D { LimitMin = new Vector2(-5), Smoothing = 2f, Priority = 3 });
        var scene = EntityScene.FromWorld(world, new Dictionary<string, Entity> { ["Thing"] = entity });
        using var other = new World();
        var read = EntityScene.Parse(scene.ToJson()).Spawn(other)["Thing"];
        Assert.Equal(world.Read<Sprite>(entity), other.Read<Sprite>(read));
        Assert.Equal(world.Read<DrawOrder>(entity), other.Read<DrawOrder>(read));
        Assert.Equal(world.Read<CanvasLook>(entity), other.Read<CanvasLook>(read));
        Assert.Equal(world.Read<CameraView2D>(entity), other.Read<CameraView2D>(read));
    }

    private sealed class SceneTreeWithCanvas : IDisposable
    {
        private readonly CanvasServer _server;

        public SceneTreeWithCanvas(Vector2 size)
        {
            _server = new CanvasServer(Tree, () => size);
            Tree.Root.SetSize(size);
        }

        public SceneTree Tree { get; } = new(new ServerRegistry());

        public void Step()
        {
            var time = new GameTime { DeltaTime = 1f / 60f };
            Tree.Tick(time);
            _server.Process(time);
        }

        public void Dispose()
        {
            _server.Dispose();
            Tree.Shutdown();
        }
    }
}
