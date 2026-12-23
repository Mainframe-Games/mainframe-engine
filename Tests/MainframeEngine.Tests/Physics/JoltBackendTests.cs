using System.Numerics;

namespace MainframeEngine.Tests.Physics;

/// <summary><see cref="Physics3DTests"/> on Jolt.</summary>
public sealed class Physics3DJoltTests() : Physics3DTests(jolt: true);

/// <summary><see cref="Physics3DQueryTests"/> on Jolt.</summary>
public sealed class Physics3DQueryJoltTests() : Physics3DQueryTests(jolt: true);

/// <summary><see cref="PhysicsEdgeCaseTests"/> on Jolt.</summary>
public sealed class PhysicsEdgeCaseJoltTests() : PhysicsEdgeCaseTests(jolt: true);

/// <summary><see cref="Joints3DTests"/> on Jolt.</summary>
public sealed class Joints3DJoltTests() : Joints3DTests(jolt: true);

/// <summary><see cref="JointBreakTests"/> on Jolt.</summary>
public sealed class JointBreakJoltTests() : JointBreakTests(jolt: true);

/// <summary><see cref="Ragdoll3DTests"/> on Jolt.</summary>
public sealed class Ragdoll3DJoltTests() : Ragdoll3DTests(jolt: true);

/// <summary><see cref="RagdollDriveTests"/> on Jolt.</summary>
public sealed class RagdollDriveJoltTests() : RagdollDriveTests(jolt: true);

/// <summary><see cref="RagdollDriveAllocationTests"/> on Jolt.</summary>
[Collection(nameof(SerialAllocationGates))]
public sealed class RagdollDriveAllocationJoltTests() : RagdollDriveAllocationTests(jolt: true);

/// <summary><see cref="PoseDriveTests"/> on Jolt.</summary>
public sealed class PoseDriveJoltTests() : PoseDriveTests(jolt: true);

/// <summary><see cref="ActiveRagdollTests"/> on Jolt.</summary>
public sealed class ActiveRagdollJoltTests() : ActiveRagdollTests(jolt: true);

/// <summary>What is particular to <see cref="JoltBackend3D"/>: how shapes become Jolt shapes, and that threads change nothing.</summary>
public sealed class JoltBackendTests : IDisposable
{
    private readonly PhysicsHarness3D _h = new(jolt: true);

    public void Dispose() => _h.Dispose();

    private StaticBody3D AddStatic(Shape3D shape, Vector3 scale, Vector3 rotationDegrees = default)
    {
        var body = new StaticBody3D();
        body.AddChild(new CollisionShape3D { Shape = shape, Scale = scale, RotationDegrees = rotationDegrees });
        return _h.Add(body);
    }

    private float Down(float x, float z)
    {
        Assert.True(_h.Query.RayCast(new Vector3(x, 20, z), new Vector3(x, -20, z), out var hit), $"nothing at {x}, {z}");
        return hit.Position.Y;
    }

    [Fact]
    public void RoundShapesUnderAnUnevenScaleKeepTheirExtents()
    {
        AddStatic(new SphereShape3D { Radius = 1f }, new Vector3(3, 0.5f, 1));
        _h.Run(1);
        Assert.Equal(0.5f, Down(0, 0), 2);
        Assert.InRange(Down(1.5f, 0), 0.40f, 0.44f); // 0.5 · √(1 − ¼)
        Assert.False(_h.Query.RayCast(new Vector3(0, 20, 1.1f), new Vector3(0, -20, 1.1f), out _));
    }

    [Fact]
    public void AMirroredMeshKeepsItsOutside()
    {
        Vector3[] slope = [new(0, 0, 0), new(0, 0, 4), new(4, 2, 0), new(4, 2, 0), new(0, 0, 4), new(4, 2, 4)];
        AddStatic(new ConcavePolygonShape3D { Faces = slope }, new Vector3(-1, 1, 1));
        _h.Run(1);
        Assert.True(_h.Query.RayCast(new Vector3(-2, 5, 2), new Vector3(-2, -5, 2), out var hit));
        Assert.Equal(1f, hit.Position.Y, 3);
        Assert.True(hit.Normal.Y > 0.8f && hit.Normal.X > 0.4f, $"{hit.Normal}");
    }

    [Fact]
    public void AShearedBoxIsStillTheBoxTheNodesShow()
    {
        // A box turned 45° about Z in a body stretched twice along X.
        var body = new StaticBody3D();
        var stretched = new Node3D { Scale = new Vector3(2, 1, 1) };
        body.AddChild(new CollisionShape3D { Shape = new BoxShape3D(), RotationDegrees = new Vector3(0, 0, 45) });
        stretched.AddChild(body);
        _h.Add(stretched);
        _h.Run(1);
        Assert.Equal(MathF.Sqrt(0.5f), Down(0, 0), 2);
        Assert.Equal(MathF.Sqrt(0.5f) - 0.5f, Down(1, 0), 2);
    }

    [Fact]
    public void ALopsidedHullTurnsAboutItsBody()
    {
        var body = new RigidBody3D { GravityScale = 0f, LinearDamp = 0f, AngularDamp = 0f, AngularVelocity = new Vector3(0, 3, 0) };
        body.AddChild(new CollisionShape3D { Shape = new ConvexPolygonShape3D { Points = [new(0, 0, 0), new(3, 0, 0), new(0, 1, 0), new(0, 0, 1)] } });
        _h.Add(body);
        _h.RunSeconds(1f);
        Assert.True(body.Position.Length() < 1e-3f, $"{body.Position}");
        Assert.True(MathF.Abs(body.RotationDegrees.Y) > 1f);
    }

    [Fact]
    public void BodiesAreTheSameOnAnyNumberOfThreads()
    {
        static List<Vector3> Heap(bool multiThreaded)
        {
            using var h = new PhysicsHarness3D(new PhysicsSettings3D { MultiThreaded = multiThreaded }, jolt: true);
            h.AddFloor(size: 100);
            var boxes = new List<RigidBody3D>();
            for (var i = 0; i < 900; i++)
                boxes.Add(h.AddBox(new Vector3(i % 10 * 1.05f, 1 + i / 100 * 1.1f, i / 10 % 10 * 1.05f + i / 100 * 0.2f), name: $"Box{i}"));
            h.Run(90);
            return boxes.ConvertAll(static box => box.Position);
        }

        Assert.Equal(Heap(multiThreaded: false), Heap(multiThreaded: true));
    }
}

/// <summary><see cref="Terrain.Terrain3DTests"/> on Jolt.</summary>
public sealed class Terrain3DJoltTests() : Terrain.Terrain3DTests(jolt: true);
