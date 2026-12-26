using System.Diagnostics;
using System.Numerics;

namespace MainframeEngine;

/// <summary>What <see cref="TerrainGenerator"/> made, in numbers.</summary>
/// <param name="Elapsed">How long it took.</param>
/// <param name="Lowest">The lowest height in metres, before it was fitted into the terrain's range.</param>
/// <param name="Highest">The highest one.</param>
/// <param name="CutOff">Points outside <see cref="TerrainData.HeightMin"/> to <see cref="TerrainData.HeightMax"/>, which were cut off there.</param>
/// <param name="Pits">Points that are lower than all eight around them.</param>
/// <param name="Flat">The share of the ground under 10°.</param>
/// <param name="Steep">The share of the ground over 40°.</param>
public readonly record struct TerrainGenerationReport(TimeSpan Elapsed, float Lowest, float Highest, int CutOff, int Pits, float Flat, float Steep);

/// <summary>Makes terrain from a <see cref="TerrainRecipe"/> (docs/worlds/terrain-generation.md), on the job workers. Not from inside a job.</summary>
public static class TerrainGenerator
{
    /// <summary>Grows whenever a change to the engine makes other land from the same recipe. A game that saves only the seed saves this beside it.</summary>
    public const int Version = 1;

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
        data.EnsureLoaded();
        Write(data, land);
        return Report(data, land.Heights, clock);
    }

    /// <summary>
    /// Writes the recipe's heights, and its surfaces when it has any, over those of a terrain, at the terrain's own size, spacing and range. Cancelled, the terrain stays as it was.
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
        return Report(data, land.Heights, clock);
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
        return Middle(field, apron, side);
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
        WriteSurfaces(data, surfaces.Weights(field, 0, data.CellsPerSide));
    }

    private static (float[] Heights, uint[][]? Surfaces) Land(TerrainRecipe recipe, TerrainData data, Vector2 origin, CancellationToken cancel)
    {
        var side = data.VerticesPerSide;
        var surfaces = recipe.Surfaces.Count > 0 && data.Profile == TerrainProfile.Realistic ? new TerrainSurfaces(recipe, data.VertexSpacing) : null;
        var field = Field(recipe, side, data.VertexSpacing, origin, surfaces?.Apron ?? 0, out var apron, cancel);
        return (Middle(field, apron, side), surfaces?.Weights(field, apron, side - 1));
    }

    // The steps, run on a field with room around it: what they read of their neighbours, and "more" for whoever reads the result.
    private static TerrainField Field(TerrainRecipe recipe, int side, float spacing, Vector2 origin, int more, out int apron, CancellationToken cancel, bool oneThread = false)
    {
        apron = more;
        foreach (var step in recipe.Steps)
            if (step is { Enabled: true })
                apron += step.Apron;
        var field = new TerrainField(side + 2 * apron, spacing, origin.X - apron * spacing, origin.Y - apron * spacing, 0, cancel) { OneThread = oneThread };
        for (var i = 0; i < recipe.Steps.Count; i++)
        {
            if (recipe.Steps[i] is not { } step)
                continue;
            field.Seed = TerrainMaths.Hash(recipe.Seed, i, unchecked((uint)step.SeedOffset * 0x9E3779B9u));
            step.Run(field);
        }

        return field;
    }

    private static float[] Middle(TerrainField field, int apron, int side)
    {
        if (apron == 0)
            return field.Heights;
        var heights = new float[side * side];
        Crop(field.Heights, field.Side, apron, heights, side);
        return heights;
    }

    private static void Crop(float[] from, int fromSide, int apron, float[] to, int side)
    {
        for (var row = 0; row < side; row++)
            from.AsSpan((row + apron) * fromSide + apron, side).CopyTo(to.AsSpan(row * side));
    }

    private static void Write(TerrainData data, (float[] Heights, uint[][]? Surfaces) land)
    {
        var heights = land.Heights;
        foreach (var height in heights)
            if (!float.IsFinite(height))
                throw new InvalidDataException("The recipe gives a height that is no number. Look for a width or a spacing of 0 in its steps.");
        data.SetHeights(new Rect2I(0, 0, data.VerticesPerSide, data.VerticesPerSide), heights);
        data.GeneratedHash = Hash(data);
        if (land.Surfaces is { } surfaces)
            WriteSurfaces(data, surfaces);
    }

    private static void WriteSurfaces(TerrainData data, uint[][] surfaces)
    {
        var all = new Rect2I(0, 0, data.CellsPerSide, data.CellsPerSide);
        for (var image = 0; image < Math.Max(surfaces.Length, data.SplatImageCount); image++)
            data.SetCells(TerrainLayers.Surface, image, all, image < surfaces.Length ? surfaces[image] : new uint[all.Area]);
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

    private static (float Lowest, float Highest) Range(float[] heights)
    {
        var (lowest, highest) = (float.PositiveInfinity, float.NegativeInfinity);
        foreach (var height in heights)
            (lowest, highest) = (Math.Min(lowest, height), Math.Max(highest, height));
        return (lowest, highest);
    }

    private static TerrainGenerationReport Report(TerrainData data, float[] heights, Stopwatch clock)
    {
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
                    h < heights[i - side - 1] && h < heights[i - side + 1] && h < heights[i + side - 1] && h < heights[i + side + 1])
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
