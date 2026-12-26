using System.Diagnostics;
using System.Numerics;

namespace MainframeEngine;

/// <summary>What <see cref="TerrainGenerator"/> made, in numbers.</summary>
/// <param name="Elapsed">How long it took.</param>
/// <param name="Lowest">The lowest height in metres, before it was fitted into the terrain's range.</param>
/// <param name="Highest">The highest one.</param>
/// <param name="CutOff">Points outside <see cref="TerrainData.HeightMin"/> to <see cref="TerrainData.HeightMax"/>, which were cut off there.</param>
/// <param name="Pits">Points that are lower than all eight around them, not counting the beds of lakes and rivers.</param>
/// <param name="Flat">The share of the ground under 10°.</param>
/// <param name="Steep">The share of the ground over 40°.</param>
public readonly record struct TerrainGenerationReport(TimeSpan Elapsed, float Lowest, float Highest, int CutOff, int Pits, float Flat, float Steep);

/// <summary>Makes terrain from a <see cref="TerrainRecipe"/> (docs/worlds/terrain-generation.md), on the job workers. Not from inside a job.</summary>
public static class TerrainGenerator
{
    /// <summary>Grows whenever a change to the engine makes other land from the same recipe. A game that saves only the seed saves this beside it.</summary>
    public const int Version = 3;

    /// <summary>A new Realistic terrain of the recipe's size, with a range of heights that fits it.</summary>
    public static TerrainData Create(TerrainRecipe recipe, CancellationToken cancel = default) => Create(recipe, out _, cancel);

    /// <inheritdoc cref="Create(TerrainRecipe, CancellationToken)"/>
    public static TerrainData Create(TerrainRecipe recipe, out TerrainGenerationReport report, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        var data = new TerrainData
        {
            SizeMeters = recipe.SizeMeters,
            VertexSpacing = recipe.VertexSpacing,
            ChunkMeters = (int)MathF.Round(64 * recipe.VertexSpacing),
        };
        report = Fill(recipe, data, cancel);
        return data;
    }

    /// <summary>Gives terrain data that is not loaded yet a range that fits the recipe, and then its heights. What else its folder has, paint for one, stays.</summary>
    internal static TerrainGenerationReport Fill(TerrainRecipe recipe, TerrainData data, CancellationToken cancel = default)
    {
        var clock = Stopwatch.StartNew();
        data.Validate();
        var land = Land(recipe, data, Vector2.Zero, cancel);
        var (lowest, highest) = Range(land.Heights);
        const float step = 32f; // round numbers, and room to sculpt
        data.HeightMin = MathF.Floor((Math.Min(lowest, 0f) - 16f) / step) * step;
        data.HeightMax = MathF.Ceiling((Math.Max(highest, 0f) + 16f) / step) * step;
        if (land.Water is { } water)
        {
            var deepest = 0f;
            foreach (var depth in water)
                deepest = Math.Max(deepest, depth);
            data.MaxWaterDepth = Math.Max(MathF.Ceiling(deepest), 1f);
        }

        data.EnsureLoaded();
        Write(data, land);
        return Report(data, land, clock);
    }

    /// <summary>
    /// Writes the recipe's heights, and its surfaces, lakes and rivers when it has any, over those of a terrain, at the terrain's own size, spacing and range. Cancelled, the terrain stays as it was.
    /// </summary>
    /// <param name="recipe">What to make.</param>
    /// <param name="data">The terrain.</param>
    /// <param name="origin">Where the terrain's corner is in the world of the recipe, in metres: tiles that lie side by side there fit together.</param>
    /// <param name="cancel">Stops it.</param>
    public static TerrainGenerationReport Generate(TerrainRecipe recipe, TerrainData data, Vector2 origin = default, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(data);
        var clock = Stopwatch.StartNew();
        data.EnsureLoaded();
        var land = Land(recipe, data, origin, cancel);
        Write(data, land);
        return Report(data, land, clock);
    }

    /// <summary>
    /// False once somebody changed the heights after the generator wrote them, and for a terrain that it never wrote: generating again would lose that work.
    /// </summary>
    public static bool IsUntouched(TerrainData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        data.EnsureLoaded();
        return data.GeneratedHash.Length > 0 && data.GeneratedHash == Hash(data);
    }

    /// <summary>
    /// False once somebody painted the splat layers of a generated terrain, or painted one that the generator never did: laying surfaces would lose that work. A terrain without any
    /// paint is untouched.
    /// </summary>
    public static bool IsSurfaceUntouched(TerrainData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        data.EnsureLoaded();
        return SurfaceHash(data) is var hash && (data.GeneratedSurfaceHash.Length > 0 ? hash == data.GeneratedSurfaceHash : hash.Length == 0);
    }

    /// <summary>The heights alone, and the ridge map when <paramref name="ridges"/> is there to take it.</summary>
    internal static float[] Heights(TerrainRecipe recipe, int side, float spacing, Vector2 origin, float[]? ridges, CancellationToken cancel,
        bool oneThread = false)
    {
        var field = Field(recipe, side, spacing, origin, 0, out var apron, cancel, oneThread);
        if (ridges is not null)
            Crop(field.Ridges, field.Side, apron, ridges, side);
        return Middle(field.Heights, field, apron, side);
    }

    /// <summary>The surfaces alone, for the cells of a terrain: one array for each splat image.</summary>
    internal static uint[][] Surfaces(TerrainRecipe recipe, int side, float spacing, Vector2 origin, CancellationToken cancel, bool oneThread = false)
    {
        var surfaces = new TerrainSurfaces(recipe, spacing);
        var field = Field(recipe, side, spacing, origin, surfaces.Apron, out var apron, cancel, oneThread);
        return surfaces.Weights(field, apron, side - 1);
    }

    /// <summary>Lays surfaces on a terrain that is there, however it was made.</summary>
    internal static void Cover(TerrainRecipe recipe, TerrainData data, CancellationToken cancel = default)
    {
        var surfaces = new TerrainSurfaces(recipe, data.VertexSpacing);
        var field = new TerrainField(data.VerticesPerSide, data.VertexSpacing, 0f, 0f, 0, cancel);
        data.Heights.CopyTo(field.Heights);
        WriteSurfaces(data, surfaces.Weights(field, 0, data.CellsPerSide), null);
    }

    /// <param name="Heights">The ground, below the water where there is some.</param>
    /// <param name="Surfaces">The splat images, when the recipe has surfaces.</param>
    /// <param name="Water">Metres of water, when a step of the recipe makes any.</param>
    /// <param name="InRiver">The points in the channel of a river.</param>
    /// <param name="Rivers">From the corner of the terrain.</param>
    /// <param name="Ground">The ground map, when the recipe has a <see cref="GroundLook"/>.</param>
    internal readonly record struct Made(float[] Heights, uint[][]? Surfaces, float[]? Water, bool[]? InRiver, List<Curve3D> Rivers, uint[]? Ground);

    private static Made Land(TerrainRecipe recipe, TerrainData data, Vector2 origin, CancellationToken cancel)
    {
        var side = data.VerticesPerSide;
        var surfaces = recipe.Surfaces.Count > 0 && data.Profile == TerrainProfile.Realistic ? new TerrainSurfaces(recipe, data.VertexSpacing) : null;
        var ground = surfaces is not null && recipe.Ground is { } look ? new TerrainGroundMap(recipe, look, data.VertexSpacing) : null;
        var more = surfaces?.Apron ?? 0;
        if (ground is not null && !recipe.Steps.Exists(static step => step is { Enabled: true, NeedsWholeMap: true }))
            more = Math.Max(more, ground.Apron); // rain and rivers make other land on another field, and such land has no neighbours for the map to agree with
        var field = Field(recipe, side, data.VertexSpacing, origin, more, out var apron, cancel);
        var corner = new Vector3(-apron * field.Spacing, 0f, -apron * field.Spacing);
        if (apron > 0)
            field.Rivers.RemoveAll(river => !Trim(river, corner, (side - 1) * field.Spacing));
        return new Made(Middle(field.Heights, field, apron, side), surfaces?.Weights(field, apron, side - 1), field.WaterOrNull is { } water ? Middle(water, field, apron, side) : null,
            field.InRiverOrNull is { } channel ? Middle(channel, field, apron, side) : null, field.Rivers, ground?.Make(field, apron, side - 1));
    }

    // Moves a river to the corner of the terrain, and ends it at the edge: it was found on a field that is a little larger. False when nothing of it is left.
    internal static bool Trim(Curve3D river, Vector3 corner, float size)
    {
        for (var i = 0; i < river.PointCount; i++)
            river.SetPointPosition(i, river.GetPointPosition(i) + corner);
        while (river.PointCount > 1 && !Inside(river.GetPointPosition(1)))
            river.RemovePoint(0);
        var last = 1;
        while (last < river.PointCount && Inside(river.GetPointPosition(last)))
            last++;
        while (river.PointCount > last + 1)
            river.RemovePoint(river.PointCount - 1);
        if (river.PointCount < 2)
            return false;
        End(0, 1);
        End(river.PointCount - 1, river.PointCount - 2);
        return true;

        bool Inside(Vector3 at) => at.X >= 0f && at.Z >= 0f && at.X <= size && at.Z <= size;

        void End(int end, int beside)
        {
            var (from, to) = (river.GetPointPosition(beside), river.GetPointPosition(end));
            if (Inside(to))
                return;
            var share = Math.Min(Share(from.X, to.X), Share(from.Z, to.Z));
            river.SetPointPosition(end, from + (to - from) * share);
            river.SetPointIn(end, river.GetPointIn(end) * share);
            river.SetPointOut(end, river.GetPointOut(end) * share);
        }

        float Share(float from, float to) => to < 0f ? from / (from - to) : to > size ? (size - from) / (to - from) : 1f;
    }

    // The steps, run on a field with room around it: what they read of their neighbours, and "more" for whoever reads the result.
    private static TerrainField Field(TerrainRecipe recipe, int side, float spacing, Vector2 origin, int more, out int apron, CancellationToken cancel, bool oneThread = false)
    {
        apron = more + ApronOf(recipe, 0, recipe.Steps.Count);
        var field = new TerrainField(side + 2 * apron, spacing, origin.X - apron * spacing, origin.Y - apron * spacing, 0, cancel) { OneThread = oneThread };
        Run(recipe, field, 0, recipe.Steps.Count);
        return field;
    }

    /// <summary>Runs some of the steps.</summary>
    internal static void Run(TerrainRecipe recipe, TerrainField field, int first, int end)
    {
        for (var i = first; i < end; i++)
        {
            if (recipe.Steps[i] is not { } step)
                continue;
            field.Seed = TerrainMaths.Hash(recipe.Seed, i, unchecked((uint)step.SeedOffset * 0x9E3779B9u));
            step.Run(field);
        }
    }

    /// <summary>Points around the land that some of the steps read.</summary>
    internal static int ApronOf(TerrainRecipe recipe, int first, int end)
    {
        var apron = 0;
        for (var i = first; i < end; i++)
            if (recipe.Steps[i] is { Enabled: true } step)
                apron += step.Apron;
        return apron;
    }

    internal static T[] Middle<T>(T[] of, TerrainField field, int apron, int side)
    {
        if (apron == 0)
            return of;
        var middle = new T[side * side];
        Crop(of, field.Side, apron, middle, side);
        return middle;
    }

    private static void Crop<T>(T[] from, int fromSide, int apron, T[] to, int side)
    {
        for (var row = 0; row < side; row++)
            from.AsSpan((row + apron) * fromSide + apron, side).CopyTo(to.AsSpan(row * side));
    }

    internal static void Write(TerrainData data, in Made land)
    {
        var heights = land.Heights;
        foreach (var height in heights)
            if (!float.IsFinite(height))
                throw new InvalidDataException("The recipe gives a height that is no number. Look for a width or a spacing of 0 in its steps.");
        var all = new Rect2I(0, 0, data.VerticesPerSide, data.VerticesPerSide);
        if (land.Water is { } water)
        {
            // The terrain keeps the surface of the water, and its depth. A terrain made before may hold less of it: then the lake is less deep.
            var surface = new float[heights.Length];
            for (var i = 0; i < surface.Length; i++)
                surface[i] = heights[i] + water[i];
            data.SetHeights(all, surface);
            data.SetWaterDepth(all, water);
            data.Rivers = land.Rivers;
        }
        else
        {
            data.SetHeights(all, heights);
        }

        data.GeneratedHash = Hash(data);
        if (land.Surfaces is { } surfaces)
            WriteSurfaces(data, surfaces, land.Ground);
    }

    private static void WriteSurfaces(TerrainData data, uint[][] surfaces, uint[]? ground)
    {
        var all = new Rect2I(0, 0, data.CellsPerSide, data.CellsPerSide);
        for (var image = 0; image < Math.Max(surfaces.Length, data.SplatImageCount); image++)
            data.SetCells(TerrainLayers.Surface, image, all, image < surfaces.Length ? surfaces[image] : new uint[all.Area]);
        if (ground is null && data.HasGroundMap)
            Array.Fill(ground = new uint[all.Area], TerrainGroundMap.Neutral);
        if (ground is not null)
            data.SetCells(TerrainLayers.Ground, 0, all, ground);
        data.GeneratedSurfaceHash = SurfaceHash(data);
    }

    // Empty for a terrain that is layer 0 everywhere, as a new one is.
    private static string SurfaceHash(TerrainData data)
    {
        if (data.Profile != TerrainProfile.Realistic)
            return "";
        var all = new Rect2I(0, 0, data.CellsPerSide, data.CellsPerSide);
        var texels = new uint[all.Area];
        var (hash, painted) = (14695981039346656037UL, false);
        for (var image = 0; image < data.SplatImageCount; image++)
        {
            data.GetCells(TerrainLayers.Surface, image, all, texels);
            var plain = image == 0 ? 0xFFu : 0u;
            if (image > 0 && texels.AsSpan().IndexOfAnyExcept(0u) < 0)
                continue; // a third image that is all zero is not saved, and must not count
            foreach (var texel in texels)
            {
                painted |= texel != plain;
                hash = unchecked((hash ^ texel) * 1099511628211UL);
            }
        }

        if (data.HasGroundMap)
        {
            data.GetCells(TerrainLayers.Ground, 0, all, texels);
            if (texels.AsSpan().IndexOfAnyExcept(TerrainGroundMap.Neutral) >= 0) // a map that changes nothing is not saved
            {
                painted = true;
                foreach (var texel in texels)
                    hash = unchecked((hash ^ texel) * 1099511628211UL);
            }
        }

        return painted ? hash.ToString("x16", System.Globalization.CultureInfo.InvariantCulture) : "";
    }

    // FNV-1a over the 16-bit heights: what the PNG holds, so a saved and loaded terrain has the same.
    private static string Hash(TerrainData data)
    {
        var hash = 14695981039346656037UL;
        foreach (var height in data.Heights)
            hash = unchecked((hash ^ data.EncodeHeight(height)) * 1099511628211UL);
        return hash.ToString("x16", System.Globalization.CultureInfo.InvariantCulture);
    }

    internal static (float Lowest, float Highest) Range(float[] heights)
    {
        var (lowest, highest) = (float.PositiveInfinity, float.NegativeInfinity);
        foreach (var height in heights)
            (lowest, highest) = (Math.Min(lowest, height), Math.Max(highest, height));
        return (lowest, highest);
    }

    private static TerrainGenerationReport Report(TerrainData data, in Made land, Stopwatch clock)
    {
        var heights = land.Heights;
        var elapsed = clock.Elapsed;
        var (lowest, highest) = Range(heights);
        var side = data.VerticesPerSide;
        var (cutOff, pits, flat, steep) = (0, 0, 0, 0);
        foreach (var height in heights)
            if (height < data.HeightMin || height > data.HeightMax)
                cutOff++;
        var perMeter = 0.5f / data.VertexSpacing;
        for (var z = 1; z < side - 1; z++)
        {
            for (var x = 1; x < side - 1; x++)
            {
                var i = z * side + x;
                var h = heights[i];
                if (h < heights[i - 1] && h < heights[i + 1] && h < heights[i - side] && h < heights[i + side] &&
                    h < heights[i - side - 1] && h < heights[i - side + 1] && h < heights[i + side - 1] && h < heights[i + side + 1] && !(land.Water?[i] > 0f) && land.InRiver?[i] != true)
                    pits++;
                var (dx, dz) = ((heights[i + 1] - heights[i - 1]) * perMeter, (heights[i + side] - heights[i - side]) * perMeter);
                var square = dx * dx + dz * dz;
                if (square < 0.0311f) // tan² 10°
                    flat++;
                else if (square > 0.7041f) // tan² 40°
                    steep++;
            }
        }

        var all = (float)Math.Max((side - 2) * (side - 2), 1);
        return new TerrainGenerationReport(elapsed, lowest, highest, cutOff, pits, flat / all, steep / all);
    }
}
