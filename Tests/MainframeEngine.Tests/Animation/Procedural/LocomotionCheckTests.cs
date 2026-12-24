using System.Globalization;
using System.Numerics;
using MainframeEngine.Tests.Animation.Humanoid;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Animation.Procedural;

/// <summary>G1g.1d: generated motion recorded with <see cref="LocomotionRecorder"/> passes the G1c clip checks.</summary>
public class LocomotionCheckTests
{
    /// <summary>
    /// A second rig: 1.3× as tall, A-pose rest, VRM (VRoid) names, bone frames that are not the canonical ones, in
    /// centimetres (the node's scale takes it to metres and to its height).
    /// </summary>
    internal static Skeleton3D TallCharacter()
    {
        var skeleton = SyntheticHumanoid.Build(RigFamily.VRoid, aPose: true, boneFrames: true, unitsPerMetre: 100f);
        skeleton.Transform = Transform3D.FromTrs(Vector3.Zero, Quaternion.Identity, new Vector3(1.3f / 100f));
        return skeleton;
    }

    private static (MainframeEngine.Animation Clip, AnimationCheckReport Report, GaitScene Scene, float Cadence) WalkAndCheck(Func<Skeleton3D>? skeleton, float speed)
    {
        var scene = new GaitScene(skeleton: skeleton, setup: l => l.Style = "walk");
        scene.Legs.SetSpeed(speed);
        scene.Legs.SetDirection(Vector3.UnitZ);
        scene.Run(1.5f);
        var recorder = new LocomotionRecorder(scene.Rig, "Skeleton");
        recorder.Capture(scene.Time);
        var turned = false;
        var cadence = 0f;
        scene.Run(5f, () =>
        {
            if (!turned && scene.Time > 3.5f)
            {
                // A 90° turn while walking: the stance foot pivots on its ball as the body turns past it.
                scene.Legs.SetDirection(Vector3.UnitX);
                turned = true;
                cadence = scene.Legs.Parameters.Cadence;
            }

            recorder.Capture(scene.Time);
        });
        scene.Legs.Stop();
        scene.Run(2.5f, () => recorder.Capture(scene.Time));
        var clip = recorder.ToAnimation("walk");
        scene.Legs.Enabled = false;
        // The capsule rests a physics margin (1 cm) above the floor while the feet plant on the floor itself, so the feet sit
        // that much below the character's origin: the ground check gets it as slack.
        var tolerances = new AnimationCheckTolerances { Ground = 0.01f + scene.Position.Y };
        var report = AnimationChecks.Run(clip, scene.Rig, "Skeleton", new AnimationCheckOptions { Root = PoseRootMode.Motion, Tolerances = tolerances });
        return (clip, report, scene, cadence);
    }

    private static string Describe(AnimationCheckReport report) =>
        string.Join("\n", report.Findings.Select(f => string.Create(CultureInfo.InvariantCulture, $"{f.Check} {f.Severity} {f.Subject} {f.From:0.00}-{f.To:0.00}: {f.Message}")));

    [Fact]
    public void ProceduralWalkOnFlatGroundPassesChecks()
    {
        var (clip, report, scene, _) = WalkAndCheck(null, 1.4f);
        using (scene)
        {
            Assert.True(clip.Length > 7f, $"{clip.Length} s");
            Assert.True(report.Findings.Count == 0, Describe(report));
        }
    }

    [Fact]
    public void OneStyleFitsTwoRigs()
    {
        var (_, report, scene, cadence) = WalkAndCheck(null, 1.4f);
        var (_, tallReport, tall, tallCadence) = WalkAndCheck(TallCharacter, 1.4f);
        using (scene)
        using (tall)
        {
            Assert.True(report.Findings.Count == 0, Describe(report));
            Assert.True(tallReport.Findings.Count == 0, "tall: " + Describe(tallReport));
            // Froude scaling: at one speed the longer legs take fewer, longer steps.
            Assert.True(tallCadence < cadence * 0.95f, $"cadence {tallCadence} (tall) vs {cadence}");
        }
    }

    [Fact]
    public void RecordsNodeTracksForARigOfNodes()
    {
        using var harness = new PhysicsHarness3D();
        harness.AddFloor(size: 200f);
        var (root, legs) = NodeWalkers.Character("Body", robot: true);
        harness.Add(root);
        harness.Run(30);
        legs.SetDirection(-Vector3.UnitZ); // the robot faces −Z
        harness.Run(60);
        var recorder = new LocomotionRecorder(legs.Rig!, "Robot");
        for (var frame = 0; frame <= 60; frame++)
        {
            recorder.Capture(frame * PhysicsHarness3D.Step);
            harness.Run(1);
        }

        var clip = recorder.ToAnimation("robot");
        foreach (var track in clip.Tracks)
        {
            Assert.Equal("", track is Rotation3DTrack r ? r.Bone : ((Position3DTrack)track).Bone);
            Assert.NotNull(root.GetNodeOrNull<Node3D>(track.Path));
        }

        var hips = clip.Tracks.OfType<Position3DTrack>().Single();
        Assert.Equal("Robot/Body/Pelvis", hips.Path.ToString());
        var travel = hips.Values[^1] - hips.Values[0];
        Assert.True(new Vector2(travel.X, travel.Z).Length() > 0.8f, $"the hips travel {travel}"); // the body's motion folded in
    }
}
