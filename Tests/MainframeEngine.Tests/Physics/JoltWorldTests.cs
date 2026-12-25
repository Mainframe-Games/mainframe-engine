using System.Numerics;

namespace MainframeEngine.Tests.Physics;

/// <summary>The Jolt simulation under the 3D backend of 2.0 (ADR 0341): steps on the job workers, layers, poses and rays in bulk.</summary>
[Collection(nameof(SerialAllocationGates))]
public sealed class JoltWorldTests
{
    private const float Delta = 1f / 60f;

    [Fact]
    public void JoltIsDeterministicAcrossWorkersAndPlatforms()
    {
        // The constant is the point: every platform that runs these tests must end there. Another version of Jolt may change it.
        const ulong expected = 10544006443210727075;
        foreach (var workers in (int[])[0, 1, 9])
        {
            using var jobs = new JobScheduler(workers, "Jolt test");
            using var world = new JoltWorld(new JoltWorldDesc(), jobs);
            Pile(world, 300);
            for (var i = 0; i < 600; i++)
                Assert.Equal(JoltStepProblems.None, world.Step(Delta));
            Assert.Equal(expected, world.StateHash);
        }
    }

    [Fact]
    public void ABodyRestsOnTheFloorAndItsPoseIsRead()
    {
        using var world = NewWorld();
        using var floor = JoltShape.Box(new Vector3(20, 1, 20));
        using var ball = JoltShape.Sphere(0.5f);
        var ids = new uint[2];
        world.Add(
        [
            new JoltBodyDesc { Shape = floor.Pointer, Position = new Vector3(0, -0.5f, 0) },
            new JoltBodyDesc { Shape = ball.Pointer, Position = new Vector3(1, 3, 2), Motion = JoltMotion.Dynamic, UserData = 7 },
        ], ids);
        for (var i = 0; i < 60; i++)
            world.Step(Delta);

        var poses = new JoltPose[4];
        Assert.Equal(1, world.ReadActive(poses));
        Assert.Equal(7ul, poses[0].UserData);
        Assert.Equal(ids[1], poses[0].Body);
        Assert.InRange(poses[0].Position.Y, 0.45f, 0.52f);
        for (var i = 0; i < 120; i++)
            world.Step(Delta);
        Assert.Equal(0, world.ActiveCount); // asleep

        world.Remove(ids);
        world.ReadPoses(ids, poses);
        Assert.Equal(MfJolt.NoBody, poses[0].Body);
        Assert.Equal(0, world.BodyCount);
    }

    [Theory]
    [InlineData(1u, 2u, 2u, 0u, true)] // only the ball's mask names the floor
    [InlineData(1u, 0u, 2u, 1u, true)] // only the floor's mask names the ball
    [InlineData(1u, 4u, 2u, 4u, false)]
    [InlineData(1u << 31, 0u, 2u, 1u << 31, true)]
    public void EitherMaskIsEnoughForAContact(uint layer, uint mask, uint floorLayer, uint floorMask, bool collides)
    {
        using var world = NewWorld();
        using var floor = JoltShape.Box(new Vector3(20, 1, 20));
        using var ball = JoltShape.Sphere(0.5f);
        var ids = new uint[2];
        world.Add(
        [
            new JoltBodyDesc { Shape = floor.Pointer, Position = new Vector3(0, -0.5f, 0), Layer = floorLayer, Mask = floorMask },
            new JoltBodyDesc { Shape = ball.Pointer, Position = new Vector3(0, 1, 0), Motion = JoltMotion.Dynamic, Layer = layer, Mask = mask },
        ], ids);
        for (var i = 0; i < 90; i++)
            world.Step(Delta);
        var poses = new JoltPose[2];
        world.ReadPoses(ids, poses);
        Assert.Equal(collides, poses[1].Position.Y > 0f);
    }

    [Fact]
    public void AKinematicBodyArrivesAtItsTargetAndCarriesWhatStandsOnIt()
    {
        using var world = NewWorld();
        using var platform = JoltShape.Box(new Vector3(4, 1, 4));
        using var crate = JoltShape.Box(Vector3.One);
        var ids = new uint[2];
        world.Add(
        [
            new JoltBodyDesc { Shape = platform.Pointer, Position = new Vector3(0, -0.5f, 0), Motion = JoltMotion.Kinematic, Friction = 1f },
            new JoltBodyDesc { Shape = crate.Pointer, Position = new Vector3(0, 0.5f, 0), Motion = JoltMotion.Dynamic, Friction = 1f },
        ], ids);
        var target = new JoltPose { Body = ids[0], Rotation = Quaternion.Identity };
        for (var i = 1; i <= 120; i++)
        {
            target.Position = new Vector3(i / 60f, -0.5f, 0);
            world.MoveKinematic([target], Delta);
            world.Step(Delta);
        }

        var poses = new JoltPose[2];
        world.ReadPoses(ids, poses);
        Assert.Equal(2f, poses[0].Position.X, 3);
        Assert.InRange(poses[1].Position.X, 1.8f, 2.05f);
    }

    [Fact]
    public void ManyRaysHitWhatOneRayHits()
    {
        using var jobs = new JobScheduler(3, "Jolt test");
        using var world = new JoltWorld(new JoltWorldDesc(), jobs);
        var ids = Pile(world, 300);
        for (var i = 0; i < 60; i++)
            world.Step(Delta);

        var rays = new JoltRay[1000];
        for (var i = 0; i < rays.Length; i++)
            rays[i] = new JoltRay { From = new Vector3(i % 40 * 0.25f - 1, 30, i / 40 * 0.4f - 1), Along = new Vector3(0, -40, 0), Mask = i % 5 == 0 ? 2u : 1u };
        var hits = new JoltRayHit[rays.Length];
        world.CastRays(rays, hits);
        var one = new JoltRayHit[1];
        for (var i = 0; i < rays.Length; i++)
        {
            world.CastRays(rays.AsSpan(i, 1), one);
            Assert.Equal(one[0].Body, hits[i].Body);
            Assert.Equal(one[0].Position, hits[i].Position);
        }

        Assert.Contains(hits, h => h.Body == ids[0] && h.Normal.Y > 0.99f); // the ground
        Assert.Contains(hits, h => h.UserData > 0);
        Assert.All(hits.Where((_, i) => i % 5 == 0), h => Assert.Equal(MfJolt.NoBody, h.Body));
    }

    [Fact]
    public void StepsPosesAndRaysAllocateNothing()
    {
        using var jobs = new JobScheduler(3, "Jolt test");
        using var world = new JoltWorld(new JoltWorldDesc(), jobs);
        Pile(world, 300);
        var poses = new JoltPose[300];
        var rays = new JoltRay[1000];
        Array.Fill(rays, new JoltRay { From = new Vector3(0, 30, 0), Along = new Vector3(0, -40, 0), Mask = 1 });
        var hits = new JoltRayHit[rays.Length];
        Frame(30);
        Assert.Equal(0, AllocationGate.SmallestWindow(() => Frame(60), () => jobs.WorkerAllocatedBytes));

        void Frame(int count)
        {
            for (var i = 0; i < count; i++)
            {
                world.Step(Delta);
                world.ReadActive(poses);
                world.CastRays(rays, hits);
            }
        }
    }

    [Fact]
    public void MistakesAreRefused()
    {
        using var world = NewWorld(maxBodies: 8);
        using var ball = JoltShape.Sphere(0.5f);
        var ids = new uint[9];
        Assert.Throws<ArgumentException>(() => world.Add([new JoltBodyDesc()], ids));
        Assert.Throws<ArgumentException>(() => world.Add([new JoltBodyDesc { Shape = ball.Pointer, Position = new Vector3(float.NaN, 0, 0) }], ids));
        var many = new JoltBodyDesc[9];
        Array.Fill(many, new JoltBodyDesc { Shape = ball.Pointer });
        Assert.Throws<InvalidOperationException>(() => world.Add(many, ids));
        Assert.Equal(0, world.BodyCount);
        Assert.Throws<ArgumentException>(() => JoltShape.Box(Vector3.Zero));
        Assert.Throws<ArgumentException>(() => JoltShape.Mesh([Vector3.Zero], [0, 1, 2]));
        world.Dispose();
        Assert.Throws<ObjectDisposedException>(() => world.Step(Delta));
    }

    private static JoltWorld NewWorld(uint maxBodies = 1024) => new(new JoltWorldDesc { MaxBodies = maxBodies });

    /// <summary>A static triangle ground and boxes, spheres, capsules, cylinders and hulls in the air above it.</summary>
    private static uint[] Pile(JoltWorld world, int count)
    {
        using var ground = JoltShape.Mesh([new(-50, 0, -50), new(50, 0, -50), new(50, 0, 50), new(-50, 0, 50)], [0, 2, 1, 0, 3, 2]);
        using var box = JoltShape.Box(Vector3.One);
        using var ball = JoltShape.Sphere(0.5f);
        using var capsule = JoltShape.Capsule(1.2f, 0.3f);
        using var cylinder = JoltShape.Cylinder(1f, 0.4f);
        using var hull = JoltShape.Convex([new(-0.5f, -0.4f, -0.5f), new(0.5f, -0.4f, -0.5f), new(0, -0.4f, 0.6f), new(0, 0.6f, 0)]);
        nint[] shapes = [box.Pointer, ball.Pointer, capsule.Pointer, cylinder.Pointer, hull.Pointer];
        var bodies = new JoltBodyDesc[count + 1];
        bodies[0] = new JoltBodyDesc { Shape = ground.Pointer };
        for (var i = 0; i < count; i++)
        {
            bodies[i + 1] = new JoltBodyDesc
            {
                Shape = shapes[i % shapes.Length],
                Position = new Vector3(i % 6 * 1.25f, 1f + i / 36 * 1.25f, i / 6 % 6 * 1.25f),
                Motion = JoltMotion.Dynamic,
                UserData = (ulong)i + 1,
            };
        }

        var ids = new uint[bodies.Length];
        world.Add(bodies, ids);
        return ids;
    }
}
