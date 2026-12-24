using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Physics;

/// <summary>Rays, casts and overlaps against the 2D bodies of entities, and the shapes that they have. Pixels, Y down.</summary>
[Collection(nameof(SerialBox2D))]
public sealed class EntityQueries2DTests : IDisposable
{
    private readonly PhysicsHarness2D _h = new();

    public void Dispose() => _h.Dispose();

    private World World => _h.Tree.World;

    private Entity Spawn(Vector2 position, Shape2D shape, BodyMode mode = BodyMode.Static) =>
        World.Spawn(new LocalTransform2D(position), default(GlobalTransform2D), new Body2D(mode), new Collider2D(shape), default(BodyVelocity2D));

    private Entity SpawnBox(Vector2 position, Vector2 size) => Spawn(position, new RectangleShape2D { Size = size });

    private Entity SpawnGround() => SpawnBox(new Vector2(0, 50), new Vector2(2000, 100));

    [Fact]
    public void ARayHitsTheClosestBodyOfItsMask()
    {
        var ground = SpawnGround();
        var box = SpawnBox(new Vector2(0, -100), new Vector2(100));
        _h.Run(1);
        Vector2 from = new(0, -500), to = new(0, 500);

        Assert.True(_h.Query.RayCast(from, to, out var hit));
        Assert.Equal(box, hit.Entity);
        Assert.Equal(-150, hit.Position.Y, 1);
        Assert.Equal(-1, hit.Normal.Y, 3);
        Assert.Equal(0.35f, hit.Fraction, 3);

        World.Get<Body2D>(box).Layer = CollisionLayers.Layer(4);
        _h.Run(1);
        Assert.True(_h.Query.RayCast(from, to, out hit, CollisionLayers.Layer(1)));
        Assert.Equal(ground, hit.Entity);
        Assert.Equal(0, hit.Position.Y, 1);
        Assert.False(_h.Query.RayCast(from, new Vector2(0, -1000), out _));
        Assert.False(_h.Query.RayCast(from, to, out _, CollisionLayers.Layer(9)));
    }

    [Fact]
    public void CastsAndOverlapsFindBodies()
    {
        var ground = SpawnGround();
        var a = SpawnBox(new Vector2(-100, -100), new Vector2(50));
        var b = SpawnBox(new Vector2(100, -100), new Vector2(50));
        _h.Run(1);

        Assert.True(_h.Query.ShapeCast(new CircleShape2D { Radius = 20 }, Transform2D.FromTrs(new Vector2(0, -300), 0, Vector2.One), new Vector2(0, 1000), out var hit));
        Assert.Equal(ground, hit.Entity);
        Assert.Equal(0.28f, hit.Fraction, 2); // 280 px of 1000
        Assert.Equal(-1, hit.Normal.Y, 3);

        var found = new List<Entity>();
        Assert.Equal(2, _h.Query.IntersectShape(new RectangleShape2D { Size = new Vector2(300, 20) }, Transform2D.FromTrs(new Vector2(0, -100), 0, Vector2.One), found));
        Assert.Contains(a, found);
        Assert.Contains(b, found);
        found.Clear();
        Assert.Equal(1, _h.Query.IntersectPoint(new Vector2(110, -90), found));
        Assert.Equal([b], found);
        Assert.Equal(0, _h.Query.IntersectPoint(new Vector2(0, -90), found)); // between the two
        Assert.Equal(0, _h.Query.IntersectPoint(new Vector2(110, -90), found, CollisionLayers.Layer(9)));
    }

    [Fact]
    public void EveryShapeScalesWithItsBody()
    {
        Shape2D[] shapes =
        [
            new RectangleShape2D(), new CircleShape2D(), new CapsuleShape2D(),
            new ConvexPolygonShape2D { Points = [new(-10, 10), new(10, 10), new(0, -10)] },
            new SegmentShape2D { A = new Vector2(-10, -5), B = new Vector2(10, -5) },
            new ConcavePolygonShape2D { Segments = [new(-10, -8), new(10, -8)] },
        ];
        for (var i = 0; i < shapes.Length; i++)
            World.Get<LocalTransform2D>(Spawn(new Vector2(i * 100, 0), shapes[i])).Scale = new Vector2(2);
        _h.Run(1);
        for (var i = 0; i < shapes.Length; i++)
        {
            Assert.True(_h.Query.RayCast(new Vector2(i * 100, -200), new Vector2(i * 100, 200), out var hit), shapes[i].GetType().Name);
            Assert.True(hit.Position.Y < -9, $"{shapes[i].GetType().Name} starts at {hit.Position.Y}");
        }
    }
}
