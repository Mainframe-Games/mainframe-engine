using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Animation;

/// <summary>Clips on entities (docs/animation/entities.md#clips): the same poses as an <see cref="AnimationPlayer"/>, events, root motion and targets.</summary>
public sealed class AnimatorTests : IDisposable
{
    private const float Delta = 1f / 60f;

    private static readonly GameTime Frame = new() { DeltaTime = Delta };
    private static readonly string[] s_bones = ["Hip", "Arm", "Hand"];
    private static readonly int[] s_parents = [-1, 0, 1];
    private static readonly Transform3D[] s_rests = [At(0f, 1f, 0f), At(0f, 1f, 0f), At(1f, 0f, 0f)];

    private readonly SceneTree _tree = new(new ServerRegistry());
    private readonly Rig _rig = new() { BoneNames = s_bones, BoneParents = s_parents, BoneRests = s_rests };
    private readonly AnimationLibrary _library = Clips();
    private readonly EventCursor<ClipEvent> _events;
    private readonly EventCursor<ClipFinished> _finished;

    public AnimatorTests()
    {
        _events = World.ReadEvents<ClipEvent>();
        _finished = World.ReadEvents<ClipFinished>();
    }

    private World World => _tree.World;

    public void Dispose()
    {
        _events.Dispose();
        _finished.Dispose();
        _tree.Shutdown();
    }

    private static Transform3D At(float x, float y, float z) => new(Basis.Identity, new Vector3(x, y, z));

    private static Quaternion About(Vector3 axis, float angle) => Quaternion.CreateFromAxisAngle(axis, angle);

    private static AnimationLibrary Clips()
    {
        var walk = new MainframeEngine.Animation { Length = 1f, LoopMode = AnimationLoopMode.Linear };
        walk.AddTrack(new Position3DTrack { Path = "Skeleton", Bone = "Hip", Times = [0, 1], Values = [new Vector3(0f, 1f, 0f), new Vector3(0f, 1.2f, 2f)] });
        walk.AddTrack(new Rotation3DTrack { Path = "Skeleton", Bone = "Arm", Times = [0, 0.5f, 1], Values = [Quaternion.Identity, About(Vector3.UnitZ, 1.5f), Quaternion.Identity] });
        walk.AddEvent("Left", 0f);
        walk.AddEvent("Right", 0.5f);
        var idle = new MainframeEngine.Animation { Length = 2f, LoopMode = AnimationLoopMode.PingPong };
        idle.AddTrack(new Rotation3DTrack { Path = "Skeleton", Bone = "Arm", Times = [0, 2], Values = [About(Vector3.UnitX, 0.2f), About(Vector3.UnitX, 0.9f)] });
        idle.AddTrack(new Scale3DTrack { Path = "Skeleton", Bone = "Hand", Times = [0, 2], Values = [Vector3.One, new Vector3(2f)] });
        var hit = new MainframeEngine.Animation { Length = 0.5f };
        hit.AddTrack(new Rotation3DTrack { Path = "Skeleton", Bone = "Hand", Times = [0, 0.5f], Values = [Quaternion.Identity, About(Vector3.UnitY, 1f)] });
        hit.AddTrack(new Position3DTrack { Path = "Lid", Times = [0, 0.5f], Values = [Vector3.Zero, new Vector3(0f, 2f, 0f)] });
        hit.AddEvent("End", 0.5f);
        var library = new AnimationLibrary();
        library.Add("walk", walk);
        library.Add("idle", idle);
        library.Add("hit", hit);
        var moves = new AnimationLibrary { ResourceName = "moves" };
        moves.Add("roll", new MainframeEngine.Animation { Length = 1f });
        library.Libraries.Add(moves);
        return library;
    }

    private Entity Spawn(Animator animator) =>
        World.Spawn(new LocalTransform(Vector3.Zero), default(GlobalTransform), new Skeleton(ResourceHandle.Of(_rig)), animator);

    private Entity Spawn(string clip) => Spawn(new Animator(ResourceHandle.Of(_library), clip));

    private void Tick(int frames = 1)
    {
        for (var i = 0; i < frames; i++)
            _tree.Tick(Frame);
    }

    private List<string> Events()
    {
        var names = new List<string>();
        foreach (ref readonly var e in _events.Read())
            names.Add(e.Name.Value);
        return names;
    }

    private int Finished() => _finished.Read().Length;

    private static void AssertNear(Vector3 expected, Vector3 actual) => Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"expected {expected}, got {actual}");

    /// <summary>Starts, loops, crossfades, a crossfade that another start interrupts, speed and the end of a clip: bone for bone what the node does.</summary>
    [Fact]
    public void ItPosesTheBonesAsAnAnimationPlayerDoes()
    {
        var skeleton = new Skeleton3D { Name = "Skeleton" };
        for (var i = 0; i < s_bones.Length; i++)
            skeleton.AddBone(s_bones[i], s_parents[i], s_rests[i]);
        var root = new Node3D { Name = "Rig" };
        root.AddChild(skeleton);
        var player = new AnimationPlayer { CallbackModeProcess = AnimationCallbackMode.Manual };
        player.AddAnimationLibrary("", Clips());
        root.AddChild(player);
        _tree.Root.AddChild(root);

        var entity = Spawn(new Animator(ResourceHandle.Of(_library)));
        var pose = World.Skeletons.PoseOf(entity)!;
        (int Frame, string Clip, float Blend, float Speed)[] plan =
            [(0, "walk", 0f, 1f), (45, "idle", 0.3f, 1f), (55, "walk", 0.4f, 1.5f), (150, "hit", 0.1f, 1f), (220, "idle", 0f, 3f)];
        var next = 0;
        for (var frame = 0; frame < 420; frame++)
        {
            var starts = next < plan.Length && plan[next].Frame == frame;
            if (starts)
            {
                var (_, clip, blend, speed) = plan[next++];
                World.Get<Animator>(entity).Play(clip, blend, speed);
                player.Play(clip, blend, speed);
            }

            player.Advance(starts ? 0f : Delta);
            Tick();
            for (var bone = 0; bone < s_bones.Length; bone++)
            {
                AssertNear(skeleton.GetBonePosePosition(bone), pose.GetPosition(bone));
                AssertNear(skeleton.GetBonePoseScale(bone), pose.GetScale(bone));
                Assert.True(Math.Abs(Quaternion.Dot(skeleton.GetBonePoseRotation(bone), pose.GetRotation(bone))) > 0.99999f, $"frame {frame}, {s_bones[bone]}");
            }
        }
    }

    [Fact]
    public void EventsComeOnceALoopAndTheFirstAtTheStart()
    {
        Spawn("walk");
        Tick();
        Assert.Equal(["Left"], Events());
        Tick(31);
        Assert.Equal(["Right"], Events());
        Tick(60);
        Assert.Equal(["Left", "Right"], Events());
        Assert.Equal(0, Finished());
    }

    [Fact]
    public void AClipThatEndsSaysSoAndGoesOnWithTheNext()
    {
        var entity = Spawn("hit");
        Tick(40);
        Assert.Equal(["End"], Events());
        Assert.Equal(1, Finished());
        Assert.True(World.Read<Animator>(entity).Finished);
        Assert.Equal(0.5, World.Read<Animator>(entity).Position, 6);
        Tick(40);
        Assert.Equal(0, Finished());

        ref var animator = ref World.Get<Animator>(entity);
        animator.Play("hit");
        animator.Next = "idle";
        Tick(40);
        Assert.Equal(1, Finished());
        Assert.Equal("idle", World.Read<Animator>(entity).Clip.Value);
        Assert.False(World.Read<Animator>(entity).Finished);
        Assert.True(World.Read<Animator>(entity).Next.IsEmpty);
    }

    [Fact]
    public void RootMotionIsGivenAndTakenOutOfThePose()
    {
        var entity = Spawn(new Animator(ResourceHandle.Of(_library), "walk") { RootBone = "Hip" });
        var travelled = Vector3.Zero;
        for (var i = 0; i < 91; i++)
        {
            Tick();
            travelled += World.Read<Animator>(entity).RootPosition;
        }

        AssertNear(new Vector3(0f, 0f, 3f), travelled); // 2 units a loop, and a loop and a half
        var hip = World.Skeletons.PoseOf(entity)!.GetPosition(0);
        AssertNear(new Vector3(0f, 1.1f, 0f), hip);

        World.Get<Animator>(entity).Paused = true;
        Tick();
        Assert.Equal(Vector3.Zero, World.Read<Animator>(entity).RootPosition);
    }

    [Fact]
    public void ATargetMovesByTheTracksOfItsPath()
    {
        var chest = Spawn("hit");
        var lid = World.Spawn(new LocalTransform(new Vector3(5f)), default(GlobalTransform), new Parent(chest), new AnimationTarget(chest, "Lid"));
        Tick(16);
        AssertNear(new Vector3(0f, 1f, 0f), World.Read<LocalTransform>(lid).Translation);
        AssertNear(new Vector3(0f, 1f, 0f), World.Read<GlobalTransform>(lid).Translation);
        World.Despawn(lid);
        Tick(2);
        Assert.False(World.IsAlive(lid));
    }

    [Fact]
    public void AnotherAnimatorsTargetLeavesACrossfadeAsItIs()
    {
        var (alone, disturbed) = (Spawn("walk"), Spawn("walk"));
        Tick(20);
        World.Get<Animator>(alone).Play("idle", 0.5f);
        World.Get<Animator>(disturbed).Play("idle", 0.5f);
        Tick(10);
        var chest = Spawn("hit");
        World.Spawn(new LocalTransform(Vector3.Zero), new AnimationTarget(chest, "Lid"));
        Tick(5);
        var pose = World.Skeletons.PoseOf(disturbed)!;
        AssertNear(World.Skeletons.PoseOf(alone)!.GetPosition(0), pose.GetPosition(0));
        Assert.True(pose.GetPosition(0).Z > 0.1f, "still on its way from the walk to the rest");
    }

    [Fact]
    public void AFixedStepAnimatorGoesOnWithTheSteps()
    {
        var entity = Spawn(new Animator(ResourceHandle.Of(_library), "walk") { FixedStep = true });
        for (var i = 0; i < 40; i++)
            _tree.Tick(new GameTime { DeltaTime = Delta / 2f });
        Assert.InRange(World.Read<Animator>(entity).Position, 18f * Delta, 20.01f * Delta);
    }

    [Fact]
    public void ItCanMoveTheSkeletonOfAnotherEntityAndSeek()
    {
        var body = World.Spawn(new LocalTransform(Vector3.Zero), default(GlobalTransform), new Skeleton(ResourceHandle.Of(_rig)));
        var brain = World.Spawn(new Animator(ResourceHandle.Of(_library), "walk") { Skeleton = body, Paused = true });
        World.Get<Animator>(brain).Seek(0.5);
        Tick(3);
        AssertNear(new Vector3(0f, 1.1f, 1f), World.Skeletons.PoseOf(body)!.GetPosition(0));
        Assert.Equal(0.5, World.Read<Animator>(brain).Position);
        Assert.Empty(Events());

        // Another rig is posed by it too, though it stands.
        World.Get<Skeleton>(body).Rig = ResourceHandle.Of(new Rig { BoneNames = ["Hip"], BoneParents = [-1], BoneRests = [At(0f, 9f, 0f)] });
        Tick();
        AssertNear(new Vector3(0f, 1.1f, 1f), World.Skeletons.PoseOf(body)!.GetPosition(0));
        World.Despawn(brain);
        Tick(2);
    }

    [Fact]
    public void AClipOfALibraryInsideTheLibraryIsFoundByItsPath()
    {
        Assert.Same(_library.Libraries[0].Animations[0], _library.Get("moves/roll"));
        Assert.Null(_library.Get("moves/none"));
        Assert.Null(_library.Get("none/roll"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void ACrowdPlaysTheSameOnAnyWorkersAndAllocatesNothing(int workers)
    {
        using var world = new World();
        using var jobs = new JobScheduler(workers, "Animators test");
        var animators = new Animators(world);
        const int count = 60;
        var crowd = new Entity[count];
        for (var i = 0; i < count; i++)
            crowd[i] = world.Spawn(new LocalTransform(Vector3.Zero), new Skeleton(ResourceHandle.Of(_rig)), new Animator(ResourceHandle.Of(_library), "walk") { Speed = 1f + (i * 0.01f), RootBone = "Hip" });
        var frame = 0;
        void Step()
        {
            if (frame++ % 20 == 0)
                foreach (var entity in crowd)
                    world.Get<Animator>(entity).Play(frame % 40 == 1 ? "walk" : "idle", 0.2f);
            animators.Advance(Delta, fixedStep: false, jobs);
        }

        for (var i = 0; i < 100; i++)
            Step();
        Assert.Equal(count, animators.InUse);
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 80; i++)
                Step();
        }));
        var first = world.Skeletons.PoseOf(crowd[0])!;
        foreach (var entity in crowd)
            Assert.Equal(first.GetRotation(1), world.Skeletons.PoseOf(entity)!.GetRotation(1));
        foreach (var entity in crowd)
            world.Despawn(entity);
        Step0();
        Assert.Equal(0, animators.InUse);

        void Step0() => animators.Advance(Delta, fixedStep: false, jobs);
    }
}
