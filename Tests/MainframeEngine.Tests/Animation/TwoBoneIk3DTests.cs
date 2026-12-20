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

    [Fact]
    public void SolvingAllocatesNothing()
    {
        AddLeg(influence: 0.7f);
        Frame(30);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 60; i++)
        {
            _target.Position = new Vector3(0.3f * MathF.Sin(i * 0.1f), 0.3f, 0.2f);
            Frame();
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
