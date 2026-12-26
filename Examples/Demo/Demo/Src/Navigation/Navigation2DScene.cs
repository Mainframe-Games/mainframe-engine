using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;

namespace Demo;

/// <summary>
/// Navigation A* 2D: a walled maze on a <see cref="WalkableGrid2D"/> (its cells saved inline, as a bake of the walls gives them), mud that costs three times as much to cross, and
/// a dozen <see cref="Chaser2D"/>s whose <see cref="PathAgent2D"/>s lead them to the clicked point. They avoid each other, the walls and a boulder that is <see cref="Rolling"/>
/// in the corridor before the target. The panel switches the diagonal mode, heuristic, jump point search, avoidance and the debug draw, and "Click adds walls" turns clicks
/// into walls: every chaser finds a new path. <see cref="Chase2D"/> has what moves.
/// </summary>
public static class Navigation2DScene
{
    public const int Columns = 26;
    public const int Rows = 15;
    public const float Cell = 32f;
    public const int ChaserCount = 12;

    /// <summary>The grid's top-left corner: the maze is centred on the origin.</summary>
    public static readonly Vector2 Origin = new(-Columns * Cell / 2, -Rows * Cell / 2);

    private static readonly Vector4 WallColor = new(0.39f, 0.45f, 0.55f, 1);
    private static readonly Vector4 MudColor = new(0.42f, 0.3f, 0.18f, 1);

    /// <summary>The walls, in cells (x, y, width, height).</summary>
    public static readonly Rect2I[] Walls =
    [
        new(5, 0, 1, 9),
        new(5, 11, 1, 4),
        new(10, 4, 1, 9),
        new(11, 4, 4, 1),
        new(15, 0, 1, 7),
        new(15, 9, 5, 1),
        new(20, 3, 1, 9),
        new(21, 11, 3, 1),
        new(1, 6, 3, 1),
    ];

    /// <summary>The mud patches, in cells (weight 3).</summary>
    public static readonly Rect2I[] Mud =
    [
        new(6, 9, 4, 3),
        new(16, 2, 4, 3),
        new(11, 11, 4, 3),
    ];

    public const float MudWeight = 3f;

    public static EntityScene Build()
    {
        using var world = new World();
        var ids = new Dictionary<string, Entity>
        {
            // The camera is left of the origin, so that the maze is right of the panel.
            ["camera"] = world.Spawn(new LocalTransform2D(new Vector2(-120, 0)), new CameraView2D()),
            ["backdrop"] = world.Spawn(
                new LocalTransform2D(),
                Drawn(new DemoShape { Size = new Vector2(1800, 1000), Color = new Vector4(0.05f, 0.07f, 0.12f, 1), ColorBottom = new Vector4(0.08f, 0.1f, 0.17f, 1) }),
                new DrawOrder(0)),
            ["floor"] = world.Spawn(
                new LocalTransform2D(),
                Drawn(new DemoShape
                {
                    Size = new Vector2(Columns * Cell, Rows * Cell),
                    Color = new Vector4(0.13f, 0.16f, 0.22f, 1),
                    ColorBottom = new Vector4(0.11f, 0.13f, 0.19f, 1),
                    Outline = new Vector4(0.3f, 0.36f, 0.48f, 1),
                    OutlineWidth = 3f,
                }),
                new DrawOrder(1)),
        };
        for (var i = 0; i < Mud.Length; i++)
        {
            var patch = new DemoShape { Size = new Vector2(Mud[i].Size.X, Mud[i].Size.Y) * Cell, Color = MudColor, ColorBottom = MudColor * new Vector4(0.8f, 0.8f, 0.8f, 1) };
            ids[$"mud{i}"] = world.Spawn(new LocalTransform2D(Center(Mud[i])), Drawn(patch), new DrawOrder(2));
        }

        for (var i = 0; i < Walls.Length; i++)
        {
            MakeWall(Walls[i].Size, out var body, out var shape, out var obstacle, out var look);
            var wall = ids[$"wall{i}"] = world.Spawn(new LocalTransform2D(Center(Walls[i])), body, shape, obstacle);
            world.Add(wall, look);
            world.Add(wall, new DrawOrder(3));
        }

        ids["grid"] = world.Spawn(new LocalTransform2D(Origin), new WalkableGrid2D(ResourceHandle.Of(BakedData()), new Vector2(Cell)), new MazeWalls());
        Chase2D.SpawnChasers(world, ids, Origin + new Vector2(23.5f, 7.5f) * Cell, ChaserCount, static i => Origin + new Vector2(1.5f + i % 3, 1.5f + i / 3 * 1.2f) * Cell, 40f, 70f);

        // Up and down the corridor between the last walls: the chasers make way for it.
        var top = Origin + new Vector2(17.5f, 1.2f) * Cell;
        ids["boulder"] = world.Spawn(
            new LocalTransform2D(top),
            new AvoidanceObstacle2D(radius: 14f),
            new Rolling { A = top, B = Origin + new Vector2(17.5f, 8.2f) * Cell, Speed = 60f },
            Drawn(new DemoShape { Kind = DemoShapeKind.Circle, Radius = 14f, Color = new Vector4(0.62f, 0.56f, 0.5f, 1), Outline = new Vector4(0, 0, 0, 0.45f), OutlineWidth = 2f }));
        world.Add(ids["boulder"], new DrawOrder(6));
        ids["panel"] = world.Spawn(Panel("Assets/Navigation/panel.rml"));
        return EntityScene.FromWorld(world, ids);
    }

    /// <summary>The centre of a rectangle of cells, in pixels.</summary>
    public static Vector2 Center(Rect2I cells) =>
        Origin + (new Vector2(cells.Position.X, cells.Position.Y) + new Vector2(cells.Size.X, cells.Size.Y) * 0.5f) * Cell;

    /// <summary>What a wall of <paramref name="cells"/> is made of: a body, the same rectangle for avoidance, so that the chasers do not push each other into it, and its look.</summary>
    internal static void MakeWall(Vector2I cells, out Body2D body, out Collider2D shape, out AvoidanceObstacle2D obstacle, out Drawing look)
    {
        var size = new Vector2(cells.X, cells.Y) * Cell;
        body = new Body2D(BodyMode.Static);
        shape = new Collider2D(new RectangleShape2D { Size = size });
        obstacle = new AvoidanceObstacle2D { Outline = ResourceHandle.Of(Outline(size)) };
        look = Drawn(new DemoShape { Size = size, Color = WallColor, ColorBottom = WallColor * new Vector4(0.75f, 0.75f, 0.75f, 1) });
    }

    /// <summary>The outline of a rectangle around its entity.</summary>
    internal static NavigationPolygon Outline(Vector2 size)
    {
        var half = size * 0.5f;
        return new NavigationPolygon { Outlines = [[new(-half.X, -half.Y), new(half.X, -half.Y), new(half.X, half.Y), new(-half.X, half.Y)]] };
    }

    /// <summary>
    /// What a physics bake of the maze gives (walls aligned to cells),
    /// written by code so the scene file needs no physics to generate; the mud's weights on top. The Demo tests check it
    /// against a real bake.
    /// </summary>
    public static NavigationGridData BakedData()
    {
        var grid = new AStarGrid2D { Region = new Rect2I(0, 0, Columns, Rows), CellSize = new Vector2(Cell) };
        grid.Update();
        foreach (var wall in Walls)
            grid.FillSolidRegion(wall);
        foreach (var patch in Mud)
            grid.FillWeightScaleRegion(patch, MudWeight);
        return NavigationGridData.FromGrid(grid, NavigationGridSource.Physics);
    }
}
