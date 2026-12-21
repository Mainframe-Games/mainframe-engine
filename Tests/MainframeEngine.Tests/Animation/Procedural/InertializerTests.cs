using System.Numerics;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.Animation.Procedural;

/// <summary>G1g.2a: the inertializer keeps a switch's pose and velocity and decays the difference to zero.</summary>
[Collection(nameof(SerialResources))]
public class InertializerTests
{
    private const float Dt = 1f / 60f;

    private static (HumanoidPose Source, HumanoidPose Previous, HumanoidPose Target) Switch(float knee, float kneeBefore, float target)
    {
        var source = new HumanoidPose { [HumanoidBone.LeftLowerLeg] = new JointAngles(knee), Hips = new HipsPose(new Vector3(0, -0.05f, 0), 10f) };
        var previous = new HumanoidPose { [HumanoidBone.LeftLowerLeg] = new JointAngles(kneeBefore), Hips = new HipsPose(new Vector3(0, -0.05f, 0), 10f) };
        var to = new HumanoidPose { [HumanoidBone.LeftLowerLeg] = new JointAngles(target) };
        return (source, previous, to);
    }

    // The knee's angle shown over time after a switch at rest from 40° to a target of 0°.
    private static List<float> Curve(Inertializer inertializer, HumanoidPose target, float seconds)
    {
        var shown = new List<float>();
        var pose = new HumanoidPose();
        for (var t = 0f; t <= seconds; t += Dt)
        {
            pose[HumanoidBone.LeftLowerLeg] = target[HumanoidBone.LeftLowerLeg];
            pose.Hips = target.Hips;
            inertializer.Apply(pose);
            shown.Add(pose[HumanoidBone.LeftLowerLeg].Flex);
            inertializer.Advance(Dt);
        }

        return shown;
    }

    [Fact]
    public void AtRestTheOffsetDecaysToZeroWithoutOvershoot()
    {
        var (source, _, target) = Switch(40f, 40f, 0f);
        var inertializer = new Inertializer(0.25f);
        inertializer.Begin(source, null, target, Dt);
        var shown = Curve(inertializer, target, 0.4f);

        Assert.Equal(40f, shown[0], 3);
        for (var i = 1; i < shown.Count; i++)
            Assert.True(shown[i] <= shown[i - 1] + 1e-4f && shown[i] >= -1e-4f, $"frame {i}: {shown[i - 1]:0.000} → {shown[i]:0.000}");
        Assert.Equal(0f, shown[(int)MathF.Ceiling(0.25f / Dt) + 1], 3);
        Assert.False(inertializer.IsActive);
    }

    [Fact]
    public void TheSwitchKeepsTheSourcesVelocity()
    {
        // The knee was bending towards the target at 300°/s (40 → 35 in one frame): this frame it shows 30.
        var (source, previous, target) = Switch(35f, 40f, 0f);
        var inertializer = new Inertializer(0.25f);
        inertializer.Begin(source, previous, target, Dt);
        var shown = Curve(inertializer, target, 0.3f);

        Assert.Equal(30f, shown[0], 3);
        var velocity = (shown[1] - shown[0]) / Dt;
        Assert.InRange(velocity, -300f * 1.15f, -300f * 0.85f);
        // And it stops: zero, with no velocity, at the end.
        Assert.Equal(0f, shown[^1], 3);
        Assert.Equal(0f, shown[^1] - shown[^2], 3);
    }

    [Fact]
    public void BonesOutsideTheMaskAndTheHipsFollowTheirOwnBits()
    {
        var (source, _, target) = Switch(40f, 40f, 0f);
        var inertializer = new Inertializer();
        inertializer.Begin(source, null, target, Dt, 1UL << (int)HumanoidBone.Hips);
        var pose = new HumanoidPose();
        inertializer.Apply(pose);

        Assert.Equal(0f, pose[HumanoidBone.LeftLowerLeg].Flex);
        Assert.Equal(10f, pose.Hips.Yaw, 3);
        Assert.Equal(-0.05f, pose.Hips.Offset.Y, 4);
    }

    [Fact]
    public void ASwitchThatChangesNothingLeavesNoOffset()
    {
        // Moving at 300°/s: last frame 35°, the frame before 40°, and the new pose carries on to 30°.
        var (source, previous, target) = Switch(35f, 40f, 30f);
        var inertializer = new Inertializer();
        inertializer.Begin(source, previous, target, Dt, ~(1UL << (int)HumanoidBone.Hips));

        Assert.False(inertializer.IsActive);
    }

    [Fact]
    public void AnglesTakeTheShortWayRound()
    {
        var source = new HumanoidPose { [HumanoidBone.Head] = new JointAngles(0f, 0f, 170f) };
        var target = new HumanoidPose { [HumanoidBone.Head] = new JointAngles(0f, 0f, -170f) };
        var inertializer = new Inertializer();
        inertializer.Begin(source, null, target, Dt);

        Assert.Equal(-20f, inertializer.OffsetOf(HumanoidBone.Head, JointComponent.Twist), 3);
    }

    [Fact]
    public void BeginApplyAndAdvanceAllocateNothing()
    {
        var (source, previous, target) = Switch(35f, 40f, 0f);
        var inertializer = new Inertializer();
        var pose = new HumanoidPose();
        void Frames()
        {
            for (var i = 0; i < 200; i++)
            {
                if (i % 20 == 0)
                    inertializer.Begin(source, previous, target, Dt);
                inertializer.Apply(pose);
                inertializer.Advance(Dt);
            }
        }

        Frames();
        Assert.Equal(0, AllocationGate.SmallestWindow(Frames));
    }
}
