using System.Globalization;
using System.Numerics;
using MainframeEngine.Tests.Animation.Humanoid;

namespace MainframeEngine.Tests.Animation.Procedural;

/// <summary>G1g.3a: the capture-point balance, and shoves on <see cref="ProceduralLocomotion3D"/>: stagger, sway, active upper body.</summary>
public class ProceduralReactionTests
{
    private const float Shove = 100f; // N·s: the proposal's, about 1.4 m/s on 70 kg

    [Fact]
    public void CaptureOffsetAndSupport()
    {
        var omega = Balance.Omega(0.9f);
        Assert.Equal(3.30f, omega, 0.01f);
        var offset = Balance.CaptureOffset(new Vector3(1.43f, 5f, 0f), omega);
        Assert.Equal(0.433f, offset.X, 0.005f);
        Assert.Equal(0f, offset.Y);

        var left = new Vector3(0.1f, 0f, 0f);
        var right = new Vector3(-0.1f, 0f, 0f);
        Assert.Equal(0f, Balance.Outside(new Vector3(0f, 1f, 0.05f), left, true, right, true, Balance.FootRadius, out _));
        Assert.Equal(0.3f, Balance.Outside(new Vector3(0.5f, 0f, 0f), left, true, right, true, Balance.FootRadius, out var closest), 1e-5f);
        Assert.Equal(0.2f, closest.X, 1e-5f);
        Assert.Equal(0.2f, Balance.Outside(new Vector3(-0.1f, 0f, 0.3f), left, false, right, true, Balance.FootRadius, out _), 1e-5f);
        Assert.True(float.IsPositiveInfinity(Balance.Outside(Vector3.Zero, left, false, right, false, Balance.FootRadius, out _)));
    }

    [Fact]
    public void SupportedPushDecaysAtOmegaAndUnsupportedCarriesOn()
    {
        var push = new Vector3(1f, 0f, 0f);
        var omega = Balance.Omega(0.9f);
        Assert.Equal(MathF.Exp(-omega), Balance.Settle(push, omega, true, 1f).X, 1e-5f);
        Assert.Equal(MathF.Exp(-omega * Balance.UnsupportedDecay), Balance.Settle(push, omega, false, 1f).X, 1e-5f);
    }

    // Outcomes, not numbers tuned to the solver: a foot steps
    // towards the push, it recovers within a few steps, it walks on, both feet are never off the ground at once.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShoveCausesAStagger(bool robot)
    {
        using var scene = new GaitScene(robot);
        scene.Legs.SetDirection(Vector3.UnitZ);
        scene.Run(2.5f);
        var walking = scene.Body.Velocity;
        var before = scene.Body.GlobalPosition;
        var widestBefore = scene.Plants.Max(p => p.Position.X - before.X);
        scene.ResetMeasures();

        // From the character's right (−X), at the chest: the push is to its left (+X).
        scene.Legs.ApplyImpulse(new Vector3(Shove, 0f, 0f), before + new Vector3(-0.2f, 1.35f, 0f));
        var shovedAt = scene.Time;
        var lastStaggering = -1f;
        scene.Run(3f, () =>
        {
            if (scene.Legs.IsStaggering)
                lastStaggering = scene.Time;
        });

        // A foot steps towards the push, and the body goes with it.
        Assert.True(lastStaggering > 0f, "the shove never made the feet step");
        var widest = scene.Plants.Max(p => p.Position.X - before.X);
        Assert.True(widest > widestBefore, $"no step went towards the push ({widest:0.00} m, the walk's widest {widestBefore:0.00} m)");
        Assert.True(scene.Body.GlobalPosition.X > before.X, "the body did not move with the push");

        // It recovers within four steps and walks on the way it was going; never both feet off the ground.
        var steps = scene.Plants.Count(p => p.Time > shovedAt && p.Time <= lastStaggering);
        Assert.True(steps <= 4, $"{steps} steps to catch the shove");
        Assert.False(scene.Legs.IsStaggering);
        var now = scene.Body.Velocity with { Y = 0f };
        Assert.True(Vector3.Dot(Vector3.Normalize(now), Vector3.Normalize(walking with { Y = 0f })) > 0.95f, $"walking {now} after the shove, {walking} before");
        Assert.Equal(0, scene.FramesInTheAir);
    }

    [Theory]
    [InlineData(1f, 0f)]
    [InlineData(0f, 1f)]
    [InlineData(-1f, 0f)]
    public void ShoveSwaysTheUpperBody(float x, float z)
    {
        using var scene = new GaitScene();
        scene.Run(0.5f);
        var push = new Vector3(x, 0f, z);
        var (head, _) = HeadOverHips(scene, push);
        var hit = scene.Body.GlobalPosition + new Vector3(0f, 1.4f, 0f) - push * 0.2f;
        scene.Legs.ApplyImpulse(push * Shove, hit);

        var peak = 0f;
        var peakAt = 0f;
        scene.Run(1.5f, () =>
        {
            var (now, local) = HeadOverHips(scene, push);
            var along = Vector3.Dot(now - head, local);
            if (along > peak)
                (peak, peakAt) = (along, scene.Time);
        });

        var start = scene.Time - 1.5f;
        // The upper body bends away from the hit at once and is upright again within the window.
        Assert.True(peak > 0.03f, $"the head moved {peak:0.000} m away from the hit");
        Assert.True(peakAt - start < 0.5f, $"the sway peaked {peakAt - start:0.00} s after the hit");
        Assert.True(scene.Legs.Sway.Length() < 5f, $"still swayed {scene.Legs.Sway} degrees after 1.5 s");
    }

    // The head over the hips in the hips' frame (the pelvis' own lean and the body's move taken out), and the push in it.
    private static (Vector3 Head, Vector3 Push) HeadOverHips(GaitScene scene, Vector3 push)
    {
        var rig = scene.Rig;
        var hips = rig.SpaceTransform * rig.GetJointGlobalPose(rig.GetRigBone(HumanoidBone.Hips));
        var toLocal = Quaternion.Conjugate(Quaternion.Normalize(hips.Basis.GetRotation()));
        var head = rig.SpaceTransform.TransformPoint(rig.GetJointGlobalPose(rig.GetRigBone(HumanoidBone.Head)).Origin);
        return (Vector3.Transform(head - hips.Origin, toLocal), Vector3.Transform(push, toLocal));
    }

    // A skinned character whose skeleton has an active ragdoll: drives on, the chest held (or the drives sag), its bodies
    // on a layer the capsule does not touch.
    private static GaitScene WithRagdoll(out PhysicalBoneSimulator3D simulator)
    {
        PhysicalBoneSimulator3D? built = null;
        var scene = new GaitScene(skeleton: () =>
        {
            var skeleton = SyntheticHumanoid.Build(RigFamily.Mixamo);
            built = PhysicalBoneSimulator3D.Build(skeleton);
            built.DriveStrength = 1f;
            built.HoldStrength = 1f;
            foreach (var child in built.Children)
                if (child is PhysicalBone3D bone)
                {
                    bone.CollisionLayer = CollisionLayers.Layer(2);
                    bone.CollisionMask = CollisionLayers.Layer(1);
                    if (bone.BoneName.EndsWith("Spine2", StringComparison.Ordinal))
                        bone.HoldStrength = 0.5f;
                }

            skeleton.AddChild(built);
            return skeleton;
        }, setup: legs =>
        {
            legs.Simulator = "../Skeleton/PhysicalBoneSimulator3D";
            var body = (CharacterBody3D)legs.Parent!;
            body.CollisionLayer = CollisionLayers.Layer(3);
            body.CollisionMask = CollisionLayers.Layer(1);
        });
        simulator = built!;
        return scene;
    }

    private const float BigShove = 400f; // N·s: the proposal's fall

    [Fact]
    public void LargeShoveFalls()
    {
        using var scene = WithRagdoll(out var simulator);
        scene.Legs.SetDirection(Vector3.UnitZ);
        scene.Run(2f);
        var fell = -1f;
        scene.Legs.Fallen += () => fell = scene.Time;
        var shovedAt = scene.Time;
        var at = scene.Body.GlobalPosition;
        scene.Legs.ApplyImpulse(new Vector3(BigShove, 0f, 0f), at + new Vector3(-0.2f, 1.35f, 0f));
        scene.Run(2f);

        // It is knocked down at once, and lies on the ground.
        Assert.True(fell >= 0f && fell - shovedAt < 0.5f, $"Fallen fired at {fell - shovedAt:0.00} s");
        Assert.True(scene.Legs.IsDown);
        var hips = simulator.PhysicalBones[0];
        Assert.True(hips.GlobalPosition.Y - at.Y < 0.4f, $"the hips are {hips.GlobalPosition.Y - at.Y:0.00} m up after 2 s");
    }

    // Standing, it falls the way it is pushed; walking, the legs can sweep it either way, so the test asks only that it
    // gets up the way it lies.
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void GetsUpFromFaceUpAndFaceDown(bool fromBehind, bool walking)
    {
        using var scene = WithRagdoll(out var simulator);
        if (walking)
            scene.Legs.SetDirection(Vector3.UnitZ);
        scene.Run(walking ? 2f : 0.5f);
        var standingHead = HeadHeight(scene);
        var got = false;
        var gotAt = 0f;
        var planted = false;
        var headUp = 0f;
        scene.Legs.GotUp += () =>
        {
            (got, gotAt) = (true, scene.Time);
            planted = scene.Legs.IsFootPlanted(Foot.Left) && scene.Legs.IsFootPlanted(Foot.Right);
            headUp = HeadHeight(scene);
        };
        var push = fromBehind ? Vector3.UnitZ : -Vector3.UnitZ;
        scene.Legs.ApplyImpulse(push * BigShove, scene.Body.GlobalPosition + new Vector3(0f, 1.35f, 0f) - push * 0.2f);
        scene.Run(0.1f);
        Assert.True(scene.Legs.IsDown);

        var recorder = new LocomotionRecorder(scene.Rig, "Skeleton");
        var lyingFaceDown = false;
        scene.Run(12f, () =>
        {
            if (scene.Legs.IsDown && !scene.Legs.IsGettingUp)
                lyingFaceDown = ChestFacesDown(scene);
            if (scene.Legs.IsGettingUp || (got && scene.Time - gotAt < 1f))
                recorder.Capture(scene.Time);
        });
        Assert.True(got, "it never got up");
        Assert.Equal(lyingFaceDown, scene.Legs.GotUpFromFaceDown);
        Assert.Equal((1f, 1f), (simulator.DriveStrength, simulator.HoldStrength)); // ready for the next hit
        if (!walking)
            Assert.Equal(fromBehind, lyingFaceDown);

        // It stands on both feet with its head up, walks on, and the get-up had no visible pop.
        Assert.True(planted, "a foot was not planted when it stood up");
        Assert.True(headUp > 0.9f * standingHead, $"the head was {headUp:0.00} m up, {standingHead:0.00} m standing");
        Assert.False(scene.Legs.IsDown);
        var clip = recorder.ToAnimation("getup");
        scene.Legs.Enabled = false;
        var report = AnimationChecks.Run(clip, scene.Rig, "Skeleton", new AnimationCheckOptions { Root = PoseRootMode.Motion });
        var spikes = report.Findings.Where(f => f.Check == "spike").ToList();
        Assert.True(spikes.Count == 0, string.Join("\n", spikes.Select(f => string.Create(CultureInfo.InvariantCulture, $"{f.Subject} {f.From:0.00}-{f.To:0.00}: {f.Message}"))));
    }

    private static bool ChestFacesDown(GaitScene scene)
    {
        var rig = scene.Rig;
        return (rig.SpaceTransform.Basis * rig.CurrentDirection(HumanoidBone.Chest, Vector3.UnitZ)).Y < 0f;
    }

    // A limping character (its right leg hurt) shoved sideways towards that leg against a healthy one under the same shove.
    private static (bool Fell, float Travel, float Staggered) ShoveTowardsTheRightLeg(bool limping, float shove)
    {
        using var scene = WithRagdoll(out _);
        if (limping)
            scene.Legs.Request(Gait.Limp);
        scene.Legs.SetDirection(Vector3.UnitZ);
        scene.Run(3f);
        var before = scene.Body.GlobalPosition;
        var shovedAt = scene.Time;
        var lastStaggering = shovedAt;
        var fell = false;
        // From its left (+X) at the chest: towards its right leg (−X).
        scene.Legs.ApplyImpulse(new Vector3(-shove, 0f, 0f), before + new Vector3(0.2f, 1.35f, 0f));
        scene.Run(3f, () =>
        {
            if (scene.Legs.IsStaggering)
                lastStaggering = scene.Time;
            fell |= scene.Legs.IsDown;
        });
        return (fell, before.X - scene.Body.GlobalPosition.X, lastStaggering - shovedAt);
    }

    [Fact]
    public void InjuredCharacterStaggersTowardsTheBadLegAndFallsSooner()
    {
        // The same shove the healthy one catches: the limping one is carried further and staggers longer.
        var healthy = ShoveTowardsTheRightLeg(false, Shove);
        var limping = ShoveTowardsTheRightLeg(true, Shove);
        Assert.False(healthy.Fell);
        Assert.True(limping.Travel > healthy.Travel, $"limping {limping.Travel:0.00} m, healthy {healthy.Travel:0.00} m");
        Assert.True(limping.Staggered > healthy.Staggered, $"limping {limping.Staggered:0.00} s, healthy {healthy.Staggered:0.00} s");

        // And a smaller shove knocks it down.
        float Falls(bool limp)
        {
            for (var shove = Shove; shove <= BigShove; shove += 25f)
                if (ShoveTowardsTheRightLeg(limp, shove).Fell)
                    return shove;
            return float.PositiveInfinity;
        }

        var healthyFalls = Falls(false);
        var limpingFalls = Falls(true);
        Assert.True(limpingFalls < healthyFalls, $"the limping one falls from {limpingFalls} N·s, the healthy one from {healthyFalls} N·s");
    }

    [Fact]
    public void LegHitStartsALimp()
    {
        using var scene = new GaitScene();
        scene.Legs.SetDirection(Vector3.UnitZ);
        scene.Run(2f);
        var changed = new List<string>();
        scene.Legs.GaitChanged += changed.Add;
        var recorder = new LocomotionRecorder(scene.Rig, "Skeleton");
        recorder.Capture(scene.Time);

        // A kick to the right shin from the side.
        var at = scene.Body.GlobalPosition;
        scene.Legs.ApplyImpulse(new Vector3(Shove, 0f, 0f), at + new Vector3(-0.15f, 0.4f, 0f));
        scene.Run(3f, () => recorder.Capture(scene.Time));

        // It limps on the kicked leg and walks on, and the switch has no visible pop.
        Assert.Contains("limp", changed);
        Assert.Equal(Foot.Right, scene.Legs.HurtLeg);
        Assert.True(scene.Legs.GetInjury(Foot.Right) >= ProceduralLocomotion3D.LimpInjury);
        Assert.Equal(0f, scene.Legs.GetInjury(Foot.Left));
        Assert.True(scene.Body.Velocity.Z > 0.2f, $"walking {scene.Body.Velocity.Z:0.00} m/s");
        var clip = recorder.ToAnimation("kick");
        scene.Legs.Enabled = false;
        var report = AnimationChecks.Run(clip, scene.Rig, "Skeleton", new AnimationCheckOptions { Root = PoseRootMode.Motion });
        var spikes = report.Findings.Where(f => f.Check == "spike").ToList();
        Assert.True(spikes.Count == 0, string.Join("\n", spikes.Select(f => string.Create(CultureInfo.InvariantCulture, $"{f.Subject} {f.From:0.00}-{f.To:0.00}: {f.Message}"))));
    }

    // A standing character's stagger steps (phase a's leftover: a hip turned 1516°/s).
    [Theory]
    [InlineData(1f, 0f)]
    [InlineData(-1f, 0f)]
    [InlineData(0f, 1f)]
    [InlineData(0f, -1f)]
    public void StandingStaggerHasNoPop(float x, float z)
    {
        using var scene = new GaitScene();
        scene.Run(0.5f);
        var recorder = new LocomotionRecorder(scene.Rig, "Skeleton");
        recorder.Capture(scene.Time);
        var push = new Vector3(x, 0f, z);
        scene.Legs.ApplyImpulse(push * Shove, scene.Body.GlobalPosition + new Vector3(0f, 1.35f, 0f) - push * 0.2f);
        var staggered = false;
        scene.Run(2.5f, () =>
        {
            staggered |= scene.Legs.IsStaggering;
            recorder.Capture(scene.Time);
        });
        Assert.True(staggered);
        Assert.False(scene.Legs.IsStaggering);
        var clip = recorder.ToAnimation("stagger");
        scene.Legs.Enabled = false;
        var report = AnimationChecks.Run(clip, scene.Rig, "Skeleton", new AnimationCheckOptions { Root = PoseRootMode.Motion });
        var spikes = report.Findings.Where(f => f.Check == "spike").ToList();
        Assert.True(spikes.Count == 0, string.Join("\n", spikes.Select(f => string.Create(CultureInfo.InvariantCulture, $"{f.Subject} {f.From:0.00}-{f.To:0.00}: {f.Message}"))));
    }

    private static float HeadHeight(GaitScene scene)
    {
        var rig = scene.Rig;
        return rig.SpaceTransform.TransformPoint(rig.GetJointGlobalPose(rig.GetRigBone(HumanoidBone.Head)).Origin).Y - scene.Body.GlobalPosition.Y;
    }

    [Fact]
    public void ActiveUpperBodyTakesTheHitAndComesBack()
    {
        using var scene = WithRagdoll(out var simulator);
        scene.Run(0.5f);
        Assert.Null(scene.Legs.ConfigurationWarning);
        var chest = simulator.PhysicalBones.ToArray().First(b => b.BoneName.EndsWith("Spine2", StringComparison.Ordinal));
        var hipsBody = simulator.PhysicalBones[0];
        var rest = chest.GlobalPosition - hipsBody.GlobalPosition;
        scene.Legs.ApplyImpulse(new Vector3(Shove, 0f, 0f), chest.GlobalPosition - new Vector3(0.2f, 0f, 0f));
        Assert.True(scene.Legs.IsReacting);
        Assert.True(chest.IsSimulatingPhysics);
        Assert.False(hipsBody.IsSimulatingPhysics);

        var swing = 0f;
        scene.Run(0.4f, () => swing = MathF.Max(swing, (chest.GlobalPosition - hipsBody.GlobalPosition - rest).X));
        Assert.True(swing > 0.01f, $"the struck chest swung {swing:0.000} m with the hit"); // it moves with the hit: no size asked

        // Held again after the reaction time, and handed back through the inertializer: no visible pop (the checks' spike).
        var recorder = new LocomotionRecorder(scene.Rig, "Skeleton");
        scene.Run(scene.Legs.ReactionTime - 0.45f); // to just before the hand-back
        recorder.Capture(scene.Time);
        scene.Run(1f, () => recorder.Capture(scene.Time));
        Assert.False(scene.Legs.IsReacting);
        Assert.False(simulator.IsSimulating);
        var clip = recorder.ToAnimation("handback");
        scene.Legs.Enabled = false;
        var report = AnimationChecks.Run(clip, scene.Rig, "Skeleton", new AnimationCheckOptions
        {
            Root = PoseRootMode.Motion,
            Tolerances = new AnimationCheckTolerances { Ground = 0.01f + scene.Body.GlobalPosition.Y },
        });
        // The upper body's hand-back (the legs' stagger steps are ShoveCausesAStagger's).
        string[] upper = ["Spine", "Chest", "Neck", "Head", "Shoulder", "Arm", "Hand"];
        var spikes = report.Findings.Where(f => f.Check == "spike" && upper.Any(u => f.Subject.Contains(u, StringComparison.Ordinal))).ToList();
        Assert.True(spikes.Count == 0, string.Join("\n", spikes.Select(f => string.Create(CultureInfo.InvariantCulture, $"{f.Subject} {f.From:0.00}-{f.To:0.00}: {f.Message}"))));
    }
}
