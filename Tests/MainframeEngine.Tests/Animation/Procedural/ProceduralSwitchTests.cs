using System.Globalization;
using System.Numerics;

namespace MainframeEngine.Tests.Animation.Procedural;

/// <summary>G1g.2a: starts, stops and turns on the spot, through the inertializer, measured by the clip checks.</summary>
public class ProceduralSwitchTests
{
    private static AnimationCheckReport Check(GaitScene scene, LocomotionRecorder recorder, string name)
    {
        var clip = recorder.ToAnimation(name);
        scene.Legs.Enabled = false;
        var tolerances = new AnimationCheckTolerances { Ground = 0.01f + scene.Body.GlobalPosition.Y };
        return AnimationChecks.Run(clip, scene.Rig, "Skeleton", new AnimationCheckOptions { Root = PoseRootMode.Motion, Tolerances = tolerances });
    }

    private static string Describe(AnimationCheckReport report) =>
        string.Join("\n", report.Findings.Select(f => string.Create(CultureInfo.InvariantCulture, $"{f.Check} {f.Severity} {f.Subject} {f.From:0.00}-{f.To:0.00}: {f.Message}")));

    private static Vector3 Yaw(float degrees) => new(MathF.Sin(degrees * MathF.PI / 180f), 0f, MathF.Cos(degrees * MathF.PI / 180f));

    [Fact]
    public void StartLeadsWithTheFootAwayFromTheTurn()
    {
        using var scene = new GaitScene();
        scene.Run(0.5f);
        var recorder = new LocomotionRecorder(scene.Rig, "Skeleton");
        recorder.Capture(scene.Time);
        // 45° to the left of the facing (+Z; the character's left is +X).
        scene.Legs.SetDirection(Yaw(45f));
        Foot? first = null;
        scene.Run(3f, () =>
        {
            if (first is null)
                foreach (var foot in (Foot[])[Foot.Left, Foot.Right])
                    if (!scene.Legs.IsFootPlanted(foot))
                        first = foot;
            recorder.Capture(scene.Time);
        });
        scene.Legs.Stop();
        scene.Run(2f, () => recorder.Capture(scene.Time));
        var report = Check(scene, recorder, "start");

        Assert.Equal(Foot.Right, first);
        Assert.True(report.Findings.Count == 0, Describe(report));
    }

    [Fact]
    public void HalfTurnInTwoSteps()
    {
        foreach (var side in (float[])[180f, -180f])
        {
            using var scene = new GaitScene();
            scene.Run(0.5f);
            scene.ResetMeasures();
            var start = scene.FacingYaw();
            var recorder = new LocomotionRecorder(scene.Rig, "Skeleton");
            recorder.Capture(scene.Time);
            // Just short of 180°, so the side is the one asked for.
            var goal = start + side * 0.98f;
            scene.Legs.TurnTo(Yaw(goal));
            float? facingAtSecond = null;
            scene.Run(3f, () =>
            {
                if (facingAtSecond is null && scene.Plants.Count == 2)
                    facingAtSecond = scene.FacingYaw();
                recorder.Capture(scene.Time);
            });
            var report = Check(scene, recorder, "half turn");
            var lead = side > 0f ? Foot.Left : Foot.Right;

            Assert.True(scene.Plants.Count >= 2, $"{side}: {scene.Plants.Count} steps");
            Assert.Equal(lead, scene.Plants[0].Foot);
            Assert.NotEqual(lead, scene.Plants[1].Foot);
            Assert.True(scene.Plants.Count <= 3, $"{side}: {scene.Plants.Count} steps");
            Assert.True(MathF.Abs(Wrap(facingAtSecond!.Value - goal)) < 15f, $"{side}: facing {Wrap(facingAtSecond.Value - goal):0.0}° off after two steps");
            Assert.Equal(0, scene.FramesInTheAir);
            Assert.True(report.Findings.Count == 0, $"{side}: " + Describe(report));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TakingPartsOverBlendsWithoutAJump(bool reEnable)
    {
        using var scene = new GaitScene(setup: l => l.WriteMask = reEnable ? LocomotionParts.All : LocomotionParts.Legs | LocomotionParts.Pelvis);
        scene.Legs.SetDirection(Vector3.UnitZ);
        scene.Run(1f);
        if (reEnable)
            scene.Legs.Enabled = false;
        // The game holds the left arm forward.
        var held = new HumanoidPose { [HumanoidBone.LeftUpperArm] = new JointAngles(60f, -10f) };
        scene.Rig.ApplyPose(held, 1UL << (int)HumanoidBone.LeftUpperArm, 1f);
        scene.Run(0.2f);
        if (reEnable)
            scene.Legs.Enabled = true;
        else
            scene.Legs.WriteMask = LocomotionParts.All;

        var skeleton = scene.Rig.Skeleton;
        var arm = scene.Rig.GetRigBone(HumanoidBone.LeftUpperArm);
        var previous = skeleton.GetBonePoseRotation(arm);
        var first = 0f;
        var worst = 0f;
        var frames = 0;
        scene.Run(0.6f, () =>
        {
            var now = skeleton.GetBonePoseRotation(arm);
            var spin = 2f * MathF.Acos(MathF.Min(1f, MathF.Abs(Quaternion.Dot(previous, now)))) * (180f / MathF.PI) / GaitScene.Dt;
            if (frames++ == 0)
                first = spin;
            worst = MathF.Max(worst, spin);
            previous = now;
        });
        var read = new HumanoidPose();
        scene.Rig.ReadPose(read);

        // The first frame shows the game's pose, then the arm swings into the gait's under the spike limit.
        Assert.True(first < 300f, $"first frame turned the arm at {first:0}°/s");
        Assert.True(worst < new AnimationCheckTolerances().AngularSpeed, $"the arm turned at {worst:0}°/s");
        Assert.True(read[HumanoidBone.LeftUpperArm].Flex < 40f, $"the arm still at {read[HumanoidBone.LeftUpperArm]}");
    }

    private static float Wrap(float degrees)
    {
        degrees %= 360f;
        return degrees > 180f ? degrees - 360f : degrees < -180f ? degrees + 360f : degrees;
    }
}
