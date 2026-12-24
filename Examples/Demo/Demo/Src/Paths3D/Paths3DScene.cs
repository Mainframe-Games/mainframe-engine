using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;
using Color = System.Drawing.Color;

namespace Demo;

/// <summary>
/// Paths 3D: rails and moving platforms. A capsule (<see cref="Rider"/>, WASD and Space) starts on a lift that ping-pongs up to a landing; a ferry shuttles between two
/// pads; a turntable turns; a guard (<see cref="Guard3D"/>) walks a patrol route by the carrot recipe; and a camera on a rail circles the yard (the panel rides it). Every
/// platform is a kinematic <see cref="Body3D"/> that a <see cref="PathFollower3D"/> with <see cref="PathFollower3D.FixedStep"/> or a system moves, and carries what stands on it.
/// </summary>
public static class Paths3DScene
{
    public const float LiftSpeed = 1.6f;
    public const float FerrySpeed = 2.2f;
    public static readonly Vector3 LiftBottom = new(-8f, 0.25f, 0f);
    public static readonly Vector3 LiftTop = new(-8f, 4.75f, 0f);
    public static readonly Vector3 RiderStart = LiftBottom + new Vector3(0, 1.15f, 0);

    private static readonly Color Slate = Color.FromArgb(78, 90, 112);
    private static readonly Color Pad = Color.FromArgb(100, 116, 139);
    private static readonly Color Platform = Color.FromArgb(245, 158, 11);
    private static readonly Color Dark = Color.FromArgb(30, 41, 59);
    private static readonly Color Green = Color.FromArgb(110, 220, 150);

    public static EntityScene Build()
    {
        using var world = new World();
        var ids = new Dictionary<string, Entity>
        {
            ["camera"] = world.Spawn(new LocalTransform(new(-6, 11, 19), Turn(-32, -12)), new CameraView()),
            ["sun"] = world.Spawn(new LocalTransform(default, Turn(-55, -30)), new DirectionalLightSource { Energy = 1.2f }),
        };
        Block("floor", new(0, -0.5f, 0), new(36, 1, 28), Slate);

        // A lift between the floor and a landing, and a ferry between two raised pads.
        AddPlatform("lift", Curve([LiftBottom, LiftTop]), LiftSpeed, PathRotationMode.None, new(3, 0.5f, 3), 0.5f);
        Block("landing", new(-12f, 2.25f, 0), new(5, 5, 5), Pad);
        Block("pad west", new(-4f, 1f, 7f), new(3, 2, 3), Pad);
        Block("pad east", new(10f, 1f, 7f), new(3, 2, 3), Pad);
        AddPlatform("ferry", Smooth([new(-1f, 1.75f, 7f), new(3f, 2.75f, 9f), new(7f, 1.75f, 7f)], closed: false), FerrySpeed, PathRotationMode.Y, new(2.5f, 0.5f, 2.5f), 1f);

        var table = ids["turntable"] = world.Spawn(
            new LocalTransform(new(8, 0.2f, -3)),
            Plain(new CylinderMesh { TopRadius = 3f, BottomRadius = 3f, Height = 0.4f }, Platform),
            new Body3D(BodyMode.Kinematic),
            new Collider3D(new CylinderShape3D { Radius = 3f, Height = 0.4f }));
        world.Add(table, new Turntable(30f));
        world.Spawn(new LocalTransform(new(1.5f, 0.21f, 0)), new Parent(table), Plain(new BoxMesh { Size = new Vector3(3f, 0.02f, 0.3f) }, Dark));

        // A rounded route the guard walks, starting off it.
        var route = Smooth([new(-6, 0, -11), new(2, 0, -12), new(4, 0, -8), new(-2, 0, -6), new(-8, 0, -7)], closed: true);
        Dots("route", route, 1f, Green);
        var guard = AddCapsule("guard", new(-1, 1, -9), 0.4f, 1.8f, Green);
        world.Add(guard, new Guard3D(ResourceHandle.Of(route)));
        world.Spawn(new LocalTransform(new(0, 0.45f, -0.35f)), new Parent(guard), Plain(new BoxMesh { Size = new Vector3(0.5f, 0.15f, 0.15f) }, Dark));

        AddRail();
        world.Add(AddCapsule("rider", RiderStart, 0.35f, 1.6f, Color.FromArgb(226, 232, 240)), new Rider());
        ids["panel"] = world.Spawn(Panel("Assets/Paths3D/panel.rml"));
        return EntityScene.FromWorld(world, ids, PlainSky());

        void Block(string id, Vector3 place, Vector3 size, Color color) =>
            ids[id] = world.Spawn(new LocalTransform(place), Plain(new BoxMesh { Size = size }, color), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = size }));

        void AddPlatform(string id, Curve3D curve, float speed, PathRotationMode turns, Vector3 size, float spacing)
        {
            Dots($"{id} path", curve, spacing, Color.FromArgb(120, 180, 255));
            var platform = ids[id] = world.Spawn(
                new LocalTransform(curve.GetPointPosition(0)), Plain(new BoxMesh { Size = size }, Platform), new Body3D(BodyMode.Kinematic), new Collider3D(new BoxShape3D { Size = size }));
            world.Add(platform, new PathFollower3D(ResourceHandle.Of(curve), speed) { Loop = false, PingPong = true, RotationMode = turns, FixedStep = true });
            world.Add(platform, new Paced(speed));
        }

        Entity AddCapsule(string id, Vector3 place, float radius, float height, Color color)
        {
            var body = ids[id] = world.Spawn(
                new LocalTransform(place),
                Plain(new CapsuleMesh { Radius = radius, Height = height }, color),
                new Body3D(BodyMode.Kinematic),
                new Collider3D(new CapsuleShape3D { Radius = radius, Height = height }));
            world.Add(body, new BodyVelocity3D());
            world.Add(body, new Character3D());
            return body;
        }

        void Dots(string id, Curve3D curve, float spacing, Color color)
        {
            var material = new StandardMaterial3D { ShadingMode = ShadingMode.BlinnPhong, AlbedoColor = color, EmissionColor = color, EmissionEnergy = 0.6f };
            var dots = new MultiMesh { Mesh = new BoxMesh { Size = new Vector3(0.12f) } };
            ids[id] = world.Spawn(new LocalTransform(), new MultiMeshInstance(ResourceHandle.Of(dots), ResourceHandle.Of<Material>(material)), new Dotted(ResourceHandle.Of(curve), spacing));
        }

        // A closed rail for a camera that circles the yard, rising and dipping, and looks at its middle.
        void AddRail()
        {
            var points = new Vector3[8];
            for (var i = 0; i < points.Length; i++)
            {
                var a = i * MathF.Tau / points.Length;
                points[i] = Rounded(new Vector3(MathF.Cos(a) * 20f, 9f + 3f * MathF.Sin(2 * a), MathF.Sin(a) * 16f));
            }

            var rail = ids["rail camera"] = world.Spawn(new LocalTransform(points[0]), new CameraView { Fov = 60f, Enabled = false, Priority = 1 }, new LooksAt { Target = new Vector3(0, 1, 0) });
            world.Add(rail, new PathFollower3D(ResourceHandle.Of(Smooth(points, closed: true)), 4f) { RotationMode = PathRotationMode.None });
            world.Add(rail, new Paced(4f));
        }
    }

    private static Curve3D Curve(ReadOnlySpan<Vector3> points)
    {
        var curve = new Curve3D { UpVectorEnabled = true };
        foreach (var point in points)
            curve.AddPoint(point);
        return curve;
    }

    private static Curve3D Smooth(Vector3[] points, bool closed)
    {
        var curve = new Curve3D { UpVectorEnabled = true };
        curve.SetSmoothPoints(points, closed);
        return curve;
    }
}
