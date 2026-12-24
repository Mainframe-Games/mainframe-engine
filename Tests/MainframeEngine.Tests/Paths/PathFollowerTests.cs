using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Paths;

/// <summary>#369: a follower that is an entity goes exactly where the node does, and <see cref="ResourceHandle{T}"/>.</summary>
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

    private static SceneTree NewTree(out Node3D scene)
    {
        var tree = new SceneTree(new ServerRegistry());
        scene = new Node3D { Name = "Scene" };
        tree.ChangeScene(scene);
        PathFollowers.AddSystems(tree.Schedules);
        return tree;
    }

    [Fact]
    public void OnTheFixedTickItGoesWhereAPhysicsFollowerGoes()
    {
        var tree = NewTree(out var scene);
        var (rail, track) = (Rail(closed: false), Track());
        var node = new PathFollow3D { Speed = 6f, ProcessCallback = PathProcessCallback.Physics };
        var flat = new PathFollow2D { Speed = 90f, ProcessCallback = PathProcessCallback.Physics };
        var path = new Path3D { Curve = rail };
        path.AddChild(node);
        scene.AddChild(path);
        var path2D = new Path2D { Curve = track };
        path2D.AddChild(flat);
        scene.AddChild(path2D);
        var entity = tree.World.Spawn(LocalTransform.Identity, new PathFollower3D(ResourceHandle.Of(rail), 6f) { FixedStep = true });
        var entity2D = tree.World.Spawn(LocalTransform2D.Identity, new PathFollower2D(ResourceHandle.Of(track), 90f) { FixedStep = true });
        for (var i = 0; i < 50; i++)
        {
            tree.Tick(new GameTime { DeltaTime = 1f / 144f, FrameCount = 1 }); // most frames have no step
            Assert.Equal((node.Progress, node.Position), (tree.World.Read<PathFollower3D>(entity).Progress, tree.World.Read<LocalTransform>(entity).Translation));
            Assert.Equal((flat.Progress, flat.Position), (tree.World.Read<PathFollower2D>(entity2D).Progress, tree.World.Read<LocalTransform2D>(entity2D).Translation));
        }

        Assert.Equal(20 * 6f / 60f, node.Progress, 0.11f);
        tree.Shutdown();
    }

    [Theory]
    [InlineData(PathRotationMode.None, true, false, 5f)]
    [InlineData(PathRotationMode.Y, false, true, 7f)]
    [InlineData(PathRotationMode.XY, false, false, 9f)]
    [InlineData(PathRotationMode.XYZ, true, false, -6f)]
    [InlineData(PathRotationMode.Oriented, false, true, -8f)]
    public void AnEntityGoesWhereTheNodeGoes(PathRotationMode mode, bool loop, bool pingPong, float speed)
    {
        var tree = NewTree(out var scene);
        var curve = Rail(closed: false);
        var path = new Path3D { Curve = curve };
        scene.AddChild(path);
        var node = new PathFollow3D { Speed = speed, RotationMode = mode, Loop = loop, PingPong = pingPong, HOffset = 0.5f, VOffset = 0.25f, Progress = 2f };
        var (looped, ended) = (0, 0);
        node.Looped += () => looped++;
        node.EndReached += () => ended++;
        path.AddChild(node);
        var entity = tree.World.Spawn(LocalTransform.Identity, new PathFollower3D(ResourceHandle.Of(curve), speed)
        {
            RotationMode = mode,
            Loop = loop,
            PingPong = pingPong,
            Offset = new Vector2(0.5f, 0.25f),
            Progress = 2f,
        });
        var (entityLooped, entityEnded) = (0, 0);
        for (var i = 0; i < 600; i++)
        {
            tree.Tick(s_step);
            var transform = tree.World.Read<LocalTransform>(entity);
            var follower = tree.World.Read<PathFollower3D>(entity);
            Assert.Equal(node.Position, transform.Translation);
            Assert.Equal(node.Rotation, transform.Rotation);
            Assert.Equal(node.Progress, follower.Progress);
            entityLooped += follower.Event == PathStepEvent.Looped ? 1 : 0;
            entityEnded += follower.Event == PathStepEvent.EndReached ? 1 : 0;
        }

        Assert.Equal((looped, ended), (entityLooped, entityEnded));
        Assert.True(looped + ended > 0);
        tree.Shutdown();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void In2DToo(bool rotates)
    {
        var tree = NewTree(out var scene);
        var curve = Track();
        var path = new Path2D { Curve = curve };
        scene.AddChild(path);
        var node = new PathFollow2D { Speed = 200f, Rotates = rotates, Loop = false, PingPong = true, HOffset = 5f, VOffset = -3f };
        path.AddChild(node);
        var entity = tree.World.Spawn(LocalTransform2D.Identity, new PathFollower2D(ResourceHandle.Of(curve), 200f)
        {
            Rotates = rotates,
            Loop = false,
            PingPong = true,
            Offset = new Vector2(5f, -3f),
        });
        for (var i = 0; i < 600; i++)
        {
            tree.Tick(s_step);
            var transform = tree.World.Read<LocalTransform2D>(entity);
            Assert.Equal(node.Position, transform.Translation);
            Assert.Equal(node.Rotation, transform.Rotation);
        }

        tree.Shutdown();
    }

    [Fact]
    public void AChangedCurveIsBakedOnceForManyFollowersAndAMovedPathCarriesThem()
    {
        var tree = NewTree(out _);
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
        var tree = NewTree(out _);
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
        var tree = NewTree(out _);
        var handle = ResourceHandle.Of(Rail(closed: true));
        for (var i = 0; i < 2000; i++)
            tree.World.Spawn(LocalTransform.Identity, new PathFollower3D(handle, 5f) { Progress = i * 0.01f });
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
