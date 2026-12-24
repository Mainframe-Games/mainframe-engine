using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;

namespace Demo;

/// <summary>
/// Navigation Mesh 2D: a hall of slanted walls and round pillars on a <see cref="WalkableArea2D"/>, whose <see cref="NavigationPolygon"/> is baked from what is attached to it
/// (a rectangle minus the static bodies and the pond, 12 px of agent radius), and a river that the <see cref="Chaser2D"/>s cross by two ferries, <see cref="PathLink2D"/>s to
/// a second area on the far bank. The panel bakes again, cuts the pond out or not, and switches the debug draw and avoidance. <see cref="Chase2D"/> has what moves.
/// </summary>
public static class NavigationMesh2DScene
{
    public const int ChaserCount = 10;
    public const float AgentRadius = 12f;

    /// <summary>The floor (pixels): the whole level, centred on the origin.</summary>
    public static readonly Rect2 Floor = new(-416, -240, 832, 480);

    /// <summary>The river between the hall and the bank.</summary>
    public static readonly Rect2 River = new(250, -240, 60, 480);

    /// <summary>The walls: centre, size, rotation (radians).</summary>
    public static readonly (Vector2 Centre, Vector2 Size, float Rotation)[] Walls =
    [
        (new(-250, -70), new(24, 300), 0.35f),
        (new(-60, 110), new(280, 24), -0.25f),
        (new(120, -90), new(24, 260), -0.45f),
    ];

    /// <summary>The pillars: centre, radius.</summary>
    public static readonly (Vector2 Centre, float Radius)[] Pillars =
    [
        (new(-110, -130), 34f),
        (new(180, 150), 30f),
        (new(363, 0), 20f),
    ];

    /// <summary>The ferries across the river: from the hall's mesh edge to the bank's (the agent radius in from each shore).</summary>
    public static readonly (Vector2 Start, Vector2 End)[] Ferries =
    [
        (new(250 - AgentRadius, -170), new(310 + AgentRadius, -170)),
        (new(250 - AgentRadius, 170), new(310 + AgentRadius, 170)),
    ];

    private static readonly Vector4 WallColor = new(0.39f, 0.45f, 0.55f, 1);
    private static readonly Vector4 WaterColor = new(0.12f, 0.32f, 0.55f, 1);

    public static EntityScene Build()
    {
        using var world = new World();
        var ids = new Dictionary<string, Entity>
        {
            ["camera"] = world.Spawn(new LocalTransform2D(new Vector2(-120, 0)), new CameraView2D()),
            ["backdrop"] = world.Spawn(
                new LocalTransform2D(),
                Drawn(new DemoShape { Size = new Vector2(1800, 1000), Color = new Vector4(0.05f, 0.07f, 0.12f, 1), ColorBottom = new Vector4(0.08f, 0.1f, 0.17f, 1) }),
                new DrawOrder(0)),
            ["floor"] = world.Spawn(
                new LocalTransform2D(),
                Drawn(new DemoShape
                {
                    Size = Floor.Size,
                    Color = new Vector4(0.13f, 0.16f, 0.22f, 1),
                    ColorBottom = new Vector4(0.11f, 0.13f, 0.19f, 1),
                    Outline = new Vector4(0.3f, 0.36f, 0.48f, 1),
                    OutlineWidth = 3f,
                }),
                new DrawOrder(1)),
        };

        // Around the level, where nothing is baked: they keep pushed chasers in.
        (Vector2 Centre, Vector2 Size)[] sides =
        [
            (new(0, Floor.Position.Y - 20), new(Floor.Size.X + 80, 40)),
            (new(0, Floor.End.Y + 20), new(Floor.Size.X + 80, 40)),
            (new(Floor.Position.X - 20, 0), new(40, Floor.Size.Y)),
            (new(Floor.End.X + 20, 0), new(40, Floor.Size.Y)),
        ];
        for (var i = 0; i < sides.Length; i++)
            ids[$"side{i}"] = world.Spawn(new LocalTransform2D(sides[i].Centre), new Body2D(BodyMode.Static), new Collider2D(new RectangleShape2D { Size = sides[i].Size }));

        // The river is in the way of bodies, belongs to neither area, and avoidance keeps the crowds at the landings off it.
        ids["river"] = world.Spawn(
            new LocalTransform2D(River.Position + River.Size * 0.5f),
            new Body2D(BodyMode.Static),
            new Collider2D(new RectangleShape2D { Size = River.Size }),
            new AvoidanceObstacle2D { Outline = ResourceHandle.Of(Navigation2DScene.Outline(River.Size)) });
        world.Add(ids["river"], Drawn(new DemoShape { Size = River.Size, Color = WaterColor, ColorBottom = WaterColor * new Vector4(0.7f, 0.7f, 0.8f, 1) }));
        world.Add(ids["river"], new DrawOrder(2));

        // All that is left of the river. What is attached is baked into it.
        var hall = Ground("hall", new Rect2(Floor.Position, new Vector2(River.Position.X - Floor.Position.X, Floor.Size.Y)));
        for (var i = 0; i < Walls.Length; i++)
        {
            var (centre, size, rotation) = Walls[i];
            Solid($"wall{i}", hall, new LocalTransform2D(centre, rotation), new RectangleShape2D { Size = size }, new DemoShape
            {
                Size = size,
                Color = WallColor,
                ColorBottom = WallColor * new Vector4(0.75f, 0.75f, 0.75f, 1),
            });
        }

        Pillar("pillar0", hall, Pillars[0]);
        Pillar("pillar1", hall, Pillars[1]);
        Vector2[] shore = [new(-50, -10), new(-20, -42), new(30, -36), new(52, 0), new(28, 38), new(-30, 34)];
        ids["pond"] = world.Spawn(
            new LocalTransform2D(new Vector2(-330, 150)),
            new Parent(hall),
            new AvoidanceObstacle2D { Outline = ResourceHandle.Of(new NavigationPolygon { Outlines = [shore] }), CutsGround = true, Layers = 0 }, // nobody steers clear of it
            new Pond());
        world.Add(ids["pond"], Drawn(new DemoShape { Kind = DemoShapeKind.Polygon, Points = shore, Color = WaterColor }));
        world.Add(ids["pond"], new DrawOrder(3));

        // The far bank: joined to the hall only by the ferries.
        var bank = Ground("bank", new Rect2(River.End.X, Floor.Position.Y, Floor.End.X - River.End.X, Floor.Size.Y));
        Pillar("rock", bank, Pillars[2]);
        for (var i = 0; i < Ferries.Length; i++)
        {
            var (start, end) = Ferries[i];
            var middle = (start + end) * 0.5f;
            var deck = new DemoShape { Size = new Vector2(end.X - start.X, 18), Color = new Vector4(0.55f, 0.42f, 0.28f, 1), Outline = new Vector4(0, 0, 0, 0.35f), OutlineWidth = 2f };
            ids[$"ferry{i}"] = world.Spawn(new LocalTransform2D(middle), new PathLink2D(start - middle, end - middle), Drawn(deck), new DrawOrder(3));
        }

        foreach (var ground in (ReadOnlySpan<Entity>)[hall, bank])
        {
            if (!GroundBaker.Bake(world, ground, out var error))
                throw new InvalidOperationException(error);
        }

        Chase2D.SpawnChasers(world, ids, new Vector2(370, 120), ChaserCount, static i => new Vector2(-385 + i % 2 * 36, -200 + i / 2 * 40), 32f, 56f);
        ids["panel"] = world.Spawn(Panel("Assets/Navigation/navmesh_panel.rml"));
        return EntityScene.FromWorld(world, ids);

        Entity Ground(string id, Rect2 floor) =>
            ids[id] = world.Spawn(new LocalTransform2D(), new WalkableArea2D(ResourceHandle.Of(new NavigationPolygon { BakingRect = floor, AgentRadius = AgentRadius })));

        void Pillar(string id, Entity ground, (Vector2 Centre, float Radius) pillar) =>
            Solid(id, ground, new LocalTransform2D(pillar.Centre), new CircleShape2D { Radius = pillar.Radius }, new DemoShape
            {
                Kind = DemoShapeKind.Circle,
                Radius = pillar.Radius,
                Color = WallColor,
                Outline = new Vector4(0, 0, 0, 0.35f),
                OutlineWidth = 2f,
            });

        void Solid(string id, Entity ground, LocalTransform2D place, Shape2D shape, DemoShape look)
        {
            ids[id] = world.Spawn(place, new Parent(ground), new Body2D(BodyMode.Static), new Collider2D(shape));
            world.Add(ids[id], Drawn(look));
            world.Add(ids[id], new DrawOrder(3));
        }
    }
}
