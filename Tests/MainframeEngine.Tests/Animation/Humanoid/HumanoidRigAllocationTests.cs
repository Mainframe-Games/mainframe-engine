using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Scene;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Animation.Humanoid;

/// <summary>G1g.1a: whole-pose writes and reads allocate nothing, on a skeleton rig and on a rig of joints, so a gait can run them every frame.</summary>
[Collection(nameof(SerialResources))]
public class HumanoidRigAllocationTests
{
    public static TheoryData<bool> Rigs => [false, true];

    [Theory]
    [MemberData(nameof(Rigs))]
    public void ApplyAndReadPoseAllocateNothing(bool ofJoints)
    {
        using var world = new World();
        HumanoidRig rig;
        if (ofJoints)
        {
            rig = NodeRobot.Rig(world, NodeRobot.LegEnd).Rig;
        }
        else
        {
            var skeleton = SyntheticHumanoid.Build(RigFamily.Mixamo).CreatePose();
            rig = new HumanoidRig(skeleton, HumanoidMap.Detect(skeleton, null, out _));
        }

        var pose = new HumanoidPose
        {
            Hips = new HipsPose(new Vector3(0, -0.02f, 0), 5f, 3f, 1f),
            [HumanoidBone.LeftUpperLeg] = new JointAngles(25f, 3f, 2f),
            [HumanoidBone.LeftLowerLeg] = new JointAngles(40f),
        };
        var read = new HumanoidPose();
        void Frames()
        {
            for (var i = 0; i < 200; i++)
            {
                pose[HumanoidBone.LeftLowerLeg] = new JointAngles(i % 60);
                rig.ApplyPose(pose);
                rig.ReadPose(read);
            }
        }

        Frames(); // warm-up
        Assert.Equal(0, AllocationGate.SmallestWindow(Frames));
        Assert.Equal(pose[HumanoidBone.LeftUpperLeg].Flex, read[HumanoidBone.LeftUpperLeg].Flex, 0.5f);
    }

    [Fact]
    public void TheReadOverloadMatchesTheAllocatingRead()
    {
        var skeleton = SyntheticHumanoid.Build(RigFamily.Blender, boneFrames: true, aPose: true).CreatePose();
        var rig = new HumanoidRig(skeleton, HumanoidMap.Detect(skeleton, null, out _));
        rig.ApplyPose(new HumanoidPose { [HumanoidBone.RightUpperArm] = new JointAngles(30f, -50f, 10f), [HumanoidBone.Spine] = new JointAngles(10f) });
        var into = new HumanoidPose { [HumanoidBone.Neck] = new JointAngles(99f) };
        rig.ReadPose(into);
        var fresh = rig.ReadPose();
        foreach (var bone in HumanoidBones.All)
            Assert.Equal(fresh[bone], into[bone]);
        Assert.Equal(fresh.Hips, into.Hips);
    }
}
