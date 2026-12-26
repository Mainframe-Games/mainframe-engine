using static MainframeEngine.TerrainMaths;

namespace MainframeEngine;

/// <summary>
/// The coarse map of a <see cref="TerrainWorld"/>: what the steps that need all of the land at once have made. It is kept in as many steps as its files have, so that a map from a file
/// gives the same tiles as one just made.
/// </summary>
internal sealed class TerrainWorldMap
{
    public const string HeightFile = "height.png", WaterFile = "water.png", SoilFile = "soil.png";

    private const float MostDeposit = 16f, FlowSteps = 2.8f;

    private readonly ushort[] _heights;
    private readonly ushort[] _water; // the level of the lakes on the scale of the heights, 0 where there is none
    private readonly byte[] _soil;    // RGBA: ridge, deposit, flow
    private readonly float[] _metres;
    private readonly float _heightMin, _heightStep;

    private TerrainWorldMap(int side, ushort[] heights, ushort[] water, byte[] soil, float heightMin, float heightMax)
    {
        (Side, _heights, _water, _soil, _heightMin, _heightStep) = (side, heights, water, soil, heightMin, (heightMax - heightMin) / 65535f);
        _metres = new float[heights.Length];
        for (var i = 0; i < heights.Length; i++)
            _metres[i] = Metres(heights[i]);
    }

    /// <summary>Points along each side.</summary>
    public int Side { get; }

    private float Metres(ushort code) => _heightMin + code * _heightStep;

    /// <summary>Takes up what the steps have made.</summary>
    /// <param name="field">The coarse field, without points around the land.</param>
    /// <param name="heightMin">The lowest height that a tile can have.</param>
    /// <param name="heightMax">The highest.</param>
    public static TerrainWorldMap From(TerrainField field, float heightMin, float heightMax)
    {
        var (side, step) = (field.Side, (heightMax - heightMin) / 65535f);
        var (heights, water, soil) = (new ushort[side * side], new ushort[side * side], new byte[side * side * 4]);
        field.ForRows(row =>
        {
            for (var i = row * side; i < (row + 1) * side; i++)
            {
                heights[i] = Code(field.Heights[i]);
                soil[i * 4] = Byte((field.Ridges[i] + 1f) * 127.5f);
                soil[i * 4 + 1] = Byte(MathF.Sqrt(Math.Max(field.DepositOrNull?[i] ?? 0f, 0f) / MostDeposit) * 255f);
                soil[i * 4 + 2] = Byte(MathF.Sqrt(MathF.Sqrt(Math.Max(field.FlowOrNull?[i] ?? 0f, 0f))) * FlowSteps);
                soil[i * 4 + 3] = 255;
                if (field.WaterOrNull?[i] is not (> 0f and var depth))
                    continue;
                water[i] = Math.Max(Code(field.Heights[i] + depth), (ushort)1);
            }
        });
        // A shore lies between a wet point and a dry one, or a little beyond where the tiles are lower than the map: the dry points at the shore know the level too.
        var wide = (ushort[])water.Clone();
        field.ForRows(row =>
        {
            for (var column = 0; column < side; column++)
            {
                var i = row * side + column;
                if (water[i] != 0)
                    continue;
                ushort level = 0;
                for (var z = Math.Max(row - 1, 0); z <= Math.Min(row + 1, side - 1); z++)
                    for (var x = Math.Max(column - 1, 0); x <= Math.Min(column + 1, side - 1); x++)
                        level = Math.Max(level, water[z * side + x]);
                if (level <= heights[i] + 2) // not where the lake runs over
                    wide[i] = level;
            }
        });
        return new TerrainWorldMap(side, heights, wide, soil, heightMin, heightMax);

        ushort Code(float height) => (ushort)Math.Clamp(MathF.Floor((height - heightMin) / step + 0.5f), 0f, 65535f);

        static byte Byte(float value) => (byte)Math.Clamp(MathF.Floor(value + 0.5f), 0f, 255f);
    }

    /// <summary>Reads the files of <see cref="Save"/>. Null when they are not there.</summary>
    public static TerrainWorldMap? Load(string folder, int side, float heightMin, float heightMax)
    {
        var path = Path.Combine(folder, HeightFile);
        if (!ContentFiles.Exists(path))
            return null;
        var height = Png.ReadGray16(path);
        var soil = Png.ReadRgba8(Path.Combine(folder, SoilFile));
        var water = Path.Combine(folder, WaterFile);
        var levels = ContentFiles.Exists(water) ? Png.ReadGray16(water).Pixels : new ushort[side * side];
        if (height.Width != side || height.Height != side || soil.Width != side || soil.Height != side || levels.Length != side * side)
            throw new InvalidDataException($"The map in '{folder}' has {height.Width} points a side, and the world needs {side}. Make it anew with `mfe terrain generate`.");
        return new TerrainWorldMap(side, height.Pixels, levels, soil.Pixels, heightMin, heightMax);
    }

    /// <summary>Writes the map as pictures.</summary>
    public void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        Png.WriteGray16(Path.Combine(folder, HeightFile), Side, Side, _heights);
        Png.WriteRgba8(Path.Combine(folder, SoilFile), Side, Side, _soil);
        var water = Path.Combine(folder, WaterFile);
        if (_water.AsSpan().IndexOfAnyExcept((ushort)0) >= 0)
            Png.WriteGray16(water, Side, Side, _water);
        else
            File.Delete(water);
    }

    /// <summary>The height at a place that need not be a point, without what the tiles add.</summary>
    /// <param name="x">Points along X.</param>
    /// <param name="z">Points along Z.</param>
    public float HeightAt(float x, float z)
    {
        (x, z) = (Math.Clamp(x, 0f, Side - 1f), Math.Clamp(z, 0f, Side - 1f));
        var (column, row) = (Math.Min((int)x, Side - 2), Math.Min((int)z, Side - 2));
        var i = row * Side + column;
        return Lerp(Lerp(_metres[i], _metres[i + 1], x - column), Lerp(_metres[i + Side], _metres[i + Side + 1], x - column), z - row);
    }

    /// <summary>The level of the lake at a place, or null.</summary>
    /// <inheritdoc cref="HeightAt" path="/param"/>
    public float? LevelAt(float x, float z)
    {
        var level = Level(Math.Clamp((int)x, 0, Side - 2), Math.Clamp((int)z, 0, Side - 2));
        return level == 0 || Metres(level) <= HeightAt(x, z) ? null : Metres(level);
    }

    /// <summary>Writes the heights, ridges, soil and flow into a field that lies somewhere in the world. A point gets the same values in every field that has it.</summary>
    /// <param name="field">The field.</param>
    /// <param name="column">Its first point, counted from the corner of the world.</param>
    /// <param name="row">As <paramref name="column"/>.</param>
    /// <param name="scale">Points of the map to one of the field.</param>
    public void Fill(TerrainField field, int column, int row, float scale)
    {
        var side = field.Side;
        var across = new Place[side];
        for (var x = 0; x < side; x++)
            across[x] = PlaceOf((column + x) * scale);
        var (deposit, flow) = (field.Deposit, field.Flow);
        field.ForRows(z =>
        {
            var place = PlaceOf((row + z) * scale);
            var (r0, r1, r2, r3) = (Row(place.At - 1), Row(place.At), Row(place.At + 1), Row(place.At + 2));
            for (var x = 0; x < side; x++)
            {
                var at = across[x];
                var i = z * side + x;
                field.Heights[i] = Curve(Curve(r0, at), Curve(r1, at), Curve(r2, at), Curve(r3, at), place.Part);
                field.Ridges[i] = Soil(0, at, place) * (1f / 127.5f) - 1f;
                var laid = Soil(1, at, place) * (1f / 255f);
                deposit[i] = laid * laid * MostDeposit;
                var drains = Soil(2, at, place) * (1f / FlowSteps);
                flow[i] = drains * drains * (drains * drains);
            }
        });
    }

    /// <summary>Lets the lakes into a field whose ground is done.</summary>
    /// <inheritdoc cref="Fill" path="/param"/>
    /// <returns>Whether there is any water.</returns>
    public bool Flood(TerrainField field, int column, int row, float scale)
    {
        if (!Any(column, row, (field.Side - 1) * scale, scale))
            return false;
        var wet = 0;
        var water = field.Water; // made here, once for all workers
        field.ForRows(z =>
        {
            for (var x = 0; x < field.Side; x++)
            {
                var level = Level(PlaceOf((column + x) * scale).At, PlaceOf((row + z) * scale).At);
                var i = z * field.Side + x;
                if (level == 0 || Metres(level) - field.Heights[i] is not (> 0.02f and var depth))
                    continue;
                water[i] = depth;
                Volatile.Write(ref wet, 1);
            }
        });
        return wet != 0;
    }

    private bool Any(int column, int row, float length, float scale)
    {
        var (x0, z0) = (PlaceOf(column * scale).At, PlaceOf(row * scale).At);
        var (x1, z1) = (PlaceOf(column * scale + length).At + 1, PlaceOf(row * scale + length).At + 1);
        for (var z = z0; z <= z1; z++)
            if (_water.AsSpan(z * Side + x0, x1 - x0 + 1).IndexOfAnyExcept((ushort)0) >= 0)
                return true;
        return false;
    }

    private ushort Level(int column, int row)
    {
        var i = row * Side + column;
        return Math.Max(Math.Max(_water[i], _water[i + 1]), Math.Max(_water[i + Side], _water[i + Side + 1]));
    }

    private readonly record struct Place(int At, float Part);

    // Beyond the edge of the world its edge goes on.
    private Place PlaceOf(float at)
    {
        at = Math.Clamp(at, 0f, Side - 1f);
        var point = Math.Min((int)at, Side - 2);
        return new Place(point, at - point);
    }

    private int Row(int row) => Math.Clamp(row, 0, Side - 1) * Side;

    private float Curve(int row, Place at) =>
        Curve(_metres[row + Math.Max(at.At - 1, 0)], _metres[row + at.At], _metres[row + at.At + 1], _metres[row + Math.Min(at.At + 2, Side - 1)], at.Part);

    // Catmull-Rom, exact at the points.
    private static float Curve(float p0, float p1, float p2, float p3, float t) =>
        p1 + 0.5f * t * (p2 - p0 + t * (2f * p0 - 5f * p1 + 4f * p2 - p3 + t * (3f * (p1 - p2) + p3 - p0)));

    private float Soil(int channel, Place x, Place z)
    {
        var i = (z.At * Side + x.At) * 4 + channel;
        var below = i + Side * 4;
        return Lerp(Lerp(_soil[i], _soil[i + 4], x.Part), Lerp(_soil[below], _soil[below + 4], x.Part), z.Part);
    }
}
