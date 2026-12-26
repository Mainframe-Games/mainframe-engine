namespace MainframeEngine;

/// <summary>What would be lost if a terrain were generated again.</summary>
internal enum TerrainLoss : byte
{
    None,

    /// <summary>Heights that were changed after the generator wrote them, or that it never wrote.</summary>
    Heights,

    /// <summary>Paint on the splat layers, and the recipe has surfaces of its own.</summary>
    Paint,

    /// <summary>All paint: the recipe has another size.</summary>
    Size,
}

/// <summary>A terrain and the recipe that it was generated from: <c>alps.terrain/terrain.mfres</c> lies beside <c>alps.mfres</c>.</summary>
internal static class GeneratedTerrain
{
    private const string FolderEnding = ".terrain";

    /// <summary>The folder for the terrain of a recipe.</summary>
    public static string FolderOf(string recipePath) => Path.ChangeExtension(recipePath, FolderEnding);

    /// <summary>Where the recipe of a terrain would be; null for one that is not in such a folder.</summary>
    public static string? RecipePathOf(TerrainData data) =>
        data.ResourcePath is { } path && Path.GetFileName(path) == TerrainData.ResourceFileName && Path.GetDirectoryName(path) is { } folder && folder.EndsWith(FolderEnding, StringComparison.Ordinal)
            ? Path.ChangeExtension(folder, FileExtensions.Resource).Replace('\\', '/')
            : null;

    /// <summary>What work by hand <see cref="Make"/> would lose.</summary>
    public static TerrainLoss LossOf(TerrainRecipe recipe, TerrainData old, string folder)
    {
        if (!TerrainGenerator.IsUntouched(old))
            return TerrainLoss.Heights;
        if (recipe.Surfaces.Count > 0 && !TerrainGenerator.IsSurfaceUntouched(old))
            return TerrainLoss.Paint;
        return IsAlike(recipe, old) || !HasPaint(folder) ? TerrainLoss.None : TerrainLoss.Size;
    }

    /// <summary>Makes the terrain anew. What the old one has besides, plants and paint for example, comes along when it has the same size. The old one stays as it is.</summary>
    /// <param name="recipe">What to make.</param>
    /// <param name="old">The terrain that is there, if any.</param>
    /// <param name="folder">Where its layers are.</param>
    /// <param name="report">What came of it.</param>
    /// <param name="cancel">Stops it.</param>
    public static TerrainData Make(TerrainRecipe recipe, TerrainData? old, string folder, out TerrainGenerationReport report, CancellationToken cancel = default)
    {
        if (old is null || !IsAlike(recipe, old))
            return TerrainGenerator.Create(recipe, out report, cancel);
        var data = (TerrainData)old.Duplicate();
        data.LayerFolder = folder;
        report = TerrainGenerator.Fill(recipe, data, cancel);
        return data;
    }

    private static bool IsAlike(TerrainRecipe recipe, TerrainData old) =>
        old.SizeMeters == recipe.SizeMeters && old.VertexSpacing == recipe.VertexSpacing && old.Profile == TerrainProfile.Realistic;

    private static bool HasPaint(string folder) =>
        Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.png").Any(static file => Path.GetFileName(file) != TerrainData.HeightmapFile); // disk-io: before it is written
}
