using System.Globalization;
using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Animation.Procedural;

/// <summary>G1g.3a: the capture-point balance, and shoves on a <see cref="Walker"/>: stagger, sway, a limp (falls: <see cref="WalkerFallTests"/>).</summary>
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
        var walking = scene.Velocity;
        var before = scene.Position;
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
        Assert.True(scene.Position.X > before.X, "the body did not move with the push");

        // It recovers within four steps and walks on the way it was going; never both feet off the ground.
        var steps = scene.Plants.Count(p => p.Time > shovedAt && p.Time <= lastStaggering);
        Assert.True(steps <= 4, $"{steps} steps to catch the shove");
        Assert.False(scene.Legs.IsStaggering);
        var now = scene.Velocity with { Y = 0f };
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
        var hit = scene.Position + new Vector3(0f, 1.4f, 0f) - push * 0.2f;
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

    private const float BigShove = 400f; // N·s: the proposal's fall

    // A limping character (its right leg hurt) shoved sideways towards that leg against a healthy one under the same shove.
    private static (bool Fell, float Travel, float Staggered) ShoveTowardsTheRightLeg(bool limping, float shove)
    {
        using var scene = new GaitScene(ragdoll: true);
        if (limping)
            scene.Legs.Style = "limp";
        scene.Legs.SetDirection(Vector3.UnitZ);
        scene.Run(3f);
        var before = scene.Position;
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
        return (fell, before.X - scene.Position.X, lastStaggering - shovedAt);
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
        var changed = scene.World.ReadEvents<GaitChanged>();
        var recorder = new LocomotionRecorder(scene.Rig, "Skeleton");
        recorder.Capture(scene.Time);

        // A kick to the right shin from the side.
        var at = scene.Position;
        scene.Legs.ApplyImpulse(new Vector3(Shove, 0f, 0f), at + new Vector3(-0.15f, 0.4f, 0f));
        scene.Run(3f, () => recorder.Capture(scene.Time));

        // It limps on the kicked leg and walks on, and the switch has no visible pop.
        Assert.Contains(changed.Read().ToArray(), change => change.Style == "limp");
        Assert.Equal(Foot.Right, scene.Legs.HurtLeg);
        Assert.True(scene.Legs.GetInjury(Foot.Right) >= WalkerCore.LimpInjury);
        Assert.Equal(0f, scene.Legs.GetInjury(Foot.Left));
        Assert.True(scene.Velocity.Z > 0.2f, $"walking {scene.Velocity.Z:0.00} m/s");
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
        scene.Legs.ApplyImpulse(push * Shove, scene.Position + new Vector3(0f, 1.35f, 0f) - push * 0.2f);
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
}
