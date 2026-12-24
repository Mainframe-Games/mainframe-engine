using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.Ecs;

using CanvasGroup = MainframeEngine.Upgrade.CanvasGroup;
using ClipChildrenMode = MainframeEngine.Upgrade.ClipChildrenMode;
using Node2D = MainframeEngine.Upgrade.Node2D;
using Polygon2D = MainframeEngine.Upgrade.Polygon2D;

/// <summary>Entities drawn as one picture, and cut to a shape (ADR 0398, docs/2d/sprites-of-entities.md#groups).</summary>
public sealed class SpriteGroupTests : IDisposable
{
    private readonly SceneTree _tree = new(new ServerRegistry());
    private readonly CanvasServer _server;
    private readonly ResourceHandle<Texture2D> _box = ResourceHandle.Of(Texture2D.FromPixels(10, 10, new byte[400]));

    public SpriteGroupTests()
    {
        _server = new CanvasServer(_tree, () => new Vector2(200, 100));
        _tree.Root.SetSize(new Vector2(200, 100));
    }

    public void Dispose()
    {
        _server.Dispose();
        _tree.Shutdown();
    }

    private World World => _tree.World;

    private CanvasFrame Frame()
    {
        var time = new GameTime { DeltaTime = 1f / 60f };
        _tree.Tick(time);
        _server.Process(time);
        return _server.Frame;
    }

    private Entity Box(int number, Vector2 at, Entity parent = default, DrawOrder order = default)
    {
        var entity = World.Spawn(new LocalTransform2D(at), default(GlobalTransform2D), new Sprite(_box) { Color = new Color(number / 255f, 0f, 0f), Centered = false }, order);
        if (!parent.IsNull)
            World.Add(entity, new Parent(parent));
        return entity;
    }

    private Entity Group(SpriteGroup group, Vector2 at, DrawOrder order = default) => World.Spawn(new LocalTransform2D(at), default(GlobalTransform2D), group, order);

    // What is drawn in a pass: the red of each sprite, or -1 for a picture.
    private static int[] Drawn(CanvasFrame frame, int pass)
    {
        var numbers = new List<int>();
        for (var b = 0; b < frame.Passes[pass].BatchCount; b++)
        {
            var batch = frame.Batches[frame.Passes[pass].FirstBatch + b];
            for (var i = 0; i < batch.IndexCount; i += 6)
                numbers.Add(batch.Texture?.ClipGroup is not null ? -1 : (int)MathF.Round(frame.Vertices[(int)frame.Indices[batch.FirstIndex + i]].Color.X * 255f));
        }

        return [.. numbers];
    }

    [Fact]
    public void AGroupIsDrawnAsOnePictureWithAMargin()
    {
        var group = Group(new SpriteGroup { Margin = 2f, Color = new Color(1f, 1f, 1f, 0.5f) }, new Vector2(20, 10));
        Box(1, default, group);
        Box(2, new Vector2(5, 0), group);
        Box(3, new Vector2(100, 10));
        var frame = Frame();

        Assert.Equal(2, frame.Passes.Count);
        Assert.Equal(Vector4.Zero, frame.Passes[0].ClearColor);
        Assert.Equal([1, 2], Drawn(frame, 0));
        Assert.Equal([-1, 3], Drawn(frame, 1));
        // The parts are from (20, 10) to (35, 20), and the margin is 2 on every side.
        var picture = frame.Batches[frame.Passes[1].FirstBatch];
        Assert.Equal(CanvasBlendMode.PremultAlpha, picture.Blend);
        var first = (int)frame.Indices[picture.FirstIndex];
        Assert.Equal(new Vector2(18, 8), frame.Vertices[first].Position);
        Assert.Equal(new Vector2(37, 22), frame.Vertices[first + 2].Position);
        Assert.Equal(new Vector2(18f / 200f, 8f / 100f), frame.Vertices[first].Uv);
        Assert.Equal(new Vector4(0.5f), frame.Vertices[first].Color);
    }

    [Fact]
    public void ItIsWhereItsOrderSaysAndItsPartsCountAmongThemselves()
    {
        var group = Group(new SpriteGroup(), new Vector2(20, 10), new DrawOrder(2));
        Box(1, default, group, new DrawOrder(9));
        Box(2, default, group, new DrawOrder(-9));
        Box(3, default, default, new DrawOrder(1));
        Box(4, default, default, new DrawOrder(3));
        var frame = Frame();
        Assert.Equal([2, 1], Drawn(frame, 0));
        Assert.Equal([3, -1, 4], Drawn(frame, 1));
    }

    [Fact]
    public void AGroupInAGroupIsPartsOfTheOuterOne()
    {
        var outer = Group(new SpriteGroup(), new Vector2(20, 10));
        var inner = Group(new SpriteGroup(), default);
        World.Add(inner, new Parent(outer));
        Box(1, default, inner);
        Box(2, default, outer);
        var other = Group(new SpriteGroup(), new Vector2(60, 10));
        Box(3, default, other);
        var frame = Frame();
        Assert.Equal(3, frame.Passes.Count);
        Assert.Equal([1, 2], Drawn(frame, 0).Order());
        Assert.Equal([3], Drawn(frame, 1));
        Assert.Equal([-1, -1], Drawn(frame, 2));

        World.Get<SpriteGroup>(inner).Visible = false;
        Assert.Equal([2], Drawn(Frame(), 0));
        World.Get<SpriteGroup>(outer).Visible = false;
        frame = Frame();
        Assert.Equal(2, frame.Passes.Count);
        Assert.Equal([3], Drawn(frame, 0));
    }

    [Fact]
    public void WithNothingOnItThereIsNoPictureOfIt()
    {
        var group = Group(new SpriteGroup(), new Vector2(20, 10));
        var part = Box(1, default, group);
        Box(2, default);
        Assert.Equal(2, Frame().Passes.Count);
        World.Get<LocalTransform2D>(part).Translation.X = 5000f; // off the screen
        var frame = Frame();
        Assert.Single(frame.Passes);
        Assert.Equal([2], Drawn(frame, 0));
        World.Get<LocalTransform2D>(part).Translation.X = 0f;
        Assert.Equal(2, Frame().Passes.Count);
        World.Despawn(group); // its parts go with it
        Assert.Single(Frame().Passes);
    }

    [Fact]
    public void WhatIsBelowAClipIsCutToItsShape()
    {
        var clip = Box(1, new Vector2(20, 10));
        World.Add(clip, new SpriteGroup(clips: true));
        Box(2, new Vector2(5, 5), clip, new DrawOrder(-5)); // still after the mask
        var frame = Frame();
        Assert.Equal([1, 2], Drawn(frame, 0));
        var pass = frame.Passes[0];
        Assert.Equal(2, pass.BatchCount);
        Assert.Equal(CanvasBlendMode.Atop, frame.Batches[pass.FirstBatch + 1].Blend);
        // Only as large as the mask, without the margin.
        var first = (int)frame.Indices[frame.Batches[frame.Passes[1].FirstBatch].FirstIndex];
        Assert.Equal((new Vector2(20, 10), new Vector2(30, 20)), (frame.Vertices[first].Position, frame.Vertices[first + 2].Position));
    }

    [Fact]
    public void ANodeTreeOfGroupsBecomesEntities()
    {
        var root = new Node2D { Name = "Root" };
        var group = new CanvasGroup { Name = "Hand", Position = new Vector2(20, 10), FitMargin = 2f, SelfModulate = new Vector4(1f, 1f, 1f, 0.5f) };
        var window = new Polygon2D { Name = "Window", Polygon = [new(0, 0), new(10, 0), new(0, 10)], ClipChildren = ClipChildrenMode.AndDraw };
        var inside = new Polygon2D { Name = "Inside", Polygon = [new(0, 0), new(20, 0), new(0, 20)] };
        root.AddChild(group);
        root.AddChild(window);
        window.AddChild(inside);
        var scene = MainframeEngine.Upgrade.NodeSceneConverter.Convert(root, out var problems);
        Assert.Empty(problems);
        using var world = new World();
        var entities = scene!.Spawn(world);
        Assert.Equal((2f, 0.5f, false), (world.Read<SpriteGroup>(entities["Hand"]).Margin, world.Read<SpriteGroup>(entities["Hand"]).Color.A, world.Read<SpriteGroup>(entities["Hand"]).Clips));
        Assert.True(world.Read<SpriteGroup>(entities["Window"]).Clips);
    }

    [Fact]
    public void AllocatesNothing()
    {
        for (var g = 0; g < 8; g++)
        {
            var group = Group(new SpriteGroup(g % 2 == 0), new Vector2(g * 20, 10));
            World.Add(group, new Sprite(_box));
            for (var i = 0; i < 5; i++)
                Box(i, new Vector2(i, i), group);
        }

        for (var i = 0; i < 10; i++)
            Frame();
        Assert.Equal(9, _server.Frame.Passes.Count);
        Assert.Equal(0, AllocationGate.SmallestWindow(() => Frame()));
    }
}
