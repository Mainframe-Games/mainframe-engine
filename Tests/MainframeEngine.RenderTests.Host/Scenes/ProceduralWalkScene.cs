using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary>
/// G1g.1: <see cref="ProceduralLocomotion3D"/> rendered. The skinned character (<c>character.glb</c>, no clip playing) walks
/// up a 15° ramp; a box robot of <see cref="Node3D"/> joints (no skeleton) walks beside it on the flat. A low sun casts
/// cascaded shadows, so planted feet meet their shadows. Seen from the side at <see cref="WalkFrame"/> (fixed 60 Hz, so
/// every run shows the same step). Self-checks: both rigs bound, the character climbed onto the ramp, the robot walked,
/// and every planted foot is on its surface.
/// </summary>
public sealed class ProceduralWalkScene(HostOptions host) : ShadowSceneBase(host)
{
    public const uint WalkFrame = 150;

    private ProceduralLocomotion3D _character = null!;
    private ProceduralLocomotion3D _robot = null!;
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
        scene.AddChild(ground);

        var model = ResourceLoader.Load<PackedScene>(SkinnedScene.CharacterPath);
        var walker = Body("Walker", new Vector3(0, 0, 0.6f));
        var instance = model.Instantiate<Node3D>();
        instance.Name = "Model";
        walker.AddChild(instance);
        model.Release();
        _character = new ProceduralLocomotion3D { Name = "Locomotion", Skeleton = "../Model/Armature" };
        walker.AddChild(_character);
        scene.AddChild(walker);

        var robot = Body("Robot", new Vector3(1.4f, 0, -1.8f)); // two metres behind, so neither hides the other
        robot.RotationDegrees = new Vector3(0, 180, 0); // the robot faces −Z: start it facing the walk
        robot.AddChild(Robot());
        _robot = new ProceduralLocomotion3D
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
        };
        robot.AddChild(_robot);
        scene.AddChild(robot);
        _robotStart = robot.Position;
    }

    private static Walker Body(string name, Vector3 at)
    {
        var body = new Walker { Name = name, Position = at };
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
            _character.SetDirection(Vector3.UnitZ);
            _robot.SetDirection(Vector3.UnitZ);
        }

        if (gameTime.FrameCount != WalkFrame)
            return;
        _checked = true;
        foreach (var legs in new[] { _character, _robot })
        {
            if (legs.ConfigurationWarning is { } warning)
                Fail($"{legs.ParentNode3D!.Name}: {warning}");
            for (var foot = Foot.Left; foot <= Foot.Right; foot++)
            {
                if (!legs.IsFootPlanted(foot))
                    continue;
                var planted = legs.PlantedPosition(foot);
                var surface = planted.Z > 2f && MathF.Abs(planted.X) < 0.8f ? MathF.Min((planted.Z - 2f) * MathF.Tan(15f * MathF.PI / 180f), 1.55f) : 0f;
                if (MathF.Abs(planted.Y - surface) > 0.03f)
                    Fail($"{legs.ParentNode3D!.Name}'s planted {foot} foot is at {planted}, {planted.Y - surface:0.000} m off its surface");
            }
        }

        if (_character.ParentNode3D!.GlobalPosition.Y < 0.15f)
            Fail($"the character did not climb onto the ramp ({_character.ParentNode3D.GlobalPosition})");
        if (Vector3.Distance(_robot.ParentNode3D!.GlobalPosition, _robotStart) < 1.5f)
            Fail($"the robot did not walk ({_robot.ParentNode3D.GlobalPosition})");
    }

    protected override void DisposeScene()
    {
        if (!_checked)
            Fail($"the procedural walk self-check did not run (frame {WalkFrame})");
    }

    // Gravity and the node's commanded velocity, moved and slid every physics step.
    private sealed class Walker : CharacterBody3D
    {
        protected override void OnPhysicsProcess(float delta)
        {
            Velocity -= UpDirection * (9.81f * delta);
            MoveAndSlide();
        }
    }
}
