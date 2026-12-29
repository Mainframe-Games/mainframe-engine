using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>
/// The hero: a <see cref="Character2D"/> seen from above, walked with the move actions (WASD / arrows / left stick), or along a loop of places when nobody steers. It tells
/// the surface under its feet: the "surface" custom data of the ground's tile (footstep sounds would read it).
/// </summary>
[Component]
public struct TileHero
{
    /// <summary>What it walks on.</summary>
    public ResourceHandle<TileMap> Ground;

    /// <summary>Where it went in the last step, in pixels per second.</summary>
    public Vector2 Going { readonly get; internal set; }

    internal int Next;
}

/// <summary>
/// A dark copy of the hero that chases it. Its <see cref="PathAgent2D"/> finds the way over the ground between the walls, and a new one when a click adds or removes a wall.
/// It is not a body: it walks the path (through bushes, as shadows do) and waits a step away from the hero.
/// </summary>
[Component]
public struct TileShadow()
{
    /// <summary>In pixels per second: a little slower than the hero, so that it never quite catches up.</summary>
    public float Speed = 55f;

    /// <summary>In pixels: this near, it waits.</summary>
    public float CatchDistance = 14f;

    /// <inheritdoc cref="TileHero.Going"/>
    public Vector2 Going { readonly get; internal set; }
}

/// <summary>The picture of its <see cref="Parent"/>, a <see cref="TileHero"/> or <see cref="TileShadow"/>: it runs or stands as that does, and faces the way it goes.</summary>
[Component]
public struct WalkingFigure;

/// <summary>On the layer of the walls: a click adds a wall, or removes the wall or water there.</summary>
[Component]
public struct WallPaint
{
    internal bool Copied;
}

/// <summary>The Tiles 2D scene: the hero, its shadow, the walls that are clicked, and the controls.</summary>
public static partial class Tiles2D
{
    private static readonly StringName s_collision = "collision", s_ySort = "ysort", s_speed = "speed", s_autopilot = "autopilot", s_navigation = "navigation", s_chase = "chase";
    private static readonly StringName s_surface = "surface", s_walls = "walls", s_click = "click", s_idle = "idle", s_run = "run";

    // Along the level's paths (cells), out to the far corner and back: the hero passes trees, bushes, walls and water.
    private static readonly Vector2[] s_round = Cells([(13, 9), (13, 6), (19, 6), (19, 1), (22, 1), (22, 5), (26, 5), (26, 9), (30, 9), (30, 13),
        (34, 13), (34, 17), (34, 13), (30, 13), (30, 9), (26, 9), (26, 5), (22, 5), (22, 1), (19, 1), (19, 6), (13, 6)]);

    [System(Schedule.FixedUpdate)]
    private static void Steer(in LocalTransform2D place, ref BodyVelocity2D velocity, ref TileHero hero, Res<InputState> input, ResMut<UiPages> pages, Res<SceneEntities> scene)
    {
        hero.Going = velocity.Linear; // which the last step took what goes into a wall out of
        var values = pages.Value[scene.Value["panel"]];
        var way = input.Value.GetVector("move_left", "move_right", "move_up", "move_down");
        if (way == Vector2.Zero && values.Get(s_autopilot, true))
        {
            if (Vector2.Distance(s_round[hero.Next], place.Translation) < 4f)
                hero.Next = (hero.Next + 1) % s_round.Length;
            way = Vector2.Normalize(s_round[hero.Next] - place.Translation);
        }

        velocity.Linear = way * values.Get(s_speed, 70f);
    }

    [System(Schedule.FixedUpdate)]
    private static void Aim(ref PathAgent2D agent, in TileShadow shadow, Res<SceneEntities> scene, Lookup<LocalTransform2D> places) =>
        agent.Target = places[scene.Value["hero"]].Translation;

    [System(Schedule.FixedUpdate)]
    private static void Chase(ref LocalTransform2D place, in PathAgent2D agent, ref TileShadow shadow, ResMut<UiPages> pages, Res<SceneEntities> scene, Res<ScheduleTime> time)
    {
        shadow.Going = Vector2.Zero;
        if (!pages.Value[scene.Value["panel"]].Get(s_chase, true) || agent.State != PathAgentState.Following || Vector2.Distance(place.Translation, agent.Target) <= shadow.CatchDistance)
            return;
        var way = agent.Next - place.Translation;
        var stride = shadow.Speed * (float)time.Value.Delta;
        if (way.Length() > stride)
            way = Vector2.Normalize(way) * stride;
        place.Translation += way;
        shadow.Going = way / (float)time.Value.Delta;
    }

    [System]
    [With(typeof(WalkingFigure))]
    private static void Animate(ref SpriteAnimator animator, ref Sprite sprite, in Parent walker, Lookup<TileHero> heroes, Lookup<TileShadow> shadows)
    {
        var going = heroes.TryGet(walker.Value, out var hero) ? hero.Going : shadows[walker.Value].Going;
        animator.Animation = going.LengthSquared() > 25f ? s_run : s_idle;
        if (MathF.Abs(going.X) > 1f)
            sprite.FlipH = going.X < 0;
    }

    [System]
    private static void Paint(
        ref TileLayer walls, ref WallPaint paint, EventReader<ActionInput> input, Res<CanvasView> view, ResMut<UiPages> pages, Res<SceneEntities> scene, Lookup<LocalTransform2D> places)
    {
        if (walls.Map.Value is not { } map)
            return;
        if (!paint.Copied) // the next visit of the scene starts with the map of its file
        {
            map = (TileMap)map.Duplicate();
            (walls.Map, paint.Copied) = (ResourceHandle.Of(map), true);
        }

        foreach (ref readonly var it in input)
        {
            if (it.Action != s_click || !it.Pressed)
                continue;
            var cell = map.LocalToMap(view.Value.ToCanvas(it.Position));
            if (!map.GetCell(cell).IsEmpty)
                map.EraseCell(cell);
            else if (!IsAt(scene.Value["hero"]) && !IsAt(scene.Value["shadow"]))
                map.SetCell(cell, 0, TilesArt.Stone);

            bool IsAt(Entity walker) => map.LocalToMap(places[walker].Translation) == cell;
        }

        pages.Value[scene.Value["panel"]].Set(s_walls, map.UsedCellCount);
    }

    [System]
    private static void TellSurface(in LocalTransform2D place, in TileHero hero, ResMut<UiPages> pages, Res<SceneEntities> scene)
    {
        if (hero.Ground.Value is not { TileSet: { } set } ground)
            return;
        var layer = set.GetCustomDataLayerByName("surface");
        pages.Value[scene.Value["panel"]].Set(s_surface, ground.GetCellTileData(ground.LocalToMap(place.Translation))?.GetCustomString(layer) ?? "");
    }

    [System]
    [With(typeof(TileHero))]
    private static void Control(ResMut<ServerRegistry> servers, ResMut<BorrowedSettings> settings, ResMut<UiPages> pages, Res<SceneEntities> scene, Lookup<TileLayer> layers)
    {
        var values = pages.Value[scene.Value["panel"]];
        layers[scene.Value["objects"]].Map.Value!.YSortEnabled = values.Get(s_ySort, true);
        var borrowed = settings.Value.For(scene.Value);
        if (servers.Value.Get<PhysicsServer2D>() is { } physics)
            borrowed.Set(physics, static p => p.DebugDrawEnabled, static (p, on) => p.DebugDrawEnabled = on, values.Get(s_collision, physics.DebugDrawEnabled));
        if (servers.Value.Get<NavigationServer2D>() is { } navigation)
            borrowed.Set(navigation, static n => n.DebugDrawEnabled, static (n, on) => n.DebugDrawEnabled = on, values.Get(s_navigation, navigation.DebugDrawEnabled));
    }

    private static Vector2[] Cells(ReadOnlySpan<(int X, int Y)> cells)
    {
        var points = new Vector2[cells.Length];
        for (var i = 0; i < cells.Length; i++)
            points[i] = new Vector2(cells[i].X * TilesArt.Cell + TilesArt.Cell / 2, cells[i].Y * TilesArt.Cell + 11);
        return points;
    }
}
