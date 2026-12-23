using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Animation;

/// <summary>Skeletons of entities: their poses, and what stands on their bones (docs/animation/entities.md).</summary>
public sealed class SkeletonEntityTests : IDisposable
{
    private static readonly GameTime Frame = new() { DeltaTime = 1f / 60f };

    private readonly SceneTree _tree = new(new ServerRegistry());
    private readonly Rig _rig = new()
    {
        BoneNames = ["Hip", "Arm", "Hand"],
        BoneParents = [-1, 0, 1],
        BoneRests = [At(0f, 1f, 0f), At(0f, 1f, 0f), At(1f, 0f, 0f)],
    };

    private World World => _tree.World;

    private Skeletons Skeletons => World.Resource<Skeletons>();

    private static Transform3D At(float x, float y, float z) => new(Basis.Identity, new Vector3(x, y, z));

    private Entity Spawn(Vector3 position = default) => World.Spawn(new LocalTransform(position), default(GlobalTransform), new Skeleton(ResourceHandle.Of(_rig)));

    private static void AssertNear(Vector3 expected, Vector3 actual) => Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"expected {expected}, got {actual}");

    public void Dispose() => _tree.Shutdown();

    [Fact]
    public void APoseStartsAtTheRestAndIsTheEntitysOwn()
    {
        var (first, second) = (Spawn(), Spawn());
        var pose = Skeletons.PoseOf(first)!;
        AssertNear(new Vector3(1f, 2f, 0f), pose.GlobalOf(2).Origin);
        pose.SetRotation(1, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f));
        AssertNear(new Vector3(0f, 3f, 0f), pose.GlobalOf(2).Origin);
        AssertNear(new Vector3(1f, 2f, 0f), Skeletons.PoseOf(second)!.GlobalOf(2).Origin);
        pose.Reset();
        AssertNear(new Vector3(1f, 2f, 0f), pose.GlobalOf(2).Origin);
    }

    [Fact]
    public void ADespawnedEntitysPoseGoesToTheNextAtItsRest()
    {
        var first = Spawn();
        var pose = Skeletons.PoseOf(first)!;
        pose.SetPosition(0, new Vector3(9f));
        World.Despawn(first);
        _tree.Tick(Frame);
        Assert.Null(Skeletons.PoseOf(first));
        Assert.Equal(0, Skeletons.Count);

        var next = Skeletons.PoseOf(Spawn())!;
        Assert.Same(pose, next);
        AssertNear(new Vector3(0f, 1f, 0f), next.GetPosition(0));
    }

    [Fact]
    public void ACopyHasAPoseOfItsOwn()
    {
        var first = Spawn();
        var pose = Skeletons.PoseOf(first)!;
        var copy = World.Spawn(World.Read<LocalTransform>(first), World.Read<Skeleton>(first));
        Assert.NotSame(pose, Skeletons.PoseOf(copy));
        Assert.Same(pose, Skeletons.PoseOf(first));
    }

    [Fact]
    public void WithoutARigThereIsNoPose()
    {
        var entity = World.Spawn(default(LocalTransform), new Skeleton());
        Assert.Null(Skeletons.PoseOf(entity));
        Assert.Null(Skeletons.PoseOf(World.Spawn(default(LocalTransform))));
        World.Get<Skeleton>(entity).Rig = ResourceHandle.Of(_rig);
        _tree.Tick(Frame);
        Assert.Equal(3, Skeletons.PoseOf(entity)!.BoneCount);
    }

    [Fact]
    public void AChangedRigGivesItsNewBones()
    {
        var pose = Skeletons.PoseOf(Spawn())!;
        _rig.BoneRests = [At(0f, 5f, 0f), At(0f, 1f, 0f), At(1f, 0f, 0f)];
        _tree.Tick(Frame);
        AssertNear(new Vector3(1f, 6f, 0f), pose.GlobalOf(2).Origin);
    }

    [Fact]
    public void WhatIsAttachedStandsOnItsBoneInTheSameFrame()
    {
        var skeleton = Spawn(new Vector3(10f, 0f, 0f));
        var tool = World.Spawn(new LocalTransform(Vector3.Zero), default(GlobalTransform), new Parent(skeleton), new BoneAttachment("Hand"));
        var tip = World.Spawn(new LocalTransform(new Vector3(0f, 0f, 2f)), default(GlobalTransform), new Parent(tool));
        Skeletons.PoseOf(skeleton)!.SetRotation(1, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2f));
        _tree.Tick(Frame);
        AssertNear(new Vector3(10f, 3f, 0f), World.Read<GlobalTransform>(tool).Translation);
        AssertNear(new Vector3(10f, 3f, 2f), World.Read<GlobalTransform>(tip).Translation);

        World.Get<BoneAttachment>(tool).Bone = "Hip";
        _tree.Tick(Frame);
        AssertNear(new Vector3(10f, 1f, 0f), World.Read<GlobalTransform>(tool).Translation);

        World.Get<BoneAttachment>(tool).Bone = "Tail"; // there is none: it stays
        _tree.Tick(Frame);
        AssertNear(new Vector3(10f, 1f, 0f), World.Read<GlobalTransform>(tool).Translation);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void ACrowdMovesAndAllocatesNothing(int workers)
    {
        using var world = new World();
        using var jobs = new JobScheduler(workers, "Skeletons test");
        const int count = 60;
        var crowd = new Entity[count];
        var tools = new Entity[count];
        for (var i = 0; i < count; i++)
        {
            crowd[i] = world.Spawn(new LocalTransform(new Vector3(i, 0f, 0f)), default(GlobalTransform), new Skeleton(ResourceHandle.Of(_rig)));
            tools[i] = world.Spawn(new LocalTransform(Vector3.Zero), default(GlobalTransform), new Parent(crowd[i]), new BoneAttachment("Hand"));
        }

        var frame = 0;
        void Step()
        {
            frame++;
            for (var i = 0; i < count; i++)
                world.Skeletons.PoseOf(crowd[i])!.SetPosition(2, new Vector3(1f, frame, i));
            world.PropagateTransforms(jobs);
        }

        for (var i = 0; i < 5; i++)
            Step();
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 20; i++)
                Step();
        }));
        for (var i = 0; i < count; i++)
            AssertNear(new Vector3(i + 1f, 2f + frame, i), world.Read<GlobalTransform>(tools[i]).Translation);
    }

    [Fact]
    public void AStringNameIsTheSameForTheSameText()
    {
        StringName hand = "Hand";
        Assert.Equal(hand, StringName.Of("Ha" + "nd"));
        Assert.Equal("Hand", hand.Value);
        Assert.NotEqual(hand, StringName.Of("hand"));
        Assert.True(default(StringName).IsEmpty);
        Assert.Equal(default, StringName.Of(""));
        for (var i = 0; i < 200; i++)
            Assert.Equal($"name {i}", StringName.Of($"name {i}").Value);
    }
}
