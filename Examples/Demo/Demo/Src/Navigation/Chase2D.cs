using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;

namespace Demo;

/// <summary>
/// A body that walks to its spot at the target, wherever its <see cref="PathAgent2D"/> leads. Mud slows it down. Bodies pass through each other (they are on layer 2 and
/// collide with layer 1), but with "Avoidance" on they walk with the <see cref="AvoidanceVelocity2D.Safe"/> velocity, which steers round the others and the boulder. It hops
/// across a <see cref="PathLink2D"/> that its path takes: the ferries of Navigation Mesh 2D.
/// </summary>
[Component]
public struct Chaser2D()
{
    /// <summary>In pixels per second.</summary>
    public float Speed = 150f;

    /// <summary>Where it stands at the target, so that they do not pile up.</summary>
    public Vector2 Spot;

    /// <summary>How many links it crossed.</summary>
    public int Crossings { readonly get; internal set; }

    internal float Mud = 1f;
}

/// <summary>Where the chasers go. A click moves it.</summary>
[Component]
public struct ChaseTarget;

/// <summary>Rolls between two places. It is no body: only avoidance keeps the chasers off it.</summary>
[Component]
public struct Rolling
{
    public Vector2 A, B;

    /// <summary>In pixels per second.</summary>
    public float Speed;

    internal bool Back;
}

/// <summary>On the grid: with "Click adds walls" on, a click puts a wall in a cell.</summary>
[Component]
public struct MazeWalls
{
    internal bool Copied;
}

/// <summary>A wall that a click added, and that another takes away.</summary>
[Component]
public struct AddedWall
{
    public Vector2I Cell;

    internal bool Stands;
}

/// <summary>Cut out of the ground or not, as "Carve the pond" says.</summary>
[Component]
public struct Pond
{
    internal bool OwnsGround;
}

/// <summary>The Navigation A* 2D and Navigation Mesh 2D scenes: the chasers, the boulder, the clicks and the controls.</summary>
public static partial class Chase2D
{
    private static readonly StringName s_click = "click", s_debug = "debug", s_avoidance = "avoidance", s_walls = "walls", s_arrived = "arrived", s_total = "total";
    private static readonly StringName s_diagonal = "diagonal", s_heuristic = "heuristic", s_jumping = "jumping", s_added = "added";
    private static readonly StringName s_pond = "pond", s_rebake = "rebake", s_bake = "bake", s_polygons = "polygons", s_crossings = "crossings";
    private static readonly string[] s_chasers = [.. Enumerable.Range(0, 12).Select(static i => $"chaser{i}")];

    [System(Schedule.FixedUpdate)]
    private static void LookAhead(
        in LocalTransform2D place, ref PathAgent2D agent, ref Chaser2D chaser, Res<SceneEntities> scene, Lookup<LocalTransform2D> places, Lookup<WalkableGrid2D> grids)
    {
        agent.Target = places[scene.Value["target"]].Translation + chaser.Spot;
        chaser.Mud = 1f;
        if (scene.Value.Find("grid") is not { IsNull: false } ground || grids[ground] is not { Cells.Value: { } cells } grid)
            return;
        var cell = grid.CellAt(places[ground].Translation, place.Translation);
        if (cells.Region.HasPoint(cell))
            chaser.Mud = MathF.Max(1f, cells.GetCellWeight(cell));
    }

    [System(Schedule.FixedUpdate)]
    [After(typeof(Chase2D), nameof(LookAhead))]
    private static void Walk(
        ref LocalTransform2D place, ref BodyVelocity2D velocity, ref AvoidanceVelocity2D avoiding, ref Chaser2D chaser, in PathAgent2D agent, ResMut<UiPages> pages, Res<SceneEntities> scene)
    {
        if (!agent.Link.IsNull)
        {
            place.Translation = agent.Next;
            velocity.Linear = avoiding.Preferred = avoiding.Safe = Vector2.Zero;
            chaser.Crossings++;
            return;
        }

        var avoids = pages.Value[scene.Value["panel"]].Get(s_avoidance, true);
        var way = agent.Next - place.Translation;
        var wanted = agent.State switch
        {
            PathAgentState.Following when way.LengthSquared() > 1e-4f => Vector2.Normalize(way) * (chaser.Speed / chaser.Mud),
            // It makes way for those who come later, and walks back to its spot after.
            PathAgentState.Arrived when avoids => ((agent.Target - place.Translation) * 4f).LimitLength(chaser.Speed),
            _ => Vector2.Zero,
        };
        velocity.Linear = avoids ? avoiding.Safe : wanted; // the safe one was worked out after the last step, for this one
        avoiding.Preferred = wanted;
    }

    [System(Schedule.FixedUpdate)]
    private static void Roll(ref LocalTransform2D place, ref AvoidanceObstacle2D obstacle, ref Rolling rolling, Res<ScheduleTime> time)
    {
        var goal = rolling.Back ? rolling.A : rolling.B;
        var way = goal - place.Translation;
        if (way.Length() <= rolling.Speed * (float)time.Value.Delta)
        {
            place.Translation = goal;
            rolling.Back = !rolling.Back;
            obstacle.Velocity = Vector2.Zero;
            return;
        }

        obstacle.Velocity = Vector2.Normalize(way) * rolling.Speed; // so that those who avoid it know where it goes
        place.Translation += obstacle.Velocity * time.Value.Delta;
    }

    [System]
    [With(typeof(ChaseTarget))]
    private static void MoveTarget(ref LocalTransform2D place, EventReader<ActionInput> input, Res<CanvasView> view, ResMut<UiPages> pages, Res<SceneEntities> scene)
    {
        foreach (ref readonly var it in input)
        {
            if (it.Action == s_click && it.Pressed && !pages.Value[scene.Value["panel"]].Get(s_walls, false))
                place.Translation = view.Value.ToCanvas(it.Position);
        }
    }

    [System]
    [With(typeof(ChaseTarget))]
    private static void Tell(
        ResMut<ServerRegistry> servers, ResMut<BorrowedSettings> settings, ResMut<UiPages> pages, Res<SceneEntities> scene, Lookup<PathAgent2D> agents, Lookup<Chaser2D> chasers,
        Lookup<WalkableArea2D> areas)
    {
        var values = pages.Value[scene.Value["panel"]];
        if (servers.Value.Get<NavigationServer2D>() is { } navigation)
            settings.Value.For(scene.Value).Set(navigation, static n => n.DebugDrawEnabled, static (n, on) => n.DebugDrawEnabled = on, values.Get(s_debug, true));

        int total = 0, arrived = 0, crossings = 0;
        foreach (var id in s_chasers)
        {
            if (scene.Value.Find(id) is not { IsNull: false } chaser)
                break;
            total++;
            arrived += agents[chaser].State == PathAgentState.Arrived ? 1 : 0;
            crossings += chasers[chaser].Crossings;
        }

        values.Set(s_total, total);
        values.Set(s_arrived, arrived);
        if (scene.Value.Find("hall") is not { IsNull: false } hall)
            return;
        values.Set(s_crossings, crossings);
        values.Get(s_bake, "");
        values.Set(s_polygons, areas[hall].Mesh.Value!.PolygonCount + areas[scene.Value["bank"]].Mesh.Value!.PolygonCount);
    }

    [System]
    private static void SetGrid(ref WalkableGrid2D grid, ref MazeWalls walls, ResMut<UiPages> pages, Res<SceneEntities> scene)
    {
        if (!walls.Copied) // clicks change the cells: the next visit of the scene starts with those of its file
            (grid.Cells, walls.Copied) = (ResourceHandle.Of((NavigationGridData)grid.Cells.Value!.Duplicate()), true);
        var values = pages.Value[scene.Value["panel"]];
        grid.DiagonalMode = values.Get(s_diagonal, "none") switch
        {
            "always" => GridDiagonalMode.Always,
            "never" => GridDiagonalMode.Never,
            "one" => GridDiagonalMode.AtLeastOneWalkable,
            _ => GridDiagonalMode.OnlyIfNoObstacles,
        };
        grid.Heuristic = values.Get(s_heuristic, "octile") switch
        {
            "euclidean" => GridHeuristic.Euclidean,
            "manhattan" => GridHeuristic.Manhattan,
            "chebyshev" => GridHeuristic.Chebyshev,
            _ => GridHeuristic.Octile,
        };
        grid.Jumping = values.Get(s_jumping, false);
    }

    /// <summary>A body for the chasers and a wall in the grid, which has all of them look for new paths. The walls of the maze stay.</summary>
    [System]
    [After(typeof(Chase2D), nameof(SetGrid))]
    [With(typeof(MazeWalls))]
    private static void AddWall(
        Entity entity, in WalkableGrid2D grid, in LocalTransform2D place, EventReader<ActionInput> input, Res<CanvasView> view, ResMut<UiPages> pages, Res<SceneEntities> scene, Commands commands)
    {
        foreach (ref readonly var it in input)
        {
            if (it.Action != s_click || !it.Pressed || !pages.Value[scene.Value["panel"]].Get(s_walls, false))
                continue;
            var cell = grid.CellAt(place.Translation, view.Value.ToCanvas(it.Position));
            if (grid.Cells.Value is not { } cells || !cells.Region.HasPoint(cell) || cells.IsCellSolid(cell))
                continue;
            cells.SetCellSolid(cell, true);
            var wall = commands.Spawn(new LocalTransform2D(grid.CenterOf(Vector2.Zero, cell)), new Parent(entity), new AddedWall { Cell = cell });
            Navigation2DScene.MakeWall(new Vector2I(1, 1), out var body, out var shape, out var obstacle, out var look);
            commands.Add(wall, body);
            commands.Add(wall, shape);
            commands.Add(wall, obstacle);
            commands.Add(wall, look);
            commands.Add(wall, new DrawOrder(3));
        }
    }

    [System]
    [After(typeof(Chase2D), nameof(AddWall))]
    private static void TakeWall(
        Entity entity, ref AddedWall wall, in Parent maze, EventReader<ActionInput> input, Res<CanvasView> view, ResMut<UiPages> pages, Res<SceneEntities> scene, Lookup<WalkableGrid2D> grids,
        Lookup<LocalTransform2D> places, Commands commands)
    {
        if (!wall.Stands) // since the click that put it there
        {
            wall.Stands = true;
            return;
        }

        foreach (ref readonly var it in input)
        {
            var grid = grids[maze.Value];
            if (it.Action != s_click || !it.Pressed || !pages.Value[scene.Value["panel"]].Get(s_walls, false)
                || grid.CellAt(places[maze.Value].Translation, view.Value.ToCanvas(it.Position)) != wall.Cell)
                continue;
            grid.Cells.Value!.SetCellSolid(wall.Cell, false);
            commands.Despawn(entity);
        }
    }

    /// <summary>Bakes the ground again when "Bake again" is pressed or the pond is to be cut out or not.</summary>
    [System]
    private static void Bake(World world, EventReader<UiAction> actions, Res<SceneEntities> scene, ResMut<UiPages> pages)
    {
        if (scene.Value.Find("pond") is not { IsNull: false } lake || !world.Has<Pond>(lake))
            return;
        var values = pages.Value[scene.Value["panel"]];
        var cuts = values.Get(s_pond, true);
        var again = cuts != world.Read<AvoidanceObstacle2D>(lake).CutsGround;
        foreach (ref readonly var it in actions)
            again |= it.Action == s_rebake;
        if (!again)
            return;

        world.Get<AvoidanceObstacle2D>(lake).CutsGround = cuts;
        ref var pond = ref world.Get<Pond>(lake);
        var started = Stopwatch.GetTimestamp();
        foreach (var ground in (ReadOnlySpan<Entity>)[scene.Value["hall"], scene.Value["bank"]])
        {
            ref var area = ref world.Get<WalkableArea2D>(ground);
            if (!pond.OwnsGround) // the next visit of the scene starts with the ground of its file
                area.Mesh = ResourceHandle.Of((NavigationPolygon)area.Mesh.Value!.Duplicate());
            if (!GroundBaker.Bake(world, ground, out var error))
                Log.Warning($"Navigation Mesh 2D: {error}");
        }

        pond.OwnsGround = true;
        values.Set(s_bake, string.Create(CultureInfo.InvariantCulture, $"{Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.0} ms"));
    }

    /// <summary>A colour from the Demo's palette for <paramref name="t"/> (0–1).</summary>
    public static Vector4 ColorFor(float t)
    {
        Vector4[] palette = [new(0.98f, 0.8f, 0.08f, 1), new(0.2f, 0.83f, 0.6f, 1), new(0.27f, 0.55f, 0.94f, 1), new(0.91f, 0.36f, 0.25f, 1)];
        var f = Math.Clamp(t, 0f, 1f) * (palette.Length - 1);
        var i = Math.Min((int)f, palette.Length - 2);
        return Vector4.Lerp(palette[i], palette[i + 1], f - i);
    }

    /// <summary>Spawns the chasers of a scene and the target they go to: the first on it, five on a ring around it and the rest on a wider one.</summary>
    /// <param name="start">Where the chaser of a number stands first.</param>
    internal static void SpawnChasers(World world, Dictionary<string, Entity> ids, Vector2 target, int count, Func<int, Vector2> start, float innerRing, float outerRing)
    {
        ids["target"] = world.Spawn(
            new LocalTransform2D(target),
            Drawn(new DemoShape { Kind = DemoShapeKind.Circle, Radius = 9f, Color = new Vector4(1f, 0.45f, 0.85f, 0.9f), Outline = new Vector4(1, 1, 1, 0.8f), OutlineWidth = 2f }),
            new DrawOrder(4),
            new ChaseTarget());
        for (var i = 0; i < count; i++)
        {
            var color = ColorFor(i / (float)count);
            var chaser = ids[s_chasers[i]] = world.Spawn(
                new LocalTransform2D(start(i)),
                new Body2D(BodyMode.Kinematic) { Layer = 2, Mask = 1 },
                new Collider2D(new CircleShape2D { Radius = 9f }),
                new Character2D());
            world.Add(chaser, new BodyVelocity2D());
            world.Add(chaser, new PathAgent2D(target) { PathDesiredDistance = 14f, TargetDesiredDistance = 10f });
            world.Add(chaser, new AvoidanceAgent2D(radius: 10f, maxSpeed: 150f) { NeighborDistance = 96f, MaxNeighbors = 8 });
            world.Add(chaser, new AvoidanceVelocity2D());
            world.Add(chaser, new Chaser2D { Spot = Spot(i) });
            world.Add(chaser, Drawn(new DemoShape { Kind = DemoShapeKind.Circle, Radius = 9f, Color = color, Outline = new Vector4(0, 0, 0, 0.4f), OutlineWidth = 2f }));
            world.Add(chaser, new DrawOrder(5));
        }

        Vector2 Spot(int i)
        {
            if (i == 0)
                return Vector2.Zero;
            var inner = Math.Min(5, count - 1);
            var angle = i <= inner ? (i - 1) * MathF.Tau / inner : (i - 1 - inner + 0.5f) * MathF.Tau / (count - 1 - inner);
            return Rounded(new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * (i <= inner ? innerRing : outerRing));
        }
    }
}
