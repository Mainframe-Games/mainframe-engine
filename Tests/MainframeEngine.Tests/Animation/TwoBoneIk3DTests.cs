using System.Numerics;

namespace MainframeEngine.Tests.Animation;

/// <summary>TwoBoneIk3D (ADR 0311): runtime two-bone IK on a node chain and on skeleton bones.</summary>
public sealed class TwoBoneIk3DTests : IDisposable
{
    private readonly SceneTree _tree = new();
    private readonly Node3D _scene = new() { Name = "Scene" };
    private readonly Node3D _target, _pole;

    public TwoBoneIk3DTests()
    {
        _tree.ChangeScene(_scene);
        _target = Add(new Node3D { Name = "Target", Position = new Vector3(0.3f, 0.3f, 0.2f) });
        _pole = Add(new Node3D { Name = "Pole", Position = new Vector3(0, 0.7f, 2f) }); // knees bend forward (+Z)
    }

    public void Dispose() => _scene.Free();

    private T Add<T>(T node) where T : Node
    {
        _scene.AddChild(node);
        return node;
    }

    private void Frame(int count = 1)
    {
        for (var i = 0; i < count; i++)
            _tree.Tick(new GameTime { DeltaTime = 1f / 60 });
    }

    // A leg hanging from (0, 1, 0): Hip → (a shin mesh holder between) → Knee → Foot, 0.5 m each.
    private (Node3D Hip, Node3D Knee, Node3D Foot, TwoBoneIk3D Ik) AddLeg(float influence = 1f)
    {
        var hip = Add(new Node3D { Name = "Hip", Position = new Vector3(0, 1, 0) });
        var holder = new Node3D { Name = "Holder" };
        hip.AddChild(holder);
        var knee = new Node3D { Name = "Knee", Position = new Vector3(0, -0.5f, 0) };
        holder.AddChild(knee);
        var foot = new Node3D { Name = "Foot", Position = new Vector3(0, -0.5f, 0) };
        knee.AddChild(foot);
        var ik = Add(new TwoBoneIk3D
        {
            Name = "LegIk",
            Root = "../Hip",
            Middle = "../Hip/Holder/Knee",
            End = "../Hip/Holder/Knee/Foot",
            Target = "../Target",
            Pole = "../Pole",
            Influence = influence,
        });
        return (hip, knee, foot, ik);
    }

    [Fact]
    public void TheFootReachesTheTargetWithTheKneeTowardsThePoleAndTheBonesKeepTheirLength()
    {
        var (hip, knee, foot, ik) = AddLeg();
        Frame();
        Assert.InRange(Vector3.Distance(foot.GlobalTransform.Origin, _target.GlobalTransform.Origin), 0f, 1e-3f);
        Assert.InRange(ik.DistanceToTarget, 0f, 1e-3f);
        Assert.True(knee.GlobalTransform.Origin.Z > 0.05f, $"the knee bends towards the pole: {knee.GlobalTransform.Origin}");
        Assert.InRange(Vector3.Distance(hip.GlobalTransform.Origin, knee.GlobalTransform.Origin), 0.499f, 0.501f);
        Assert.InRange(Vector3.Distance(knee.GlobalTransform.Origin, foot.GlobalTransform.Origin), 0.499f, 0.501f);
    }

    [Fact]
    public void ATargetOutOfReachStraightensTheLegTowardsIt()
    {
        var (hip, _, foot, ik) = AddLeg();
        _target.Position = new Vector3(2f, 1f, 0);
        Frame();
        var toFoot = foot.GlobalTransform.Origin - hip.GlobalTransform.Origin;
        Assert.InRange(toFoot.Length(), 0.99f, 1.001f);
        Assert.InRange(Vector3.Dot(Vector3.Normalize(toFoot), Vector3.UnitX), 0.999f, 1f);
        Assert.InRange(ik.DistanceToTarget, 0.99f, 1.01f);
    }

    [Fact]
    public void APartialInfluenceDoesNotFeedOnItselfAndAReposedJointIsSolvedFromTheNewPose()
    {
        var (hip, knee, foot, _) = AddLeg(influence: 0.5f);
        Frame();
        var first = foot.GlobalTransform.Origin;
        Frame(30); // nothing re-poses the leg: the same blend from the stored animated pose every frame
        Assert.InRange(Vector3.Distance(foot.GlobalTransform.Origin, first), 0f, 1e-5f);
        Assert.True(Vector3.Distance(first, _target.GlobalTransform.Origin) > 0.05f, "half way, not at the target");

        // An animation re-poses the hip each frame: that is the new input, not the IK's own output.
        var kicked = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.4f);
        for (var i = 0; i < 5; i++)
        {
            hip.Rotation = kicked;
            Frame();
        }

        var moved = foot.GlobalTransform.Origin;
        hip.Rotation = kicked;
        Frame();
        Assert.InRange(Vector3.Distance(foot.GlobalTransform.Origin, moved), 0f, 1e-5f);
        Assert.True(Vector3.Distance(moved, first) > 0.01f, "the new animated pose changed the result");
        Assert.InRange(Vector3.Distance(knee.GlobalTransform.Origin, foot.GlobalTransform.Origin), 0.499f, 0.501f);
    }

    [Fact]
    public void ZeroInfluenceLeavesTheAnimatedPoseAndTargetRotationTurnsTheFoot()
    {
        var (_, knee, foot, ik) = AddLeg();
        _target.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f);
        ik.UseTargetRotation = true;
        Frame();
        var footRotation = Quaternion.Normalize(foot.GlobalTransform.Basis.GetRotation());
        Assert.InRange(MathF.Abs(Quaternion.Dot(footRotation, _target.Rotation)), 0.9999f, 1.0001f);

        ik.Influence = 0f;
        Frame();
        Assert.Equal(Quaternion.Identity, knee.Rotation); // the animated (rest) rotations are back
        Assert.InRange(Vector3.Distance(foot.GlobalTransform.Origin, Vector3.Zero), 0f, 1e-5f);
    }

    [Fact]
    public void OnSkeletonBonesTheEndBoneReachesTheTarget()
    {
        var skeleton = Add(new Skeleton3D { Name = "Skeleton", Position = new Vector3(1, 0, 0) });
        var hip = skeleton.AddBone("Hip", -1, Transform3D.FromTrs(new Vector3(0, 1, 0), Quaternion.Identity, Vector3.One));
        var knee = skeleton.AddBone("Knee", hip, Transform3D.FromTrs(new Vector3(0, -0.5f, 0), Quaternion.Identity, Vector3.One));
        var foot = skeleton.AddBone("Foot", knee, Transform3D.FromTrs(new Vector3(0, -0.5f, 0), Quaternion.Identity, Vector3.One));
        skeleton.ResetBonePoses();
        _target.Position = new Vector3(1.3f, 0.3f, 0.2f);
        skeleton.AddChild(new TwoBoneIk3D { Name = "Ik", RootBone = "Hip", MiddleBone = "Knee", EndBone = "Foot", Target = "../../Target", Pole = "../../Pole" });
        Frame();
        var footWorld = (skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(foot)).Origin;
        Assert.InRange(Vector3.Distance(footWorld, _target.GlobalTransform.Origin), 0f, 1e-3f);
        Assert.True(skeleton.GetBoneGlobalPose(knee).Origin.Z > 0.05f, "the knee bends towards the pole");
    }

    // A character of a spine with two legs of a hip, a knee, a foot and a toe, each leg with an IK.
    private (Skeleton3D Skeleton, TwoBoneIk3D[] Legs) AddWalker(string name, float x)
    {
        var skeleton = Add(new Skeleton3D { Name = name, Position = new Vector3(x, 0, 0), Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, x) });
        var legs = new TwoBoneIk3D[2];
        var pelvis = skeleton.AddBone("Pelvis", -1, Transform3D.FromTrs(new Vector3(0, 1, 0), Quaternion.Identity, Vector3.One));
        for (var s = 0; s < 2; s++)
        {
            var side = s == 0 ? 0.1f : -0.1f;
            var hip = skeleton.AddBone($"Hip{s}", pelvis, Transform3D.FromTrs(new Vector3(side, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, side), Vector3.One));
            var knee = skeleton.AddBone($"Knee{s}", hip, Transform3D.FromTrs(new Vector3(0, -0.5f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.2f), Vector3.One));
            var foot = skeleton.AddBone($"Foot{s}", knee, Transform3D.FromTrs(new Vector3(0, -0.5f, 0), Quaternion.Identity, Vector3.One));
            skeleton.AddBone($"Toe{s}", foot, Transform3D.FromTrs(new Vector3(0, 0, 0.1f), Quaternion.Identity, Vector3.One));
        }

        skeleton.ResetBonePoses();
        for (var s = 0; s < 2; s++)
        {
            Add(new Node3D { Name = $"{name}Target{s}" });
            skeleton.AddChild(legs[s] = new TwoBoneIk3D
            {
                Name = $"Ik{s}",
                RootBone = $"Hip{s}",
                MiddleBone = $"Knee{s}",
                EndBone = $"Foot{s}",
                Target = $"../../{name}Target{s}",
                Pole = "../../Pole",
                UseTargetRotation = s == 0,
                Influence = s == 0 ? 1f : 0.6f,
            });
        }

        return (skeleton, legs);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void ChainsSolvedTogetherAreTheOnesSolvedOneByOne(int workers)
    {
        using var jobs = new JobScheduler(workers, "IK test");
        SkeletonPoseQueue.Of(_tree).Scheduler = jobs;
        const int count = 20;
        var together = Enumerable.Range(0, count).Select(i => AddWalker($"T{i}", i * 0.3f)).ToArray();
        var alone = Enumerable.Range(0, count).Select(i => AddWalker($"A{i}", i * 0.3f)).ToArray();
        for (var frame = 0; frame < 12; frame++)
        {
            for (var i = 0; i < count; i++)
                foreach (var (walker, name) in new[] { (together[i], $"T{i}"), (alone[i], $"A{i}") })
                {
                    if (frame % 3 != 0) // else nothing poses the leg since the last solve
                        walker.Skeleton.SetBonePoseRotation(walker.Skeleton.FindBone("Hip0"), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.05f * (frame + i)));
                    for (var s = 0; s < 2; s++)
                    {
                        var target = _scene.GetNode<Node3D>($"{name}Target{s}");
                        target.Position = new Vector3(i * 0.3f, 0.2f + 0.01f * frame, 0.1f * s);
                        target.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.1f * frame);
                    }
                }

            foreach (var (skeleton, legs) in alone)
                foreach (var leg in legs)
                {
                    leg.Solve();
                    skeleton.GetBoneGlobalPose(0); // reading it has it solved now
                }

            foreach (var (_, legs) in together)
                foreach (var leg in legs)
                    leg.Solve();

            for (var i = 0; i < count; i++)
            {
                for (var bone = 0; bone < alone[i].Skeleton.GetBoneCount(); bone++)
                    Assert.Equal(alone[i].Skeleton.GetBoneGlobalPose(bone), together[i].Skeleton.GetBoneGlobalPose(bone));
                Assert.Equal(alone[i].Legs[1].DistanceToTarget, together[i].Legs[1].DistanceToTarget);
                Assert.InRange(together[i].Legs[0].DistanceToTarget, 0f, 2e-3f);
            }
        }
    }

    [Fact]
    public void AClipUnderTheIkIsPlayedOnceAFrame()
    {
        var (skeleton, legs) = AddWalker("W", 0f);
        _scene.GetNode<Node3D>("WTarget0").Position = new Vector3(0.1f, 0.3f, 0.2f);
        _scene.GetNode<Node3D>("WTarget1").Position = new Vector3(-0.1f, 0.2f, 0f);
        var clip = new MainframeEngine.Animation { ResourceName = "swing", Length = 1f, LoopMode = AnimationLoopMode.Linear };
        clip.AddTrack(new Rotation3DTrack
        {
            Path = "W",
            Bone = "Hip0",
            Times = [0f, 0.5f],
            Values = [Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.6f)],
        });
        var library = new AnimationLibrary();
        library.Animations.Add(clip);
        var player = new AnimationPlayer { Name = "Player" };
        player.AddAnimationLibrary("", library);
        Add(player);
        player.Play("swing");
        Frame(7);
        Assert.InRange(legs[0].DistanceToTarget, 0f, 1e-3f);

        // The clip asked for again on top of a chain that waits: the chain is solved on the pose before, then again on the new one.
        player.Advance(0.1);
        legs[0].Solve();
        player.Advance(0.1);
        legs[0].Solve();
        Assert.InRange(legs[0].DistanceToTarget, 0f, 1e-3f);
        legs[0].Influence = 0f;
        legs[0].Solve();
        Assert.NotEqual(Quaternion.Identity, skeleton.GetBonePoseRotation(skeleton.FindBone("Hip0")));
        var animated = skeleton.GetBonePoseRotation(skeleton.FindBone("Hip0"));
        Assert.InRange(MathF.Abs(animated.Y) + MathF.Abs(animated.Z), 0f, 1e-5f); // the clip's own rotation is back: about X only
    }

    [Fact]
    public void BonesAssignedAnewAreFoundAgain()
    {
        var (skeleton, legs) = AddWalker("W", 0f);
        _scene.GetNode<Node3D>("WTarget0").Position = new Vector3(0.1f, 0.3f, 0.2f);
        Frame(2);
        skeleton.AddBone("Tail", 0, Transform3D.Identity);
        Frame(1);
        Assert.InRange(legs[0].DistanceToTarget, 0f, 1e-3f);
        skeleton.BoneNames = ["Pelvis"];
        skeleton.BoneParents = [-1];
        skeleton.BoneRests = [Transform3D.Identity];
        Frame(2); // its bones are gone: a warning, nothing solved
        Assert.Equal(1, skeleton.GetBoneCount());
    }

    [Fact]
    public void SolvingBonesAllocatesNothing()
    {
        for (var i = 0; i < 20; i++)
            AddWalker($"W{i}", i);
        Frame(30);
        Assert.Equal(0, AllocationGate.SmallestWindow(() => Frame(60)));
    }

    [Fact]
    public void SolvingAllocatesNothing()
    {
        AddLeg(influence: 0.7f);
        Frame(30);
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            for (var i = 0; i < 60; i++)
            {
                _target.Position = new Vector3(0.3f * MathF.Sin(i * 0.1f), 0.3f, 0.2f);
                Frame();
            }
        }));
    }
}
