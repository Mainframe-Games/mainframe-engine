using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo.Tests;

/// <summary>Navigation A* 2D: the saved grid is what a bake of the walls gives, the chasers reach the target while they avoid each other and the boulder, clicked walls send them round, and the controls.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class Navigation2DSceneTests() : SceneTest("navigation_2d", static servers =>
{
    servers.Register(new PhysicsServer2D(new PhysicsSettings2D()));
    servers.Register(new NavigationServer2D());
})
{
    private NavigationServer2D Navigation => Servers.Get<NavigationServer2D>()!;

    private WalkableGrid2D Grid => Read<WalkableGrid2D>("grid");

    private NavigationGridData Cells => Grid.Cells.Value!;

    private int Arrived => Panel.Get<int>("arrived");

    private Vector2 PlaceOf(string id) => Read<LocalTransform2D>(id).Translation;

    [Fact]
    public void TheSavedGridIsWhatABakeOfTheWallsGives()
    {
        var saved = Navigation2DScene.BakedData();
        Assert.Equal(saved.Solid, Cells.Solid);
        Assert.Equal(Navigation2DScene.Walls.Sum(w => w.Area), Cells.SolidCount);
        Assert.Equal(Navigation2DScene.MudWeight, Cells.GetCellWeight(new Vector2I(7, 10)));
        Assert.True(GroundBaker.Bake(World, this["grid"], out var error), error);
        Assert.Equal(saved.Solid, Cells.Solid);
    }

    [Fact]
    public void ChasersWalkTheMazeToTheTargetApartAndOffTheBoulder()
    {
        // Avoidance keeps centres 20 px apart (a few px of slack where a body slides along a wall instead), and 24 px from the 14 px boulder.
        Assert.Equal(Navigation2DScene.ChaserCount, Panel.Get<int>("total"));
        var closest = float.PositiveInfinity;
        var closestBoulder = float.PositiveInfinity;
        var boulder = PlaceOf("boulder");
        var places = new Vector2[Navigation2DScene.ChaserCount];
        for (var tick = 0; tick < 60 * 30 && Arrived < places.Length; tick++)
        {
            Tick();
            for (var i = 0; i < places.Length; i++)
            {
                places[i] = PlaceOf($"chaser{i}");
                closestBoulder = MathF.Min(closestBoulder, Vector2.Distance(places[i], PlaceOf("boulder")));
                for (var j = 0; j < i; j++)
                    closest = MathF.Min(closest, Vector2.Distance(places[i], places[j]));
            }
        }

        Assert.Equal(places.Length, Arrived);
        Assert.All(places, p => Assert.True(p.X > Navigation2DScene.Origin.X + 20 * Navigation2DScene.Cell)); // past the last wall
        Assert.True(closest >= 17f, $"closest chasers {closest}");
        Assert.True(closestBoulder >= 21f, $"closest to the boulder {closestBoulder}");
        Assert.NotEqual(boulder, PlaceOf("boulder"));
    }

    [Fact]
    public void WithoutAvoidanceTheyArriveToo()
    {
        Panel.Set("avoidance", false);
        for (var tick = 0; tick < 60 * 30 && Arrived < Navigation2DScene.ChaserCount; tick++)
            Tick();
        Assert.Equal(Navigation2DScene.ChaserCount, Arrived);
    }

    [Fact]
    public void ClickedWallsSendTheChasersRoundAndCanBeRemoved()
    {
        ClickOn(new Vector2I(2, 12)); // the switch is off: it moves the target
        Assert.True(Vector2.Distance(CenterOf(new Vector2I(2, 12)), PlaceOf("target")) < 0.01f);
        ClickOn(new Vector2I(23, 7));

        Panel.Set("walls", true);
        var target = PlaceOf("target");
        var bodies = World.Query<Body2D>().EntityCount;
        var path = Path();
        // The gap in the first wall: they have to go round below it.
        ClickOn(new Vector2I(5, 9));
        ClickOn(new Vector2I(5, 10));
        ClickOn(new Vector2I(5, 1)); // the maze's own wall
        ClickOn(new Vector2I(-2, 5)); // outside
        Assert.Equal((target, bodies + 2), (PlaceOf("target"), World.Query<Body2D>().EntityCount));
        Assert.True(Cells.IsCellSolid(new Vector2I(5, 9)) && Cells.IsCellSolid(new Vector2I(5, 10)) && Cells.IsCellSolid(new Vector2I(5, 1)));
        Assert.NotEqual(path, Path());

        ClickOn(new Vector2I(5, 9));
        Assert.False(Cells.IsCellSolid(new Vector2I(5, 9)));
        Assert.Equal(bodies + 1, World.Query<Body2D>().EntityCount);

        Tree.Show(DemoScenes.ById("basic_2d")!);
        Tick();
        Assert.Equal(0, World.Query<Body2D>().EntityCount); // the added one too
        Tree.Show(DemoScenes.ById("navigation_2d")!);
        Tick(3);
        Assert.Equal(Navigation2DScene.BakedData().Solid, Cells.Solid);
    }

    [Fact]
    public void ThePanelSetsTheGridAndTheDebugDraw()
    {
        Assert.True(Navigation.DebugDrawEnabled); // the scene turns it on
        Assert.Equal((GridDiagonalMode.OnlyIfNoObstacles, GridHeuristic.Octile, false), (Grid.DiagonalMode, Grid.Heuristic, Grid.Jumping));
        Panel.Set("diagonal", "always");
        Panel.Set("heuristic", "manhattan");
        Panel.Set("jumping", true);
        Panel.Set("debug", false);
        Tick();
        Assert.Equal((GridDiagonalMode.Always, GridHeuristic.Manhattan, true), (Grid.DiagonalMode, Grid.Heuristic, Grid.Jumping));
        Assert.False(Navigation.DebugDrawEnabled);

        Panel.Set("debug", true);
        Tick();
        Tree.Show(DemoScenes.ById("basic_2d")!);
        Tick(2);
        Assert.False(Navigation.DebugDrawEnabled); // as it was before the scene
    }

    private Vector2 CenterOf(Vector2I cell) => Grid.CenterOf(Navigation2DScene.Origin, cell);

    private void ClickOn(Vector2I cell) => Click(World.Resource<CanvasView>().ToWindow.TransformPoint(CenterOf(cell)));

    private Vector2[] Path() => Navigation.PathOf(Read<PathAgent2D>("chaser0"))!.Points.ToArray();
}
