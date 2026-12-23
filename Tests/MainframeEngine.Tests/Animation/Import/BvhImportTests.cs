using System.Numerics;
using MainframeEngine.Tests.Animation.Humanoid;

namespace MainframeEngine.Tests.Animation.Import;

/// <summary>
/// G1g.4d: BVH files read, and retargeted onto other rigs. The fixture is our own (no 100STYLE data): a 1.85 m T-pose on
/// 100STYLE's XSens joint names, in centimetres, 4 frames — at rest; walked 10 cm forward with the left knee bent 30°;
/// turned 90° left with the right elbow at +40° about Y; the same with −40° (one of the two bends the elbow backwards).
/// </summary>
public class BvhImportTests
{
    private const string Path = "Skeleton";

    private static BvhFile Fixture() => BvhFile.Read(System.IO.Path.Combine(AppContext.BaseDirectory, "Animation", "Import", "Fixtures", "xsens_fixture.bvh"));

    [Fact]
    public void TheHierarchyChannelsAndFramesAreRead()
    {
        var bvh = Fixture();

        Assert.Equal(23, bvh.Joints.Count);
        Assert.Equal(6 + 22 * 3, bvh.ChannelCount);
        Assert.Equal(4, bvh.FrameCount);
        Assert.Equal(60f, bvh.FrameRate, 0.01f);
        var knee = bvh.Joints[bvh.IndexOf("LeftKnee")];
        Assert.Equal("LeftHip", bvh.Joints[knee.Parent].Name);
        Assert.Equal(new Vector3(0, -44, 0), knee.Offset);
        Assert.Equal([BvhChannel.YRotation, BvhChannel.XRotation, BvhChannel.ZRotation], knee.Channels);
        Assert.Equal(new Vector3(0, 0, 5), bvh.Joints[bvh.IndexOf("LeftToe")].EndSite);
        Assert.Equal(0.01f, bvh.GuessScale()); // centimetres
        Assert.True(BvhImport.IsXsens(bvh));

        // Position channels replace the root's offset; the knee's 30° is about X.
        Assert.Equal(new Vector3(0, 95, 10), bvh.LocalPosition(1, 0));
        var bent = bvh.LocalRotation(1, bvh.IndexOf("LeftKnee"));
        Assert.Equal(30f, 2f * MathF.Acos(Math.Clamp(bent.W, -1f, 1f)) * 180f / MathF.PI, 0.01f);
        Assert.Equal(1f, MathF.Abs(Vector3.Normalize(new Vector3(bent.X, bent.Y, bent.Z)).X), 1e-4f);
    }

    [Fact]
    public void RotationChannelsApplyInTheirListedOrder()
    {
        static BvhFile One(string channels) => BvhFile.Parse($$"""
            HIERARCHY
            ROOT Hips
            {
              OFFSET 0 0 0
              CHANNELS 3 {{channels}}
              End Site
              {
                OFFSET 0 1 0
              }
            }
            MOTION
            Frames: 1
            Frame Time: 0.033333
            30 40 50
            """);

        static Quaternion Axis(Vector3 axis, float degrees) => Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180f);
        var zxy = One("Zrotation Xrotation Yrotation").LocalRotation(0, 0);
        var xyz = One("Xrotation Yrotation Zrotation").LocalRotation(0, 0);

        Assert.True(MathF.Abs(Quaternion.Dot(zxy, Axis(Vector3.UnitZ, 30) * Axis(Vector3.UnitX, 40) * Axis(Vector3.UnitY, 50))) > 0.9999f);
        Assert.True(MathF.Abs(Quaternion.Dot(xyz, Axis(Vector3.UnitX, 30) * Axis(Vector3.UnitY, 40) * Axis(Vector3.UnitZ, 50))) > 0.9999f);
        Assert.True(MathF.Abs(Quaternion.Dot(zxy, xyz)) < 0.99f);
        Assert.Equal(1f, One("Zrotation Xrotation Yrotation").GuessScale()); // a metre-sized skeleton
    }

    [Theory]
    [InlineData("HIERARCHY\nMOTION\nFrames: 0\nFrame Time: 0.1", "no ROOT")]
    [InlineData("HIERARCHY\nROOT Hips\n{\n OFFSET 0 0 0\n CHANNELS 1 Wrotation\n}\nMOTION", "line 5: unknown channel 'Wrotation'")]
    [InlineData("HIERARCHY\nROOT Hips\n{\n OFFSET 0 0 0\n CHANNELS 1 Xrotation\n}\nMOTION\nFrames: 2\nFrame Time: 0.1\n5", "ends early")]
    [InlineData("HIERARCHY\nROOT Hips\n{\n OFFSET 0 zero 0\n}", "line 4: expected a number")]
    public void DamagedFilesSayWhereTheyAreWrong(string text, string message)
    {
        var e = Assert.Throws<InvalidDataException>(() => BvhFile.Parse(text, "walk.bvh"));
        Assert.Contains("'walk.bvh'", e.Message, StringComparison.Ordinal);
        Assert.Contains(message, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void XsensBonesMapToTheirCanonicalNames()
    {
        var bvh = Fixture();
        var skeleton = BvhImport.ToSkeleton(bvh, bvh.GuessScale());
        var map = BvhImport.Map(bvh, skeleton, out _);

        // Name detection would take XSens's RightShoulder (the upper arm) for the shoulder and Chest for the chest.
        Assert.Equal("RightShoulder", map.Get(HumanoidBone.RightUpperArm));
        Assert.Equal("RightCollar", map.Get(HumanoidBone.RightShoulder));
        Assert.Equal("LeftHip", map.Get(HumanoidBone.LeftUpperLeg));
        Assert.Equal("Chest", map.Get(HumanoidBone.Spine));
        Assert.Equal("Chest4", map.Get(HumanoidBone.UpperChest));
        Assert.Equal(0.95f, new HumanoidRig(skeleton, map).Proportions.HipHeight, 0.01f);
    }

    [Fact]
    public void RetargetedPosesKeepTheirAnglesOnAnAPoseRig()
    {
        var bvh = Fixture();
        var skeleton = SyntheticHumanoid.Build(RigFamily.Mixamo, aPose: true, boneFrames: true); // a 1.8 m A-pose, rolled bone frames
        var rig = new HumanoidRig(skeleton, HumanoidMap.Detect(skeleton, null, out _));
        var clip = BvhImport.Retarget(bvh, rig, Path, "fixture");

        var poses = Enumerable.Range(0, 4).Select(f =>
        {
            skeleton.ResetBonePoses();
            ClipSampler.Apply(clip, skeleton, Path, f / 60.0);
            return rig.ReadPose();
        }).ToArray();

        Assert.Equal(3f / 60f, clip.Length, 0.002f); // frames 0..3 at the file's 60 fps, from 0 s
        Assert.Equal(0f, poses[0][HumanoidBone.LeftLowerLeg].Flex, 0.5f);
        Assert.Equal(30f, poses[1][HumanoidBone.LeftLowerLeg].Flex, 0.5f);
        Assert.Equal(90f, poses[2].Hips.Yaw, 0.5f);

        // The file's T-pose is a T-pose on the A-pose rig: arms level, not hanging at its rest.
        skeleton.ResetBonePoses();
        Assert.True(Height(rig, HumanoidBone.LeftUpperArm) - Height(rig, HumanoidBone.LeftHand) > 0.1f);
        ClipSampler.Apply(clip, skeleton, Path, 0.0);
        Assert.Equal(Height(rig, HumanoidBone.LeftUpperArm), Height(rig, HumanoidBone.LeftHand), 0.01f);

        // The root walks 10 cm a frame in the file, scaled by the hip heights (0.95 m there).
        var ratio = rig.Proportions.HipHeight / 0.95f;
        var step = poses[1].Hips.Offset - poses[0].Hips.Offset;
        Assert.Equal(0.10f * ratio, step.Z, 0.003f);
        Assert.Equal(0f, step.Y, 0.003f);

        // One of ±40° bends the elbow; the other would bend it backwards and is clamped to the joint's range.
        float[] elbows = [poses[2][HumanoidBone.RightLowerArm].Flex, poses[3][HumanoidBone.RightLowerArm].Flex];
        Assert.Contains(elbows, e => MathF.Abs(e - 40f) < 0.5f);
        Assert.Contains(elbows, e => MathF.Abs(e) < 0.5f);
    }

    [Fact]
    public void RetargetedFeetStandOnTheTargetsGround()
    {
        var bvh = Fixture();
        var skeleton = SyntheticHumanoid.Build(RigFamily.Unreal);
        var rig = new HumanoidRig(skeleton, HumanoidMap.Detect(skeleton, null, out _));
        skeleton.ResetBonePoses();
        var restToes = Height(rig, HumanoidBone.RightToes);

        var clip = BvhImport.Retarget(bvh, rig, Path, "fixture");
        for (var f = 0; f < 4; f++)
        {
            skeleton.ResetBonePoses();
            ClipSampler.Apply(clip, skeleton, Path, f / 60.0);
            Assert.Equal(restToes, Height(rig, HumanoidBone.RightToes), 0.005f); // the right foot stands throughout
        }

        Assert.DoesNotContain(AnimationChecks.Run(clip, rig, Path, new AnimationCheckOptions { Root = PoseRootMode.Motion }).Findings,
            f => f.Check == "ground");
    }

    private static float Height(HumanoidRig rig, HumanoidBone bone) =>
        rig.ToCharacterSpace(rig.GetJointGlobalPose(rig.GetRigBone(bone)).Origin).Y;
}
