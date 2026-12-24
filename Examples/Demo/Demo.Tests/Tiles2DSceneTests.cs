using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo.Tests;

/// <summary>Tiles 2D: the generated atlas and tile set, the level's layers, the hero walking the map, the shadow chasing it over the ground between the walls, and the controls.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class Tiles2DSceneTests() : SceneTest("tiles_2d", static servers =>
{
    servers.Register(new PhysicsServer2D(new PhysicsSettings2D()));
    servers.Register(new NavigationServer2D());
})
{
    private TileMap Walls => Read<TileLayer>("walls").Map.Value!;

    private Vector2 PlaceOf(string id) => Read<LocalTransform2D>(id).Translation;

    [Fact]
    public void TheCommittedAtlasAndTileSetAreTheGeneratedOnes()
    {
        var png = Png.ReadRgba8(ContentPaths.Resolve(Tiles2DScene.AtlasPath));
        Assert.Equal((TilesArt.Width, TilesArt.Height), (png.Width, png.Height));
        Assert.Equal(TilesArt.Pixels(), png.Pixels);

        var set = ResourceLoader.Load<TileSet>(Tiles2DScene.TileSetPath);
        try
        {
            var source = set.GetSource(0)!;
            Assert.Equal(8, source.Tiles.Length);
            Assert.Single(set.PhysicsLayers);
            var surface = set.GetCustomDataLayerByName("surface");
            Assert.Equal("stone", source.GetTileData(TilesArt.Stone).GetCustomString(surface));
            Assert.Equal(TilesArt.Cell, source.GetTileData(TilesArt.Canopy).YSortOrigin);
            Assert.Equal(8, source.GetTileData(TilesArt.Bush).Collision[0].Points.Length);
        }
        finally
        {
            set.Release();
        }
    }

    [Fact]
    public void TheLevelFillsThreeLayers()
    {
        Assert.Equal(Tiles2DScene.Level.Length * Tiles2DScene.Level[0].Length, Read<TileLayer>("ground").Map.Value!.UsedCellCount);
        Assert.Equal(Tiles2DScene.Level.Sum(row => row.Count(c => c is '#' or '~')), Walls.UsedCellCount);
        Assert.Equal(new Rect2I(0, 0, 42, 20), Walls.GetUsedRect());
    }

    [Fact]
    public void TheHeroWalksTheMapAndTellsTheSurface()
    {
        var start = PlaceOf("hero");
        var surfaces = new HashSet<string>();
        for (var i = 0; i < 600; i++)
        {
            Tick();
            surfaces.Add(Panel.Get<string>("surface")!);
            Assert.True(Walls.GetCell(Walls.LocalToMap(PlaceOf("hero"))).IsEmpty);
        }

        Assert.True(Vector2.Distance(start, PlaceOf("hero")) > 20f, $"the hero stayed at {PlaceOf("hero")}");
        Assert.Contains("dirt", surfaces);
        Assert.Equal("run", Read<SpriteAnimator>("hero figure").Animation.Value);

        Panel.Set("autopilot", false);
        Tick(5);
        Assert.Equal("idle", Read<SpriteAnimator>("hero figure").Animation.Value);
    }

    [Fact]
    public void TheShadowChasesTheHeroRoundWallsAndWater()
    {
        Panel.Set("autopilot", false); // it stands still
        Assert.True(Vector2.Distance(PlaceOf("shadow"), PlaceOf("hero")) > 300f);
        for (var i = 0; i < 1500; i++)
        {
            Tick();
            var cell = Walls.LocalToMap(PlaceOf("shadow"));
            Assert.True(Walls.GetCell(cell).IsEmpty, $"the shadow stepped on {cell} at tick {i}");
        }

        Assert.True(Vector2.Distance(PlaceOf("shadow"), PlaceOf("hero")) <= 15f, $"the shadow stopped at {PlaceOf("shadow")}, the hero is at {PlaceOf("hero")}");
    }

    [Fact]
    public void AClickOnTheShadowsPathPutsAWallThereThatItGoesRound()
    {
        Panel.Set("autopilot", false);
        Tick(30);
        var cell = LongestLeg();
        Assert.Contains(cell, CellsOfPath());
        var before = Panel.Get<int>("walls");
        ClickOn(cell);
        Assert.False(Walls.GetCell(cell).IsEmpty);
        Assert.Equal(before + 1, Panel.Get<int>("walls"));
        Tick(2);
        Assert.DoesNotContain(cell, CellsOfPath());
        Assert.Equal(PathAgentState.Following, Read<PathAgent2D>("shadow").State);

        ClickOn(cell); // and away again
        Assert.Equal(before, Panel.Get<int>("walls"));
        ClickOn(Walls.LocalToMap(PlaceOf("hero"))); // not where somebody stands
        Assert.Equal(before, Panel.Get<int>("walls"));
    }

    [Fact]
    public void TheControlsSortTheObjectsAndShowWhatIsSolid()
    {
        Panel.Set("ysort", false);
        Panel.Set("collision", true);
        Panel.Set("navigation", true);
        Tick();
        Assert.False(Read<TileLayer>("objects").Map.Value!.YSortEnabled);
        Assert.True(Servers.Get<PhysicsServer2D>()!.DebugDrawEnabled);
        Assert.True(Servers.Get<NavigationServer2D>()!.DebugDrawEnabled);
        Tree.Show(DemoScenes.ById("sprites_2d")!);
        Tick(2);
        Assert.False(Servers.Get<PhysicsServer2D>()!.DebugDrawEnabled);
        Assert.False(Servers.Get<NavigationServer2D>()!.DebugDrawEnabled);
    }

    private void ClickOn(Vector2I cell) => Click(World.Resource<CanvasView>().ToWindow.TransformPoint(Walls.MapToLocal(cell)));

    private ReadOnlySpan<Vector2> Path() => Servers.Get<NavigationServer2D>()!.PathOf(Read<PathAgent2D>("shadow"))!.Points;

    // Paths have only their corners: the cell halfway along the longest leg.
    private Vector2I LongestLeg()
    {
        var points = Path();
        var leg = 0;
        for (var i = 1; i < points.Length - 1; i++)
        {
            if (Vector2.Distance(points[i], points[i + 1]) > Vector2.Distance(points[leg], points[leg + 1]))
                leg = i;
        }

        return Walls.LocalToMap((points[leg] + points[leg + 1]) * 0.5f);
    }

    // The cells its path goes through, looked at every pixel.
    private HashSet<Vector2I> CellsOfPath()
    {
        var points = Path();
        var cells = new HashSet<Vector2I>();
        for (var i = 0; i + 1 < points.Length; i++)
        {
            var steps = Math.Max(1, (int)Vector2.Distance(points[i], points[i + 1]));
            for (var s = 0; s <= steps; s++)
                cells.Add(Walls.LocalToMap(Vector2.Lerp(points[i], points[i + 1], s / (float)steps)));
        }

        return cells;
    }
}
