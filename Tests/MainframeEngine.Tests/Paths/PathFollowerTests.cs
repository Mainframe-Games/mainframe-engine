using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Paths;

/// <summary>Entities that follow a curve (#369, ADR 0215, G13), and <see cref="ResourceHandle{T}"/>.</summary>
public sealed class PathFollowerTests
{
    private static readonly GameTime s_step = new() { DeltaTime = 1f / 60f, FrameCount = 1 };

    private static Curve3D Rail(bool closed)
    {
        var curve = new Curve3D { UpVectorEnabled = true };
        curve.SetSmoothPoints([new(0, 0, 0), new(6, 2, 0), new(8, 3, 6), new(0, 1, 9)], closed);
        curve.SetPointTilt(1, 0.4f);
        return curve;
    }

    private static Curve2D Track()
    {
        var curve = new Curve2D();
        curve.SetSmoothPoints([new(0, 0), new(300, 40), new(320, 300), new(0, 280)], false);
        return curve;
    }

    private static SceneTree NewTree()
    {
        var tree = new SceneTree(new ServerRegistry());
        PathFollowers.AddSystems(tree.Schedules);
        return tree;
    }

    private static ResourceHandle<Curve3D> Curve(params ReadOnlySpan<Vector3> points)
    {
        var curve = new Curve3D { BakeInterval = 0.05f };
        foreach (var point in points)
            curve.AddPoint(point);
        return ResourceHandle.Of(curve);
    }

    // 10 m along +X, then up 10 m if it climbs.
    private static ResourceHandle<Curve3D> Line(bool climbs = false) => climbs ? Curve(default, new(10, 0, 0), new(10, 10, 0)) : Curve(default, new(10, 0, 0));

    // 100 px along +X, then 100 px down (+Y).
    private static ResourceHandle<Curve2D> LineAndTurn()
    {
        var curve = new Curve2D { BakeInterval = 0.5f };
        curve.AddPoint(Vector2.Zero);
        curve.AddPoint(new Vector2(100, 0));
        curve.AddPoint(new Vector2(100, 100));
        return ResourceHandle.Of(curve);
    }

    private static LocalTransform PlaceOf(ref PathFollower3D follower, LocalTransform? from = null)
    {
        var place = from ?? LocalTransform.Identity;
        PathFollowers.Advance(ref place, ref follower, 0f);
        return place;
    }

    private static LocalTransform2D PlaceOf(ref PathFollower2D follower, LocalTransform2D? from = null)
    {
        var place = from ?? LocalTransform2D.Identity;
        PathFollowers.Advance(ref place, ref follower, 0f);
        return place;
    }

    private static Vector3 Turned(in LocalTransform place, Vector3 axis) => Vector3.Transform(axis, place.Rotation);

    private static void AssertNear(Vector3 expected, Vector3 actual) => Assert.Equal(0f, Vector3.Distance(expected, actual), 1e-3f);

    [Fact]
    public void ProgressPlacesItAndLeavesItsScale()
    {
        var follower = new PathFollower3D(Line(), 0f) { Progress = 4f };
        var place = PlaceOf(ref follower, new LocalTransform(Vector3.One) { Scale = new Vector3(2) });
        AssertNear(new Vector3(4, 0, 0), place.Translation);
        AssertNear(Vector3.UnitX, Turned(place, -Vector3.UnitZ)); // -Z goes along the curve
        Assert.Equal(new Vector3(2), place.Scale);

        var flat = new PathFollower2D(LineAndTurn(), 0f) { Progress = 150f, Cubic = false };
        var place2D = PlaceOf(ref flat, new LocalTransform2D(Vector2.One) { Scale = new Vector2(2) });
        Assert.Equal(0f, Vector2.Distance(new Vector2(100, 50), place2D.Translation), 1e-3f);
        Assert.Equal(MathF.PI / 2, place2D.Rotation, 3); // +X goes along the curve, here down
        Assert.Equal(new Vector2(2), place2D.Scale);
    }

    [Theory]
    [InlineData(true, 12f, 2f)]
    [InlineData(true, -1f, 9f)]
    [InlineData(false, 12f, 10f)]
    [InlineData(false, -1f, 0f)]
    [InlineData(true, float.NaN, 0f)]
    public void ProgressWrapsOrStopsAtTheEnds(bool loop, float progress, float expected)
    {
        var follower = new PathFollower3D(Line(), 0f) { Progress = progress, Loop = loop };
        PlaceOf(ref follower);
        Assert.Equal(expected, follower.Progress, 3);
        var flat = new PathFollower2D(LineAndTurn(), 0f) { Progress = progress * 20f, Loop = loop };
        PlaceOf(ref flat);
        Assert.Equal(expected * 20f, flat.Progress, 2);
    }

    [Fact]
    public void AnOffsetIsInItsOwnFrame()
    {
        var follower = new PathFollower3D(Line(), 0f) { Progress = 5f, Offset = new Vector2(1, 2) };
        AssertNear(new Vector3(5, 2, 1), PlaceOf(ref follower).Translation); // it looks along +X, so its right is +Z

        var flat = new PathFollower2D(LineAndTurn(), 0f) { Progress = 150f, Offset = new Vector2(5, 10), Cubic = false };
        Assert.Equal(0f, Vector2.Distance(new Vector2(90, 55), PlaceOf(ref flat).Translation), 1e-3f); // it goes down, so its down is -X
        flat.Rotates = false;
        var place = PlaceOf(ref flat, new LocalTransform2D(Vector2.Zero, 0.3f));
        Assert.Equal((new Vector2(105, 60), 0.3f), (place.Translation, place.Rotation));
    }

    [Fact]
    public void ItTurnsAsItsModeSays()
    {
        var follower = new PathFollower3D(Line(climbs: true), 0f) { Progress = 15f, Cubic = false, RotationMode = PathRotationMode.XY };
        AssertNear(Vector3.UnitY, Turned(PlaceOf(ref follower), -Vector3.UnitZ));
        follower.RotationMode = PathRotationMode.Y;
        AssertNear(-Vector3.UnitZ, Turned(PlaceOf(ref follower), -Vector3.UnitZ)); // straight up is no direction on the ground
        follower.Progress = 5f;
        AssertNear(Vector3.UnitX, Turned(PlaceOf(ref follower), -Vector3.UnitZ));
        follower.RotationMode = PathRotationMode.None;
        var own = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.3f);
        Assert.Equal(own, PlaceOf(ref follower, new LocalTransform(Vector3.Zero, own)).Rotation);
    }

    [Fact]
    public void ItRollsWithTheTiltOfTheCurve()
    {
        var follower = new PathFollower3D(Line(), 0f) { Progress = 5f };
        follower.Curve.Value!.SetPointTilt(0, MathF.PI / 2);
        follower.Curve.Value.SetPointTilt(1, MathF.PI / 2);
        Assert.Equal(0f, Turned(PlaceOf(ref follower), Vector3.UnitY).Y, 3);
        follower.Tilt = false;
        AssertNear(Vector3.UnitY, Turned(PlaceOf(ref follower), Vector3.UnitY));
    }

    [Fact]
    public void AnOrientedOneNeverFlips()
    {
        var curve = new Curve3D { BakeInterval = 0.05f, UpVectorEnabled = true };
        curve.SetSmoothPoints([new(0, 0, 0), new(10, 0, 0), new(10, 10, 0), new(0, 10, 0)], closed: false);
        var follower = new PathFollower3D(ResourceHandle.Of(curve), 0f) { RotationMode = PathRotationMode.Oriented };
        var before = Vector3.UnitY;
        for (; follower.Progress < curve.GetBakedLength() - 0.25f; follower.Progress += 0.25f)
        {
            var up = Turned(PlaceOf(ref follower), Vector3.UnitY);
            Assert.True(Vector3.Dot(up, before) > 0.95f, $"up flips at {follower.Progress}");
            before = up;
        }
    }

    [Fact]
    public void ItGoesAtItsSpeedAndSaysWhenItLoops()
    {
        var tree = NewTree();
        var entity = tree.World.Spawn(LocalTransform.Identity, new PathFollower3D(Line(), 6f)); // 0.1 m a frame
        var flat = tree.World.Spawn(LocalTransform2D.Identity, new PathFollower2D(LineAndTurn(), 120f)); // 2 px a frame
        var loops = (0, 0);
        for (var i = 0; i < 120; i++)
        {
            tree.Tick(s_step);
            loops.Item1 += tree.World.Read<PathFollower3D>(entity).Event == PathStepEvent.Looped ? 1 : 0;
            loops.Item2 += tree.World.Read<PathFollower2D>(flat).Event == PathStepEvent.Looped ? 1 : 0;
            if (i == 29)
                Assert.Equal((3f, 60f), (tree.World.Read<PathFollower3D>(entity).Progress, tree.World.Read<PathFollower2D>(flat).Progress), Near);
        }

        Assert.Equal((2f, 40f), (tree.World.Read<PathFollower3D>(entity).Progress, tree.World.Read<PathFollower2D>(flat).Progress), Near);
        Assert.Equal((1, 1), loops);
        AssertNear(new Vector3(2, 0, 0), tree.World.Read<LocalTransform>(entity).Translation);
        tree.Shutdown();
    }

    private static bool Near((float, float) a, (float, float) b) => MathF.Abs(a.Item1 - b.Item1) < 0.01f && MathF.Abs(a.Item2 - b.Item2) < 0.05f;

    [Fact]
    public void WithoutALoopItStopsOrTurnsBack()
    {
        var place = LocalTransform.Identity;
        var follower = new PathFollower3D(Line(), 60f) { Loop = false };
        var ends = 0;
        void Go(int frames)
        {
            for (var i = 0; i < frames; i++)
            {
                PathFollowers.Advance(ref place, ref follower, 1f / 60f);
                ends += follower.Event == PathStepEvent.EndReached ? 1 : 0;
            }
        }

        Go(15);
        Assert.Equal((10f, 1), (MathF.Round(follower.Progress, 3), ends)); // told once
        (follower.Progress, follower.PingPong) = (8f, true);
        Go(3); // 9, 10, and back to 9
        Assert.Equal((9f, 2), (MathF.Round(follower.Progress, 3), ends));
        Go(2);
        Assert.Equal(7f, place.Translation.X, 3);

        var flat = new PathFollower2D(LineAndTurn(), 600f) { Loop = false, PingPong = true, Progress = 180f };
        var place2D = LocalTransform2D.Identity;
        for (var i = 0; i < 4; i++)
            PathFollowers.Advance(ref place2D, ref flat, 1f / 60f);
        Assert.Equal(180f, flat.Progress, 2); // 190, 200, 190, 180
    }

    [Fact]
    public void OnTheFixedTickItGoesAsFarAsTheSteps()
    {
        var tree = NewTree();
        var entity = tree.World.Spawn(LocalTransform.Identity, new PathFollower3D(Line(), 6f) { FixedStep = true });
        var flat = tree.World.Spawn(LocalTransform2D.Identity, new PathFollower2D(LineAndTurn(), 90f) { FixedStep = true });
        for (var i = 0; i < 50; i++)
        {
            tree.Tick(new GameTime { DeltaTime = 1f / 144f, FrameCount = 1 }); // most frames have no step
            var steps = tree.World.Read<PathFollower3D>(entity).Progress / 0.1f;
            Assert.Equal(MathF.Round(steps), steps, 3);
        }

        Assert.Equal(20 * 0.1f, tree.World.Read<PathFollower3D>(entity).Progress, 0.11f);
        Assert.Equal(20 * 1.5f, tree.World.Read<PathFollower2D>(flat).Progress, 1.6f);
        tree.Shutdown();
    }

    [Fact]
    public void ItGoesToAnotherCurveAndStaysWithoutOne()
    {
        var follower = new PathFollower3D(Line(), 0f) { Progress = 5f };
        follower.Curve.Value!.SetPointPosition(1, new Vector3(0, 0, 10));
        AssertNear(new Vector3(0, 0, 5), PlaceOf(ref follower).Translation);
        follower.Curve = Line(climbs: true);
        AssertNear(new Vector3(5, 0, 0), PlaceOf(ref follower).Translation);
        (follower.Curve, follower.Speed) = (default, 100f);
        Assert.Equal(new Vector3(3, 4, 5), PlaceOf(ref follower, new LocalTransform(new Vector3(3, 4, 5))).Translation);
    }

    [Fact]
    public void FollowersAndTheirCurvesAreSaved()
    {
        using var world = new World();
        var rail = Rail(closed: true);
        var track = Track();
        track.BakeInterval = 2.5f;
        var a = world.Spawn(LocalTransform.Identity, new PathFollower3D(ResourceHandle.Of(rail), 4f) { Loop = false, RotationMode = PathRotationMode.Y, Offset = new Vector2(1.5f, 0), FixedStep = true });
        var b = world.Spawn(LocalTransform2D.Identity, new PathFollower2D(ResourceHandle.Of(track), 40f) { Rotates = false, PingPong = true });
        using var loaded = new World();
        var there = EntityScene.Parse(EntityScene.FromWorld(world, new Dictionary<string, Entity> { ["a"] = a, ["b"] = b }).ToJson()).Spawn(loaded);

        var follower = loaded.Read<PathFollower3D>(there["a"]);
        Assert.Equal((4f, false, PathRotationMode.Y, new Vector2(1.5f, 0), true), (follower.Speed, follower.Loop, follower.RotationMode, follower.Offset, follower.FixedStep));
        var curve = follower.Curve.Value!;
        Assert.Equal((true, true), (curve.Closed, curve.UpVectorEnabled));
        Assert.Equal(rail.Points, curve.Points);
        Assert.Equal(rail.GetBakedLength(), curve.GetBakedLength(), 3);
        var flat = loaded.Read<PathFollower2D>(there["b"]);
        Assert.Equal((40f, false, true, 2.5f), (flat.Speed, flat.Rotates, flat.PingPong, flat.Curve.Value!.BakeInterval));
        Assert.Equal(track.Points, flat.Curve.Value.Points);
    }

    [Fact]
    public void AChangedCurveIsBakedOnceForManyFollowersAndAMovedPathCarriesThem()
    {
        var tree = NewTree();
        var curve = Rail(closed: true);
        var handle = ResourceHandle.Of(curve);
        var path = tree.World.Spawn(LocalTransform.Identity, default(GlobalTransform));
        var entities = new Entity[5000];
        for (var i = 0; i < entities.Length; i++)
            entities[i] = tree.World.Spawn(LocalTransform.Identity, default(GlobalTransform), new Parent(path), new PathFollower3D(handle, 3f) { Progress = i % 20 });
        for (var frame = 0; frame < 30; frame++)
        {
            curve.SetPointPosition(1, new Vector3(6, 2 + frame * 0.1f, 0)); // the workers find it changed at the same time
            tree.World.Set(path, new LocalTransform(new Vector3(frame, 0, 0)));
            tree.Tick(s_step);
            for (var i = 0; i < entities.Length; i += 7)
            {
                var at = curve.SampleBaked(tree.World.Read<PathFollower3D>(entities[i]).Progress, cubic: true);
                Assert.Equal(at, tree.World.Read<LocalTransform>(entities[i]).Translation);
                Assert.Equal(at.X + frame, tree.World.Read<GlobalTransform>(entities[i]).Translation.X, 1e-4f);
            }
        }

        tree.Shutdown();
    }

    [Fact]
    public void AReleasedCurveLeavesItsFollowersWhereTheyAre()
    {
        var tree = NewTree();
        var curve = Rail(closed: false);
        var handle = ResourceHandle.Of(curve);
        Assert.Equal(handle, ResourceHandle.Of(curve));
        Assert.Same(curve, handle.Value);
        var entity = tree.World.Spawn(LocalTransform.Identity, new PathFollower3D(handle, 5f));
        tree.Tick(s_step);
        var at = tree.World.Read<LocalTransform>(entity).Translation;
        Assert.True(ResourceHandle.Release(curve));
        Assert.False(ResourceHandle.Release(curve));
        var other = ResourceHandle.Of(Rail(closed: true)); // may take the free place
        Assert.Null(handle.Value);
        Assert.NotEqual(handle, other);
        Assert.Null(default(ResourceHandle<Curve3D>).Value);
        tree.Tick(s_step);
        Assert.Equal(at, tree.World.Read<LocalTransform>(entity).Translation);
        tree.Shutdown();
    }

    [Fact]
    public void FollowingAllocatesNothing()
    {
        var tree = NewTree();
        var handle = ResourceHandle.Of(Rail(closed: true));
        var flat = ResourceHandle.Of(Track());
        for (var i = 0; i < 2000; i++)
        {
            tree.World.Spawn(LocalTransform.Identity, new PathFollower3D(handle, 5f) { Progress = i * 0.01f, RotationMode = (PathRotationMode)(i % 5), FixedStep = i % 2 == 0 });
            tree.World.Spawn(LocalTransform2D.Identity, new PathFollower2D(flat, 50f) { Progress = i * 0.1f, Rotates = i % 2 == 0 });
        }

        for (var i = 0; i < 60; i++)
            tree.Tick(s_step);
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 30; i++)
                tree.Tick(s_step);
        }));
        tree.Shutdown();
    }
}
