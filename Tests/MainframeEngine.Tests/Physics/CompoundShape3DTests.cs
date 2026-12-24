using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.Tests.Physics;

/// <summary><see cref="CompoundShape3D"/>: several shapes in one collider (docs/physics/physics.md#several-shapes).</summary>
public sealed class CompoundShape3DTests : IDisposable
{
    private readonly PhysicsHarness3D _h = new();

    private World World => _h.Tree.World;

    public void Dispose() => _h.Dispose();

    // A top on two legs, 1 m high, its origin at the feet.
    private static CompoundShape3D Table()
    {
        var leg = new BoxShape3D { Size = new Vector3(0.2f, 0.9f, 0.2f) };
        return new CompoundShape3D(
            [new BoxShape3D { Size = new Vector3(2f, 0.1f, 1f) }, leg, leg],
            [At(0f, 0.95f), At(-0.8f, 0.45f), At(0.8f, 0.45f)]);
    }

    private static Transform3D At(float x, float y) => new(Basis.Identity, new Vector3(x, y, 0f));

    [Fact]
    public void ABodyStandsOnItsPartsAndIsHollowBetweenThem()
    {
        World.Spawn(new LocalTransform(new Vector3(0, -0.5f, 0)), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = new Vector3(20, 1, 20) }));
        var table = World.Spawn(new LocalTransform(new Vector3(0, 0.2f, 0)), new Body3D(10f), new Collider3D(Table()));
        _h.RunSeconds(1);
        Assert.Equal(0f, World.Read<LocalTransform>(table).Translation.Y, 1);
        Assert.True(_h.Query.RayCast(new Vector3(0, 5, 0), new Vector3(0, -5, 0), out var hit));
        Assert.Equal((table, 1f), (hit.Entity, MathF.Round(hit.Position.Y, 1)));
        Assert.False(_h.Query.RayCast(new Vector3(0, 0.5f, 3), new Vector3(0, 0.5f, -3), out _));
        Assert.True(_h.Query.RayCast(new Vector3(0.8f, 0.5f, 3), new Vector3(0.8f, 0.5f, -3), out _));
    }

    [Fact]
    public void ItsPartsScaleWithTheBodyAndChangeWithTheirShapes()
    {
        var shape = Table();
        var table = World.Spawn(new LocalTransform(Vector3.Zero, Quaternion.Identity, new Vector3(2f)), new Body3D(BodyMode.Static), new Collider3D(shape));
        _h.Run(1);
        Assert.Equal(2f, Top());

        ((BoxShape3D)shape.Shapes[0]).Size = new Vector3(2f, 0.5f, 1f);
        World.Get<Collider3D>(table).Offset = Vector3.Zero; // written: the body asks again
        _h.Run(1);
        Assert.Equal(2.4f, Top());

        float Top() => _h.Query.RayCast(new Vector3(0, 5, 0), new Vector3(0, -5, 0), out var hit) ? MathF.Round(hit.Position.Y, 2) : float.NaN;
    }

    [Fact]
    public void AConcavePartIsForBodiesThatDoNotFall()
    {
        var shape = new CompoundShape3D([new BoxShape3D(), new ConcavePolygonShape3D { Faces = [Vector3.Zero, Vector3.UnitZ, Vector3.UnitX] }], []);
        Assert.True(shape.IsConcave);
        Assert.False(Table().IsConcave);
        Assert.Throws<ArgumentException>(() => shape.Shapes = [shape]);
    }

    [Fact]
    public void ANodesShapesBecomeOne()
    {
        var body = new StaticBody3D { Name = "Body" };
        body.AddChild(new CollisionShape3D { Name = "A", Shape = new BoxShape3D() });
        body.AddChild(new CollisionShape3D { Name = "B", Shape = new BoxShape3D(), Position = new Vector3(5, 0, 0), Scale = new Vector3(2f) });
        var scene = NodeTwins.Convert(body, out var problems)!;
        Assert.Empty(problems);
        EntityScene.Parse(scene.ToJson(), "Body").Spawn(World);
        _h.Run(1);
        Assert.True(_h.Query.RayCast(new Vector3(5, 5, 0), new Vector3(5, -5, 0), out var hit));
        Assert.Equal(1f, hit.Position.Y, 3);
        Assert.True(_h.Query.RayCast(new Vector3(0, 5, 0), new Vector3(0, -5, 0), out hit));
        Assert.Equal(0.5f, hit.Position.Y, 3);
    }
}
