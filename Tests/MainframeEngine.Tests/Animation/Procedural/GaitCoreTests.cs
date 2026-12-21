using System.Numerics;

namespace MainframeEngine.Tests.Animation.Procedural;

/// <summary>G1g.1b: the gait's clock and shape, without nodes: phase, duty factor, Froude scaling, landings, lean, limp, 0 B.</summary>
public class GaitCoreTests
{
    private const float Dt = 1f / 60f;
    private const float Leg = GaitStyle.ReferenceLegLength;

    [Fact]
    public void WalkToRunKeepsThePhaseAndFliesWithinOneCycle()
    {
        var walk = GaitStyle.Create(Gait.Walk).Evaluate(1.4f, Leg);
        var run = GaitStyle.Create(Gait.Run).Evaluate(3.5f, Leg);
        var core = new GaitCore();
        var motion = new GaitMotion(1.4f, 0f, 0f);
        for (var i = 0; i < 60; i++)
            core.Step(walk, Dt, motion);

        var previous = core.Phase;
        var maxAdvance = MathF.Max(walk.Cadence, run.Cadence) * Dt;
        var flying = float.NaN;
        for (var i = 0; i < 120; i++)
        {
            core.Step(run, Dt, motion with { Speed = 3.5f });
            var advance = core.Phase - previous;
            advance -= MathF.Floor(advance);
            Assert.True(advance <= maxAdvance + 1e-5f, $"step {i}: the phase jumped {advance} (at most {maxAdvance})");
            previous = core.Phase;
            if (float.IsNaN(flying) && core.Current.DutyFactor < 0.5f)
                flying = (i + 1) * Dt;
        }

        Assert.True(flying <= 1f / run.Cadence, $"the duty factor went below 0.5 after {flying} s; a run cycle is {1f / run.Cadence} s");
    }

    [Theory]
    [InlineData(Gait.Walk)]
    [InlineData(Gait.Run)]
    [InlineData(Gait.Sneak)]
    [InlineData(Gait.Limp)]
    public void StrideTimesCadenceIsTheSpeed(Gait gait)
    {
        var style = GaitStyle.Create(gait);
        foreach (var speed in new[] { style.MinSpeed, style.DefaultSpeed, style.MaxSpeed })
            foreach (var incline in new[] { -15f, 0f, 15f })
            {
                var p = style.Evaluate(speed, Leg, incline);
                Assert.Equal(speed, p.CycleLength * p.Cadence, speed * 0.01f);
            }

        var walkLike = gait is not Gait.Run;
        Assert.Equal(walkLike, style.Evaluate(style.DefaultSpeed, Leg).DutyFactor > 0.5f);
    }

    [Fact]
    public void ALongerLegScalesByFroude()
    {
        var walk = GaitStyle.Create(Gait.Walk);
        var reference = walk.Evaluate(1.4f, Leg);
        var tall = walk.Evaluate(1.4f * MathF.Sqrt(1.3f), Leg * 1.3f);
        Assert.Equal(reference.CycleLength * 1.3f, tall.CycleLength, reference.CycleLength * 1.3f * 0.05f);
        Assert.Equal(reference.Cadence / MathF.Sqrt(1.3f), tall.Cadence, reference.Cadence * 0.05f);
        Assert.Equal(reference.DutyFactor, tall.DutyFactor, 1e-4f);
        Assert.Equal(reference.SwingHeight * 1.3f, tall.SwingHeight, 1e-4f);
    }

    [Fact]
    public void AClimbShortensTheStrideAndLeansForward()
    {
        var walk = GaitStyle.Create(Gait.Walk);
        var flat = walk.Evaluate(1.4f, Leg);
        var up = walk.Evaluate(1.4f, Leg, incline: 15f);
        var down = walk.Evaluate(1.4f, Leg, incline: -15f);
        Assert.True(up.CycleLength < flat.CycleLength && down.CycleLength < flat.CycleLength);
        Assert.True(up.ForwardTilt > flat.ForwardTilt && down.ForwardTilt < flat.ForwardTilt);
    }

    [Fact]
    public void LandingsFollowTheTurn()
    {
        var velocity = new Vector3(0, 0, 1.4f);
        var yawRate = MathF.PI / 2f; // 90° a second, to the left
        const float time = 0.5f;
        const float stance = 0.6f;

        // Integrate the arc numerically to the foot's mid-stance: the landing is beside the hips then.
        var position = Vector3.Zero;
        var v = velocity;
        const int steps = 10_000;
        const float midStance = time + stance * 0.5f;
        for (var i = 0; i < steps; i++)
        {
            position += v * (midStance / steps);
            v = Vector3.Transform(v, Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawRate * midStance / steps));
        }

        var heading = Vector3.Normalize(v);
        var expected = position + Vector3.Cross(Vector3.UnitY, heading) * 0.09f;
        var landing = GaitCore.PredictLanding(Vector3.Zero, velocity, yawRate, time, stance, 0.09f, Vector3.UnitZ);
        Assert.True(Vector3.Distance(expected, landing) < 0.01f, $"expected {expected}, got {landing}");
        Assert.True(landing.X > 0.2f, "turning left (+X is the left of +Z) carries the landing left");
    }

    [Fact]
    public void AStillBodyLandsBesideItself()
    {
        var landing = GaitCore.PredictLanding(new Vector3(1, 0, 2), Vector3.Zero, 0f, 0.4f, 0.6f, -0.09f, -Vector3.UnitZ);
        // Facing −Z, the right is +X.
        Assert.True(Vector3.Distance(new Vector3(1.09f, 0, 2), landing) < 1e-4f, landing.ToString());
    }

    [Fact]
    public void TheBodyLeansIntoTurnsAndAcceleration()
    {
        var walk = GaitStyle.Create(Gait.Walk).Evaluate(1.4f, Leg);
        walk.ForwardTilt = 0f;
        var core = new GaitCore();
        var yawRate = 60f * MathF.PI / 180f;
        var sample = core.Step(walk, Dt, new GaitMotion(1.4f, 2f, yawRate));
        var expectedRoll = MathF.Atan(1.4f * yawRate / 9.81f) * 180f / MathF.PI;
        var expectedPitch = MathF.Atan(2f / 9.81f) * 180f / MathF.PI;
        Assert.Equal(expectedRoll, sample.LeanRoll, 2f);
        Assert.True(sample.LeanRoll > 0f, "a left turn leans left");
        Assert.Equal(expectedPitch, sample.LeanPitch, 2f);

        var hard = core.Step(walk, Dt, new GaitMotion(7f, 40f, 3f));
        Assert.Equal(walk.LeanMax, hard.LeanRoll, 1e-3f);
        Assert.Equal(walk.LeanMax, hard.LeanPitch, 1e-3f);
    }

    [Fact]
    public void FeetAlternateWithDoubleSupportInAWalkAndFlightInARun()
    {
        foreach (var (gait, speed) in new[] { (Gait.Walk, 1.4f), (Gait.Run, 3.5f) })
        {
            var p = GaitStyle.Create(gait).Evaluate(speed, Leg);
            var core = new GaitCore();
            int both = 0, none = 0, landsLeft = 0, landsRight = 0;
            var frames = (int)MathF.Ceiling(2f / p.Cadence / Dt); // two cycles
            for (var i = 0; i < frames; i++)
            {
                var s = core.Step(p, Dt, new GaitMotion(speed, 0f, 0f));
                both += s.Left.InStance && s.Right.InStance ? 1 : 0;
                none += !s.Left.InStance && !s.Right.InStance ? 1 : 0;
                landsLeft += s.Left.Landed ? 1 : 0;
                landsRight += s.Right.Landed ? 1 : 0;
            }

            Assert.InRange(landsLeft, 1, 2);
            Assert.InRange(landsRight, 1, 2);
            if (gait == Gait.Walk)
                Assert.True(both > 0 && none == 0, $"walk: double support {both}, flight {none}");
            else
                Assert.True(none > 0 && both == 0, $"run: double support {both}, flight {none}");
        }
    }

    [Fact]
    public void ALimpShortensTheHurtStanceAndTheHealthyStep()
    {
        var limp = GaitStyle.Create(Gait.Limp);
        var p = limp.Evaluate(limp.DefaultSpeed, Leg);
        var core = new GaitCore();
        float leftStance = 0f, rightStance = 0f, travelled = 0f;
        float? lastStrike = null;
        Foot? lastFoot = null;
        var steps = new List<(Foot Foot, float Length)>();
        var frames = (int)MathF.Ceiling(4f / p.Cadence / Dt);
        var stiff = 0f;
        for (var i = 0; i < frames; i++)
        {
            var s = core.Step(p, Dt, new GaitMotion(p.Speed, 0f, 0f), Foot.Right);
            travelled += p.Speed * Dt;
            leftStance += s.Left.InStance ? Dt : 0f;
            rightStance += s.Right.InStance ? Dt : 0f;
            stiff = MathF.Max(stiff, s.Right.KneeStiffness);
            Assert.Equal(0f, s.Left.KneeStiffness);
            foreach (var (foot, timing) in new[] { (Foot.Left, s.Left), (Foot.Right, s.Right) })
            {
                if (!timing.Landed)
                    continue;
                // A step's length is how far the body went since the other foot landed.
                if (lastStrike is { } strike && lastFoot != foot)
                    steps.Add((foot, travelled - strike));
                (lastStrike, lastFoot) = (travelled, foot);
            }
        }

        Assert.True(rightStance < leftStance * 0.75f, $"right (hurt) stance {rightStance} s, left {leftStance} s");
        var left = steps.Where(s => s.Foot == Foot.Left).Average(s => s.Length);
        var right = steps.Where(s => s.Foot == Foot.Right).Average(s => s.Length);
        Assert.True(left < right * 0.8f, $"the healthy (left) step {left} m should be short against the hurt one's {right} m");
        Assert.Equal(p.Asymmetry, stiff, 1e-4f);
        Assert.Equal(p.Speed, (left + right) * p.Cadence, p.Speed * 0.05f);
    }

    /// <summary>
    /// A strike shift (a matched clip's uneven steps) shortens the right foot's stance and lengthens the left's, with no
    /// stiff knee; and while it flips from one side to the other every 0.4 s, no foot takes a spurious step: its stances
    /// and swings stay whole.
    /// </summary>
    [Fact]
    public void AStrikeShiftUnevensTheStepsAndNeverRestartsOne()
    {
        var p = GaitStyle.Create(Gait.Walk).Evaluate(1.3f, Leg);
        var motion = new GaitMotion(1.3f, 0f, 0f);
        var core = new GaitCore();
        var steady = core.Step(p with { StrikeShift = 0.15f }, Dt, motion);
        Assert.Equal(0.3f * (1f / p.Cadence), steady.Left.StanceTime - steady.Right.StanceTime, 1e-3f);
        Assert.Equal(0f, steady.Right.KneeStiffness);

        var since = new float[2]; // seconds since each foot last landed or lifted
        var shortest = float.MaxValue;
        for (var i = 0; i < 1800; i++)
        {
            var s = core.Step(p with { StrikeShift = i / 24 % 2 == 0 ? 0.15f : -0.15f }, Dt, motion);
            Assert.InRange(core.Current.StrikeShift, -0.15f, 0.15f);
            for (var f = 0; f < 2; f++)
            {
                var timing = s.Of((Foot)f);
                since[f] += Dt;
                if (!timing.Landed && !timing.Lifted)
                    continue;
                if (i > 120)
                    shortest = MathF.Min(shortest, since[f]);
                since[f] = 0f;
            }
        }

        Assert.True(shortest > 0.15f, $"a stance or swing lasted {shortest:0.000} s");
    }

    [Fact]
    public void SteppingAllocatesNothing()
    {
        var walk = GaitStyle.Create(Gait.Walk).Evaluate(1.4f, Leg);
        var run = GaitStyle.Create(Gait.Run).Evaluate(3.5f, Leg);
        var core = new GaitCore();
        var sink = 0f;
        void Frames()
        {
            for (var i = 0; i < 600; i++)
            {
                var s = core.Step(i % 200 < 100 ? walk : run, Dt, new GaitMotion(2f, 0.5f, 0.3f), Foot.Left);
                sink += s.PelvisBob + GaitCore.PredictLanding(Vector3.Zero, Vector3.UnitZ, 0.3f, 0.4f, 0.6f, 0.09f, Vector3.UnitZ).X;
            }
        }

        Frames();
        Assert.Equal(0, AllocationGate.SmallestWindow(Frames));
        Assert.True(float.IsFinite(sink));
    }
}
