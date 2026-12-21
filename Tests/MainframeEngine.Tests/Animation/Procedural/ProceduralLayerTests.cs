using System.Globalization;
using System.Numerics;
using MainframeEngine.Tests.Animation.Humanoid;

namespace MainframeEngine.Tests.Animation.Procedural;

/// <summary>G1g.2c: an upper-body clip over the gait, handed over both ways, and the head looking at a point.</summary>
public class ProceduralLayerTests
{
    // A wave of the right hand, baked from a pose script with PoseBaker on the test rig's bone names.
    private const string Wave = """
        {
          "model": "Assets/Characters/test.glb",
          "library": "Assets/Characters/test_anims.mfres",
          "name": "wave",
          "length": 1.0,
          "loop": "Linear",
          "root": "inPlace",
          "keys": [
            { "t": 0.0, "pose": "stand", "joints": { "RightUpperArm": { "flex": 10, "abduct": 70, "twist": -25 }, "RightLowerArm": { "flex": 95 } } },
            { "t": 0.5, "pose": "stand", "joints": { "RightUpperArm": { "flex": 10, "abduct": 70, "twist": 25 }, "RightLowerArm": { "flex": 95 } } },
            { "t": 1.0, "pose": "stand", "joints": { "RightUpperArm": { "flex": 10, "abduct": 70, "twist": -25 }, "RightLowerArm": { "flex": 95 } } }
          ]
        }
        """;

    private static MainframeEngine.Animation BakeWave()
    {
        var skeleton = SyntheticHumanoid.Build(RigFamily.Mixamo);
        var rig = new HumanoidRig(skeleton, HumanoidMap.Detect(skeleton, null, out _));
        return PoseBaker.Bake(PoseScriptParser.Parse(Wave), rig, "Skeleton").Animation;
    }

    private static string Describe(IEnumerable<AnimationCheckFinding> findings) =>
        string.Join("\n", findings.Select(f => string.Create(CultureInfo.InvariantCulture, $"{f.Check} {f.Severity} {f.Subject} {f.From:0.00}-{f.To:0.00}: {f.Message}")));

    [Fact]
    public void UpperBodyClipOverTheGait()
    {
        using var scene = new GaitScene();
        var library = new AnimationLibrary();
        library.Add("wave", BakeWave());
        var player = new AnimationPlayer { Name = "Player" };
        player.AddAnimationLibrary("", library);
        scene.Body.AddChild(player);
        player.Play("wave");
        scene.Legs.SetDirection(Vector3.UnitZ);
        scene.Run(1.5f);

        var recorder = new LocomotionRecorder(scene.Rig, "Skeleton");
        recorder.Capture(scene.Time);
        var arm = HumanoidBone.RightUpperArm;
        var read = new HumanoidPose();
        float Abduct()
        {
            scene.Rig.ReadPose(read);
            return read[arm].Abduct;
        }

        // The node writes the whole body over the clip: the arm hangs and swings.
        Assert.True(Abduct() < -40f, $"the gait's arm at {read[arm]}");

        // The clip takes the arms (way out), then gives them back (way in).
        scene.ResetMeasures();
        scene.Legs.WriteMask = LocomotionParts.Legs | LocomotionParts.Pelvis | LocomotionParts.Spine | LocomotionParts.Head;
        var waved = new List<float>();
        scene.Run(1.5f, () =>
        {
            recorder.Capture(scene.Time);
            waved.Add(Abduct());
        });
        var plantsUnderTheClip = scene.Plants.Count;
        Assert.True(read[arm].Abduct > 55f, $"the clip's arm at {read[arm]}");
        Assert.True(read[HumanoidBone.RightLowerArm].Flex is > 80f and < 110f, $"the clip's forearm at {read[HumanoidBone.RightLowerArm]}");
        // The hand-off takes BlendTime, not one frame.
        Assert.True(waved[0] < 0f, $"the arm jumped to {waved[0]:0}° on the switch");

        scene.Legs.WriteMask = LocomotionParts.All;
        scene.Run(1f, () => recorder.Capture(scene.Time));
        Assert.True(Abduct() < -40f, $"the gait's arm back at {read[arm]}");

        scene.Legs.Stop();
        scene.Run(1.5f, () => recorder.Capture(scene.Time));
        var clip = recorder.ToAnimation("wave over walk");
        scene.Legs.Enabled = false;
        var tolerances = new AnimationCheckTolerances { Ground = 0.01f + scene.Body.GlobalPosition.Y };
        var report = AnimationChecks.Run(clip, scene.Rig, "Skeleton", new AnimationCheckOptions { Root = PoseRootMode.Motion, Tolerances = tolerances });

        Assert.True(plantsUnderTheClip >= 3, $"{plantsUnderTheClip} steps under the clip");
        Assert.True(scene.WorstSlide < 0.02f, $"a planted foot slid {scene.WorstSlide:0.000} m");
        var bad = report.Findings.Where(f => f.Check is "footSlide" or "spike").ToList();
        Assert.True(bad.Count == 0, Describe(bad));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LooksAtAPointWithinRange(bool robot)
    {
        using var scene = new GaitScene(robot: robot);
        scene.Run(0.5f);
        var recorder = new LocomotionRecorder(scene.Rig, robot ? "Robot" : "Skeleton");
        recorder.Capture(scene.Time);
        var rig = scene.Rig;
        var facing = scene.FacingYaw();
        Vector3 HeadPosition() => rig.SpaceTransform.TransformPoint(rig.GetJointGlobalPose(rig.GetRigBone(HumanoidBone.Head)).Origin);
        float HeadYaw()
        {
            var forward = rig.SpaceTransform.Basis * rig.CurrentDirection(HumanoidBone.Head, Vector3.UnitZ);
            return MathF.Atan2(forward.X, forward.Z) * (180f / MathF.PI);
        }

        float Yaw(Vector3 v) => MathF.Atan2(v.X, v.Z) * (180f / MathF.PI);
        Vector3 Towards(float degrees) => new(MathF.Sin(degrees * MathF.PI / 180f), 0f, MathF.Cos(degrees * MathF.PI / 180f));
        var read = new HumanoidPose();
        var outOfRange = new List<string>();
        void CheckRange()
        {
            recorder.Capture(scene.Time);
            rig.ReadPose(read);
            foreach (var bone in (HumanoidBone[])[HumanoidBone.Spine, HumanoidBone.Chest, HumanoidBone.Neck, HumanoidBone.Head])
            {
                if (rig.GetRigBone(bone) < 0)
                    continue;
                var a = read[bone];
                if (!HumanoidLimits.Get(bone, JointComponent.Twist).Contains(a.Twist, 0.5f) || !HumanoidLimits.Get(bone, JointComponent.Flex).Contains(a.Flex, 0.5f))
                    outOfRange.Add($"{scene.Time:0.00} {bone} {a}");
            }
        }

        // 60° to the left, 2 m away, at head height.
        var target = HeadPosition() + Towards(facing + 60f) * 2f;
        scene.Legs.LookAt(target);
        scene.Run(1.5f, CheckRange);
        var toTarget = Wrap(Yaw(target - HeadPosition()) - facing);
        var looked = Wrap(HeadYaw() - facing);
        Assert.True(MathF.Abs(looked - toTarget) < 5f, $"the head turned {looked:0.0}°, the point is at {toTarget:0.0}°");

        // Behind: as far round as the joints go, no further.
        scene.Legs.LookAt(HeadPosition() + Towards(facing + 175f) * 2f);
        scene.Run(1.5f, CheckRange);
        var behind = Wrap(HeadYaw() - facing);
        Assert.True(behind > looked + 10f && behind < 175f, $"looking behind turned the head {behind:0.0}°");

        // Cleared: back to the facing.
        scene.Legs.LookAt(null);
        scene.Run(1.5f, CheckRange);
        Assert.True(MathF.Abs(Wrap(HeadYaw() - facing)) < 3f, $"the head stayed at {Wrap(HeadYaw() - facing):0.0}°");
        Assert.True(outOfRange.Count == 0, string.Join("\n", outOfRange.Take(10)));

        if (!robot)
        {
            var clip = recorder.ToAnimation("look");
            scene.Legs.Enabled = false;
            var report = AnimationChecks.Run(clip, rig, "Skeleton", new AnimationCheckOptions { Root = PoseRootMode.Motion });
            var bad = report.Findings.Where(f => f.Check is "range" or "spike").ToList();
            Assert.True(bad.Count == 0, Describe(bad));
        }
    }

    private static float Wrap(float degrees)
    {
        degrees %= 360f;
        return degrees > 180f ? degrees - 360f : degrees < -180f ? degrees + 360f : degrees;
    }
}
