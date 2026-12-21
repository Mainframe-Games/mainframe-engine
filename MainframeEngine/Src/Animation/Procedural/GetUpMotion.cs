using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Getting up off the ground (G1g.3b): key poses in the canonical humanoid space (ADR 0281, the animate skill's angles),
/// from lying face down (a push-up, hands and knees, a kneel) or face up (sitting up, feet tucked, a squat) to the
/// standing pose, eased between keys. Canonical, so one motion fits every mapped rig, skeletons and rigs of nodes;
/// <see cref="ProceduralLocomotion3D"/> sets the hips' height each frame so the lowest part touches the ground.
/// </summary>
public static class GetUpMotion
{
    private readonly record struct Key(float Time, float Pitch, float Hip, float Knee, float LeadHip, float LeadKnee, float Arm, float Elbow,
        float Spine, float ArmAbduct = -80f);

    // Face down: the character faces where its head lay. Lead = the left leg, which steps forward to kneel.
    private static readonly Key[] FaceDownKeys =
    [
        new(0.00f, 90f, 0f, 0f, 0f, 0f, 0f, 10f, 0f),
        new(0.45f, 80f, 0f, 10f, 0f, 10f, 80f, 30f, -10f, -20f), // hands under the shoulders
        new(0.95f, 85f, 85f, 95f, 85f, 95f, 85f, 10f, 0f, -15f), // hands and knees
        new(1.55f, 25f, 0f, 95f, 95f, 95f, 30f, 20f, 10f), // kneeling on the right knee, the left foot forward
        new(2.25f, 5f, 5f, 10f, 15f, 20f, 0f, 10f, 0f),
        new(2.60f, 0f, 0f, 0f, 0f, 0f, 0f, 10f, 0f),
    ];

    // Face up: the character faces its feet.
    private static readonly Key[] FaceUpKeys =
    [
        new(0.00f, -90f, 0f, 0f, 0f, 0f, 0f, 10f, 0f),
        new(0.50f, -20f, 85f, 10f, 85f, 10f, -30f, 10f, 15f, -70f), // sitting up, hands behind
        new(1.00f, 5f, 115f, 130f, 115f, 130f, 30f, 20f, 25f), // feet tucked under, leaning forward
        new(1.60f, 35f, 105f, 115f, 105f, 115f, 40f, 20f, 10f), // a deep squat
        new(2.30f, 5f, 10f, 15f, 10f, 15f, 0f, 10f, 0f),
        new(2.60f, 0f, 0f, 0f, 0f, 0f, 0f, 10f, 0f),
    ];

    /// <summary>Seconds a get-up takes.</summary>
    public static float Length(bool faceDown) => (faceDown ? FaceDownKeys : FaceUpKeys)[^1].Time;

    /// <summary>
    /// Writes the get-up's pose at <paramref name="time"/> seconds into <paramref name="pose"/> (the hips at the rest
    /// height: the caller fits them to the ground). Allocates nothing.
    /// </summary>
    public static void Sample(bool faceDown, float time, HumanoidPose pose)
    {
        var keys = faceDown ? FaceDownKeys : FaceUpKeys;
        var i = 0;
        while (i < keys.Length - 2 && time >= keys[i + 1].Time)
            i++;
        var a = keys[i];
        var b = keys[i + 1];
        var t = Math.Clamp((time - a.Time) / (b.Time - a.Time), 0f, 1f);
        t = t * t * (3f - 2f * t);

        pose.Hips = new HipsPose(Vector3.Zero, 0f, Lerp(a.Pitch, b.Pitch, t), 0f);
        pose[HumanoidBone.Spine] = new JointAngles(Lerp(a.Spine, b.Spine, t) * 0.5f);
        pose[HumanoidBone.Chest] = new JointAngles(Lerp(a.Spine, b.Spine, t) * 0.5f);
        pose[HumanoidBone.UpperChest] = default;
        pose[HumanoidBone.Neck] = default;
        pose[HumanoidBone.Head] = default;
        pose[HumanoidBone.LeftUpperLeg] = new JointAngles(Lerp(a.LeadHip, b.LeadHip, t));
        pose[HumanoidBone.LeftLowerLeg] = new JointAngles(Lerp(a.LeadKnee, b.LeadKnee, t));
        pose[HumanoidBone.RightUpperLeg] = new JointAngles(Lerp(a.Hip, b.Hip, t));
        pose[HumanoidBone.RightLowerLeg] = new JointAngles(Lerp(a.Knee, b.Knee, t));
        // The feet level with the shins' lean (knee − hip − pitch, the animate skill's rule), within reason.
        pose[HumanoidBone.LeftFoot] = new JointAngles(Math.Clamp(Lerp(a.LeadKnee - a.LeadHip - a.Pitch, b.LeadKnee - b.LeadHip - b.Pitch, t), -40f, 30f));
        pose[HumanoidBone.RightFoot] = new JointAngles(Math.Clamp(Lerp(a.Knee - a.Hip - a.Pitch, b.Knee - b.Hip - b.Pitch, t), -40f, 30f));
        pose[HumanoidBone.LeftToes] = default;
        pose[HumanoidBone.RightToes] = default;
        pose[HumanoidBone.LeftShoulder] = default;
        pose[HumanoidBone.RightShoulder] = default;
        var arm = new JointAngles(Lerp(a.Arm, b.Arm, t), Lerp(a.ArmAbduct, b.ArmAbduct, t));
        pose[HumanoidBone.LeftUpperArm] = arm;
        pose[HumanoidBone.RightUpperArm] = arm;
        pose[HumanoidBone.LeftLowerArm] = new JointAngles(Lerp(a.Elbow, b.Elbow, t));
        pose[HumanoidBone.RightLowerArm] = new JointAngles(Lerp(a.Elbow, b.Elbow, t));
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}
