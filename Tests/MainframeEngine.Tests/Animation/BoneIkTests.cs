using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Animation;

/// <summary>IK on the bones of entities (docs/animation/entities.md#ik): goals out of reach, part of the influence, targets that move, 0 B.</summary>
public sealed class BoneIkTests : IDisposable
{
    private static readonly GameTime Frame = new() { DeltaTime = 1f / 60f };

    private readonly SceneTree _tree = new(new ServerRegistry());
    private readonly Rig _rig = new()
    {
        BoneNames = ["Pelvis", "Hip", "Knee", "Foot", "Toe"],
        BoneParents = [-1, 0, 1, 2, 3],
        BoneRests =
        [
            At(0f, 1f, 0f), Transform3D.FromTrs(new Vector3(0.1f, 0f, 0f), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.1f), Vector3.One),
            Transform3D.FromTrs(new Vector3(0f, -0.5f, 0f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.2f), Vector3.One), At(0f, -0.5f, 0f), At(0f, 0f, 0.1f),
        ],
    };

    private World World => _tree.World;

    public void Dispose() => _tree.Shutdown();

    private static Transform3D At(float x, float y, float z) => new(Basis.Identity, new Vector3(x, y, z));

    private static LocalTransform Place(Vector3 at, float yaw = 0f) => new(at, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw), Vector3.One);

    private Entity Walker(Vector3 at, float yaw = 0f) => World.Spawn(Place(at, yaw), default(GlobalTransform), new Skeleton(ResourceHandle.Of(_rig)));

    private static BoneIk Leg(Entity walker) => new(walker, "Hip", "Knee", "Foot");

    private Vector3 FootOf(Entity walker) =>
        (World.Read<GlobalTransform>(walker).ToTransform3D() * World.Skeletons.PoseOf(walker)!.GlobalOf(3)).Origin;

    private static void AssertNear(Vector3 expected, Vector3 actual, float within = 1e-3f) => Assert.True(Vector3.Distance(expected, actual) < within, $"expected {expected}, got {actual}");

    // A straight leg from (0, 1, 0), half a metre to the knee and half to the foot, that bends towards +Z.
    private (Entity Leg, Entity Goal, SkeletonPose Pose) StraightLeg(Vector3 goal, float influence = 1f)
    {
        var rig = new Rig { BoneNames = ["Hip", "Knee", "Foot"], BoneParents = [-1, 0, 1], BoneRests = [At(0f, 1f, 0f), At(0f, -0.5f, 0f), At(0f, -0.5f, 0f)] };
        var walker = World.Spawn(Place(Vector3.Zero), default(GlobalTransform), new Skeleton(ResourceHandle.Of(rig)));
        var target = World.Spawn(Place(goal));
        var leg = World.Spawn(Leg(walker) with { Target = target, Pole = World.Spawn(Place(new Vector3(0f, 0.7f, 2f))), Influence = influence });
        _tree.Tick(Frame);
        return (leg, target, World.Skeletons.PoseOf(walker)!);
    }

    [Fact]
    public void TheFootReachesItsGoalWithTheKneeTowardsThePoleAndTheBonesKeepTheirLength()
    {
        var goal = new Vector3(0.3f, 0.3f, 0.2f);
        var (leg, _, pose) = StraightLeg(goal);
        AssertNear(goal, pose.GlobalOf(2).Origin);
        Assert.InRange(World.Read<BoneIk>(leg).Distance, 0f, 1e-3f);
        var knee = pose.GlobalOf(1).Origin;
        Assert.True(knee.Z > 0.05f, $"{knee}");
        Assert.Equal(0.5f, Vector3.Distance(new Vector3(0f, 1f, 0f), knee), 3);
        Assert.Equal(0.5f, Vector3.Distance(knee, goal), 3);
    }

    [Fact]
    public void AGoalOutOfReachStraightensTheLegTowardsIt()
    {
        var (leg, _, pose) = StraightLeg(new Vector3(2f, 1f, 0f));
        AssertNear(new Vector3(1f, 1f, 0f), pose.GlobalOf(2).Origin, 0.02f);
        Assert.InRange(World.Read<BoneIk>(leg).Distance, 0.99f, 1.02f);
    }

    [Fact]
    public void APartOfTheInfluenceStopsOnTheWayAndNoneLeavesThePose()
    {
        var goal = new Vector3(0.3f, 0.3f, 0.2f);
        var (leg, target, pose) = StraightLeg(goal, influence: 0.5f);
        var foot = pose.GlobalOf(2).Origin;
        Assert.InRange(Vector3.Distance(foot, goal), 0.05f, Vector3.Distance(Vector3.Zero, goal) - 0.05f);
        for (var i = 0; i < 5; i++) // posed anew each frame, as a clip does: always from there, not from the last result
        {
            pose.SetRotation(0, Quaternion.Identity);
            _tree.Tick(Frame);
            AssertNear(foot, pose.GlobalOf(2).Origin, 1e-5f);
        }

        World.Set(target, Place(goal, 0.7f));
        World.Get<BoneIk>(leg) = World.Read<BoneIk>(leg) with { Influence = 1f, TurnsEnd = true };
        _tree.Tick(Frame);
        Assert.InRange(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(pose.GlobalOf(2).Basis.GetRotation()), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f))), 0.9999f, 1.0001f);

        World.Get<BoneIk>(leg).Influence = 0f;
        _tree.Tick(Frame);
        AssertNear(Vector3.Zero, pose.GlobalOf(2).Origin, 1e-5f);
        Assert.Equal(Quaternion.Identity, pose.GetRotation(1));
    }

    [Fact]
    public void ALimbsOwnEntityIsItsGoalAndMayBeAttached()
    {
        var walker = Walker(new Vector3(1f, 0f, 0f));
        var cart = World.Spawn(Place(new Vector3(0f, 0.2f, 0f)), default(GlobalTransform));
        World.Spawn(Place(new Vector3(1.1f, 0f, 0.1f)), default(GlobalTransform), new Parent(cart), Leg(walker));
        _tree.Tick(Frame);
        AssertNear(new Vector3(1.1f, 0.2f, 0.1f), FootOf(walker));
        World.Get<LocalTransform>(cart).Translation = new Vector3(0f, 0.3f, 0.2f); // moved in this frame, seen in this frame
        _tree.Tick(Frame);
        AssertNear(new Vector3(1.1f, 0.3f, 0.3f), FootOf(walker));
    }

    [Fact]
    public void APoseNobodyTouchesIsNotSolvedAgain()
    {
        var walker = Walker(Vector3.Zero);
        var leg = World.Spawn(Place(new Vector3(0.1f, 0.3f, 0.1f)), Leg(walker) with { Influence = 0.5f });
        _tree.Tick(Frame);
        var pose = World.Skeletons.PoseOf(walker)!;
        var (version, foot) = (pose.Version, FootOf(walker));
        for (var i = 0; i < 5; i++)
            _tree.Tick(Frame);
        Assert.Equal(version, pose.Version);
        World.Get<LocalTransform>(leg).Translation.Y = 0.31f;
        _tree.Tick(Frame);
        Assert.NotEqual(version, pose.Version);
        Assert.True(Vector3.Distance(foot, FootOf(walker)) < 0.02f, "half way from the pose as it was, not from the last result");
        World.Get<LocalTransform>(leg).Translation.Y = 0.3f;
        _tree.Tick(Frame);
        AssertNear(foot, FootOf(walker), 1e-5f);

        World.Despawn(leg);
        pose.SetRotation(1, Quaternion.Identity);
        _tree.Tick(Frame);
        Assert.Equal(Quaternion.Identity, pose.GetRotation(1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void ACrowdReachesItsGoalsAndAllocatesNothing(int workers)
    {
        using var world = new World();
        using var jobs = new JobScheduler(workers, "Bone IK test");
        const int count = 60;
        var walkers = new Entity[count];
        var legs = new Entity[count];
        for (var i = 0; i < count; i++)
        {
            walkers[i] = world.Spawn(Place(new Vector3(i, 0f, 0f)), default(GlobalTransform), new Skeleton(ResourceHandle.Of(_rig)));
            legs[i] = world.Spawn(Place(new Vector3(i + 0.1f, 0.2f, 0f)), Leg(walkers[i]));
        }

        var frame = 0;
        void Step()
        {
            frame++;
            foreach (var leg in legs)
                world.Get<LocalTransform>(leg).Translation.Y = 0.2f + (0.1f * MathF.Sin(frame * 0.1f));
            world.PropagateTransforms(jobs);
        }

        for (var i = 0; i < 5; i++)
            Step();
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 20; i++)
                Step();
        }));
        foreach (var leg in legs)
            Assert.InRange(world.Read<BoneIk>(leg).Distance, 0f, 1e-3f);
    }
}
