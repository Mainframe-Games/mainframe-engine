using Color = System.Drawing.Color;
using System.Numerics;
using MainframeEngine;
using static Demo.DemoBuild;

namespace Demo;

/// <summary>
/// Procedural locomotion (G1g.1, <see cref="ProceduralLocomotion3D"/>): characters with no walk clips walk, run and limp
/// loops of points over a hill (15° ramps) and a field of ridges. Their feet plant where a ray finds the ground and stay
/// there until they lift; the pelvis sits as high as both legs reach; the legs are solved to the feet. The skinned
/// character (<c>character.glb</c>) walks and stops at each corner, turning on the spot; a box robot of
/// <see cref="Node3D"/> joints (no skeleton, as MOTH's) walks the same loop; a second character limps on its right leg;
/// a third runs a wide loop; a fourth walks a loop over a flight of stairs (G1g.2b: 17 cm risers, 28 cm treads, up to a
/// landing and down again), stepping onto each tread. The walker waves on every other leg of its loop (G1g.2c: a clip
/// baked with <see cref="PoseBaker"/> on an <see cref="AnimationPlayer"/> takes the arms, handed over both ways through the
/// inertializer) and the robot looks at the camera. A fifth character (G1g.4, labelled) walks a loop just outside the
/// walker's with motion matching on: its body and arms play frames of <c>walker_motion.mfres</c>, a small database
/// recorded from the walker itself (<c>mfe anim gait</c> at 1.1, 1.4 and 1.7 m/s, then <c>mfe anim motiondb build
/// --tag walk --mirror</c>), while its feet stay its own. Games build theirs from 100STYLE (docs/animation/animation.md).
/// </summary>
public static class ProceduralLocomotionScene
{
    public const string MotionDatabasePath = "Assets/Animations/walker_motion.mfres";

    public static Node Build()
    {
        var root = new Node3D { Name = "procedural_locomotion" };
        var camera = Add(root, root, new Camera3D { Name = "Camera", Current = true, Position = new Vector3(2.5f, 9f, 25f) });
        camera.RotationDegrees = new Vector3(-24f, 0, 0);
        Add(root, root, new WorldEnvironment { Name = "Environment", Sky = new Sky { Mode = SkyEnvironmentType.Procedural } });
        Add(root, root, new DirectionalLight3D { Name = "Sun", Energy = 1.1f, CastsShadows = true, RotationDegrees = new Vector3(-50, 35, 0) });

        var ground = Add(root, root, new StaticBody3D { Name = "Ground" });
        Block(root, ground, "Floor", new Vector3(0, -0.5f, 8), new Vector3(40, 1, 40), default, Color.FromArgb(92, 104, 96));
        // A hill along x = 0: a 15° ramp up from z = 2, a 3 m top 1.55 m high, a ramp down to z ≈ 16.6 (solid wedges).
        Block(root, ground, "RampUp", new Vector3(0, -1.156f, 5.416f), new Vector3(4, 4, 6), new Vector3(-15, 0, 0), Color.FromArgb(150, 140, 120));
        Block(root, ground, "Top", new Vector3(0, -0.45f, 9.3f), new Vector3(4, 4, 3), default, Color.FromArgb(150, 140, 120));
        Block(root, ground, "RampDown", new Vector3(0, -1.156f, 13.184f), new Vector3(4, 4, 6), new Vector3(15, 0, 0), Color.FromArgb(150, 140, 120));
        // Stairs along x = −10: eight steps up from z = 2 to a 2 m landing 1.36 m high and eight down (solid boxes).
        for (var i = 1; i <= 8; i++)
        {
            var from = 2f + (i - 1) * 0.28f;
            var to = 2f + 2f * 8 * 0.28f + 2f - (i - 1) * 0.28f;
            Block(root, ground, $"Stair{i}", new Vector3(-10, i * 0.17f / 2f, (from + to) / 2f), new Vector3(2.4f, i * 0.17f, to - from), default,
                i % 2 == 0 ? Color.FromArgb(150, 140, 120) : Color.FromArgb(135, 126, 108));
        }

        // Ridges 10 cm high across the return lane at x = −5.
        for (var i = 0; i < 12; i++)
            Block(root, ground, $"Ridge{i}", new Vector3(-5, 0, 3 + i * 0.8f), new Vector3(3, 0.1414f, 0.1414f), new Vector3(45, 0, 0), Color.FromArgb(120, 110, 96));

        var loop = Route(root, "Loop", new Vector3(0, 0, -1), new Vector3(0, 0, 19), new Vector3(-5, 0, 19), new Vector3(-5, 0, -1));
        var square = Route(root, "Square", new Vector3(4, 0, 1), new Vector3(4, 0, 8), new Vector3(7, 0, 8), new Vector3(7, 0, 1));
        var wide = Route(root, "Wide", new Vector3(10, 0, -2), new Vector3(10, 0, 18), new Vector3(14, 0, 18), new Vector3(14, 0, -2));
        var outer = Route(root, "Outer", new Vector3(1.3f, 0, -2.3f), new Vector3(1.3f, 0, 20.3f), new Vector3(-6.3f, 0, 20.3f), new Vector3(-6.3f, 0, -2.3f));
        var stairs = Route(root, "Stairs", new Vector3(-10, 0, -1), new Vector3(-10, 0, 13), new Vector3(-13, 0, 13), new Vector3(-13, 0, -1));

        var model = ResourceLoader.Load<PackedScene>(Animation3DScene.CharacterPath);
        try
        {
            var walker = Character(root, model, "Walker", new Vector3(0, 0, -1), loop, "walk", pause: 0.8f);
            walker.WaveWhileWalking = true;
            WavePlayer(root, walker);
            Character(root, model, "Limper", new Vector3(4, 0, 1), square, "limp", pause: 1.2f);
            Character(root, model, "Runner", new Vector3(10, 0, -2), wide, "run", pause: 0f);
            Character(root, model, "Climber", new Vector3(-10, 0, -1), stairs, "walk", pause: 0.5f);
            var matcher = Character(root, model, "Matcher", new Vector3(1.3f, 0, -2.3f), outer, "walk", pause: 0.8f);
            matcher.GetNode<ProceduralLocomotion3D>("Locomotion").Database = ResourceLoader.Load<MotionDatabase>(MotionDatabasePath);
            Tag(root, walker, "Procedural gait");
            Tag(root, matcher, "Motion matching");
        }
        finally
        {
            model.Release();
        }

        Robot(root, new Vector3(-5, 0, 19), loop).LookAtCamera = true;
        Add(root, root, new Shover { Name = "Shover" });
        return root;
    }

    private static void Tag(Node root, Node3D body, string text) =>
        Add(root, body, new Label3D
        {
            Name = "Tag",
            Position = new Vector3(0, 2.15f, 0),
            Text = text,
            FontSize = 40,
            OutlineSize = 10,
            Billboard = BillboardMode.Enabled,
        });

    private static void Block(Node root, Node body, string name, Vector3 position, Vector3 size, Vector3 rotation, Color color)
    {
        Add(root, body, new CollisionShape3D { Name = name + "Shape", Position = position, RotationDegrees = rotation, Shape = new BoxShape3D { Size = size } });
        Add(root, body, new MeshInstance3D
        {
            Name = name,
            Position = position,
            RotationDegrees = rotation,
            Mesh = new BoxMesh { Size = size },
            MaterialOverride = new StandardMaterial3D { ShadingMode = ShadingMode.BlinnPhong, AlbedoColor = color },
        });
    }

    private static Node3D Route(Node root, string name, params Vector3[] points)
    {
        var route = Add(root, root, new Node3D { Name = name });
        for (var i = 0; i < points.Length; i++)
            Add(root, route, new Node3D { Name = $"P{i}", Position = points[i] });
        return route;
    }

    private static RouteWalker Body(Node root, string name, Vector3 at, Node3D route, float pause, int startAt)
    {
        var body = Add(root, root, new RouteWalker { Name = name, Position = at, Route = $"../{route.Name}", Pause = pause, StartAt = startAt });
        Add(root, body, new CollisionShape3D { Name = "Shape", Position = new Vector3(0, 0.9f, 0), Shape = new CapsuleShape3D { Radius = 0.3f, Height = 1.8f } });
        return body;
    }

    // A right-hand wave, looping, baked on the character's own skeleton.
    private const string Wave = """
        {
          "model": "Assets/Models/Character/character.glb",
          "library": "Assets/Models/Character/character_anims.mfres",
          "name": "wave",
          "length": 1.0,
          "loop": "Linear",
          "root": "inPlace",
          "keys": [
            { "t": 0.0, "pose": "stand", "joints": { "RightUpperArm": { "flex": 15, "abduct": 75, "twist": -25 }, "RightLowerArm": { "flex": 100 } } },
            { "t": 0.5, "pose": "stand", "joints": { "RightUpperArm": { "flex": 15, "abduct": 75, "twist": 25 }, "RightLowerArm": { "flex": 100 } } },
            { "t": 1.0, "pose": "stand", "joints": { "RightUpperArm": { "flex": 15, "abduct": 75, "twist": -25 }, "RightLowerArm": { "flex": 100 } } }
          ]
        }
        """;

    private static void WavePlayer(Node root, RouteWalker body)
    {
        var skeleton = body.GetNode<Skeleton3D>("Model/Armature");
        var rig = new HumanoidRig(skeleton, HumanoidMap.Detect(skeleton, null, out _));
        var library = new AnimationLibrary();
        library.Add("wave", PoseBaker.Bake(PoseScriptParser.Parse(Wave), rig, "Model/Armature").Animation);
        var player = Add(root, body, new AnimationPlayer { Name = "Player" });
        player.AddAnimationLibrary("", library);
    }

    private static RouteWalker Character(Node root, PackedScene model, string name, Vector3 at, Node3D route, string style, float pause)
    {
        var body = Body(root, name, at, route, pause, startAt: 1);
        var instance = model.Instantiate<Node3D>();
        instance.Name = "Model";
        Add(root, body, instance);
        Add(root, body, new ProceduralLocomotion3D
        {
            Name = "Locomotion",
            Skeleton = "../Model/Armature",
            Style = style,
        });
        Add(root, body, new ActiveRagdoll { Name = "Ragdoll" });
        body.CollisionLayer = CollisionLayers.Layer(3); // clear of the ragdoll's bodies (layer 2)
        body.CollisionMask = CollisionLayers.Layer(1);
        return body;
    }

    // A box robot of Node3D joints, as MOTH's: origin at the feet, forward −Z, legs ending under the knees.
    private static RouteWalker Robot(Node root, Vector3 at, Node3D route)
    {
        var body = Body(root, "Robot", at, route, pause: 0f, startAt: 3);
        var shell = Color.FromArgb(70, 130, 180);
        var joint = Color.FromArgb(40, 44, 52);
        var robot = Add(root, body, new Node3D { Name = "Frame" });
        var hull = Joint(root, robot, "Body", Vector3.Zero);
        var pelvis = Joint(root, hull, "Pelvis", new Vector3(0, 0.95f, 0));
        Part(root, pelvis, "Mesh", Vector3.Zero, new Vector3(0.34f, 0.16f, 0.22f), joint);
        var torso = Joint(root, pelvis, "Torso", new Vector3(0, 0.08f, 0));
        Part(root, torso, "Mesh", new Vector3(0, 0.33f, 0), new Vector3(0.46f, 0.4f, 0.27f), shell);
        var head = Joint(root, torso, "Head", new Vector3(0, 0.62f, 0));
        Part(root, head, "Mesh", new Vector3(0, 0.12f, 0), new Vector3(0.22f, 0.25f, 0.25f), shell);
        Part(root, head, "Visor", new Vector3(0, 0.14f, -0.12f), new Vector3(0.18f, 0.06f, 0.02f), Color.FromArgb(250, 200, 60));
        foreach (var (side, x) in new[] { ("L", -1f), ("R", 1f) })
        {
            var shoulder = Joint(root, torso, "Shoulder" + side, new Vector3(x * 0.3f, 0.48f, 0));
            Part(root, shoulder, "Mesh", new Vector3(0, -0.17f, 0), new Vector3(0.09f, 0.28f, 0.09f), shell);
            var elbow = Joint(root, shoulder, "Elbow", new Vector3(0, -0.32f, 0));
            elbow.RotationDegrees = new Vector3(15f, 0, 0);
            Part(root, elbow, "Mesh", new Vector3(0, -0.14f, 0), new Vector3(0.11f, 0.27f, 0.11f), joint);
            var hip = Joint(root, pelvis, "Hip" + side, new Vector3(x * 0.11f, -0.05f, 0));
            Part(root, hip, "Mesh", new Vector3(0, -0.2f, 0), new Vector3(0.14f, 0.4f, 0.15f), shell);
            var knee = Joint(root, hip, "Knee", new Vector3(0, -0.42f, 0));
            Part(root, knee, "Mesh", new Vector3(0, -0.2f, 0), new Vector3(0.12f, 0.4f, 0.12f), joint);
            Part(root, knee, "Foot", new Vector3(0, -0.41f, -0.04f), new Vector3(0.13f, 0.06f, 0.24f), joint);
        }

        Add(root, body, new ProceduralLocomotion3D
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
        return body;
    }

    private static Node3D Joint(Node root, Node parent, string name, Vector3 at) => Add(root, parent, new Node3D { Name = name, Position = at });

    private static void Part(Node root, Node3D parent, string name, Vector3 centre, Vector3 size, Color color) =>
        Add(root, parent, new MeshInstance3D
        {
            Name = name,
            Position = centre,
            Mesh = new BoxMesh { Size = size },
            MaterialOverride = new StandardMaterial3D { ShadingMode = ShadingMode.BlinnPhong, AlbedoColor = color },
        });
}
