using System.Globalization;
using System.Numerics;
using MainframeEngine.Tests.Animation.Procedural;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Animation.Matching;

/// <summary>
/// G1g.4 phase c: <see cref="ProceduralLocomotion3D"/> playing a <see cref="MotionDatabase"/> recorded off the walker
/// itself (straight and turning walks, each mirrored). Outcomes: the clip checks, the feet on hills and stairs, which clip a
/// turn picks, hand-offs to the gait and back, and 0 B.
/// </summary>
public class MatchedLocomotionTests(ITestOutputHelper output)
{
    private static readonly Lazy<MotionDatabase> s_database = new(() =>
    {
        var (a, walk) = MotionDatabaseTests.Record("walk", seconds: 4f);
        var (b, turn) = MotionDatabaseTests.Record("turn", turn: true, seconds: 4f);
        using (a)
        using (b)
        {
            var builder = new MotionDatabaseBuilder(a.Rig, "Skeleton");
            builder.Add(walk, "walk");
            builder.Add(walk, "walk", mirror: true);
            builder.Add(turn, "walk");
            builder.Add(turn, "walk", mirror: true);
            return builder.Build();
        }
    });

    /// <summary>Walks recorded off the walker: "walk", "turn" (left), and their mirrors, all tagged <c>walk</c>.</summary>
    internal static MotionDatabase WalkerDatabase => s_database.Value;

    private static GaitScene Matched(Action<PhysicsHarness3D>? ground = null, string matchingStyle = "", bool matchLegs = false)
    {
        var style = GaitStyle.Create(Gait.Walk);
        style.TurnRate = 90f;
        return new GaitScene(ground: ground, setup: legs =>
        {
            legs.Styles = [style];
            legs.Database = WalkerDatabase;
            legs.MatchingStyle = matchingStyle;
            legs.MatchLegs = matchLegs;
        });
    }

    private static string Describe(AnimationCheckReport report) =>
        string.Join("\n", report.Findings.Select(f => string.Create(CultureInfo.InvariantCulture, $"{f.Check} {f.Severity} {f.Subject} {f.From:0.00}-{f.To:0.00}: {f.Message}")));

    [Fact]
    public void GaitPhaseFollowsTheContacts()
    {
        var database = WalkerDatabase;
        var clip = database.Clips[0];
        var touchDowns = 0;
        for (var f = clip.Start + 1; f < clip.Start + clip.Count; f++)
        {
            var phase = database.GaitPhase(f);
            Assert.InRange(phase, 0f, 1f);
            if (database.IsPlanted(f, Foot.Left) && !database.IsPlanted(f - 1, Foot.Left))
            {
                touchDowns++;
                Assert.True(phase < 0.02f, $"the left foot touches down at phase {phase:0.000}");
            }
            else
            {
                // Forwards between touch-downs.
                Assert.True(phase > database.GaitPhase(f - 1), $"frame {f}: {database.GaitPhase(f - 1):0.000} then {phase:0.000}");
            }
        }

        Assert.True(touchDowns >= 3, $"{touchDowns} left touch-downs in a 4 s walk");
    }

    [Fact]
    public void NoDatabaseIsTheGaitUnchanged()
    {
        // A database without the style's tag plays nothing: the poses are the gait's, exactly.
        using var plain = new GaitScene();
        using var other = new GaitScene(setup: legs =>
        {
            legs.Database = WalkerDatabase;
            legs.MatchingStyle = "swim";
        });
        var a = new HumanoidPose();
        var b = new HumanoidPose();
        var worst = 0f;
        foreach (var scene in (GaitScene[])[plain, other])
            scene.Legs.SetDirection(Vector3.UnitZ);
        for (var f = 0; f < 300; f++)
        {
            if (f == 150)
                foreach (var scene in (GaitScene[])[plain, other])
                    scene.Legs.SetDirection(Vector3.UnitX);
            plain.Run(GaitScene.Dt);
            other.Run(GaitScene.Dt);
            Assert.False(other.Legs.IsMatching);
            plain.Rig.ReadPose(a);
            other.Rig.ReadPose(b);
            worst = MathF.Max(worst, Vector3.Distance(a.Hips.Offset, b.Hips.Offset));
            foreach (var bone in HumanoidBones.All)
            {
                var (x, y) = (a[bone], b[bone]);
                worst = MathF.Max(worst, MathF.Max(MathF.Abs(x.Flex - y.Flex), MathF.Max(MathF.Abs(x.Abduct - y.Abduct), MathF.Abs(x.Twist - y.Twist))));
            }
        }

        Assert.True(worst < 1e-4f, $"the poses differ by {worst}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MatchedWalkPassesTheGaitChecks(bool matchLegs)
    {
        using var scene = Matched(matchLegs: matchLegs);
        scene.Legs.SetDirection(Vector3.UnitZ);
        scene.Run(1.5f);
        var recorder = new LocomotionRecorder(scene.Rig, "Skeleton");
        recorder.Capture(scene.Time);
        var matched = 0;
        var moving = 0;
        scene.Run(6f, () =>
        {
            if (scene.Time > 4f && scene.Time - GaitScene.Dt <= 4f)
                scene.Legs.SetDirection(Vector3.UnitX);
            if (scene.Legs.IsMoving)
            {
                moving++;
                matched += scene.Legs.IsMatching ? 1 : 0;
            }

            recorder.Capture(scene.Time);
        });
        scene.Legs.Stop();
        scene.Run(2.5f, () => recorder.Capture(scene.Time));
        scene.Legs.Enabled = false;
        var tolerances = new AnimationCheckTolerances { Ground = 0.01f + scene.Body.GlobalPosition.Y };
        var report = AnimationChecks.Run(recorder.ToAnimation("matched"), scene.Rig, "Skeleton",
            new AnimationCheckOptions { Root = PoseRootMode.Motion, Tolerances = tolerances });
        output.WriteLine($"matched {matched} of {moving} moving frames, {scene.Legs.MatchSwitches} searches switched, slide {scene.WorstSlide:0.000} m");

        Assert.True(matched > 0.8f * moving, $"matched {matched} of {moving} moving frames");
        Assert.True(scene.Legs.MatchSwitches >= 3, $"{scene.Legs.MatchSwitches} switches");
        Assert.True(scene.WorstSlide < 0.02f, $"slide {scene.WorstSlide:0.000} m");
        Assert.Equal(0, scene.FramesInTheAir);
        Assert.True(report.Findings.Count == 0, Describe(report));
    }

    [Theory]
    [InlineData("ramp", false)]
    [InlineData("bumps", false)]
    [InlineData("ramp", true)]
    [InlineData("bumps", true)]
    public void MatchedFeetPlantOnSlopeAndBumps(string ground, bool matchLegs)
    {
        using var scene = Matched(h => ProceduralLocomotionTests.Ground(h, ground), matchLegs: matchLegs);
        scene.Legs.SetDirection(Vector3.UnitZ);
        var worstHeight = 0f;
        var matched = 0;
        scene.Run(6f, () =>
        {
            matched += scene.Legs.IsMatching ? 1 : 0;
            for (var s = 0; s < 2; s++)
            {
                var foot = (Foot)s;
                if (!scene.Legs.IsFootPlanted(foot))
                    continue;
                var contact = scene.Legs.PlantedPosition(foot);
                Assert.True(scene.Harness.Query.RayCast(contact + Vector3.UnitY, contact - Vector3.UnitY, out var hit, CollisionLayers.All, scene.Body));
                worstHeight = MathF.Max(worstHeight, MathF.Abs(contact.Y - hit.Position.Y));
            }
        });

        Assert.True(matched > 200, $"matched {matched} frames");
        Assert.True(scene.Body.GlobalPosition.Z > 4f, $"walked to z {scene.Body.GlobalPosition.Z:0.00}");
        Assert.True(worstHeight < 0.02f, $"planted {worstHeight:0.000} m off the surface");
        Assert.True(scene.WorstReachMiss < 0.01f, $"a leg fell {scene.WorstReachMiss:0.000} m short");
        Assert.True(scene.WorstSlide < 0.02f, $"slide {scene.WorstSlide:0.000} m");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MatchedWalkClimbsAndDescendsStairs(bool matchLegs)
    {
        var stairs = new ProceduralStairsTests.Stairs(6);
        using var scene = Matched(stairs.Build, matchLegs: matchLegs);
        scene.Run(0.3f);
        var recorder = new LocomotionRecorder(scene.Rig, "Skeleton");
        var origin = scene.Rig.SpaceTransform.Origin;
        recorder.Capture(scene.Time);
        scene.Legs.SetDirection(Vector3.UnitZ);
        var highest = 0f;
        var matched = 0;
        scene.Run(14f, () =>
        {
            recorder.Capture(scene.Time);
            highest = MathF.Max(highest, scene.Body.GlobalPosition.Y);
            matched += scene.Legs.IsMatching ? 1 : 0;
        });
        scene.Legs.Enabled = false;
        var report = AnimationChecks.Run(recorder.ToAnimation("stairs"), scene.Rig, "Skeleton", new AnimationCheckOptions
        {
            Root = PoseRootMode.Motion,
            Ground = (x, z) => stairs.Height(origin.Z + z) - origin.Y,
        });

        Assert.True(matched > 300, $"matched {matched} frames");
        Assert.True(scene.Body.GlobalPosition.Z > stairs.End + 1f, $"stopped at z = {scene.Body.GlobalPosition.Z}");
        Assert.True(highest > stairs.Top - 0.02f, $"never reached the landing: {highest}");
        Assert.True(report.Findings.Count == 0, Describe(report));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TurnPicksATurningClip(bool left)
    {
        using var scene = Matched();
        scene.Legs.SetDirection(Vector3.UnitZ);
        scene.Run(2.5f);
        Assert.True(scene.Legs.IsMatching);
        // The turn clip turns left half a second in; its mirror turns right.
        var turning = left ? "turn" : "turn (mirrored)";
        var database = WalkerDatabase;
        var clip = database.Clips.First(c => c.Name == turning);
        scene.Legs.SetDirection(left ? Vector3.UnitX : -Vector3.UnitX);
        var picked = false;
        scene.Run(0.8f, () =>
        {
            var frame = scene.Legs.MatchedFrame;
            picked |= scene.Legs.MatchedClip == turning && frame > clip.Start + 25 && frame < clip.Start + 120;
        });

        Assert.True(picked, $"the {(left ? "left" : "right")} turn played {scene.Legs.MatchedClip} frame {scene.Legs.MatchedFrame}");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShoveStaggersAndReturnsToMatching(bool matchLegs)
    {
        using var scene = Matched(matchLegs: matchLegs);
        scene.Legs.SetDirection(Vector3.UnitZ);
        scene.Run(2.5f);
        Assert.True(scene.Legs.IsMatching);
        scene.ResetMeasures();
        var at = scene.Body.GlobalPosition;
        scene.Legs.ApplyImpulse(new Vector3(100f, 0f, 0f), at + new Vector3(-0.2f, 1.35f, 0f));
        var staggered = false;
        var handedBack = false;
        scene.Run(3f, () =>
        {
            staggered |= scene.Legs.IsStaggering;
            handedBack |= scene.Legs.IsStaggering && !scene.Legs.IsMatching;
        });

        Assert.True(staggered, "the shove never made the feet step");
        Assert.True(handedBack, "the gait did not take the stagger");
        Assert.False(scene.Legs.IsStaggering);
        Assert.True(scene.Legs.IsMatching, "it did not go back to the database");
        Assert.Equal(0, scene.FramesInTheAir);
    }

    [Fact]
    public void AnInjuryLimpsOnTheGaitWithoutALimpClip()
    {
        using var scene = Matched();
        scene.Legs.SetDirection(Vector3.UnitZ);
        scene.Run(2f);
        Assert.True(scene.Legs.IsMatching);
        scene.Legs.Injure(Foot.Right, 1f);
        scene.Run(1f);

        Assert.Equal("limp", scene.Legs.CurrentStyle!.ResourceName);
        Assert.False(scene.Legs.IsMatching);
        Assert.True(scene.Legs.IsMoving);
    }

    /// <summary>
    /// A database recorded off a high-stepping walker (its swing 0.22 m), played by a default one (0.09 m): with
    /// <see cref="ProceduralLocomotion3D.MatchLegs"/> the swinging feet rise as the clip's do, and the feet still never slide;
    /// without it they keep the gait's.
    /// </summary>
    [Fact]
    public void MatchedLegsFollowTheClip()
    {
        var (recorded, clip) = MotionDatabaseTests.Record("high", seconds: 4f, style: s => s.SwingHeight = 0.22f);
        MotionDatabase database;
        using (recorded)
        {
            var builder = new MotionDatabaseBuilder(recorded.Rig, "Skeleton");
            builder.Add(clip, "walk");
            builder.Add(clip, "walk", mirror: true);
            database = builder.Build();
        }

        float Highest(bool matchLegs, out float slide)
        {
            using var scene = new GaitScene(setup: legs =>
            {
                legs.Styles = [GaitStyle.Create(Gait.Walk)];
                legs.Database = database;
                legs.MatchLegs = matchLegs;
            });
            scene.Legs.SetDirection(Vector3.UnitZ);
            scene.Run(1.5f);
            scene.ResetMeasures();
            var highest = 0f;
            scene.Run(4f, () =>
            {
                Assert.True(scene.Legs.IsMatching, "stopped matching");
                for (var s = 0; s < 2; s++)
                {
                    if (!scene.Legs.IsFootPlanted((Foot)s))
                        highest = MathF.Max(highest, scene.Legs.PlantedPosition((Foot)s).Y - scene.Body.GlobalPosition.Y);
                }
            });
            slide = scene.WorstSlide;
            Assert.Equal(0, scene.FramesInTheAir);
            return highest;
        }

        var withLegs = Highest(true, out var slideWithLegs);
        var without = Highest(false, out _);
        output.WriteLine($"swing height: legs from the clip {withLegs:0.000} m (slide {slideWithLegs:0.000} m), upper body only {without:0.000} m");

        Assert.True(withLegs > 0.17f, $"legs from the clip swung {withLegs:0.000} m high");
        Assert.True(without < 0.12f, $"upper body only swung {without:0.000} m high");
        Assert.True(slideWithLegs < 0.02f, $"slide {slideWithLegs:0.000} m");
    }

    /// <summary>200 matched walkers on the job path, every level of detail in use, 600 frames: 0 B.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MatchingCrowdAllocatesNothing(bool matchLegs)
    {
        var database = WalkerDatabase;
        using var scheduler = new JobScheduler(3, "Test job worker");
        using var harness = new PhysicsHarness3D();
        harness.AddFloor(size: 400f);
        LocomotionCrowd.Of(harness.Tree).Scheduler = scheduler;
        harness.Add(new Camera3D { Name = "Camera", Current = true, Position = new Vector3(-30f, 1.7f, -30f), RotationDegrees = new Vector3(0f, -135f, 0f) });
        var walkers = new ProceduralLocomotion3D[200];
        for (var i = 0; i < walkers.Length; i++)
        {
            var (body, legs) = GaitScene.Character($"Walker{i}");
            legs.Database = database;
            legs.MatchLegs = matchLegs;
            body.Position = new Vector3(i % 16 * 8f - 30f, 0f, i / 16 * 12f - 30f);
            harness.Add(body);
            walkers[i] = legs;
        }

        var frame = 0;
        var matchedFrames = 0;
        void Window()
        {
            for (var f = 0; f < 600; f++, frame++)
            {
                if (frame % 150 == 0)
                {
                    var leg = frame / 150 % 4;
                    for (var i = 0; i < walkers.Length; i++)
                    {
                        if (leg == 3)
                        {
                            walkers[i].Stop();
                            continue;
                        }

                        var angle = (leg + i % 4) * MathF.PI / 2f;
                        walkers[i].SetDirection(new Vector3(MathF.Sin(angle), 0f, MathF.Cos(angle)));
                        walkers[i].SetSpeed(leg == 1 ? 3.5f : 1.3f);
                    }
                }

                harness.Run(1);
                matchedFrames += walkers[0].IsMatching ? 1 : 0;
            }
        }

        Window();
        var levels = walkers.Select(w => w.Detail).Distinct().Count();
        var allocated = AllocationGate.SmallestWindow(Window, elsewhere: () => scheduler.WorkerAllocatedBytes);

        Assert.True(allocated == 0, $"{allocated} B over 600 frames of 200 matched walkers");
        Assert.True(levels >= 3, $"{levels} levels of detail");
        Assert.True(matchedFrames > 100, $"walker 0 matched {matchedFrames} frames");
    }
}
