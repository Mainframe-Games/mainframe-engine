using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Physics;

/// <summary><see cref="CompoundShape2D"/>: several shapes in one collider (docs/physics/physics.md#bodies-of-entities).</summary>
[Collection(nameof(SerialBox2D))]
public sealed class CompoundShape2DTests : IDisposable
{
    private readonly PhysicsHarness2D _h = new();

    private World World => _h.Tree.World;

    public void Dispose() => _h.Dispose();

    // A top on two legs, 100 px high, its origin at the feet (y goes down).
    private static CompoundShape2D Table()
    {
        var leg = new RectangleShape2D { Size = new Vector2(20, 90) };
        return new CompoundShape2D([new RectangleShape2D { Size = new Vector2(200, 10) }, leg, leg], [At(0, -95), At(-80, -45), At(80, -45)]);
    }

    private static Transform2D At(float x, float y) => Transform2D.FromTrs(new Vector2(x, y), 0f, Vector2.One);

    [Fact]
    public void ABodyStandsOnItsPartsAndIsHollowBetweenThem()
    {
        World.Spawn(new LocalTransform2D(new Vector2(0, 50)), new Body2D(BodyMode.Static), new Collider2D(new RectangleShape2D { Size = new Vector2(2000, 100) }));
        var table = World.Spawn(new LocalTransform2D(new Vector2(0, -20)), new Body2D(10f), new Collider2D(Table()));
        _h.RunSeconds(1);
        Assert.InRange(World.Read<LocalTransform2D>(table).Translation.Y, -2f, 2f);
        Assert.Equal((table, -100f), Down(0));
        Assert.False(_h.Query.RayCast(new Vector2(-60, -50), new Vector2(60, -50), out _));
        Assert.True(_h.Query.RayCast(new Vector2(-60, -50), new Vector2(120, -50), out var leg));
        Assert.Equal(table, leg.Entity);
        Assert.Throws<NotSupportedException>(() => _h.Query.ShapeCast(Table(), At(0, -500), new Vector2(0, 400), out _));
    }

    [Fact]
    public void ItsPartsScaleWithTheBodyAndChangeWithTheirShapes()
    {
        var shape = Table();
        var table = World.Spawn(new LocalTransform2D(Vector2.Zero, 0f, new Vector2(2f)), new Body2D(BodyMode.Static), new Collider2D(shape));
        _h.Run(1);
        Assert.Equal((table, -200f), Down(0));

        ((RectangleShape2D)shape.Shapes[0]).Size = new Vector2(200, 50);
        World.Get<Collider2D>(table).Offset = Vector2.Zero; // written: the body asks again
        _h.Run(1);
        Assert.Equal((table, -240f), Down(0));
    }

    [Fact]
    public void AConcavePartIsForBodiesThatDoNotFall()
    {
        var shape = new CompoundShape2D([new CircleShape2D(), new SegmentShape2D()], []);
        Assert.True(shape.IsConcave);
        Assert.False(Table().IsConcave);
        Assert.Throws<ArgumentException>(() => shape.Shapes = [shape]);
    }

    [Fact]
    public void ANodesShapesBecomeOne()
    {
        var body = new MainframeEngine.Upgrade.StaticBody2D { Name = "Body" };
        body.AddChild(new MainframeEngine.Upgrade.CollisionShape2D { Name = "A", Shape = new RectangleShape2D { Size = new Vector2(20) } });
        body.AddChild(new MainframeEngine.Upgrade.CollisionShape2D { Name = "B", Shape = new RectangleShape2D { Size = new Vector2(20) }, Position = new Vector2(500, 0), Scale = new Vector2(2f) });
        var scene = MainframeEngine.Upgrade.NodeSceneConverter.Convert(body, out var problems)!;
        Assert.Empty(problems);
        EntityScene.Parse(scene.ToJson(), "Body").Spawn(World);
        _h.Run(1);
        Assert.Equal((-10f, -20f), (Down(0).Y, Down(500).Y));
    }

    [Fact]
    public void AGridIsBakedFromItsParts()
    {
        var ground = World.Spawn(new LocalTransform2D(Vector2.Zero), new WalkableGrid2D(ResourceHandle.Of(new NavigationGridData { Region = new Rect2I(-10, -10, 20, 20) }), new Vector2(10)));
        World.Spawn(new LocalTransform2D(Vector2.Zero), new Body2D(BodyMode.Static), new Collider2D(new CompoundShape2D([new RectangleShape2D { Size = new Vector2(10) }, new SegmentShape2D { B = new Vector2(0, 30) }], [At(-45, 5), At(45, 0)])));
        Assert.True(GroundBaker.Bake(World, ground, out var error), error);
        var cells = World.Read<WalkableGrid2D>(ground).Cells.Value!;
        Assert.True(Solid(cells, -5, 0));
        Assert.True(Solid(cells, 4, 1));
        Assert.False(Solid(cells, 0, 0));
    }

    private static bool Solid(NavigationGridData cells, int x, int y) => cells.IsCellSolid(new Vector2I(x, y));

    private (Entity Entity, float Y) Down(float x) =>
        _h.Query.RayCast(new Vector2(x, -500), new Vector2(x, 500), out var hit) ? (hit.Entity, MathF.Round(hit.Position.Y)) : default;
}
