using System.Numerics;
using Color = System.Drawing.Color;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;

namespace Demo;

/// <summary>
/// Physics 3D: a stack of crates, a ramp, a character that shoves, a click that drops a crate, and joints: a rope bridge of hinged planks, a shop sign on a weld that breaks, a
/// <see cref="Mannequin3D"/> that crates knock down, and two joints of six axes: a dish that tilts and springs back, and a drawer. <see cref="Physics3D"/> has what moves.
/// </summary>
public static class Physics3DScene
{
    /// <summary>Planks in the bridge.</summary>
    public const int Planks = 9;

    /// <summary>How far the drawer slides out, in metres.</summary>
    public const float DrawerTravel = 0.4f;

    /// <summary>Where the dish is on its pedestal.</summary>
    private static readonly Vector3 GimbalAt = new(-2.5f, 1.25f, 3.5f);

    private static readonly Vector3 DrawerAt = new(2f, 0.6f, 4.5f);

    private static readonly Color Wood = Color.FromArgb(180, 130, 82);
    private static readonly Color Slate = Color.FromArgb(100, 116, 139);
    private static readonly Color Pale = Color.FromArgb(226, 232, 240);
    private static readonly Color Blue = Color.FromArgb(56, 189, 248);

    public static EntityScene Build()
    {
        using var world = new World();
        var models = new List<SceneEntities>();
        var ids = new Dictionary<string, Entity>
        {
            ["camera"] = world.Spawn(new LocalTransform(new(0, 6, 13), Turn(-19.093493f, 0)), new CameraView()), // looks at (0, 1.5, 0)
            ["sun"] = world.Spawn(new LocalTransform(default, Turn(-55, -30)), new DirectionalLightSource { Energy = 1.2f }),
        };

        Fixed("floor", new(0, -0.5f, 0), new(30, 1, 16), Color.FromArgb(78, 90, 112));
        world.Get<LocalTransform>(Fixed("ramp", new(5.5f, 1f, 0), new(6, 0.3f, 4), Slate)).Rotation = Turn(0, 0, 18);
        ids["pusher"] = world.Spawn(
            new LocalTransform(new(-6, 0.95f, 0)),
            new Body3D(BodyMode.Kinematic),
            new Collider3D(new CapsuleShape3D { Radius = 0.5f, Height = 1.8f }),
            new BodyVelocity3D());
        world.Add(ids["pusher"], new Character3D());
        world.Add(ids["pusher"], new Pusher3D());
        Figures.Add(world, models, ids, "pusher", feet: 0.9f, female: false);

        AddBridge();
        AddSign();
        AddMannequin();
        AddDish();
        AddDrawer();
        ids["crates"] = world.Spawn(new CratePile());
        ids["panel"] = world.Spawn(Panel("Assets/Physics/panel3d.rml"));
        return EntityScene.FromWorld(world, ids, PlainSky(), models);

        Entity Fixed(string id, Vector3 at, Vector3 size, Color color) =>
            ids[id] = world.Spawn(new LocalTransform(at), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = size }), Plain(new BoxMesh { Size = size }, color));

        Entity Box(string id, LocalTransform place, Vector3 size, float mass, Color color) => ids[id] = world.Spawn(
            place, new Body3D(mass), new Collider3D(new BoxShape3D { Size = size }), new BodyVelocity3D(), Plain(new BoxMesh { Size = size }, color));

        void Join(string id, Vector3 at, Quaternion turn, BodyJoint3D joint) => ids[id] = world.Spawn(new LocalTransform(at, turn), joint, new JointState());

        // Planks hinged edge to edge between two posts at the back. It is made sagging, as a chain between fixed ends needs slack.
        void AddBridge()
        {
            const float y = 2.6f, left = -6.4f, span = 4.2f, sag = 0.5f, z = -5f;
            var before = Fixed("left post", new(left - 0.2f, y / 2, z), new(0.4f, y, 0.4f), Slate);
            var last = Fixed("right post", new(left + span + 0.2f, y / 2, z), new(0.4f, y, 0.4f), Slate);
            for (var i = 0; i <= Planks; i++)
            {
                var (a, b) = (Point(i), Point(i + 1));
                var plank = last;
                if (i < Planks)
                {
                    var turn = Turn(0, 0, float.RadiansToDegrees(MathF.Atan2(b.Y - a.Y, b.X - a.X)));
                    plank = Box($"plank{i}", new LocalTransform((a + b) / 2, turn), new(MathF.Round(Vector3.Distance(a, b) * 0.92f, 4), 0.08f, 1.4f), 2f, Wood);
                }

                Join($"hinge{i}", a, Quaternion.Identity, new BodyJoint3D(before, plank, JointKind3D.Hinge) { Axis = Degrees(-40, 40) });
                before = plank;
            }

            static Vector3 Point(int i) => Rounded(new Vector3(left + span * i / Planks, y - sag * MathF.Sin(MathF.PI * i / Planks), z));
        }

        void AddSign()
        {
            const float x = 9f, z = -3f;
            Fixed("sign post", new(x, 1.75f, z), new(0.25f, 3.5f, 0.25f), Slate);
            var arm = Fixed("sign arm", new(x - 0.7f, 3.4f, z), new(1.4f, 0.15f, 0.15f), Slate);
            var at = new Vector3(x - 0.8f, 2.8f, z);
            var board = Box("sign", new LocalTransform(at), new(1.1f, 0.8f, 0.08f), 3f, Color.FromArgb(250, 204, 21));
            world.Add(board, new Home3D(at));
            Join("sign weld", at + new Vector3(0, 0.5f, 0), Quaternion.Identity, new BodyJoint3D(arm, board, JointKind3D.Weld) { BreakForce = 90 });
        }

        // It stands on its own bones until a crate hits one.
        void AddMannequin()
        {
            ids["mannequin"] = world.Spawn(new LocalTransform(new(2.2f, 0, 1.9f)));
            var model = Figures.Add(world, models, ids, "mannequin", feet: 0f, female: true);
            var bones = model["Armature"];
            world.Add(bones, new Mannequin3D());
            world.Add(bones, new Topples { Strength = 0f, Layer = Physics3D.MannequinLayer, Mask = CollisionLayers.Default | Physics3D.CrateLayer, ReportsContacts = true });
        }

        // It tilts up to 40 degrees about X and Z, and springs back level.
        void AddDish()
        {
            var pedestal = Fixed("pedestal", new(GimbalAt.X, 0.6f, GimbalAt.Z), new(0.3f, 1.2f, 0.3f), Slate);
            var dish = Box("dish", new LocalTransform(GimbalAt + new Vector3(0, 0.05f, 0)), new(1.1f, 0.08f, 1.1f), 2f, Blue);
            Join("gimbal", GimbalAt, Quaternion.Identity, new BodyJoint3D(pedestal, dish, JointKind3D.Axes));
            var tilt = Degrees(-40, 40).WithSpring(1.5f, 0.3f);
            world.Add(ids["gimbal"], new JointAxes3D { TurnX = tilt, TurnZ = tilt });
        }

        // It slides out of its cabinet, wobbles a few degrees, and closes softly.
        void AddDrawer()
        {
            var cabinet = Fixed("cabinet", new(DrawerAt.X, 0.5f, DrawerAt.Z - 0.2f), new(1f, 1f, 0.8f), Wood);
            var drawer = Box("drawer", new LocalTransform(DrawerAt), new(0.8f, 0.3f, 0.7f), 1f, Pale);
            Join("slide", DrawerAt, Turn(0, -90), new BodyJoint3D(cabinet, drawer, JointKind3D.Axes)); // X points out of the front
            world.Add(ids["slide"], new JointAxes3D { X = JointAxis.Between(0f, DrawerTravel).WithSpring(0.6f, 1f), TurnY = Degrees(-5, 5) });
        }

        static JointAxis Degrees(float lower, float upper) => JointAxis.Between(float.DegreesToRadians(lower), float.DegreesToRadians(upper));
    }
}
