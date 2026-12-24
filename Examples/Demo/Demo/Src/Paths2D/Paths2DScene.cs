using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;

namespace Demo;

/// <summary>
/// Paths 2D: curves with <see cref="PathFollower2D"/>s. A closed race track whose cars lap at their own speeds (turning with the curve), an open arc whose lift ping-pongs
/// between its ends, and a guard walking a patrol route by the carrot recipe (<see cref="Guard2D"/>).
/// </summary>
public static class Paths2DScene
{
    /// <summary>The cars' speeds in pixels per second.</summary>
    public static readonly float[] CarSpeeds = [210f, 180f, 150f, 120f];

    private static readonly Vector4[] CarColors =
    [
        new(1f, 0.42f, 0.38f, 1),
        new(1f, 0.8f, 0.3f, 1),
        new(0.4f, 0.85f, 0.55f, 1),
        new(0.45f, 0.7f, 1f, 1),
    ];

    public const float LiftSpeed = 140f;

    public static EntityScene Build()
    {
        using var world = new World();
        var ids = new Dictionary<string, Entity>
        {
            // The camera is left of the middle, so that the paths are right of the panel.
            ["camera"] = world.Spawn(new LocalTransform2D(new Vector2(-120, 0)), new CameraView2D()),
            ["backdrop"] = world.Spawn(
                new LocalTransform2D(),
                Drawn(new DemoShape { Size = new Vector2(1800, 1000), Color = new Vector4(0.05f, 0.07f, 0.12f, 1), ColorBottom = new Vector4(0.08f, 0.1f, 0.17f, 1) }),
                new DrawOrder(0)),
        };
        AddTrack(world, ids);
        AddLift(world, ids);
        AddPatrol(world, ids);
        ids["panel"] = world.Spawn(Panel("Assets/Paths2D/panel.rml"));
        return EntityScene.FromWorld(world, ids);
    }

    // A closed oval: four cars lap it at different speeds, +X along the curve.
    private static void AddTrack(World world, Dictionary<string, Entity> ids)
    {
        var points = new Vector2[8];
        for (var i = 0; i < points.Length; i++)
        {
            var a = i * MathF.Tau / points.Length;
            points[i] = Rounded(new Vector2(MathF.Cos(a) * 320f, MathF.Sin(a) * 135f));
        }

        var curve = new Curve2D();
        curve.SetSmoothPoints(points, closed: true);
        var track = ids["track"] = world.Spawn(new LocalTransform2D(new Vector2(60, -120)), Drawn(new Road { Curve = curve, Width = 26f }), new DrawOrder(1));
        for (var i = 0; i < CarSpeeds.Length; i++)
        {
            var body = new DemoShape
            {
                Kind = DemoShapeKind.Polygon,
                Points = [new(16, 0), new(-10, -9), new(-5, 0), new(-10, 9)],
                Color = CarColors[i],
                Outline = new Vector4(0, 0, 0, 0.45f),
                OutlineWidth = 2f,
            };
            var car = ids[$"car{i}"] = world.Spawn(new LocalTransform2D(), new Parent(track), Drawn(body), new DrawOrder(2));
            world.Add(car, new Paced(CarSpeeds[i]));
            world.Add(car, new PathFollower2D(ResourceHandle.Of(curve), CarSpeeds[i])
            {
                Progress = i * 385f, // a quarter lap apart
                Offset = new Vector2(0, i % 2 == 0 ? -6f : 6f),
            });
        }
    }

    // An open arc: a lift ping-pongs between its ends.
    private static void AddLift(World world, Dictionary<string, Entity> ids)
    {
        var curve = new Curve2D();
        curve.SetSmoothPoints([new(0, 150), new(120, 0), new(250, 60), new(330, 170)], closed: false);
        var arc = ids["arc"] = world.Spawn(
            new LocalTransform2D(new Vector2(-390, 90)),
            Drawn(new Road { Curve = curve, Width = 6f, Color = new Vector4(0.36f, 0.4f, 0.5f, 1), LineColor = Vector4.Zero }),
            new DrawOrder(1));
        var platform = new DemoShape
        {
            Size = new Vector2(64, 14),
            Color = new Vector4(0.95f, 0.6f, 0.95f, 1),
            ColorBottom = new Vector4(0.7f, 0.4f, 0.75f, 1),
            Outline = new Vector4(1, 1, 1, 0.5f),
            OutlineWidth = 2f,
        };
        var lift = ids["lift"] = world.Spawn(new LocalTransform2D(), new Parent(arc), Drawn(platform), new DrawOrder(2));
        world.Add(lift, new Paced(LiftSpeed));
        world.Add(lift, new PathFollower2D(ResourceHandle.Of(curve), LiftSpeed) { Loop = false, PingPong = true, Rotates = false });
    }

    // A rounded route the guard patrols: it starts inside and joins the route at its closest point.
    private static void AddPatrol(World world, Dictionary<string, Entity> ids)
    {
        var curve = new Curve2D();
        curve.SetSmoothPoints([new(-140, -90), new(140, -90), new(160, 90), new(-140, 100)], closed: true, tension: 0.35f);
        var route = ids["route"] = world.Spawn(
            new LocalTransform2D(new Vector2(260, 200)),
            Drawn(new Road { Curve = curve, Width = 4f, Color = new Vector4(0.4f, 0.75f, 0.55f, 0.5f), LineColor = Vector4.Zero }),
            new DrawOrder(1));
        var body = new DemoShape { Kind = DemoShapeKind.Circle, Radius = 12f, Color = new Vector4(0.4f, 0.85f, 0.6f, 1), Outline = new Vector4(0, 0, 0, 0.45f), OutlineWidth = 2f };
        var guard = ids["guard"] = world.Spawn(new LocalTransform2D(), new Parent(route), Drawn(body), new DrawOrder(3));
        world.Add(guard, new Guard2D(ResourceHandle.Of(curve)));
        world.Spawn(
            new LocalTransform2D(),
            new Parent(guard),
            Drawn(new DemoShape { Kind = DemoShapeKind.Polygon, Points = [new(20, 0), new(10, -5), new(10, 5)], Color = new Vector4(1, 1, 1, 0.85f) }),
            new DrawOrder(4));
        ids["carrot"] = world.Spawn(
            new LocalTransform2D(),
            new Parent(route),
            Drawn(new DemoShape { Kind = DemoShapeKind.Circle, Radius = 4f, Color = new Vector4(1f, 0.6f, 0.2f, 0.9f) }),
            new DrawOrder(2));
        world.Add(ids["carrot"], new CarrotOf { Guard = guard });
    }
}
