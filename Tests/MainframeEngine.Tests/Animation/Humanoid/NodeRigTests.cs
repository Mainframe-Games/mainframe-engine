using System.Numerics;
using MainframeEngine.Tests.Scene;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Animation.Humanoid;

/// <summary>
/// G1g.1a: a <see cref="HumanoidRig"/> over <see cref="Node3D"/> joints with no skeleton (MOTH's robots, #347) takes
/// canonical poses like a skeleton rig, with virtual leg ends where there is no ankle, and leaves unmapped joints alone.
/// </summary>
[Collection(nameof(SerialResources))]
public class NodeRigTests
{
    private static (Node3D Robot, HumanoidRig Rig) Robot()
    {
        var robot = NodeRobot.Build();
        return (robot, new HumanoidRig(robot, NodeRobot.Map(), NodeRobot.LegEnd));
    }

    [Fact]
    public void MeasuresTheRobotsProportions()
    {
        var (_, rig) = Robot();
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
        var robot = NodeRobot.Build();
        var rig = new HumanoidRig(robot, NodeRobot.Map());
        Assert.Equal(0.84f, rig.Proportions.LegLength, 0.01f);
    }

    [Fact]
    public void PosesRoundTripThroughTheJoints()
    {
        var (_, rig) = Robot();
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
    public void AKneeFlexBendsTheKneeNodeBackwards()
    {
        var (_, rig) = Robot();
        var knee = rig.GetJointNode(HumanoidBone.LeftLowerLeg)!;
        var foot = rig.GetRigBone(HumanoidBone.LeftFoot);
        rig.ApplyPose(rig.RestPose());
        var restEnd = rig.GetJointGlobalPose(foot).Origin;

        var pose = rig.RestPose();
        pose[HumanoidBone.LeftLowerLeg] = new JointAngles(60f);
        rig.ApplyPose(pose);

        var angle = 2f * MathF.Acos(Math.Clamp(MathF.Abs(knee.Rotation.W), 0f, 1f)) * (180f / MathF.PI);
        Assert.Equal(60f, angle, 0.5f);
        var end = rig.GetJointGlobalPose(foot).Origin;
        Assert.True(end.Z > restEnd.Z + 0.3f, $"the foot end moves behind (+Z on a robot facing −Z): {restEnd} → {end}");
        Assert.True(end.Y > restEnd.Y + 0.2f, $"and up: {restEnd} → {end}");
    }

    [Fact]
    public void TheRestPoseAppliedPutsEveryJointAtItsRest()
    {
        var (robot, rig) = Robot();
        var before = Transforms(robot);
        var rest = rig.RestPose();
        var pose = rest.Clone();
        pose[HumanoidBone.LeftUpperLeg] = new JointAngles(40f);
        rig.ApplyPose(pose);
        rig.ApplyPose(rest);
        var after = Transforms(robot);
        foreach (var (path, transform) in before)
        {
            Assert.True(Vector3.Distance(transform.Origin, after[path].Origin) < 1e-4f, path);
            var dot = MathF.Abs(Quaternion.Dot(transform.Basis.GetRotation(), after[path].Basis.GetRotation()));
            Assert.True(dot > 0.99999f, $"{path}: rotation {dot}");
        }
    }

    [Fact]
    public void UnmappedJointsStayTheGames()
    {
        var (robot, rig) = Robot();
        var body = robot.GetNode<Node3D>("Body");
        body.Position = new Vector3(0, -0.3f, 0);
        body.RotationDegrees = new Vector3(10f, 0, 0);
        rig.ApplyPose(new HumanoidPose { [HumanoidBone.LeftUpperLeg] = new JointAngles(20f) });
        Assert.Equal(new Vector3(0, -0.3f, 0), body.Position);
        Assert.Equal(10f, body.RotationDegrees.X, 1e-3f);
    }

    [Theory]
    [InlineData(HumanoidBone.Hips)]
    [InlineData(HumanoidBone.LeftUpperLeg)]
    [InlineData(HumanoidBone.RightLowerLeg)]
    public void AMissingRequiredJointThrowsNamingIt(HumanoidBone missing)
    {
        var bones = NodeRobot.Map().ToDictionary().Where(e => e.Key != missing).ToDictionary();
        var error = Assert.Throws<ArgumentException>(() => new HumanoidRig(NodeRobot.Build(), new HumanoidMap(bones)));
        Assert.Contains(missing.ToString(), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AJointThatIsNotThereThrowsNamingIt()
    {
        var bones = NodeRobot.Map().ToDictionary().ToDictionary();
        bones[HumanoidBone.Head] = "Body/Pelvis/Torso/Neck";
        var error = Assert.Throws<ArgumentException>(() => new HumanoidRig(NodeRobot.Build(), new HumanoidMap(bones), NodeRobot.LegEnd));
        Assert.Contains("Body/Pelvis/Torso/Neck", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ASkeletonOnlyMemberSaysItIsARigOfNodes()
    {
        var (robot, rig) = Robot();
        Assert.Same(robot, rig.JointsRoot);
        Assert.Throws<InvalidOperationException>(() => rig.Skeleton);
    }

    [Fact]
    public void DetectsTheNodeRobotsLegsByStructure()
    {
        var robot = NodeRobot.Build();
        var map = HumanoidMap.Detect(robot, null, out var report);
        var expected = NodeRobot.Map();
        foreach (var bone in new[]
                 {
                     HumanoidBone.Hips, HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg, HumanoidBone.RightUpperLeg,
                     HumanoidBone.RightLowerLeg,
                 })
            Assert.True(expected.Get(bone) == map.Get(bone), $"{bone}: expected {expected.Get(bone)}, got {map.Get(bone)}; notes: {string.Join(" | ", report.Notes)}; map: {string.Join(", ", report.Entries.Select(e => $"{e.Bone}={e.RigBone}/{e.Source}"))}");
        Assert.DoesNotContain(report.UnmappedRigBones, n => n.Contains("MeshInstance", StringComparison.Ordinal));
        // The detected map makes a working rig.
        Assert.Equal(0.86f, new HumanoidRig(robot, map, NodeRobot.LegEnd).Proportions.LegLength, 0.01f);
    }

    [Fact]
    public void OverridesTakePaths()
    {
        var robot = NodeRobot.Build();
        var map = HumanoidMap.Detect(robot, new Dictionary<string, string> { ["Head"] = "Body/Pelvis/Torso" }, out _);
        Assert.Equal("Body/Pelvis/Torso", map.Get(HumanoidBone.Head));
    }

    private static Dictionary<string, Transform3D> Transforms(Node3D root)
    {
        var all = new Dictionary<string, Transform3D>();
        void Walk(Node node)
        {
            if (node is Node3D n3 && node != root)
                all[root.GetPathTo(node).ToString()] = n3.Transform;
            foreach (var child in node.Children)
                Walk(child);
        }

        Walk(root);
        return all;
    }
}
