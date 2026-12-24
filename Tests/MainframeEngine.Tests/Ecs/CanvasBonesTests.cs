using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.Ecs;

using Bone2D = MainframeEngine.Upgrade.Bone2D;
using Node2D = MainframeEngine.Upgrade.Node2D;
using Polygon2D = MainframeEngine.Upgrade.Polygon2D;
using Skeleton2D = MainframeEngine.Upgrade.Skeleton2D;

/// <summary>Drawings that bend with bones of entities (ADR 0398, docs/2d/sprites-of-entities.md#bones).</summary>
public sealed class CanvasBonesTests : IDisposable
{
    private readonly SceneTree _tree = new(new ServerRegistry());
    private readonly CanvasServer _server;

    private readonly PolygonDrawing _strip = new()
    {
        Polygon = [new(0, 0), new(50, 0), new(100, 0), new(100, 10), new(50, 10), new(0, 10)],
        BoneWeights = [[1, 0.5f, 0, 0, 0.5f, 1], [0, 0.5f, 1, 1, 0.5f, 0]],
    };

    public CanvasBonesTests()
    {
        _server = new CanvasServer(_tree, () => new Vector2(400, 300));
        _tree.Root.SetSize(new Vector2(400, 300));
    }

    public void Dispose()
    {
        _server.Dispose();
        _tree.Shutdown();
    }

    private World World => _tree.World;

    private Vector2[] Drawn()
    {
        var time = new GameTime { DeltaTime = 1f / 60f };
        _tree.Tick(time);
        _server.Process(time);
        return [.. _server.Frame.Vertices.ToArray().Select(v => v.Position)];
    }

    private static void Near(Vector2 expected, Vector2 actual) => Assert.True(Vector2.Distance(expected, actual) < 1e-3f, $"expected {expected}, got {actual}");

    // A strip at (200, 95) along two bones that start at (200, 100).
    private (Entity Skeleton, Entity A, Entity B, Entity Strip) Rig(Vector2 moved = default)
    {
        var skeleton = World.Spawn(new LocalTransform2D(new Vector2(200, 100) + moved), default(GlobalTransform2D));
        var a = World.Spawn(new LocalTransform2D(Vector2.Zero), default(GlobalTransform2D), new Parent(skeleton), new CanvasBone(skeleton, 0, Transform2D.Identity));
        var b = World.Spawn(new LocalTransform2D(new Vector2(50, 0)), default(GlobalTransform2D), new Parent(a), new CanvasBone(skeleton, 1, Transform2D.FromTrs(new Vector2(50, 0), 0, Vector2.One)));
        var strip = World.Spawn(new LocalTransform2D(new Vector2(200, 95) + moved), default(GlobalTransform2D), new Drawing(ResourceHandle.Of<CanvasDrawing>(_strip)), new CanvasSkin(skeleton));
        return (skeleton, a, b, strip);
    }

    [Fact]
    public void AtRestNothingMovesAndABoneTakesItsPointsAlong()
    {
        var (skeleton, _, b, strip) = Rig();
        var at = new Vector2(200, 95);
        var rest = Drawn();
        for (var i = 0; i < rest.Length; i++)
            Near(at + _strip.Polygon[i], rest[i]);

        World.Get<LocalTransform2D>(b).Rotation = MathF.PI / 2;
        var bent = Drawn();
        Near(at, bent[0]);
        Near(at + new Vector2(0, 10), bent[5]);
        Near(at + new Vector2(55, 55), bent[2]);
        Near(at + new Vector2(45, 55), bent[3]);
        Near(at + (new Vector2(50, 0) + new Vector2(55, 5)) / 2, bent[1]);

        World.Get<LocalTransform2D>(skeleton).Translation.Y += 30f;
        World.Get<LocalTransform2D>(strip).Translation.Y += 30f;
        Near(at + new Vector2(55, 85), Drawn()[2]);
    }

    [Fact]
    public void EntitiesWithOneDrawingHaveBonesOfTheirOwn()
    {
        Rig();
        var other = Rig(new Vector2(0, 50));
        World.Get<LocalTransform2D>(other.B).Rotation = MathF.PI / 2;
        var drawn = Drawn();
        Assert.Equal(12, drawn.Length);
        var ends = new[] { drawn[2], drawn[8] }.OrderBy(p => p.X).ToArray();
        Near(new Vector2(255, 200), ends[0]);
        Near(new Vector2(300, 95), ends[1]);

        World.Despawn(other.Skeleton); // the strip stays, as it was drawn
        drawn = Drawn();
        Assert.Contains(drawn, p => Vector2.Distance(p, new Vector2(300, 145)) < 1e-3f);
    }

    [Fact]
    public void WeightsAreMadeToSumToOneAndOnlyTheFourHeaviestCount()
    {
        var (old, _, b, strip) = Rig();
        World.Get<LocalTransform2D>(b).Rotation = 0.7f;
        var expected = Drawn();
        _strip.BoneWeights = [[1, 1.5f, 0, 0, 1.5f, 1], [0, 1.5f, 1, 1, 1.5f, 0]];
        _strip.QueueRedraw();
        var actual = Drawn();
        for (var i = 0; i < expected.Length; i++)
            Near(expected[i], actual[i]);

        // Five bones hold the first point, the lightest of them the least; nothing holds the others.
        World.Despawn(strip);
        World.Despawn(old);
        var skeleton = World.Spawn(new LocalTransform2D(), default(GlobalTransform2D));
        for (var i = 0; i < 5; i++)
            World.Spawn(new LocalTransform2D(new Vector2(i == 0 ? 1000 : 8, 0)), default(GlobalTransform2D), new Parent(skeleton), new CanvasBone(skeleton, i, Transform2D.Identity));
        var triangle = new PolygonDrawing { Polygon = [new(0, 0), new(10, 0), new(0, 10)], BoneWeights = [[0.01f, 0, 0], [1, 0, 0], [1, 0, 0], [1, 0, 0], [1, 0, 0]] };
        World.Spawn(new LocalTransform2D(), default(GlobalTransform2D), new Drawing(ResourceHandle.Of<CanvasDrawing>(triangle)), new CanvasSkin(skeleton));
        actual = Drawn();
        Near(new Vector2(8, 0), actual[0]);
        Near(new Vector2(10, 0), actual[1]);
        Near(new Vector2(0, 10), actual[2]);
    }

    [Fact]
    public void ANodeTreeOfBonesBecomesEntitiesThatBendAlike()
    {
        var root = new Node2D { Name = "Root" };
        var skeleton = new Skeleton2D { Name = "Skeleton", Position = new Vector2(200, 100) };
        var a = new Bone2D { Name = "A", Rest = Transform2D.Identity };
        var b = new Bone2D { Name = "B", Position = new Vector2(50, 0), Rotation = 0.7f, Rest = Transform2D.FromTrs(new Vector2(50, 0), 0, Vector2.One) };
        var strip = new Polygon2D { Name = "Strip", Position = new Vector2(200, 95), Polygon = _strip.Polygon, Skeleton = "../Skeleton" };
        root.AddChild(strip); // before the bones it follows
        root.AddChild(skeleton);
        skeleton.AddChild(a);
        a.AddChild(b);
        strip.BonePaths = ["A/B", "A"]; // in another order than the bones
        strip.BoneWeights = [_strip.BoneWeights[1], _strip.BoneWeights[0]];
        var rig = Rig();
        World.Get<LocalTransform2D>(rig.B).Rotation = 0.7f;
        var expected = Drawn();
        foreach (var entity in new[] { rig.Strip, rig.B, rig.A, rig.Skeleton })
            World.Despawn(entity);
        var scene = MainframeEngine.Upgrade.NodeSceneConverter.Convert(root, out var problems);
        Assert.Empty(problems);
        scene!.Spawn(World);
        var actual = Drawn();
        Assert.Equal(expected.Length, actual.Length);
        for (var i = 0; i < expected.Length; i++)
            Near(expected[i], actual[i]);
    }

    [Fact]
    public void AllocatesNothing()
    {
        var bones = new Entity[8];
        for (var i = 0; i < bones.Length; i++)
            bones[i] = Rig(new Vector2(0, i * 10)).B;
        for (var i = 0; i < 10; i++)
            Drawn();
        var time = new GameTime { DeltaTime = 1f / 60f };
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            foreach (var bone in bones)
                World.Get<LocalTransform2D>(bone).Rotation += 0.1f;
            _tree.Tick(time);
            _server.Process(time);
        }));
    }
}
