using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;

namespace Demo;

/// <summary>
/// Tiles 2D: three <see cref="TileLayer"/>s painted from a small ASCII level with one generated atlas (<see cref="TilesArt"/>, <c>Assets/Tiles2D/tiles.png</c> + the
/// <see cref="TileSet"/> <c>tiles.mfres</c>): the ground (grass, paths, flowers), the walls (what blocks: stone and water, with full-tile collision) and the y-sorted objects
/// (trees whose canopy sorts at the trunk's base, bushes with polygon collision). The Sprites 2D hero (<see cref="TileHero"/>) sorts among them, so it walks behind and in
/// front of the trees; a camera follows it. A <see cref="TileShadow"/> chases it over the ground that the walls leave (<see cref="WalkableTiles2D"/>). <see cref="Tiles2D"/>
/// has what moves, the controls, and the click that adds or removes a wall.
/// </summary>
public static class Tiles2DScene
{
    public const string AtlasPath = "Assets/Tiles2D/tiles.png";
    public const string TileSetPath = "Assets/Tiles2D/tiles.mfres";

    /// <summary>The level: # wall, . grass, = path, ~ water, * flowers, T tree (canopy above), b bush, @ hero start, s shadow start.</summary>
    public static readonly string[] Level =
    [
        "##########################################",
        "#....*....T........====.........T....*...#",
        "#..T...........b...=..=....T.............#",
        "#.......~~~~~......=..=.........b....T...#",
        "#...*..~~~~~~~.....=..=..............*...#",
        "#.......~~~~~...T..=..=====......T.......#",
        "#..b.........=======......=..............#",
        "#.....T......=.....#####..=....b....T....#",
        "#............=.....#...#..=..............#",
        "#..==========@.....#...#..=====....*.....#",
        "#..=...............##.##......=..........#",
        "#..=....T....b...........T....=....T..b..#",
        "#..=.....................*....=..........#",
        "#..=======.....T.....b........=====......#",
        "#........=...........~~~~~........=..T...#",
        "#..T.....=.....*....~~~~~~~.......=......#",
        "#........==========.~~~~~~~..T....=......#",
        "#...b..............~~~~~~~........=..*...#",
        "#.........T.....*.........b.......=.....s#",
        "##########################################",
    ];

    public static EntityScene Build()
    {
        using var world = new World();
        var tiles = ResourceLoader.Load<TileSet>(TileSetPath);
        var ground = new TileMap { TileSet = tiles };
        var walls = new TileMap { TileSet = tiles };
        var objects = new TileMap { TileSet = tiles, YSortEnabled = true };
        var start = Vector2.Zero;
        var shadowStart = Vector2.Zero;
        for (var y = 0; y < Level.Length; y++)
        {
            for (var x = 0; x < Level[y].Length; x++)
            {
                var cell = new Vector2I(x, y);
                var c = Level[y][x];
                ground.SetCell(cell, 0, c switch
                {
                    '=' or '@' => TilesArt.Path,
                    '*' => TilesArt.Flowers,
                    _ => TilesArt.Grass,
                }, (x * 7 + y * 3) % 5 == 0 && c == '.' ? TileSetAtlasSource.TransformFlipH : 0);
                switch (c)
                {
                    case '#':
                        walls.SetCell(cell, 0, TilesArt.Stone);
                        break;
                    case '~':
                        walls.SetCell(cell, 0, TilesArt.Water);
                        break;
                    case 'T':
                        objects.SetCell(cell + new Vector2I(0, -1), 0, TilesArt.Canopy);
                        objects.SetCell(cell, 0, TilesArt.Trunk);
                        break;
                    case 'b':
                        objects.SetCell(cell, 0, TilesArt.Bush);
                        break;
                    case '@':
                        start = ground.MapToLocal(cell) + new Vector2(0, 6);
                        break;
                    case 's':
                        shadowStart = ground.MapToLocal(cell) + new Vector2(0, 6);
                        break;
                }
            }
        }

        var ids = new Dictionary<string, Entity>();
        Layer("ground", ground, 0);
        world.Add(Layer("walls", walls, 1), new WalkableTiles2D());
        world.Add(ids["walls"], new WallPaint());
        Layer("objects", objects, 2);

        var hero = ids["hero"] = world.Spawn(
            new LocalTransform2D(start),
            new Body2D(BodyMode.Kinematic),
            new Collider2D(new CircleShape2D { Radius = 4 }, new Vector2(0, -3)),
            new Character2D { MotionMode = CharacterMotionMode2D.Floating });
        world.Add(hero, new BodyVelocity2D());
        world.Add(hero, new TileHero { Ground = ResourceHandle.Of(ground) });
        Figure("hero figure", hero, new(1f, 1f, 1f));
        ids["camera"] = world.Spawn(new LocalTransform2D(), new Parent(hero), new CameraView2D
        {
            Zoom = new Vector2(3),
            Smoothing = 6,
            LimitMin = Vector2.Zero,
            LimitMax = new Vector2(Level[0].Length, Level.Length) * TilesArt.Cell,
        });

        // 16 px cells: never skip a corner.
        var shadow = ids["shadow"] = world.Spawn(new LocalTransform2D(shadowStart), new PathAgent2D(shadowStart) { PathDesiredDistance = 4f }, new TileShadow());
        Figure("shadow figure", shadow, new(0.25f, 0.2f, 0.4f, 0.85f)); // a dark copy of the hero
        ids["panel"] = world.Spawn(Panel("Assets/Tiles2D/panel.rml"));
        return EntityScene.FromWorld(world, ids);

        Entity Layer(string id, TileMap map, int z) => ids[id] = world.Spawn(new LocalTransform2D(), new TileLayer(ResourceHandle.Of(map)), new DrawOrder(z), Sprites2DScene.Sharp);

        // Smaller than its sheet, which its walker is not. It sorts by where its walker is: the feet.
        void Figure(string id, Entity walker, MainframeEngine.Color color)
        {
            var frames = ResourceHandle.Of(ResourceLoader.Load<SpriteFrames>(Sprites2DScene.FramesPath));
            var figure = ids[id] = world.Spawn(
                new LocalTransform2D(default, 0f, new Vector2(0.75f)), new Parent(walker), new Sprite { Offset = Sprites2DScene.Feet, Color = color }, new SpriteAnimator(frames, "idle"));
            world.Add(figure, new DrawOrder(2) { Sort = DepthSort.ByY });
            world.Add(figure, Sprites2DScene.Sharp);
            world.Add(figure, new WalkingFigure());
        }
    }

    /// <summary>The tile set: one physics layer (stone, water: full tiles; trunks and bushes: polygons) and "surface" data.</summary>
    public static TileSet CreateTileSet(Texture2D atlas)
    {
        var set = new TileSet { TileSize = new Vector2I(TilesArt.Cell, TilesArt.Cell) };
        set.AddPhysicsLayer();
        var surface = set.AddCustomDataLayer("surface", CustomDataType.String);
        var source = new TileSetAtlasSource { Texture = atlas, TextureRegionSize = set.TileSize };
        set.AddSource(source);
        for (var y = 0; y < TilesArt.Rows; y++)
            for (var x = 0; x < TilesArt.Columns; x++)
                source.CreateTile(new Vector2I(x, y));

        source.GetOrCreateTileData(TilesArt.Grass).SetCustomData(surface, "grass");
        source.GetOrCreateTileData(TilesArt.Flowers).SetCustomData(surface, "grass");
        source.GetOrCreateTileData(TilesArt.Path).SetCustomData(surface, "dirt");
        var stone = source.GetOrCreateTileData(TilesArt.Stone);
        stone.SetCustomData(surface, "stone");
        stone.Collision = [TileCollisionPolygon.FullTile(set.TileSize)];
        var water = source.GetOrCreateTileData(TilesArt.Water);
        water.SetCustomData(surface, "water");
        water.Collision = [TileCollisionPolygon.FullTile(set.TileSize)];
        source.GetOrCreateTileData(TilesArt.Canopy).YSortOrigin = TilesArt.Cell; // sorts at the trunk's base
        source.GetOrCreateTileData(TilesArt.Trunk).AddCollisionPolygon(0, [new(-3, 2), new(3, 2), new(3, 8), new(-3, 8)]);
        var bush = source.GetOrCreateTileData(TilesArt.Bush);
        bush.AddCollisionPolygon(0, [new(-6, 1), new(-3, -2), new(3, -2), new(6, 1), new(6, 4), new(3, 7), new(-3, 7), new(-6, 4)]);
        bush.Probability = 0.5f;
        return set;
    }

    /// <summary>
    /// Writes <c>tiles.png</c> (+ its <c>.mfmeta</c>) and <c>tiles.mfres</c> under <paramref name="assets"/> and where the
    /// running game loads content from, like <see cref="Sprites2DScene.WriteAssets"/>.
    /// </summary>
    public static void WriteAssets(string assets)
    {
        var folder = Path.Combine(assets, "Tiles2D");
        var png = Path.Combine(folder, "tiles.png");
        TilesArt.Write(png);
        if (!File.Exists(png + ".mfmeta"))
            File.WriteAllText(png + ".mfmeta", "{\n  \"uid\": \"tex_7a3e91c40d25\"\n}"); // a fixed UID: the tile set references it
        var output = Path.GetDirectoryName(ContentPaths.Resolve(AtlasPath))!;
        Mirror(folder, output, "tiles.png", "tiles.png.mfmeta");
        AssetDatabase.Current.Scan();
        var atlas = ResourceLoader.Load<Texture2D>(AtlasPath);
        try
        {
            var uid = ResourceSaver.Save(CreateTileSet(atlas), TileSetPath);
            Mirror(output, folder, "tiles.mfres");
            Log.Info($"Wrote tiles.png and tiles.mfres ({uid})");
        }
        finally
        {
            atlas.Release();
        }
    }

    private static void Mirror(string from, string to, params string[] files)
    {
        if (string.Equals(Path.GetFullPath(from), Path.GetFullPath(to), StringComparison.Ordinal))
            return;
        Directory.CreateDirectory(to);
        foreach (var file in files)
            File.Copy(Path.Combine(from, file), Path.Combine(to, file), overwrite: true);
    }
}
