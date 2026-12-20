using System.Numerics;
using MainframeEngine.Tests.Animation.Humanoid;
using MainframeEngine.Tests.Physics;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Animation.Procedural;

/// <summary>A body for the gait: gravity, and either the node's velocity (<see cref="ProceduralLocomotion3D.DriveBody"/>) or <see cref="Walk"/>.</summary>
internal sealed class GaitBody : CharacterBody3D
{
    public Vector3? Walk { get; set; }

    protected override void OnPhysicsProcess(float delta)
    {
        var velocity = Velocity;
        if (Walk is { } walk)
        {
            velocity.X = walk.X;
            velocity.Z = walk.Z;
        }

        velocity.Y -= 9.81f * delta;
        Velocity = velocity;
        MoveAndSlide();
    }
}

/// <summary>A humanoid on a body with a <see cref="ProceduralLocomotion3D"/>, in headless physics, with what each frame did.</summary>
internal sealed class GaitScene : IDisposable
{
    public const float Dt = PhysicsHarness3D.Step;

    public GaitScene(bool robot = false, Action<PhysicsHarness3D>? ground = null, Action<ProceduralLocomotion3D>? setup = null,
        Func<Skeleton3D>? skeleton = null, float yawDegrees = 0f)
    {
        Harness = new PhysicsHarness3D();
        if (ground is null)
            Harness.AddFloor(size: 200f);
        else
            ground(Harness);

        (Body, Legs) = Character("Body", robot, skeleton);
        Body.RotationDegrees = new Vector3(0f, yawDegrees, 0f);
        setup?.Invoke(Legs);
        Legs.FootPlanted += (foot, position, normal) => Plants.Add((Time, foot, position, normal));
        Harness.Add(Body);
        Harness.Run(30); // settle on the ground
    }

    /// <summary>A body with a capsule and a humanoid (a skeleton, or the robot of nodes) and its locomotion node, not yet in a tree.</summary>
    public static (GaitBody Body, ProceduralLocomotion3D Legs) Character(string name, bool robot = false, Func<Skeleton3D>? skeleton = null)
    {
        var body = new GaitBody { Name = name };
        body.AddChild(new CollisionShape3D { Position = new Vector3(0, 0.9f, 0), Shape = new CapsuleShape3D { Radius = 0.3f, Height = 1.8f } });
        var legs = new ProceduralLocomotion3D { Name = "Locomotion" };
        if (robot)
        {
            body.AddChild(NodeRobot.Build());
            legs.JointsRoot = "../Robot";
            legs.LegEndOffset = NodeRobot.LegEnd;
            legs.Hips = "../Robot/Body/Pelvis";
            legs.Spine = "../Robot/Body/Pelvis/Torso";
            legs.Head = "../Robot/Body/Pelvis/Torso/Head";
            legs.LeftUpperLeg = "../Robot/Body/Pelvis/HipL";
            legs.LeftLowerLeg = "../Robot/Body/Pelvis/HipL/Knee";
            legs.RightUpperLeg = "../Robot/Body/Pelvis/HipR";
            legs.RightLowerLeg = "../Robot/Body/Pelvis/HipR/Knee";
            legs.LeftUpperArm = "../Robot/Body/Pelvis/Torso/ShoulderL";
            legs.LeftLowerArm = "../Robot/Body/Pelvis/Torso/ShoulderL/Elbow";
            legs.RightUpperArm = "../Robot/Body/Pelvis/Torso/ShoulderR";
            legs.RightLowerArm = "../Robot/Body/Pelvis/Torso/ShoulderR/Elbow";
        }
        else
        {
            var rig = skeleton?.Invoke() ?? SyntheticHumanoid.Build(RigFamily.Mixamo);
            rig.Name = "Skeleton";
            body.AddChild(rig);
            legs.Skeleton = "../Skeleton";
        }

        body.AddChild(legs);
        return (body, legs);
    }

    public PhysicsHarness3D Harness { get; }
    public GaitBody Body { get; }
    public ProceduralLocomotion3D Legs { get; }
    public HumanoidRig Rig => Legs.Rig!;
    public float Time { get; private set; }
    public List<(float Time, Foot Foot, Vector3 Position, Vector3 Normal)> Plants { get; } = [];

    /// <summary>
    /// The worst distance a planted foot slid while it stayed planted: over its stance, each frame's least move of its ankle,
    /// heel and toes, summed (a foot rolls on its heel and then its ball, so one of them stays put each frame; a rig of nodes
    /// has no heel or toes). Horizontal: a roll lifts them.
    /// </summary>
    public float WorstSlide { get; private set; }

    /// <summary>The worst distance between a planted foot's solved end and where the node aimed it.</summary>
    public float WorstReachMiss { get; private set; }

    /// <summary>Frames on which neither foot was planted.</summary>
    public int FramesInTheAir { get; private set; }

    private readonly Vector3?[] _plantedAt = new Vector3?[2];
    private readonly Vector3?[] _lastToes = new Vector3?[2];
    private readonly Vector3?[] _lastHeel = new Vector3?[2];
    private readonly Vector3?[] _lastEnd = new Vector3?[2];
    private readonly float[] _slid = new float[2];

    /// <summary>The heel: under the ankle along the foot's up, by the rest ankle height (world).</summary>
    public Vector3 Heel(Foot foot)
    {
        var bone = foot == Foot.Left ? HumanoidBone.LeftFoot : HumanoidBone.RightFoot;
        var up = Vector3.Normalize(Rig.SpaceTransform.Basis * Rig.CurrentDirection(bone, Vector3.UnitY));
        return End(foot) - up * Rig.RestCanonicalPosition(bone).Y;
    }

    /// <summary>Where the toes joint is now (world), or null on a rig without toes.</summary>
    public Vector3? Toes(Foot foot) =>
        Rig.GetRigBone(foot == Foot.Left ? HumanoidBone.LeftToes : HumanoidBone.RightToes) is var toes and >= 0
            ? Rig.SpaceTransform.TransformPoint(Rig.GetJointGlobalPose(toes).Origin)
            : null;

    /// <summary>Where the leg's end (ankle, or a rig of nodes' leg end) is now (world).</summary>
    public Vector3 End(Foot foot) =>
        Rig.SpaceTransform.TransformPoint(Rig.GetJointGlobalPose(Rig.GetRigBone(foot == Foot.Left ? HumanoidBone.LeftFoot : HumanoidBone.RightFoot)).Origin);

    /// <summary>Runs <paramref name="seconds"/>, calling <paramref name="each"/> after every frame.</summary>
    public void Run(float seconds, Action? each = null)
    {
        var frames = (int)MathF.Round(seconds / Dt);
        for (var i = 0; i < frames; i++)
        {
            Harness.Run(1);
            Time += Dt;
            var any = false;
            for (var s = 0; s < 2; s++)
            {
                var foot = (Foot)s;
                if (!Legs.IsFootPlanted(foot))
                {
                    _plantedAt[s] = null;
                    _lastEnd[s] = _lastHeel[s] = _lastToes[s] = null;
                    _slid[s] = 0f;
                    continue;
                }

                any = true;
                var end = End(foot);
                _plantedAt[s] ??= end;
                var toes = Toes(foot);
                var heel = toes is null ? end : Heel(foot);
                if (_lastEnd[s] is { } lastEnd)
                {
                    var step = Flat(end - lastEnd);
                    if (toes is { } t && _lastToes[s] is { } lastToes)
                        step = MathF.Min(step, MathF.Min(Flat(t - lastToes), Flat(heel - _lastHeel[s]!.Value)));
                    _slid[s] += step;
                }

                (_lastEnd[s], _lastHeel[s], _lastToes[s]) = (end, heel, toes);
                var slide = _slid[s];
                WorstSlide = MathF.Max(WorstSlide, slide);
                WorstReachMiss = MathF.Max(WorstReachMiss, Vector3.Distance(end, Legs.FootTarget(foot)));
            }

            if (!any)
                FramesInTheAir++;
            each?.Invoke();
        }
    }

    private static float Flat(Vector3 v) => MathF.Sqrt(v.X * v.X + v.Z * v.Z);

    public void ResetMeasures()
    {
        WorstSlide = 0f;
        WorstReachMiss = 0f;
        FramesInTheAir = 0;
        Plants.Clear();
    }

    public float FacingYaw()
    {
        var forward = Rig.SpaceTransform.Basis * Vector3.Transform(Vector3.UnitZ, Rig.CharacterRotation);
        return MathF.Atan2(forward.X, forward.Z) * (180f / MathF.PI);
    }

    public void Dispose() => Harness.Dispose();
}

/// <summary>G1g.1c: <see cref="ProceduralLocomotion3D"/> on a skeleton and on a rig of nodes, in headless physics.</summary>
public class ProceduralLocomotionTests
{
    private const float Dt = GaitScene.Dt;

    [Fact]
    public void UnmappedRigWarnsAndDoesNothing()
    {
        // A skeleton with no legs.
        using (var harness = new PhysicsHarness3D())
        {
            var body = new GaitBody();
            var skeleton = new Skeleton3D { Name = "Skeleton" };
            skeleton.AddBone("Root", -1, Transform3D.Identity);
            skeleton.AddBone("Tail", 0, new Transform3D(Basis.Identity, Vector3.UnitY));
            body.AddChild(skeleton);
            var legs = new ProceduralLocomotion3D { Skeleton = "../Skeleton" };
            body.AddChild(legs);
            harness.Add(body);
            harness.Run(10);
            Assert.Null(legs.Rig);
            Assert.Contains("LeftUpperLeg", legs.ConfigurationWarning);
            Assert.Contains("RightLowerLeg", legs.ConfigurationWarning);
            Assert.Equal(Quaternion.Identity, skeleton.GetBonePoseRotation(1));
        }

        // A robot missing its right hip.
        using (var harness = new PhysicsHarness3D())
        {
            var body = new GaitBody();
            var robot = NodeRobot.Build();
            var pelvis = robot.GetNode<Node3D>("Body/Pelvis");
            var hip = pelvis.GetNode<Node3D>("HipR");
            pelvis.RemoveChild(hip);
            body.AddChild(robot);
            var legs = new ProceduralLocomotion3D { JointsRoot = "../Robot", Hips = "../Robot/Body/Pelvis" };
            body.AddChild(legs);
            harness.Add(body);
            var knee = pelvis.GetNode<Node3D>("HipL/Knee");
            var before = knee.Rotation;
            harness.Run(10);
            Assert.Null(legs.Rig);
            Assert.Contains("Right", legs.ConfigurationWarning);
            Assert.Equal(before, knee.Rotation);
        }
    }

    [Theory]
    [InlineData(0.5f, "walk")]
    [InlineData(1.4f, "walk")]
    [InlineData(3f, "run")]
    [InlineData(5f, "run")]
    public void GaitFollowsBodySpeed(float speed, string gait)
    {
        using var scene = new GaitScene(setup: legs => legs.DriveBody = false);
        scene.Body.Walk = new Vector3(0, 0, speed);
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
                Assert.True(scene.Harness.Query.RayCast(contact + Vector3.UnitY, contact - Vector3.UnitY, out var hit, CollisionLayers.All, scene.Body));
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
        Assert.True(scene.Body.GlobalPosition.Z > 4f, $"walked to z {scene.Body.GlobalPosition.Z:0.00}");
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

        var lastHeading = Heading(scene.Body.Velocity);
        var turnRates = new List<float>();
        var errors = new List<float>();
        var t = 0f;
        scene.Run(0.95f, () =>
        {
            t += Dt;
            var heading = Heading(scene.Body.Velocity);
            var rate = (heading - lastHeading) / Dt;
            lastHeading = heading;
            if (t < 0.5f)
                return;
            turnRates.Add(rate * (180f / MathF.PI));
            var speed = new Vector3(scene.Body.Velocity.X, 0, scene.Body.Velocity.Z).Length();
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
        var stopped = 0;
        var stoppedAt = -1f;
        scene.Legs.Stopped += () =>
        {
            stopped++;
            stoppedAt = scene.Time;
        };
        var stopAt = scene.Time;
        var cycle = 1f / scene.Legs.Parameters.Cadence;
        scene.Legs.Stop();
        scene.Run(3f);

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
        var matches = 0;
        scene.Legs.FootPlanted += (foot, position, _) =>
        {
            if (Vector3.Distance(position, scene.Legs.PlantedPosition(foot)) < 1e-5f)
                matches++;
        };
        scene.Run(5f);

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
        var arrived = 0;
        scene.Legs.Arrived += () => arrived++;
        scene.Legs.MoveTo(point, 0.3f);
        scene.Run(10f);

        Assert.Equal(1, arrived);
        var at = scene.Body.GlobalPosition;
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
        scene.Legs.Request("run");
        var skeleton = scene.Rig.Skeleton;
        var previous = new Quaternion[skeleton.GetBoneCount()];
        for (var b = 0; b < previous.Length; b++)
            previous[b] = skeleton.GetBonePoseRotation(b);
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
                var now = skeleton.GetBonePoseRotation(b);
                var dot = MathF.Min(1f, MathF.Abs(Quaternion.Dot(previous[b], now)));
                var spin = 2f * MathF.Acos(dot) * (180f / MathF.PI) / Dt;
                if (spin > worstSpin)
                {
                    worstSpin = spin;
                    worstBone = skeleton.GetBoneName(b);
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
    public void RobotOfNodesWalksWithFeetPlanted()
    {
        // Turned to face +Z, up the ramp (the robot faces −Z).
        using var scene = new GaitScene(robot: true, ground: h => Ground(h, "ramp"), setup: legs => legs.DriveBody = false, yawDegrees: 180f);
        scene.Body.Walk = new Vector3(0, 0, 1.6f);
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
                if (scene.Harness.Query.RayCast(end + Vector3.UnitY, end - Vector3.UnitY, out var hit, CollisionLayers.All, scene.Body))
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
        Assert.True(scene.Body.GlobalPosition.Y > 0.5f, $"the robot is at {scene.Body.GlobalPosition}");
        Assert.True(scene.WorstSlide < 0.02f, $"slide {scene.WorstSlide:0.000} m");
        Assert.True(worstHeight < 0.02f, $"an end {worstHeight:0.000} m off the surface");
        // As the checks' range rule: an error past the limit by more than its slack.
        Assert.True(worstRange <= slack, $"{worstJoint}: {worstRange:0.0}° past its limit");
    }

    [Fact]
    public void WriteMaskLeavesTheRestToTheGame()
    {
        Node3D torso = null!, head = null!, shoulder = null!, knee = null!;
        var game = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.4f);
        using var scene = new GaitScene(robot: true, setup: legs =>
        {
            legs.DriveBody = false;
            legs.WriteMask = LocomotionParts.Legs | LocomotionParts.Pelvis;
        });
        var robot = scene.Body.GetNode<Node3D>("Robot");
        torso = robot.GetNode<Node3D>("Body/Pelvis/Torso");
        head = torso.GetNode<Node3D>("Head");
        shoulder = torso.GetNode<Node3D>("ShoulderL");
        knee = robot.GetNode<Node3D>("Body/Pelvis/HipL/Knee");
        torso.Rotation = game;
        head.Rotation = game;
        shoulder.Rotation = game;
        scene.Body.Walk = new Vector3(0, 0, 1.4f);
        var kneeAngles = new List<float>();
        scene.Run(3f, () =>
        {
            Assert.True(Same(game, torso.Rotation) && Same(game, head.Rotation) && Same(game, shoulder.Rotation), "the game's writes were kept");
            kneeAngles.Add(2f * MathF.Acos(MathF.Min(1f, MathF.Abs(knee.Rotation.W))) * (180f / MathF.PI));
            // The game's writes for the next frame (it runs before the node).
            torso.Rotation = game;
            head.Rotation = game;
            shoulder.Rotation = game;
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
        harness.AddFloor(size: 200f);
        if (kind == "ramp")
        {
            harness.AddStaticBox(new Vector3(0, -1.156f, 5.416f), new Vector3(4, 4f, 6), new Vector3(-15f, 0, 0), "Ramp"); // a solid wedge
            harness.AddStaticBox(new Vector3(0, 1.45f, 12.8f), new Vector3(4, 0.2f, 10), default, "Top");
            return;
        }

        for (var i = 0; i < 12; i++)
            harness.AddStaticBox(new Vector3(0, 0, 1f + i * 0.6f), new Vector3(4, 0.1414f, 0.1414f), new Vector3(45f, 0, 0), $"Ridge{i}");
    }

    private static bool Same(Quaternion a, Quaternion b) => MathF.Abs(Quaternion.Dot(a, b)) > 0.99999f;

    private static float Heading(Vector3 v) => MathF.Atan2(v.X, v.Z);

    private static float Wrap(float degrees)
    {
        degrees %= 360f;
        return degrees > 180f ? degrees - 360f : degrees < -180f ? degrees + 360f : degrees;
    }
}
