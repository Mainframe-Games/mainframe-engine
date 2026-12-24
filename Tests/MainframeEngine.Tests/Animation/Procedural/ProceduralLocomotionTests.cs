using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Animation.Humanoid;
using MainframeEngine.Tests.Physics;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Animation.Procedural;

/// <summary>G1g.1c: a <see cref="Walker"/> on a skeleton and on a robot of entities, in headless physics.</summary>
public class ProceduralLocomotionTests
{
    private const float Dt = GaitScene.Dt;

    [Fact]
    public void ASkeletonWithoutLegsIsLeftAsItIs()
    {
        using var harness = new PhysicsHarness3D();
        var world = harness.Tree.World;
        var rig = new Rig { BoneNames = ["Root", "Tail"], BoneParents = [-1, 0], BoneRests = [Transform3D.Identity, new Transform3D(Basis.Identity, Vector3.UnitY)] };
        var entity = world.Spawn(LocalTransform.Identity, default(GlobalTransform), new MainframeEngine.Ecs.Skeleton(ResourceHandle.Of(rig)), new Walker { Direction = Vector3.UnitZ });
        harness.Run(10);
        Assert.Null(world.Walkers.RigOf(entity));
        Assert.Equal(Quaternion.Identity, world.Skeletons.PoseOf(entity)!.GetRotation(1));
    }

    [Theory]
    [InlineData(0.5f, "walk")]
    [InlineData(1.4f, "walk")]
    [InlineData(3f, "run")]
    [InlineData(5f, "run")]
    public void GaitFollowsBodySpeed(float speed, string gait)
    {
        using var scene = new GaitScene(setup: legs => legs.Steers = false);
        scene.Walk = new Vector3(0, 0, speed);
        scene.Run(2f);
        scene.ResetMeasures();
        scene.Run(speed < 1f ? 8f : 4f);

        Assert.Equal(gait, scene.Legs.CurrentStyle!.ResourceName);
        Assert.Equal(gait == "run", scene.Legs.Parameters.DutyFactor < 0.5f);
        var left = scene.Plants.Where(p => p.Foot == Foot.Left).ToList();
        Assert.True(left.Count >= 3, $"{left.Count} left plants");
        var period = (left[^1].Time - left[0].Time) / (left.Count - 1);
        var stride = (left[^1].Position.Z - left[0].Position.Z) / (left.Count - 1);
        Assert.InRange(stride / period, speed * 0.95f, speed * 1.05f);
        Assert.InRange(1f / period, scene.Legs.Parameters.Cadence * 0.95f, scene.Legs.Parameters.Cadence * 1.05f);
        Assert.True(scene.WorstSlide < 0.02f, $"slide {scene.WorstSlide:0.000} m");
    }

    public static TheoryData<string> Grounds => ["ramp", "bumps"];

    [Theory]
    [MemberData(nameof(Grounds))]
    public void FeetPlantOnSlopeAndBumps(string ground)
    {
        using var scene = new GaitScene(ground: h => Ground(h, ground));
        scene.Legs.SetDirection(Vector3.UnitZ);
        var worstHeight = 0f;
        var worstTilt = 0f;
        scene.Run(6f, () =>
        {
            for (var s = 0; s < 2; s++)
            {
                var foot = (Foot)s;
                if (!scene.Legs.IsFootPlanted(foot))
                    continue;
                // The planted contact on the collider under it (probed after the fact).
                var contact = scene.Legs.PlantedPosition(foot);
                Assert.True(scene.Harness.Query.RayCast(contact + Vector3.UnitY, contact - Vector3.UnitY, out var hit, exclude: scene.Body));
                worstHeight = MathF.Max(worstHeight, MathF.Abs(contact.Y - hit.Position.Y));
                // The sole against the surface: it may roll on its heel or ball, never tip to a side (its across axis lies
                // in the surface).
                var bone = foot == Foot.Left ? HumanoidBone.LeftFoot : HumanoidBone.RightFoot;
                var across = Vector3.Normalize(scene.Rig.SpaceTransform.Basis * scene.Rig.CurrentDirection(bone, Vector3.UnitX));
                var tilt = MathF.Asin(Math.Clamp(MathF.Abs(Vector3.Dot(across, hit.Normal)), 0f, 1f)) * (180f / MathF.PI);
                worstTilt = MathF.Max(worstTilt, tilt);
            }
        });
        var landings = scene.Plants.Count;

        Assert.True(landings >= 8, $"{landings} landings");
        Assert.True(scene.Position.Z > 4f, $"walked to z {scene.Position.Z:0.00}");
        Assert.True(worstHeight < 0.02f, $"planted {worstHeight:0.000} m off the surface");
        Assert.True(worstTilt < 10f, $"sole {worstTilt:0.0}° off the surface");
        // The pelvis drops so both legs reach: every planted foot's end is where it was aimed.
        Assert.True(scene.WorstReachMiss < 0.01f, $"a leg fell {scene.WorstReachMiss:0.000} m short");
        Assert.True(scene.WorstSlide < 0.02f, $"slide {scene.WorstSlide:0.000} m");
    }

    [Fact]
    public void TurnWhileWalkingLeansIntoTheTurn()
    {
        var style = GaitStyle.Create(Gait.Walk);
        style.TurnRate = 90f;
        using var scene = new GaitScene(setup: legs => legs.Styles = [style]);
        scene.Legs.SetDirection(Vector3.UnitZ);
        scene.Run(3f);
        scene.Legs.SetDirection(Vector3.UnitX); // 90° to the character's left

        var lastHeading = Heading(scene.Velocity);
        var turnRates = new List<float>();
        var errors = new List<float>();
        var t = 0f;
        scene.Run(0.95f, () =>
        {
            t += Dt;
            var heading = Heading(scene.Velocity);
            var rate = (heading - lastHeading) / Dt;
            lastHeading = heading;
            if (t < 0.5f)
                return;
            turnRates.Add(rate * (180f / MathF.PI));
            var speed = new Vector3(scene.Velocity.X, 0, scene.Velocity.Z).Length();
            var expected = Math.Clamp(MathF.Atan(speed * rate / 9.81f) * (180f / MathF.PI), -style.LeanMax, style.LeanMax);
            errors.Add(MathF.Abs(scene.Legs.Lean.Roll - expected));
        });

        Assert.InRange(turnRates.Average(), 85f, 95f);
        Assert.True(scene.Legs.Lean.Roll > 5f, $"lean {scene.Legs.Lean.Roll:0.0}°");
        Assert.True(errors.Max() < 2f, $"lean off atan(a/g) by {errors.Max():0.00}°");
        Assert.True(scene.WorstSlide < 0.02f, $"slide {scene.WorstSlide:0.000} m");
    }

    [Fact]
    public void TurnOnTheSpotKeepsAFootDown()
    {
        using var scene = new GaitScene();
        scene.Run(0.5f);
        scene.ResetMeasures();
        var start = scene.FacingYaw();
        var goal = start + 120f;
        var direction = new Vector3(MathF.Sin(goal * MathF.PI / 180f), 0, MathF.Cos(goal * MathF.PI / 180f));
        scene.Legs.TurnTo(direction);
        var footYaw = new float?[2];
        var worstStep = 0f;
        var seen = 0;
        scene.Run(4f, () =>
        {
            // The pose is written after the landing: read the landed foot's yaw on the same frame, after the write.
            for (; seen < scene.Plants.Count; seen++)
            {
                var foot = scene.Plants[seen].Foot;
                var bone = foot == Foot.Left ? HumanoidBone.LeftFoot : HumanoidBone.RightFoot;
                var forward = scene.Rig.SpaceTransform.Basis * scene.Rig.CurrentDirection(bone, Vector3.UnitZ);
                var yaw = MathF.Atan2(forward.X, forward.Z) * (180f / MathF.PI);
                if (footYaw[(int)foot] is { } before)
                    worstStep = MathF.Max(worstStep, MathF.Abs(Wrap(yaw - before)));
                footYaw[(int)foot] = yaw;
            }
        });

        Assert.True(MathF.Abs(Wrap(scene.FacingYaw() - goal)) < 3f, $"facing off by {Wrap(scene.FacingYaw() - goal):0.0}°");
        Assert.Equal(0, scene.FramesInTheAir);
        Assert.True(scene.Plants.Count >= 4, $"{scene.Plants.Count} steps");
        Assert.True(worstStep <= GaitStyle.Create(Gait.Walk).TurnStepAngle + 2f, $"a step turned {worstStep:0.0}°");
        Assert.True(scene.WorstSlide < 0.02f, $"slide {scene.WorstSlide:0.000} m");
    }

    [Fact]
    public void StopEndsOnBothFeet()
    {
        using var scene = new GaitScene();
        scene.Legs.SetDirection(Vector3.UnitZ);
        scene.Run(3f);
        var stops = scene.World.ReadEvents<WalkerStopped>();
        var stopped = 0;
        var stoppedAt = -1f;
        var stopAt = scene.Time;
        var cycle = 1f / scene.Legs.Parameters.Cadence;
        scene.Legs.Stop();
        scene.Run(3f, () =>
        {
            foreach (ref readonly var _ in stops.Read())
                (stopped, stoppedAt) = (stopped + 1, scene.Time);
        });

        Assert.Equal(1, stopped);
        Assert.True(stoppedAt - stopAt <= cycle, $"stopped after {stoppedAt - stopAt:0.00} s (cycle {cycle:0.00} s)");
        Assert.True(scene.Legs.IsFootPlanted(Foot.Left) && scene.Legs.IsFootPlanted(Foot.Right));
        var apart = scene.Legs.PlantedPosition(Foot.Left) - scene.Legs.PlantedPosition(Foot.Right);
        Assert.InRange(MathF.Abs(apart.X), 0.18f - 0.03f, 0.18f + 0.03f);
        Assert.True(MathF.Abs(apart.Z) < 0.05f, $"feet {apart.Z:0.000} m apart along the travel");
    }

    [Fact]
    public void FootPlantedFiresOncePerStep()
    {
        using var scene = new GaitScene();
        scene.Legs.SetDirection(Vector3.UnitZ);
        scene.Run(1.5f);
        scene.ResetMeasures();
        var (matches, seen) = (0, 0);
        scene.Run(5f, () =>
        {
            for (var i = seen; i < scene.Plants.Count; i++, seen++)
                matches += Vector3.Distance(scene.Plants[i].Position, scene.Legs.PlantedPosition(scene.Plants[i].Foot)) < 1e-5f ? 1 : 0;
        });

        var plants = scene.Plants;
        for (var i = 1; i < plants.Count; i++)
            Assert.NotEqual(plants[i - 1].Foot, plants[i].Foot);
        var expected = 2f * 5f * scene.Legs.Parameters.Cadence;
        Assert.InRange(plants.Count, expected - 2f, expected + 2f);
        Assert.Equal(plants.Count, matches);
        Assert.All(plants, p => Assert.True(p.Normal.Y > 0.99f));
    }

    [Fact]
    public void MoveToArrivesAndStops()
    {
        using var scene = new GaitScene();
        var point = new Vector3(3.6f, 0, 4.8f); // 6 m away
        var arrivals = scene.World.ReadEvents<WalkerArrived>();
        scene.Legs.MoveTo(point, 0.3f);
        scene.Run(10f);

        Assert.Equal(1, arrivals.Read().Length);
        var at = scene.Position;
        Assert.True(new Vector2(at.X - point.X, at.Z - point.Z).Length() <= 0.3f, $"stopped at {at}");
        Assert.False(scene.Legs.IsMoving);
    }

    [Fact]
    public void WalkToRunKeepsPhaseAndHasNoSpike()
    {
        using var scene = new GaitScene();
        scene.Legs.SetDirection(Vector3.UnitZ);
        scene.Run(3f);
        var cycle = 1f / scene.Legs.Parameters.Cadence;
        scene.Legs.Style = "run";
        var skeleton = scene.Rig.Pose;
        var previous = new Quaternion[skeleton.BoneCount];
        for (var b = 0; b < previous.Length; b++)
            previous[b] = skeleton.GetRotation(b);
        var phase = scene.Legs.Phase;
        var worstJump = 0f;
        var worstSpin = 0f;
        var worstBone = "";
        var worstAt = 0f;
        var flightAt = -1f;
        var t = 0f;
        scene.Run(2f, () =>
        {
            t += Dt;
            var advance = scene.Legs.Phase - phase;
            advance -= MathF.Floor(advance);
            worstJump = MathF.Max(worstJump, advance - scene.Legs.Parameters.Cadence * Dt);
            phase = scene.Legs.Phase;
            if (flightAt < 0f && scene.Legs.Parameters.DutyFactor < 0.5f)
                flightAt = t;
            for (var b = 0; b < previous.Length; b++)
            {
                var now = skeleton.GetRotation(b);
                var dot = MathF.Min(1f, MathF.Abs(Quaternion.Dot(previous[b], now)));
                var spin = 2f * MathF.Acos(dot) * (180f / MathF.PI) / Dt;
                if (spin > worstSpin)
                {
                    worstSpin = spin;
                    worstBone = skeleton.NameOf(b);
                    worstAt = t;
                }

                previous[b] = now;
            }
        });

        Assert.True(worstJump < 1e-3f, $"phase jumped {worstJump:0.0000}");
        Assert.InRange(flightAt, 0f, cycle);
        Assert.Equal("run", scene.Legs.CurrentStyle!.ResourceName);
        Assert.True(worstSpin < new AnimationCheckTolerances().AngularSpeed, $"{worstBone} turned at {worstSpin:0}°/s at {worstAt:0.000} s");
    }

    [Fact]
    public void ARobotWalksWithFeetPlanted()
    {
        // Turned to face +Z, up the ramp (the robot faces −Z).
        using var scene = new GaitScene(robot: true, ground: h => Ground(h, "ramp"), setup: legs => legs.Steers = false, yawDegrees: 180f);
        scene.Walk = new Vector3(0, 0, 1.6f);
        var read = new HumanoidPose();
        var worstHeight = 0f;
        var worstRange = 0f;
        var worstJoint = "";
        var slack = new AnimationCheckTolerances().Range;
        scene.Run(10f, () =>
        {
            for (var s = 0; s < 2; s++)
            {
                var foot = (Foot)s;
                if (!scene.Legs.IsFootPlanted(foot))
                    continue;
                var end = scene.End(foot);
                if (scene.Harness.Query.RayCast(end + Vector3.UnitY, end - Vector3.UnitY, out var hit, exclude: scene.Body))
                    worstHeight = MathF.Max(worstHeight, MathF.Abs(end.Y - hit.Position.Y));
            }

            scene.Rig.ReadPose(read);
            foreach (var bone in new[] { HumanoidBone.LeftUpperLeg, HumanoidBone.LeftLowerLeg, HumanoidBone.RightUpperLeg, HumanoidBone.RightLowerLeg })
                foreach (var component in new[] { JointComponent.Flex, JointComponent.Abduct })
                {
                    var range = HumanoidLimits.Get(bone, component);
                    var value = read[bone][component];
                    var past = MathF.Max(range.Min - value, value - range.Max);
                    if (past > worstRange)
                    {
                        worstRange = past;
                        worstJoint = $"{bone} {component} {value:0.0}° ({range.Min:0}..{range.Max:0})";
                    }
                }
        });

        Assert.True(scene.Plants.Count >= 10, $"{scene.Plants.Count} plants");
        Assert.True(scene.Position.Y > 0.5f, $"the robot is at {scene.Position}");
        Assert.True(scene.WorstSlide < 0.02f, $"slide {scene.WorstSlide:0.000} m");
        Assert.True(worstHeight < 0.02f, $"an end {worstHeight:0.000} m off the surface");
        // As the checks' range rule: an error past the limit by more than its slack.
        Assert.True(worstRange <= slack, $"{worstJoint}: {worstRange:0.0}° past its limit");
    }

    [Fact]
    public void ItsPartsLeaveTheRestToTheGame()
    {
        var game = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f);
        using var scene = new GaitScene(robot: true, setup: legs =>
        {
            legs.Steers = false;
            legs.Parts = LocomotionParts.Legs | LocomotionParts.Pelvis;
        });
        Entity[] held = [scene.Robot["Body/Pelvis/Torso"], scene.Robot["Body/Pelvis/Torso/Head"], scene.Robot["Body/Pelvis/Torso/ShoulderL"]];
        void Hold()
        {
            foreach (var joint in held)
                scene.World.Get<LocalTransform>(joint).Rotation = game;
        }

        Hold();
        scene.Walk = new Vector3(0, 0, 1.4f);
        var kneeAngles = new List<float>();
        scene.Run(3f, () =>
        {
            Assert.All(held, joint => Assert.True(Same(game, scene.World.Read<LocalTransform>(joint).Rotation), "the game's writes were kept"));
            kneeAngles.Add(2f * MathF.Acos(MathF.Min(1f, MathF.Abs(scene.World.Read<LocalTransform>(scene.Robot["Body/Pelvis/HipL/Knee"]).Rotation.W))) * (180f / MathF.PI));
            Hold(); // before the walker of the next frame
        });

        Assert.True(kneeAngles.Max() - kneeAngles.Min() > 20f, "the knee follows the gait");
    }

    [Fact]
    public void LimpFavoursTheHurtLeg()
    {
        using var scene = new GaitScene(setup: legs =>
        {
            legs.Style = "limp";
            legs.HurtLeg = Foot.Right;
        });
        scene.Legs.SetDirection(Vector3.UnitZ);
        scene.Run(2f);
        scene.ResetMeasures();
        var stance = new[] { new List<float>(), new List<float>() };
        var downSince = new float?[2];
        scene.Run(10f, () =>
        {
            for (var s = 0; s < 2; s++)
            {
                var planted = scene.Legs.IsFootPlanted((Foot)s);
                if (planted && downSince[s] is null)
                    downSince[s] = scene.Time;
                else if (!planted && downSince[s] is { } since)
                {
                    stance[s].Add(scene.Time - since);
                    downSince[s] = null;
                }
            }
        });

        var plants = scene.Plants.Skip(1).ToList();
        var leftSteps = new List<float>();
        var rightSteps = new List<float>();
        for (var i = 1; i < plants.Count; i++)
            (plants[i].Foot == Foot.Left ? leftSteps : rightSteps).Add(plants[i].Position.Z - plants[i - 1].Position.Z);
        var leftStance = stance[0].Skip(1).Average();
        var rightStance = stance[1].Skip(1).Average();

        Assert.Equal("limp", scene.Legs.CurrentStyle!.ResourceName);
        Assert.True(rightStance <= 0.75f * leftStance, $"stance: hurt {rightStance:0.000} s, healthy {leftStance:0.000} s");
        Assert.True(leftSteps.Average() <= 0.8f * rightSteps.Average(), $"steps: healthy {leftSteps.Average():0.000} m, hurt {rightSteps.Average():0.000} m");
        var left = plants.Where(p => p.Foot == Foot.Left).ToList();
        var period = (left[^1].Time - left[0].Time) / (left.Count - 1);
        var stride = (left[^1].Position.Z - left[0].Position.Z) / (left.Count - 1);
        Assert.InRange(stride / period, scene.Legs.CurrentSpeed * 0.95f, scene.Legs.CurrentSpeed * 1.05f);
        Assert.True(scene.WorstSlide < 0.02f, $"slide {scene.WorstSlide:0.000} m");
    }

    // ── Helpers ──────────────────────────────────────────────────────────

    // A floor with a 15° ramp from z = 2 (to 1.55 m up at z ≈ 7.8), or 10 cm ridges every 0.6 m from z = 1.
    internal static void Ground(PhysicsHarness3D harness, string kind)
    {
        static Quaternion About(float degrees) => Quaternion.CreateFromAxisAngle(Vector3.UnitX, float.DegreesToRadians(degrees));
        harness.AddFloor(size: 200f);
        if (kind == "ramp")
        {
            harness.AddStaticBox(new Vector3(0, -1.156f, 5.416f), new Vector3(4, 4f, 6), About(-15f)); // a solid wedge
            harness.AddStaticBox(new Vector3(0, 1.45f, 12.8f), new Vector3(4, 0.2f, 10));
            return;
        }

        for (var i = 0; i < 12; i++)
            harness.AddStaticBox(new Vector3(0, 0, 1f + i * 0.6f), new Vector3(4, 0.1414f, 0.1414f), About(45f));
    }

    private static bool Same(Quaternion a, Quaternion b) => MathF.Abs(Quaternion.Dot(a, b)) > 0.99999f;

    private static float Heading(Vector3 v) => MathF.Atan2(v.X, v.Z);

    private static float Wrap(float degrees)
    {
        degrees %= 360f;
        return degrees > 180f ? degrees - 360f : degrees < -180f ? degrees + 360f : degrees;
    }
}
