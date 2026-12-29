using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

/// <summary>
/// G1g.1: <see cref="ProceduralLocomotion3D"/> rendered. The skinned character (<c>character.glb</c>, no clip playing) walks
/// up a 15° ramp; a box robot of <see cref="Node3D"/> joints (no skeleton) walks beside it on the flat; behind them a second
/// character climbs stairs (G1g.2b: 17 cm risers, 28 cm treads). A low sun casts cascaded shadows, so planted feet meet
/// their shadows. Seen from the side at <see cref="WalkFrame"/> (fixed 60 Hz, so every run shows the same step).
/// Self-checks: every rig bound, the character climbed onto the ramp, the climber up the stairs, the robot walked, and
/// every planted foot is on its surface (a climber's sole on its tread).
/// </summary>
public sealed partial class ProceduralWalkScene(HostOptions host) : ShadowSceneBase(host)
{
    public const uint WalkFrame = 150;

    private CharacterBody3D _character = null!;
    private CharacterBody3D _robot = null!;
    private CharacterBody3D _climber = null!;

    // The stairs: a lane at x = −1.8, eight steps up from z = 2.
    private const float StairsX = -1.8f, StairsHalfWidth = 0.7f, StairsStart = 2f, Rise = 0.17f, Tread = 0.28f;
    private const int StairCount = 8;
    private Vector3 _robotStart;
    private bool _checked;

    protected override void Build(Node3D scene)
    {
        Camera.Position = new Vector3(6.2f, 2.1f, 1.8f);
        Camera.LookAt(new Vector3(0.6f, 0.75f, 1.8f));
        scene.AddChild(Sun(new Vector3(-0.45f, -0.6f, -0.65f), 0.85f));

        var ground = new StaticBody3D { Name = "Ground" };
        Block(ground, "Floor", new Vector3(0, -0.5f, 3), new Vector3(14, 1, 16), default, Plain(170, 175, 165));
        // A 15° ramp up from z = 2 under the character's lane (x = 0), a solid wedge as in the Demo's hill.
        Block(ground, "Ramp", new Vector3(0, -1.156f, 5.416f), new Vector3(1.6f, 4, 6), new Vector3(-15, 0, 0), Plain(190, 170, 140));
        for (var i = 1; i <= StairCount; i++)
        {
            var from = StairsStart + (i - 1) * Tread;
            const float end = 10f;
            Block(ground, $"Stair{i}", new Vector3(StairsX, i * Rise / 2f, (from + end) / 2f), new Vector3(2f * StairsHalfWidth - (i * 0.004f), i * Rise, end - from), // narrower each, or their sides fight for the same depth
                default, Plain(i % 2 == 0 ? 175 : 160, 160, 150));
        }

        scene.AddChild(ground);

        _character = Person("Walker", new Vector3(0, 0, 0.6f));
        scene.AddChild(_character);
        _climber = Person("Climber", new Vector3(StairsX, 0, 0.6f));
        scene.AddChild(_climber);

        var robot = _robot = Body("Robot", new Vector3(1.4f, 0, -1.8f)); // two metres behind, so neither hides the other
        robot.RotationDegrees = new Vector3(0, 180, 0); // the robot faces −Z: start it facing the walk
        robot.AddChild(Robot());
        robot.AddChild(new ProceduralLocomotion3D
        {
            Name = "Locomotion",
            JointsRoot = "../Frame",
            LegEndOffset = new Vector3(0, -0.44f, 0),
            Hips = "../Frame/Body/Pelvis",
            Spine = "../Frame/Body/Pelvis/Torso",
            Head = "../Frame/Body/Pelvis/Torso/Head",
            LeftUpperLeg = "../Frame/Body/Pelvis/HipL",
            LeftLowerLeg = "../Frame/Body/Pelvis/HipL/Knee",
            RightUpperLeg = "../Frame/Body/Pelvis/HipR",
            RightLowerLeg = "../Frame/Body/Pelvis/HipR/Knee",
            LeftUpperArm = "../Frame/Body/Pelvis/Torso/ShoulderL",
            LeftLowerArm = "../Frame/Body/Pelvis/Torso/ShoulderL/Elbow",
            RightUpperArm = "../Frame/Body/Pelvis/Torso/ShoulderR",
            RightLowerArm = "../Frame/Body/Pelvis/Torso/ShoulderR/Elbow",
        });
        scene.AddChild(robot);
        _robotStart = robot.Position;
        Tree.Schedules.Add(new FallSystem());
    }

    private static CharacterBody3D Person(string name, Vector3 at)
    {
        var body = Body(name, at);
        var model = NodeScene.Load(SkinnedScene.CharacterPath);
        model.Name = "Model";
        body.AddChild(model);
        body.AddChild(new ProceduralLocomotion3D { Name = "Locomotion", Skeleton = "../Model/Armature" });
        return body;
    }

    private static CharacterBody3D Body(string name, Vector3 at)
    {
        var body = new CharacterBody3D { Name = name, Position = at };
        body.AddChild(new CollisionShape3D { Position = new Vector3(0, 0.9f, 0), Shape = new CapsuleShape3D { Radius = 0.3f, Height = 1.8f } });
        return body;
    }

    private static void Block(Node3D body, string name, Vector3 position, Vector3 size, Vector3 rotation, StandardMaterial3D material)
    {
        body.AddChild(new CollisionShape3D { Name = name + "Shape", Position = position, RotationDegrees = rotation, Shape = new BoxShape3D { Size = size } });
        body.AddChild(new MeshInstance3D { Name = name, Position = position, RotationDegrees = rotation, Mesh = new BoxMesh { Size = size }, MaterialOverride = material });
    }

    // The Demo's robot: origin at the feet, forward −Z, legs ending 0.44 m under the knees.
    private static Node3D Robot()
    {
        var shell = Plain(70, 130, 180);
        var dark = Plain(40, 44, 52);
        var frame = new Node3D { Name = "Frame" };
        var hull = Joint(frame, "Body", Vector3.Zero);
        var pelvis = Joint(hull, "Pelvis", new Vector3(0, 0.95f, 0));
        Part(pelvis, Vector3.Zero, new Vector3(0.34f, 0.16f, 0.22f), dark);
        var torso = Joint(pelvis, "Torso", new Vector3(0, 0.08f, 0));
        Part(torso, new Vector3(0, 0.33f, 0), new Vector3(0.46f, 0.4f, 0.27f), shell);
        var head = Joint(torso, "Head", new Vector3(0, 0.62f, 0));
        Part(head, new Vector3(0, 0.12f, 0), new Vector3(0.22f, 0.25f, 0.25f), shell);
        foreach (var (side, x) in new[] { ("L", -1f), ("R", 1f) })
        {
            var shoulder = Joint(torso, "Shoulder" + side, new Vector3(x * 0.3f, 0.48f, 0));
            Part(shoulder, new Vector3(0, -0.17f, 0), new Vector3(0.09f, 0.28f, 0.09f), shell);
            var elbow = Joint(shoulder, "Elbow", new Vector3(0, -0.32f, 0));
            elbow.RotationDegrees = new Vector3(15f, 0, 0);
            Part(elbow, new Vector3(0, -0.14f, 0), new Vector3(0.11f, 0.27f, 0.11f), dark);
            var hip = Joint(pelvis, "Hip" + side, new Vector3(x * 0.11f, -0.05f, 0));
            Part(hip, new Vector3(0, -0.2f, 0), new Vector3(0.14f, 0.4f, 0.15f), shell);
            var knee = Joint(hip, "Knee", new Vector3(0, -0.42f, 0));
            Part(knee, new Vector3(0, -0.2f, 0), new Vector3(0.12f, 0.4f, 0.12f), dark);
            Part(knee, new Vector3(0, -0.41f, -0.04f), new Vector3(0.13f, 0.06f, 0.24f), dark);
        }

        return frame;
    }

    private static Node3D Joint(Node3D parent, string name, Vector3 at)
    {
        var joint = new Node3D { Name = name, Position = at };
        parent.AddChild(joint);
        return joint;
    }

    private static void Part(Node3D parent, Vector3 centre, Vector3 size, StandardMaterial3D material) =>
        parent.AddChild(new MeshInstance3D { Name = "Mesh" + parent.Children.Count, Position = centre, Mesh = new BoxMesh { Size = size }, MaterialOverride = material });

    protected override void UpdateScene(in GameTime gameTime)
    {
        if (gameTime.FrameCount == 2)
        {
            foreach (var body in new[] { _character, _robot, _climber })
                Shown.Get<Walker>(body).Direction = Vector3.UnitZ;
        }

        if (gameTime.FrameCount != WalkFrame)
            return;
        _checked = true;
        var walkers = World.Resource<Walkers>();
        foreach (var body in new[] { _character, _robot, _climber })
        {
            var walker = Shown[body];
            if (walkers.RigOf(walker) is not { } rig)
            {
                Fail($"{body.Name} does not walk");
                continue;
            }

            for (var foot = Foot.Left; foot <= Foot.Right; foot++)
            {
                if (!walkers.TryGetFoot(walker, foot, out var at, out var planted) || !planted)
                    continue;
                var surface = at.Z > 2f && MathF.Abs(at.X) < 0.8f ? MathF.Min((at.Z - 2f) * MathF.Tan(15f * MathF.PI / 180f), 1.55f)
                    : MathF.Abs(at.X - StairsX) < StairsHalfWidth ? StairHeight(at.Z) : 0f;
                if (MathF.Abs(at.Y - surface) > 0.03f)
                    Fail($"{body.Name}'s planted {foot} foot is at {at}, {at.Y - surface:0.000} m off its surface");
                // A climber's whole sole (heel to toe tip) is on the tread under its ankle.
                if (body == _climber)
                {
                    var ankle = rig.SpaceTransform.TransformPoint(rig.GetJointGlobalPose(rig.GetRigBone(foot == Foot.Left ? HumanoidBone.LeftFoot : HumanoidBone.RightFoot)).Origin);
                    var toes = rig.SpaceTransform.TransformPoint(rig.GetJointGlobalPose(rig.GetRigBone(foot == Foot.Left ? HumanoidBone.LeftToes : HumanoidBone.RightToes)).Origin);
                    var tip = toes + (toes - ankle) * 0.25f;
                    var heel = ankle - (toes - ankle) * 0.25f;
                    if (StairHeight(heel.Z) != surface || StairHeight(tip.Z) != surface)
                        Fail($"the climber's planted {foot} foot spans a step's edge (heel z {heel.Z:0.000}, toe tip z {tip.Z:0.000})");
                }
            }
        }

        if (Shown.PlaceOf(_character).Origin is { Y: < 0.15f } low)
            Fail($"the character did not climb onto the ramp ({low})");
        if (Shown.PlaceOf(_climber).Origin is { Y: < 2f * Rise - 0.02f } below)
            Fail($"the climber did not climb the stairs ({below})");
        if (Shown.PlaceOf(_robot).Origin is var end && Vector3.Distance(end, _robotStart) < 1.5f)
            Fail($"the robot did not walk ({end})");
    }

    protected override void DisposeScene()
    {
        if (!_checked)
            Fail($"the procedural walk self-check did not run (frame {WalkFrame})");
    }

    private static float StairHeight(float z) => Rise * Math.Clamp(MathF.Floor((z - StairsStart) / Tread) + 1f, 0f, StairCount);

    [System(Schedule.FixedUpdate)]
    private static void Fall(ref BodyVelocity3D velocity, in Character3D character, Res<ScheduleTime> time) =>
        velocity.Linear -= character.Up * (9.81f * (float)time.Value.Delta);
}
