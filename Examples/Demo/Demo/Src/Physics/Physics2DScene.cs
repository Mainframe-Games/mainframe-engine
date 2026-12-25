using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;

namespace Demo;

/// <summary>
/// Physics 2D: a funnel and pegs that circles and boxes rain through, a click adds one, and joints: a chain of pinned links, a <see cref="Car2D"/> on two wheels with motors and
/// springs, a bridge of planks whose pins break under a pile, and a <see cref="Lift2D"/> with two crates. <see cref="Physics2D"/> has what moves.
/// </summary>
public static class Physics2DScene
{
    /// <summary>Links in the chain.</summary>
    public const int Links = 8;

    /// <summary>Planks in the bridge.</summary>
    public const int Planks = 8;

    /// <summary>The platform of the lift, left of the funnel, at the bottom.</summary>
    public static readonly Vector2 PlatformAt = new(-460, 160), PlatformSize = new(100, 16);

    /// <summary>The crates, resting on the platform.</summary>
    public static readonly Vector2[] CratesAt = [new(-485, 141), new(-435, 141)];

    /// <summary>The <see cref="DrawOrder"/> of what rains.</summary>
    internal const int InFront = 10;

    private const float BridgeY = 205f, BridgeLeft = 170f, BridgeSpan = 330f, BridgeSag = 40f;

    private static readonly Vector4 Wall = new(0.39f, 0.45f, 0.55f, 1);
    private static readonly Vector4 Metal = new(0.8f, 0.82f, 0.86f, 1);
    private static readonly Vector4 Wood = new(0.71f, 0.51f, 0.32f, 1);
    private static readonly Vector4 Paint = new(0.22f, 0.74f, 0.97f, 1);
    private static readonly Vector4 Tyre = new(0.12f, 0.13f, 0.16f, 1);
    private static readonly Vector4 Edge = new(0, 0, 0, 0.35f);

    public static EntityScene Build()
    {
        using var world = new World();
        var ids = new Dictionary<string, Entity>
        {
            // The camera is left of the origin, so that the scene is right of the panel.
            ["camera"] = world.Spawn(new LocalTransform2D(new Vector2(-60, 0)), new CameraView2D()),
            ["backdrop"] = world.Spawn(
                new LocalTransform2D(),
                Drawn(new DemoShape { Size = new Vector2(1600, 900), Color = new Vector4(0.05f, 0.07f, 0.12f, 1), ColorBottom = new Vector4(0.09f, 0.11f, 0.2f, 1) }),
                new DrawOrder(0)),
        };

        Fixed("ground", new(0, 330), new(1100, 30));
        Fixed("left funnel", new(-225, -170), new(300, 20), 30f);
        Fixed("right funnel", new(225, -170), new(300, 20), -30f);
        Fixed("left wall", new(-540, 120), new(20, 440));
        Fixed("right wall", new(540, 120), new(20, 440));
        var peg = new Collider2D(new CircleShape2D { Radius = 9f });
        var pegLook = Drawn(new DemoShape { Kind = DemoShapeKind.Circle, Radius = 9f, Color = new Vector4(0.89f, 0.91f, 0.94f, 1) });
        for (var row = 0; row < 4; row++)
        {
            for (var column = 0; column < 7 - row % 2; column++)
                ids[$"peg{row}_{column}"] = world.Spawn(
                    new LocalTransform2D(new Vector2(-300 + column * 100 + row % 2 * 50, 20 + row * 70)), new Body2D(BodyMode.Static), peg, pegLook, new DrawOrder(1));
        }

        AddChain();
        AddCar();
        AddBridge();
        AddLift();
        ids["rain"] = world.Spawn(new Rain2D(40));
        ids["panel"] = world.Spawn(Panel("Assets/Physics/panel2d.rml"));
        return EntityScene.FromWorld(world, ids);

        void Fixed(string id, Vector2 at, Vector2 size, float degrees = 0f) => ids[id] = world.Spawn(
            new LocalTransform2D(at, float.DegreesToRadians(degrees)),
            new Body2D(BodyMode.Static),
            new Collider2D(new RectangleShape2D { Size = size }),
            Drawn(new DemoShape { Size = size, Color = Wall, ColorBottom = Wall * new Vector4(0.75f, 0.75f, 0.75f, 1) }),
            new DrawOrder(1));

        Entity Moving(string id, Vector2 at, float mass, Collider2D shape, Drawing look, int order, float turn = 0f)
        {
            var body = ids[id] = world.Spawn(new LocalTransform2D(at, turn), new Body2D(mass), shape, new BodyVelocity2D(), look);
            world.Add(body, new DrawOrder(order));
            return body;
        }

        void AddChain() // eight links hanging from the world right of the funnel
        {
            const float x = 480f, top = -330f, step = 24f;
            var shape = new Collider2D(new CapsuleShape2D { Radius = 5, Height = step });
            var look = Drawn(new DemoShape { Size = new Vector2(10, step), Color = Metal, Outline = Edge, OutlineWidth = 1.5f });
            var above = Entity.Null;
            for (var i = 0; i < Links; i++)
            {
                var link = Moving($"link{i}", new Vector2(x, top + (i + 0.5f) * step), 0.5f, shape, look, 2);
                ids[$"chain pin{i}"] = world.Spawn(new LocalTransform2D(new Vector2(x, top + i * step)), new BodyJoint2D(above, link), new JointState());
                above = link;
            }

            world.Get<BodyVelocity2D>(above).Linear = new Vector2(-260, 0); // sets it swinging
        }

        void AddCar()
        {
            const float x = -300f, y = 286f;
            var size = new Vector2(96, 22);
            var car = Moving(
                "car", new Vector2(x, y - 8), 3f, new Collider2D(new RectangleShape2D { Size = size }), Drawn(new DemoShape { Size = size, Color = Paint, Outline = Edge, OutlineWidth = 2f }), 3);
            var round = new Collider2D(new CircleShape2D { Radius = 15 });
            var look = Drawn(new DemoShape { Kind = DemoShapeKind.Circle, Radius = 15, Color = Tyre, Outline = Metal, OutlineWidth = 3f });
            world.Add(car, new Car2D(Wheel("left wheel", -34f), Wheel("right wheel", 34f)));

            Entity Wheel(string id, float side)
            {
                var at = new Vector2(x + side, y + 12);
                var wheel = Moving(id, at, 1f, round, look, 4);
                return ids[$"{id} joint"] = world.Spawn(
                    new LocalTransform2D(at, -MathF.PI / 2), // X points up, along the suspension
                    new BodyJoint2D(car, wheel, JointKind2D.Wheel) { Axis = JointAxis.Between(-8f, 8f).WithSpring(4f, 0.7f).WithMotor(Car2D.WheelSpeed, 600_000f) },
                    new JointState());
            }
        }

        // Planks pinned edge to edge between two pillars under the right side of the pegs. It is made sagging, as a chain between fixed ends needs slack.
        void AddBridge()
        {
            const float ground = 315f;
            var pillar = new Vector2(24, ground - BridgeY);
            Fixed("left pillar", new(BridgeLeft - 12, (ground + BridgeY) / 2), pillar);
            Fixed("right pillar", new(BridgeLeft + BridgeSpan + 12, (ground + BridgeY) / 2), pillar);
            var before = ids["left pillar"];
            for (var i = 0; i <= Planks; i++)
            {
                var plank = ids["right pillar"];
                if (i < Planks)
                {
                    var (a, b) = (BridgePoint(i), BridgePoint(i + 1));
                    var size = new Vector2(MathF.Round(Vector2.Distance(a, b) * 0.94f, 3), 8);
                    var turn = MathF.Round(MathF.Atan2(b.Y - a.Y, b.X - a.X), 5);
                    plank = Moving($"plank{i}", (a + b) / 2, 0.5f, new Collider2D(new RectangleShape2D { Size = size }), Drawn(Plain(size, 1.5f)), 5, turn);
                    world.Add(plank, new Home2D((a + b) / 2, turn));
                }

                ids[$"bridge pin{i}"] = world.Spawn(new LocalTransform2D(BridgePoint(i)), new BodyJoint2D(before, plank) { BreakForce = 60_000f }, new JointState());
                before = plank;
            }
        }

        void AddLift()
        {
            var platform = Moving(
                "platform", PlatformAt, 2f, new Collider2D(new RectangleShape2D { Size = PlatformSize }),
                Drawn(new DemoShape { Size = PlatformSize, Color = Paint, Outline = Edge, OutlineWidth = 2f }), 6);
            world.Add(platform, new Home2D(PlatformAt));
            var size = new Vector2(20);
            for (var i = 0; i < CratesAt.Length; i++)
                world.Add(Moving($"crate{i}", CratesAt[i], 0.5f, new Collider2D(new RectangleShape2D { Size = size }), Drawn(Plain(size, 1.5f)), 6), new Home2D(CratesAt[i]));
            ids["lift"] = world.Spawn(new LocalTransform2D(PlatformAt), new BodyJoint2D(default, platform, JointKind2D.Pull), new JointPull2D { VelocityMaxForce = 20_000f }, new Lift2D());
        }

        static DemoShape Plain(Vector2 size, float edge) => new() { Size = size, Color = Wood, Outline = Edge, OutlineWidth = edge };
    }

    // Rounded, so that every processor writes the same scene file.
    private static Vector2 BridgePoint(int i) => new(BridgeLeft + BridgeSpan * i / Planks, MathF.Round(BridgeY + BridgeSag * MathF.Sin(MathF.PI * i / Planks), 3));
}
