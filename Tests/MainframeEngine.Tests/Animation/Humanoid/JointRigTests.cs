using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Scene;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Animation.Humanoid;

/// <summary>
/// G1g.1a: a <see cref="HumanoidRig"/> over joints that are entities, with no skeleton (MOTH's robots, #347), takes
/// canonical poses like a skeleton rig, with virtual leg ends where there is no ankle, and leaves other joints alone.
/// </summary>
[Collection(nameof(SerialResources))]
public sealed class JointRigTests : IDisposable
{
    private readonly World _world = new();

    public void Dispose() => _world.Dispose();

    private (Dictionary<string, Entity> Robot, EntityJoints Joints, HumanoidRig Rig) Robot(Vector3? legEnd = null)
    {
        var (robot, joints, rig) = NodeRobot.Rig(_world, legEnd ?? NodeRobot.LegEnd);
        return (robot, joints, rig);
    }

    [Fact]
    public void MeasuresTheRobotsProportions()
    {
        var (_, _, rig) = Robot();
        Assert.Equal(0.86f, rig.Proportions.LegLength, 0.01f);
        // Hips at 0.95, the leg ends at 0.95 − 0.05 − 0.42 − 0.44 = 0.04.
        Assert.Equal(0.91f, rig.Proportions.HipHeight, 0.01f);
        // Facing −Z, left −X: the character frame turns canonical +Z (forward) to −Z.
        var forward = Vector3.Transform(Vector3.UnitZ, rig.CharacterRotation);
        Assert.True(Vector3.Distance(-Vector3.UnitZ, forward) < 1e-4f, $"forward {forward}");
    }

    [Fact]
    public void ADefaultLegEndIsTheThighsLengthOnDown()
    {
        var (_, _, rig) = Robot(Vector3.Zero);
        Assert.Equal(0.84f, rig.Proportions.LegLength, 0.01f);
    }

    [Fact]
    public void PosesRoundTripThroughTheJoints()
    {
        var (_, _, rig) = Robot();
        var pose = new HumanoidPose
        {
            Hips = new HipsPose(new Vector3(0.02f, -0.05f, 0.03f), 10f, 5f, -3f),
            [HumanoidBone.Spine] = new JointAngles(12f, 4f, -6f),
            [HumanoidBone.Head] = new JointAngles(-8f, 3f, 15f),
            [HumanoidBone.LeftUpperLeg] = new JointAngles(30f, 5f, 4f),
            [HumanoidBone.LeftLowerLeg] = new JointAngles(45f),
            [HumanoidBone.RightUpperLeg] = new JointAngles(-15f, -4f, -2f),
            [HumanoidBone.RightLowerLeg] = new JointAngles(10f),
            [HumanoidBone.LeftUpperArm] = new JointAngles(20f, -60f, 10f),
            [HumanoidBone.LeftLowerArm] = new JointAngles(35f),
            [HumanoidBone.RightUpperArm] = new JointAngles(-10f, -70f, 5f),
            [HumanoidBone.RightLowerArm] = new JointAngles(20f),
        };
        rig.ApplyPose(pose);
        var read = rig.ReadPose();

        foreach (var bone in HumanoidBones.All)
        {
            if (bone == HumanoidBone.Hips || rig.GetRigBone(bone) < 0 || bone is HumanoidBone.LeftFoot or HumanoidBone.RightFoot)
                continue;
            var (expected, actual) = (pose[bone], read[bone]);
            Assert.True(MathF.Abs(expected.Flex - actual.Flex) < 0.5f && MathF.Abs(expected.Abduct - actual.Abduct) < 0.5f &&
                        MathF.Abs(expected.Twist - actual.Twist) < 0.5f, $"{bone}: wrote {expected}, read {actual}");
        }

        Assert.Equal(pose.Hips.Yaw, read.Hips.Yaw, 0.5f);
        Assert.Equal(pose.Hips.Pitch, read.Hips.Pitch, 0.5f);
        Assert.Equal(pose.Hips.Roll, read.Hips.Roll, 0.5f);
        Assert.True(Vector3.Distance(pose.Hips.Offset, read.Hips.Offset) < 1e-3f, $"hips offset {read.Hips.Offset}");
    }

    [Fact]
    public void AKneeFlexBendsTheKneeBackwards()
    {
        var (robot, joints, rig) = Robot();
        var foot = rig.GetRigBone(HumanoidBone.LeftFoot);
        rig.ApplyPose(rig.RestPose());
        var restEnd = rig.GetJointGlobalPose(foot).Origin;

        var pose = rig.RestPose();
        pose[HumanoidBone.LeftLowerLeg] = new JointAngles(60f);
        rig.ApplyPose(pose);
        joints.Write(_world);

        var angle = 2f * MathF.Acos(Math.Clamp(MathF.Abs(_world.Read<LocalTransform>(robot["Body/Pelvis/HipL/Knee"]).Rotation.W), 0f, 1f)) * (180f / MathF.PI);
        Assert.Equal(60f, angle, 0.5f);
        var end = rig.GetJointGlobalPose(foot).Origin;
        Assert.True(end.Z > restEnd.Z + 0.3f, $"the foot end moves behind (+Z on a robot facing −Z): {restEnd} → {end}");
        Assert.True(end.Y > restEnd.Y + 0.2f, $"and up: {restEnd} → {end}");
    }

    [Fact]
    public void TheRestPoseAppliedPutsEveryJointAtItsRest()
    {
        var (robot, joints, rig) = Robot();
        var before = robot.ToDictionary(joint => joint.Key, joint => _world.Read<LocalTransform>(joint.Value));
        var rest = rig.RestPose();
        var pose = rest.Clone();
        pose[HumanoidBone.LeftUpperLeg] = new JointAngles(40f);
        rig.ApplyPose(pose);
        joints.Write(_world);
        Assert.NotEqual(before["Body/Pelvis/HipL"].Rotation, _world.Read<LocalTransform>(robot["Body/Pelvis/HipL"]).Rotation);
        rig.ApplyPose(rest);
        joints.Write(_world);
        foreach (var (path, place) in before)
        {
            var after = _world.Read<LocalTransform>(robot[path]);
            Assert.True(Vector3.Distance(place.Translation, after.Translation) < 1e-4f, path);
            var dot = MathF.Abs(Quaternion.Dot(place.Rotation, after.Rotation));
            Assert.True(dot > 0.99999f, $"{path}: rotation {dot}");
        }
    }

    [Fact]
    public void OtherJointsStayTheGames()
    {
        var (robot, joints, rig) = Robot();
        var bent = new LocalTransform(new Vector3(0, -0.3f, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.2f), Vector3.One);
        _world.Set(robot["Body"], bent);
        Assert.True(joints.Read(_world));
        rig.ApplyPose(new HumanoidPose { [HumanoidBone.LeftUpperLeg] = new JointAngles(20f) });
        joints.Write(_world);
        Assert.Equal(bent, _world.Read<LocalTransform>(robot["Body"]));
    }

    [Theory]
    [InlineData(HumanoidBone.Hips)]
    [InlineData(HumanoidBone.LeftUpperLeg)]
    [InlineData(HumanoidBone.RightLowerLeg)]
    public void AMissingRequiredJointIsNamed(HumanoidBone missing)
    {
        var root = _world.Spawn(LocalTransform.Identity);
        var robot = NodeRobot.Spawn(_world, root, root);
        var joints = NodeRobot.Map().ToDictionary().Where(joint => joint.Key != missing).Select(joint => (robot[joint.Value], joint.Key)).ToList();
        Assert.Null(EntityJoints.Of(_world, root, joints, NodeRobot.LegEnd, out var problem));
        Assert.Contains(missing.ToString(), problem, StringComparison.Ordinal);
    }

    [Fact]
    public void AJointThatIsNotUnderItIsNamed()
    {
        var root = _world.Spawn(LocalTransform.Identity);
        var robot = NodeRobot.Spawn(_world, root, root);
        var joints = NodeRobot.Map().ToDictionary().Select(joint => (joint.Key == HumanoidBone.Head ? _world.Spawn(LocalTransform.Identity) : robot[joint.Value], joint.Key)).ToList();
        Assert.Null(EntityJoints.Of(_world, root, joints, NodeRobot.LegEnd, out var problem));
        Assert.Contains("Head", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void ASkeletonOnlyMemberSaysItIsARigOfJoints()
    {
        var (_, _, rig) = Robot();
        Assert.Throws<InvalidOperationException>(() => rig.Skeleton);
    }

    [Fact]
    public void DetectsTheRobotsLegsByStructure()
    {
        var map = HumanoidDetector.Detect(NodeRobot.Joints(), null, out var report);
        var expected = NodeRobot.Map();
        foreach (var bone in new[]
                 {
                     HumanoidBone.Hips, HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg, HumanoidBone.RightUpperLeg,
                     HumanoidBone.RightLowerLeg,
                 })
            Assert.True(expected.Get(bone) == map.Get(bone), $"{bone}: expected {expected.Get(bone)}, got {map.Get(bone)}; notes: {string.Join(" | ", report.Notes)}; map: {string.Join(", ", report.Entries.Select(e => $"{e.Bone}={e.RigBone}/{e.Source}"))}");
    }

    [Fact]
    public void OverridesTakePaths()
    {
        var map = HumanoidDetector.Detect(NodeRobot.Joints(), new Dictionary<string, string> { ["Head"] = "Body/Pelvis/Torso" }, out _);
        Assert.Equal("Body/Pelvis/Torso", map.Get(HumanoidBone.Head));
    }
}
