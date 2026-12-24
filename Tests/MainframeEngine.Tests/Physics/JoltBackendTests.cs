using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Physics;

/// <summary>What is particular to <see cref="JoltBackend3D"/>: how shapes become Jolt shapes, and that threads change nothing.</summary>
public sealed class JoltBackendTests : IDisposable
{
    private readonly PhysicsHarness3D _h = new();

    public void Dispose() => _h.Dispose();

    private void AddStatic(Shape3D shape, Vector3 scale, Quaternion? turn = null) =>
        _h.World.Spawn(new LocalTransform(Vector3.Zero, Quaternion.Identity, scale), new Body3D(BodyMode.Static), new Collider3D(shape, Vector3.Zero, turn ?? Quaternion.Identity));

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
    public void ABoxThatIsTurnedAndThenStretchedIsSheared()
    {
        AddStatic(new BoxShape3D(), new Vector3(2, 1, 1), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4f));
        _h.Run(1);
        Assert.Equal(MathF.Sqrt(0.5f), Down(0, 0), 2);
        Assert.Equal(MathF.Sqrt(0.5f) - 0.5f, Down(1, 0), 2);
    }

    [Fact]
    public void ALopsidedHullTurnsAboutItsBody()
    {
        var body = _h.AddBody(Vector3.Zero, new ConvexPolygonShape3D { Points = [new(0, 0, 0), new(3, 0, 0), new(0, 1, 0), new(0, 0, 1)] });
        _h.BodyOf(body) = new Body3D(1f) { GravityScale = 0f, LinearDamping = 0f, AngularDamping = 0f };
        _h.World.Get<BodyVelocity3D>(body).Angular = new Vector3(0, 3, 0);
        _h.RunSeconds(1f);
        Assert.True(_h.PositionOf(body).Length() < 1e-3f, $"{_h.PositionOf(body)}");
        Assert.True(MathF.Abs(_h.World.Read<LocalTransform>(body).Rotation.Y) > 0.01f);
    }

    [Fact]
    public void BodiesAreTheSameOnAnyNumberOfThreads()
    {
        static List<Vector3> Heap(int workers)
        {
            using var h = new PhysicsHarness3D(new PhysicsSettings3D { MaxWorkers = workers });
            h.AddFloor(size: 100);
            var boxes = new List<Entity>();
            for (var i = 0; i < 900; i++)
                boxes.Add(h.AddBox(new Vector3(i % 10 * 1.05f, 1 + i / 100 * 1.1f, i / 10 % 10 * 1.05f + i / 100 * 0.2f)));
            h.Run(90);
            return boxes.ConvertAll(h.PositionOf);
        }

        Assert.Equal(Heap(workers: 0), Heap(workers: 3));
    }
}
