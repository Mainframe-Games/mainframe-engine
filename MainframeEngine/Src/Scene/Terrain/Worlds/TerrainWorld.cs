using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// A generated land that is far larger than one terrain (docs/worlds/terrain-worlds.md). The steps of its <see cref="Recipe"/> that need all of the land at once, such as rivers, run on a
/// coarse map of it, which is kept in a folder beside the file. The tiles are made from the map in full detail while the game runs, on workers, as the cells of
/// <see cref="StreamedCells"/> (<see cref="StreamedCells.Land"/>).
/// </summary>
[EditorIcon("mountain")]
public sealed partial class TerrainWorld : Resource
{
    /// <summary>Most points along a side of the map.</summary>
    public const int MaxMapSide = 4097;

    private readonly Lock _gate = new();
    private TerrainWorldMap? _map;
    private RiverTrench[] _trenches = [];

    /// <summary>The steps and surfaces. Its <see cref="TerrainRecipe.VertexSpacing"/> is that of the tiles; its size does not count.</summary>
    [Export]
    public TerrainRecipe? Recipe { get; set; }

    /// <summary>Metres along each side of the whole land.</summary>
    [Export(Range = "256,32768,256")]
    public int SizeMeters { get; set; } = 8192;

    /// <summary>Metres along each side of a tile.</summary>
    [Export(Range = "32,2048,32")]
    public int TileMeters { get; set; } = 256;

    /// <summary>Metres between two points of the coarse map. Finer rivers and valleys take four times as long for each half.</summary>
    [Export(Range = "1,16,1")]
    public int MapSpacing { get; set; } = 4;

    /// <summary>Metres between two points of the stand-ins that are drawn far away.</summary>
    [Export(Range = "2,64,2")]
    public int FarSpacing { get; set; } = 8;

    /// <summary>Where there is no ground, for caves: their <see cref="TerrainHole.Position"/> is in the world. The stand-ins far away have none.</summary>
    [Export]
    public List<TerrainHole> Holes { get; set => field = value ?? []; } = [];

    /// <summary>What the ground is drawn with: one material for all tiles, with its layers in the order of the recipe's surfaces.</summary>
    [ExportGroup("Look")]
    [Export]
    public Material? Material { get; set; }

    /// <summary>What the lakes and rivers are drawn with; null for a <see cref="WaterMaterial3D"/>.</summary>
    [Export]
    public Material? WaterMaterial { get; set; }

    /// <summary>What grows on the tiles (<see cref="TerrainData.FoliageTypes"/>).</summary>
    [Export]
    public FoliageType[] FoliageTypes { get; set => field = value ?? []; } = [];

    /// <summary>
    /// Puts something on every tile and stand-in as it is made: trees, rocks, houses. Set by the game before the tiles come, and not saved. It runs on a worker, for several tiles at once,
    /// and has to give a tile the same things each time.
    /// </summary>
    public Action<TerrainTile>? Populate { get; set; }

    /// <summary>Above 1 keeps finer levels of detail of the tiles further away, below 1 drops them sooner.</summary>
    [Export(Range = "0.1,8,0.1")]
    public float LodBias { get; set; } = 1f;

    /// <summary>The lowest height that a tile can have. <see cref="MakeMap"/> sets it.</summary>
    [ExportGroup("Made")]
    [Export]
    public float HeightMin { get; set; }

    /// <summary>The highest one.</summary>
    [Export]
    public float HeightMax { get; set; }

    /// <summary>How deep the deepest lake is.</summary>
    [Export]
    public float MaxWaterDepth { get; set; } = 1f;

    /// <summary>A mark of the recipe that the map was made from, to say so when it has changed since.</summary>
    [Export]
    public string MadeFrom { get; set => field = value ?? ""; } = "";

    /// <summary>The rivers of the whole land, from its corner.</summary>
    [Export]
    public List<Curve3D> Rivers { get; set => field = value ?? []; } = [];

    /// <summary>Tiles along each side.</summary>
    public int TilesPerSide => SizeMeters / TileMeters;

    /// <summary>The first tile along X and Z. Tile (0, 0) has the origin of the world in its middle.</summary>
    public int FirstTile => -(TilesPerSide / 2);

    /// <summary>Whether a tile is one of the land's.</summary>
    /// <param name="tile">Where it is along X and Z.</param>
    public bool Has(Vector2I tile) => (uint)(tile.X - FirstTile) < (uint)TilesPerSide && (uint)(tile.Y - FirstTile) < (uint)TilesPerSide;

    /// <summary>The place in the world of the land's corner, which <see cref="Rivers"/> count from.</summary>
    public (double X, double Z) Corner => ((FirstTile - 0.5) * TileMeters, (FirstTile - 0.5) * TileMeters);

    /// <summary>Whether the map is there, in memory or as files.</summary>
    public bool HasMap => _map is not null || (MapFolder is { } folder && ContentFiles.Exists(Path.Combine(folder, TerrainWorldMap.HeightFile)));

    /// <summary>The folder of the map: beside the file, with <c>.map</c> for its extension. Null for a land that has no file.</summary>
    public string? MapFolder => ResourcePath is { } path ? Path.ChangeExtension(AssetDatabase.Current.ToAbsolutePath(path), ".map") : null;

    /// <summary>How high the ground is, by the map: without the small shapes that the tiles add. For a place to set something down before its tile is there. Reads the map the first time.</summary>
    /// <param name="x">Metres along X in the world.</param>
    /// <param name="z">Metres along Z.</param>
    public float HeightAt(double x, double z)
    {
        var (atX, atZ) = OnMap(x, z);
        return Map.HeightAt(atX, atZ);
    }

    /// <summary>The level of the lake at a place, or null where there is none.</summary>
    /// <inheritdoc cref="HeightAt" path="/param"/>
    public float? WaterLevelAt(double x, double z)
    {
        var (atX, atZ) = OnMap(x, z);
        return Map.LevelAt(atX, atZ);
    }

    private (float X, float Z) OnMap(double x, double z) => ((float)((x - Corner.X) / MapSpacing), (float)((z - Corner.Z) / MapSpacing));

    /// <summary>Whether the recipe is another one than the map was made from.</summary>
    public bool IsMapOutdated => MadeFrom != Mark();

    /// <summary>
    /// Runs the steps up to the last that needs the whole land, and sets <see cref="Rivers"/>, <see cref="HeightMin"/> and <see cref="HeightMax"/>. It takes some seconds up to a minute.
    /// Cancelled, all stays as it was.
    /// </summary>
    public void MakeMap(CancellationToken cancel = default)
    {
        Validate();
        var recipe = Recipe!;
        var side = SizeMeters / MapSpacing + 1;
        var details = FirstDetail(recipe);
        var apron = TerrainGenerator.ApronOf(recipe, 0, details);
        var field = new TerrainField(side + 2 * apron, MapSpacing, -apron * MapSpacing, -apron * MapSpacing, 0, cancel) { IsMap = true };
        TerrainGenerator.Run(recipe, field, 0, details);
        if (apron > 0)
        {
            var corner = new Vector3(-apron * MapSpacing, 0f, -apron * MapSpacing);
            field.Rivers.RemoveAll(river => !TerrainGenerator.Trim(river, corner, SizeMeters));
            var whole = field;
            field = new TerrainField(side, MapSpacing, 0f, 0f, 0, cancel) { IsMap = true };
            Copy(whole.Heights, field.Heights);
            Copy(whole.Ridges, field.Ridges);
            if (whole.DepositOrNull is { } deposit)
                Copy(deposit, field.Deposit);
            if (whole.FlowOrNull is { } flow)
                Copy(flow, field.Flow);
            if (whole.WaterOrNull is { } water)
                Copy(water, field.Water);
            field.Rivers.AddRange(whole.Rivers);

            void Copy(float[] from, float[] to) => TerrainGenerator.Middle(from, whole, apron, side).CopyTo(to, 0);
        }

        // The tiles add shapes of their own, which must fit in too.
        var (lowest, highest) = TerrainGenerator.Range(field.Heights);
        if (details < recipe.Steps.Count)
        {
            var around = TerrainGenerator.ApronOf(recipe, details, recipe.Steps.Count);
            var detailed = new TerrainField(side + 2 * around, MapSpacing, -around * MapSpacing, -around * MapSpacing, 0, cancel);
            for (var z = 0; z < detailed.Side; z++)
                for (var x = 0; x < detailed.Side; x++)
                    detailed.Heights[z * detailed.Side + x] = field.Heights[Math.Clamp(z - around, 0, side - 1) * side + Math.Clamp(x - around, 0, side - 1)];
            TerrainGenerator.Run(recipe, detailed, details, recipe.Steps.Count);
            var (low, high) = TerrainGenerator.Range(detailed.Heights);
            (lowest, highest) = (Math.Min(lowest, low), Math.Max(highest, high));
        }

        if (!float.IsFinite(lowest) || !float.IsFinite(highest))
            throw new InvalidDataException("The recipe gives a height that is no number. Look for a width or a spacing of 0 in its steps.");
        const float round = 32f;
        var deepest = 0f;
        foreach (var depth in field.WaterOrNull ?? [])
            deepest = Math.Max(deepest, depth);
        lock (_gate)
        {
            HeightMin = MathF.Floor((lowest - 16f) / round) * round;
            HeightMax = MathF.Ceiling((highest + 16f) / round) * round;
            MaxWaterDepth = MathF.Ceiling(deepest + 3f); // the channels of rivers go deeper into it
            Rivers = field.Rivers;
            MadeFrom = Mark();
            Take(TerrainWorldMap.From(field, HeightMin, HeightMax));
        }
    }

    /// <summary>Writes the map into <see cref="MapFolder"/>. Save the resource itself too: it has the rivers and the range of the heights.</summary>
    public void SaveMap() => Map.Save(MapFolder ?? throw new InvalidOperationException("The land has no file yet: save it first."));

    /// <summary>Checks the sizes.</summary>
    /// <exception cref="InvalidDataException">Something does not fit.</exception>
    public void Validate()
    {
        if (Recipe is not { } recipe)
            throw new InvalidDataException("The land has no recipe.");
        if (TileMeters <= 0 || SizeMeters < TileMeters || SizeMeters % TileMeters != 0)
            throw new InvalidDataException($"A land of {SizeMeters} m is no whole number of tiles of {TileMeters} m.");
        if (MapSpacing <= 0 || TileMeters % MapSpacing != 0 || SizeMeters / MapSpacing + 1 > MaxMapSide || SizeMeters / MapSpacing < 16)
            throw new InvalidDataException($"A map with a point every {MapSpacing} m does not fit {SizeMeters} m of land: it has 17 to {MaxMapSide} points a side, and a tile ends at a point.");
        if (FarSpacing < 2 || FarSpacing % 2 != 0 || TileMeters % FarSpacing != 0 || TileMeters / FarSpacing < 2)
            throw new InvalidDataException($"Stand-ins with a point every {FarSpacing} m do not fit tiles of {TileMeters} m.");
        if (!(recipe.VertexSpacing > 0f) || MapSpacing % recipe.VertexSpacing != 0f)
            throw new InvalidDataException($"The {MapSpacing} m between two points of the map are no whole number of the {recipe.VertexSpacing} m between two of a tile.");
        NewTile().Validate();
    }

    // What comes after the last step that needs the whole land is done tile by tile.
    private static int FirstDetail(TerrainRecipe recipe)
    {
        for (var i = recipe.Steps.Count - 1; i >= 0; i--)
            if (recipe.Steps[i] is { Enabled: true, NeedsWholeMap: true })
                return i + 1;
        return 0;
    }

    private TerrainWorldMap Map
    {
        get
        {
            if (_map is { } known)
                return known;
            lock (_gate)
            {
                if (_map is { } made)
                    return made;
                Validate();
                if (MapFolder is { } folder && TerrainWorldMap.Load(folder, SizeMeters / MapSpacing + 1, HeightMin, HeightMax) is { } map)
                {
                    if (IsMapOutdated)
                        Log.Warning($"[Terrain] The recipe of '{ResourcePath}' has changed since its map was made. `mfe terrain generate` makes it anew.");
                    Take(map);
                    return map;
                }

                Log.Warning($"[Terrain] '{ResourcePath ?? ResourceName}' has no map, so it is made now, which takes a while. `mfe terrain generate` keeps it in files.");
                MakeMap();
                return _map!;
            }
        }
    }

    private void Take(TerrainWorldMap map)
    {
        _trenches = [.. Rivers.Select(static river => new RiverTrench(river))];
        _map = map;
    }

    private string Mark()
    {
        if (Recipe is not { } recipe)
            return "";
        var hash = 14695981039346656037UL;
        foreach (var b in new Serialization.SceneWriter().WriteResource(recipe, ""))
            hash = unchecked((hash ^ b) * 1099511628211UL);
        return FormattableString.Invariant($"{hash:x16}-{TerrainGenerator.Version}-{SizeMeters}-{MapSpacing}");
    }
}
