using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Physics;

/// <summary>Rays, casts and overlaps against the bodies of entities, and the shapes that they have.</summary>
public sealed class EntityQueries3DTests : IDisposable
{
    private readonly PhysicsHarness3D _h = new();

    public void Dispose() => _h.Dispose();

    private World World => _h.Tree.World;

    private Entity Spawn(Vector3 position, Shape3D shape, BodyMode mode = BodyMode.Static) =>
        World.Spawn(new LocalTransform(position), default(GlobalTransform), new Body3D(mode), new Collider3D(shape), default(BodyVelocity3D));

    private Entity SpawnBox(Vector3 position, Vector3 size) => Spawn(position, new BoxShape3D { Size = size });

    private Entity SpawnFloor() => SpawnBox(new Vector3(0, -0.5f, 0), new Vector3(40, 1, 40));

    [Fact]
    public void ARayHitsTheClosestBodyOfItsMask()
    {
        var floor = SpawnFloor();
        var box = SpawnBox(new Vector3(0, 2, 0), new Vector3(2));
        _h.Run(1);
        Vector3 from = new(0, 10, 0), to = new(0, -10, 0);

        Assert.True(_h.Query.RayCast(from, to, out var hit));
        Assert.Equal(box, hit.Entity);
        Assert.Equal(3, hit.Position.Y, 3);
        Assert.Equal(Vector3.UnitY, hit.Normal);
        Assert.Equal(0.35f, hit.Fraction, 3);

        World.Get<Body3D>(box).Layer = CollisionLayers.Layer(5);
        _h.Run(1);
        Assert.True(_h.Query.RayCast(from, to, out hit, CollisionLayers.Layer(1)));
        Assert.Equal(floor, hit.Entity);

        Assert.False(_h.Query.RayCast(from, new Vector3(0, 20, 0), out _));
        Assert.False(_h.Query.RayCast(from, new Vector3(0, 5, 0), out _));
        Assert.False(_h.Query.RayCast(from, to, out _, CollisionLayers.Layer(9)));
    }

    [Fact]
    public void ARayFromInsideAConvexShapeHitsItAtItsStartOrPassesIt()
    {
        var floor = SpawnFloor();
        var box = SpawnBox(new Vector3(0, 2, 0), new Vector3(2));
        _h.Run(1);

        Assert.True(_h.Query.RayCast(new Vector3(0, 2, 0), new Vector3(0, -10, 0), out var hit));
        Assert.Equal((box, 0f, Vector3.Zero), (hit.Entity, hit.Fraction, hit.Normal));

        Assert.True(_h.Query.RayCast(new Vector3(0, 2, 0), new Vector3(0, -10, 0), out hit, hitFromInside: false));
        Assert.Equal(floor, hit.Entity);
        Assert.Equal(0, hit.Position.Y, 3);
    }

    [Fact]
    public void AShapeCastSaysHowFarItIsSafe()
    {
        var floor = SpawnFloor();
        _h.Run(1);
        var sphere = new SphereShape3D { Radius = 0.5f };
        var from = Transform3D.FromTrs(new Vector3(0, 5, 0), Quaternion.Identity, Vector3.One);

        Assert.True(_h.Query.ShapeCast(sphere, from, new Vector3(0, -10, 0), out var hit));
        Assert.Equal(floor, hit.Entity);
        Assert.Equal(0.45f, hit.Fraction, 2); // 4.5 of 10
        Assert.Equal(1, hit.Normal.Y, 3);
        Assert.Equal(0, hit.Position.Y, 2);

        Assert.False(_h.Query.ShapeCast(sphere, from, new Vector3(0, -3, 0), out _));
        Assert.False(_h.Query.ShapeCast(sphere, from, new Vector3(0, -10, 0), out _, exclude: floor));
        Assert.Throws<NotSupportedException>(() => _h.Query.ShapeCast(new ConcavePolygonShape3D(), from, Vector3.UnitY, out _));
    }

    [Fact]
    public void OverlapsFindEachBodyOnce()
    {
        var a = SpawnBox(Vector3.Zero, Vector3.One);
        var b = SpawnBox(new Vector3(1.5f, 0, 0), Vector3.One);
        SpawnBox(new Vector3(10, 0, 0), Vector3.One);
        _h.Run(1);

        var found = new List<Entity>();
        var probe = new BoxShape3D { Size = new Vector3(2, 1, 1) };
        Assert.Equal(2, _h.Query.IntersectShape(probe, Transform3D.FromTrs(new Vector3(0.75f, 0, 0), Quaternion.Identity, Vector3.One), found));
        Assert.Contains(a, found);
        Assert.Contains(b, found);

        found.Clear();
        Assert.Equal(1, _h.Query.IntersectPoint(new Vector3(1.6f, 0.2f, 0), found));
        Assert.Equal([b], found);
        Assert.Equal(0, _h.Query.IntersectPoint(new Vector3(0.75f, 0, 0), found)); // between the two
        Assert.Equal(0, _h.Query.IntersectPoint(Vector3.Zero, found, CollisionLayers.Layer(9)));
    }

    [Fact]
    public void EveryShapeScalesWithItsBody()
    {
        Shape3D[] shapes =
        [
            new BoxShape3D(), new SphereShape3D(), new CapsuleShape3D(), new CylinderShape3D(),
            new ConvexPolygonShape3D { Points = [new(-0.5f, -0.5f, -0.5f), new(0.5f, -0.5f, -0.5f), new(0, 0.5f, -0.5f), new(0, 0, 0.5f)] },
        ];
        float[] tops = [1f, 1f, 2f, 2f, 0.5f]; // in the middle, at twice the size
        for (var i = 0; i < shapes.Length; i++)
            World.Get<LocalTransform>(Spawn(new Vector3(i * 5, 0, 0), shapes[i])).Scale = new Vector3(2);
        _h.Run(1);
        for (var i = 0; i < shapes.Length; i++)
        {
            Assert.True(_h.Query.RayCast(new Vector3(i * 5, 10, 0), new Vector3(i * 5, -10, 0), out var hit), shapes[i].GetType().Name);
            Assert.True(MathF.Abs(hit.Position.Y - tops[i]) < 0.01f, $"{shapes[i].GetType().Name} ends at {hit.Position.Y}, not {tops[i]}");
        }
    }

    [Fact]
    public void AMeshAndAHeightMapCarryWhatFallsOnThem()
    {
        var hill = Spawn(Vector3.Zero, new HeightMapShape3D { MapWidth = 3, MapDepth = 3, MapData = [0, 0, 0, 0, 1, 0, 0, 0, 0] });
        World.Get<LocalTransform>(hill).Scale = new Vector3(4, 1, 4);
        var ground = new ConcavePolygonShape3D { Faces = [new(-5, 0, -5), new(-5, 0, 5), new(5, 0, -5), new(5, 0, -5), new(-5, 0, 5), new(5, 0, 5)] };
        Spawn(new Vector3(20, 0, 0), ground);
        var ball = Spawn(new Vector3(21, 3, 1), new SphereShape3D(), BodyMode.Dynamic);
        _h.RunSeconds(2);

        Assert.True(_h.Query.RayCast(new Vector3(0.2f, 5, 0.2f), new Vector3(0.2f, -5, 0.2f), out var hit));
        Assert.Equal(hill, hit.Entity);
        Assert.InRange(hit.Position.Y, 0.85f, 0.97f); // beside the top
        Assert.InRange(World.Read<LocalTransform>(ball).Translation.Y, 0.45f, 0.56f);
    }

    [Fact]
    public void AMeshIsNoShapeForABodyThatFalls()
    {
        Spawn(Vector3.Zero, new ConcavePolygonShape3D { Faces = [Vector3.Zero, Vector3.UnitX, Vector3.UnitZ] }, BodyMode.Dynamic);
        _h.Run(2); // says so in the log
        Assert.False(_h.Query.RayCast(new Vector3(0.2f, 5, 0.2f), new Vector3(0.2f, -5, 0.2f), out _));
    }

    [Fact]
    public void ALargeMeshOrMapFollowsItsChanges()
    {
        var map = new HeightMapShape3D { MapWidth = 65, MapDepth = 65, MapData = [.. Enumerable.Repeat(1f, 65 * 65)] };
        var mesh = new ConcavePolygonShape3D { Faces = map.GetFaces().ToArray() };
        var apart = new Vector3(100, 0, 0);
        var (first, second) = (Spawn(Vector3.Zero, map), Spawn(apart, mesh));
        _h.Run(1);
        Assert.Equal(1f, HeightUnder(Vector3.Zero), 3);
        Assert.Equal(1f, HeightUnder(apart), 3);

        // Twice: the second comes while the first is being made.
        for (var i = 2; i <= 3; i++)
        {
            map.MapData = [.. Enumerable.Repeat((float)i, 65 * 65)];
            mesh.Faces = [.. mesh.Faces.Select(p => p + Vector3.UnitY)];
            World.Get<Collider3D>(first).Offset = World.Get<Collider3D>(second).Offset = Vector3.Zero; // written, so that they are looked at
            _h.Run(1);
        }

        Assert.Equal(3f, HeightUnder(Vector3.Zero), 3);
        Assert.Equal(3f, HeightUnder(apart), 3);

        float HeightUnder(Vector3 at) =>
            _h.Query.RayCast(at + new Vector3(0.3f, 10, 0.4f), at + new Vector3(0.3f, -10, 0.4f), out var hit) ? hit.Position.Y : float.NaN;
    }

    [Fact]
    public void LayersAndMasksMeetWhenEitherSideLooks()
    {
        var floor = SpawnFloor();
        var ghost = Spawn(new Vector3(-3, 2, 0), new BoxShape3D(), BodyMode.Dynamic);
        World.Get<Body3D>(ghost) = new Body3D(1f) { Layer = CollisionLayers.Layer(2), Mask = 0 };
        var oneWay = Spawn(new Vector3(3, 2, 0), new BoxShape3D(), BodyMode.Dynamic);
        World.Get<Body3D>(oneWay).Mask = 0; // the floor looks for its layer
        _h.RunSeconds(3);
        Assert.True(HeightOf(ghost) < -5);
        Assert.InRange(HeightOf(oneWay), 0.45f, 0.51f);
        Assert.True(World.Read<BodyVelocity3D>(oneWay).Sleeping);

        World.Get<Body3D>(floor).Mask = 0; // also for one that sleeps on it
        World.Get<Body3D>(oneWay).Layer = CollisionLayers.Layer(3);
        _h.RunSeconds(1);
        Assert.True(HeightOf(oneWay) < -1);

        float HeightOf(Entity entity) => World.Read<LocalTransform>(entity).Translation.Y;
    }

    [Fact]
    public void ALockedAxisStays()
    {
        var body = Spawn(new Vector3(5, 10, 0), new BoxShape3D(), BodyMode.Dynamic);
        World.Get<Body3D>(body) = new Body3D(1f) { GravityScale = 0f, LockedAxes = AxisLock.LinearX | AxisLock.AngularX | AxisLock.AngularY | AxisLock.AngularZ };
        World.Get<BodyVelocity3D>(body) = new BodyVelocity3D(new Vector3(3, 3, 0), new Vector3(2, 1, 3));
        _h.RunSeconds(1);

        var place = World.Read<LocalTransform>(body);
        Assert.Equal(5, place.Translation.X, 3);
        Assert.True(place.Translation.Y > 11);
        Assert.Equal(Quaternion.Identity, place.Rotation);
    }

    [Fact]
    public void ASmallBallComesToRestOnALargeBoxWithoutSpinningAway()
    {
        SpawnBox(new Vector3(45, -5, -5.5f), new Vector3(125, 10, 130));
        var ball = Spawn(new Vector3(3.464f, 0.986f, -7.938f), new SphereShape3D { Radius = 0.0446f }, BodyMode.Dynamic);
        _h.RunSeconds(4);

        Assert.True(World.Read<BodyVelocity3D>(ball).Angular.Length() < 1e-3f);
        var at = World.Read<LocalTransform>(ball).Translation;
        Assert.Equal(3.464f, at.X, 3);
        Assert.Equal(-7.938f, at.Z, 3);
        Assert.InRange(at.Y, 0.0446f - 0.0105f, 0.0446f);
    }

    [Fact]
    public void AStoppedTreeStopsItsBodies()
    {
        var box = Spawn(new Vector3(0, 100, 0), new BoxShape3D(), BodyMode.Dynamic);
        _h.Run(5);
        _h.Tree.Paused = true;
        var (at, steps) = (World.Read<GlobalTransform>(box), _h.Space.StepCount);
        _h.Run(10, PhysicsHarness3D.Step * 1.37f);
        Assert.Equal(at, World.Read<GlobalTransform>(box));
        Assert.Equal(steps, _h.Space.StepCount);
    }

    /// <summary>A height map and its triangles as a mesh, side by side: rays from everywhere hit both alike.</summary>
    [Theory]
    [InlineData(17, 17, 1f, 1f, 1f, 0f)]
    [InlineData(12, 7, 1f, 1f, 1f, 0f)] // rays past the shorter side find nothing
    [InlineData(5, 18, 2f, 0.5f, 1.5f, 0.6f)]
    [InlineData(40, 4, 0.5f, 1f, 1f, 0f)] // too long for a square
    [InlineData(3, 9, 1f, 1f, 1f, 0f)]
    [InlineData(9, 9, 1f, 1f, -1f, 0.6f)] // mirrored
    [InlineData(9, 9, -1f, 1f, 1f, 0f)]
    public void HeightMapsAreTheirTriangles(int width, int depth, float x, float y, float z, float turn)
    {
        var rng = new Random(width * 100 + depth);
        var map = new HeightMapShape3D { MapWidth = width, MapDepth = depth, MapData = [.. Enumerable.Range(0, width * depth).Select(_ => rng.NextSingle() * 2f)] };
        var place = new Transform3D(Basis.FromQuaternion(Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn)) *
            new Basis(Vector3.UnitX * x, Vector3.UnitY * y, Vector3.UnitZ * z), new Vector3(3, 1, -2));
        var apart = new Vector3(0, 0, 200);
        Shape3D[] shapes = [map, new ConcavePolygonShape3D { Faces = map.GetFaces().ToArray() }];
        for (var i = 0; i < shapes.Length; i++)
        {
            World.Spawn(new LocalTransform(place.Origin + apart * i, Quaternion.CreateFromAxisAngle(Vector3.UnitY, turn), new Vector3(x, y, z)), new Body3D(BodyMode.Static),
                new Collider3D(shapes[i]));
        }

        _h.Run(1);

        var hits = 0;
        var reach = new Vector3(width, 0, depth) * 0.6f * MathF.Max(MathF.Abs(x), MathF.Abs(z));
        for (var i = 0; i < 1000; i++)
        {
            var from = place.Origin + new Vector3(rng.NextSingle() * 2 - 1, 0, rng.NextSingle() * 2 - 1) * reach + new Vector3(0, i % 4 == 0 ? -6 : 8, 0);
            var to = place.Origin + new Vector3(rng.NextSingle() * 2 - 1, 0, rng.NextSingle() * 2 - 1) * reach + new Vector3(0, i % 4 == 0 ? 8 : -6, 0);
            var found = _h.Query.RayCast(from, to, out var hit);
            var wanted = _h.Query.RayCast(from + apart, to + apart, out var expected);
            if (found != wanted) // only within a hair of an edge
            {
                Assert.True(_h.Query.RayCast(from, to + new Vector3(0.02f, 0, 0.02f), out _) != found || _h.Query.RayCast(from, to - new Vector3(0.02f, 0, 0.02f), out _) != found,
                    $"ray {i}: {found}, its triangles {wanted}");
                continue;
            }

            if (!found)
                continue;
            hits++;
            Assert.InRange(Vector3.Distance(hit.Position + apart, expected.Position), 0f, 0.03f);
        }

        Assert.InRange(hits, 200, 999);
    }

    [Fact]
    public void AShapeWithoutAVolumeDoesNotStopTheOthers()
    {
        Spawn(Vector3.Zero, new ConvexPolygonShape3D { Points = [Vector3.Zero, Vector3.UnitX, Vector3.UnitZ, new(1, 0, 1)] });
        var squashed = Spawn(new Vector3(5, 0, 0), new BoxShape3D(), BodyMode.Dynamic);
        World.Get<LocalTransform>(squashed).Scale = new Vector3(1, 0, 1);
        var sound = SpawnBox(new Vector3(10, 0, 0), Vector3.One);
        _h.Run(5); // says so in the log

        Assert.False(_h.Query.RayCast(new Vector3(5, 5, 0), new Vector3(5, -5, 0), out _));
        Assert.True(_h.Query.RayCast(new Vector3(10, 5, 0), new Vector3(10, -5, 0), out var hit));
        Assert.Equal(sound, hit.Entity);
    }

    [Fact]
    public void ALockedAxisIsNoHindranceToAKinematicBody()
    {
        var body = Spawn(Vector3.Zero, new BoxShape3D(), BodyMode.Kinematic);
        World.Get<Body3D>(body).LockedAxes = AxisLock.LinearX;
        _h.Run(1);
        World.Get<LocalTransform>(body).Translation = new Vector3(3, 0, 0);
        _h.Run(2);
        Assert.True(_h.Query.RayCast(new Vector3(3, 5, 0), new Vector3(3, -5, 0), out _));
    }

    [Fact]
    public void ABallThatRollsOnABoxKeepsItsLineAndSlowsDown()
    {
        SpawnBox(new Vector3(0, -5, 0), new Vector3(100, 10, 100));
        var ball = Spawn(new Vector3(0, 0.04f, 0), new SphereShape3D { Radius = 0.0446f }, BodyMode.Dynamic);
        World.Get<Body3D>(ball).AngularDamping = 0.1f;
        _h.Run(1);
        World.Get<BodyVelocity3D>(ball).Linear = new Vector3(0, 0, -2);
        _h.RunSeconds(3);

        Assert.Equal(0f, World.Read<LocalTransform>(ball).Translation.X, 3);
        Assert.InRange(World.Read<BodyVelocity3D>(ball).Linear.Z, -1.99f, -0.5f);
    }
}
