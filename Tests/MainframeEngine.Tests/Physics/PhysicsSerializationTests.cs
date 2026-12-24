using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;

namespace MainframeEngine.Tests.Physics;

/// <summary>Colliders and their shape resources round-trip through <c>.mfscene</c> JSON.</summary>
[Collection(nameof(SerialBox2D))]
public sealed class PhysicsSerializationTests
{
    private static World Resaved(World world)
    {
        var copy = new World();
        EntityScene.Parse(EntityScene.FromWorld(world).ToJson()).Spawn(copy);
        return copy;
    }

    private static T[] All<T>(World world)
        where T : unmanaged
    {
        var found = new List<T>();
        foreach (var chunk in world.Query<T>())
            found.AddRange(chunk.ReadColumn<T>());
        return [.. found];
    }

    [Fact]
    public void ThreeDimensionalShapesRoundTrip()
    {
        var box = new BoxShape3D { Size = new Vector3(2, 1, 3) };
        Shape3D[] shapes =
        [
            box, box, new HeightMapShape3D { MapWidth = 3, MapDepth = 2, MapData = [0, 1, 2, 3, 4, 5] }, new ConcavePolygonShape3D { Faces = [Vector3.Zero, Vector3.UnitX, Vector3.UnitZ] },
            new SphereShape3D { Radius = 0.75f }, new CapsuleShape3D { Radius = 0.3f, Height = 1.5f }, new CylinderShape3D { Radius = 0.2f, Height = 0.9f },
            new ConvexPolygonShape3D { Points = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ] },
        ];
        using var world = new World();
        foreach (var shape in shapes)
            world.Spawn(new Collider3D(shape));

        using var copy = Resaved(world);
        var read = All<Collider3D>(copy).Select(static collider => collider.Shape.Value!).ToArray();
        Assert.Equal(new Vector3(2, 1, 3), ((BoxShape3D)read[0]).Size);
        Assert.Same(read[0], read[1]); // one inline resource per distinct instance
        var terrain = (HeightMapShape3D)read[2];
        Assert.Equal((3, 2), (terrain.MapWidth, terrain.MapDepth));
        Assert.Equal([0f, 1, 2, 3, 4, 5], terrain.MapData);
        Assert.Equal(3, ((ConcavePolygonShape3D)read[3]).Faces.Length);
        Assert.Equal(0.75f, ((SphereShape3D)read[4]).Radius);
        var (capsule, cylinder) = ((CapsuleShape3D)read[5], (CylinderShape3D)read[6]);
        Assert.Equal((0.3f, 1.5f, 0.2f, 0.9f), (capsule.Radius, capsule.Height, cylinder.Radius, cylinder.Height));
        Assert.Equal(4, ((ConvexPolygonShape3D)read[7]).Points.Length);
    }

    [Fact]
    public void TwoDimensionalShapesRoundTrip()
    {
        Shape2D[] shapes =
        [
            new RectangleShape2D { Size = new Vector2(1000, 100) }, new ConcavePolygonShape2D { Segments = [new(-500, -50), new(500, -50)] },
            new SegmentShape2D { A = new Vector2(-10, 0), B = new Vector2(10, 0) }, new CircleShape2D { Radius = 15 }, new CapsuleShape2D { Radius = 5, Height = 40 },
            new ConvexPolygonShape2D { Points = [new(-5, 0), new(5, 0), new(0, -8)] },
        ];
        using var world = new World();
        foreach (var shape in shapes)
            world.Spawn(new Collider2D(shape));

        using var copy = Resaved(world);
        var read = All<Collider2D>(copy).Select(static collider => collider.Shape.Value!).ToArray();
        Assert.Equal(new Vector2(1000, 100), ((RectangleShape2D)read[0]).Size);
        Assert.Equal(2, ((ConcavePolygonShape2D)read[1]).Segments.Length);
        Assert.Equal(new Vector2(10, 0), ((SegmentShape2D)read[2]).B);
        Assert.Equal(15, ((CircleShape2D)read[3]).Radius);
        Assert.Equal(40, ((CapsuleShape2D)read[4]).Height);
        Assert.Equal(3, ((ConvexPolygonShape2D)read[5]).Points.Length);
    }

    [Fact]
    public void EveryPhysicsTypeIsRegistered()
    {
        Type[] types =
        [
            typeof(StaticBody3D), typeof(RigidBody3D), typeof(CharacterBody3D), typeof(Area3D), typeof(CollisionShape3D),
            typeof(BoxShape3D), typeof(SphereShape3D), typeof(CapsuleShape3D), typeof(CylinderShape3D), typeof(ConvexPolygonShape3D),
            typeof(ConcavePolygonShape3D), typeof(HeightMapShape3D), typeof(PhysicsMaterial),
            typeof(StaticBody2D), typeof(RigidBody2D), typeof(CharacterBody2D), typeof(Area2D), typeof(CollisionShape2D),
            typeof(RectangleShape2D), typeof(CircleShape2D), typeof(CapsuleShape2D), typeof(ConvexPolygonShape2D),
            typeof(SegmentShape2D), typeof(ConcavePolygonShape2D),
        ];
        foreach (var type in types)
        {
            var info = TypeRegistry.Get(type);
            Assert.True(info is not null, type.Name);
            Assert.NotNull(info.CreateInstance());
        }

        Assert.Contains(TypeRegistry.Get(typeof(RigidBody3D))!.Signals, s => s.Name == "BodyEntered");
        Assert.Contains(TypeRegistry.Get(typeof(Area2D))!.Signals, s => s.Name == "BodyExited");
        Assert.Contains(TypeRegistry.Get(typeof(Area3D))!.Signals, s => s.Name == "AreaEntered");
        Assert.Contains(TypeRegistry.Get(typeof(Area2D))!.Signals, s => s.Name == "AreaExited");
    }
}
