namespace MainframeEngine;

/// <summary>
/// Ez Tree's 15 tree and bush presets, as <see cref="TreeOptions"/> <c>.mfres</c> files in the engine's
/// <c>Assets/Trees/Presets/</c> (values copied from Ez Tree's JSON unchanged, plus the engine's <c>Scale</c> 0.3), listed
/// under Ez Tree's display names in its order (<c>src/lib/presets/index.js</c>), then the engine's own species (ADR 0172):
/// birch, beech, spruce and fir, small, medium and large, with procedural leaves and bark.
/// </summary>
public static class TreePresets
{
    /// <summary>The engine folder holding the preset files.</summary>
    public const string Folder = "Assets/Trees/Presets";

    private static readonly (string Name, string File)[] Entries =
    [
        ("Ash Small", "ash_small"),
        ("Ash Medium", "ash_medium"),
        ("Ash Large", "ash_large"),
        ("Aspen Small", "aspen_small"),
        ("Aspen Medium", "aspen_medium"),
        ("Aspen Large", "aspen_large"),
        ("Bush 1", "bush_1"),
        ("Bush 2", "bush_2"),
        ("Bush 3", "bush_3"),
        ("Oak Small", "oak_small"),
        ("Oak Medium", "oak_medium"),
        ("Oak Large", "oak_large"),
        ("Pine Small", "pine_small"),
        ("Pine Medium", "pine_medium"),
        ("Pine Large", "pine_large"),

        // The engine's species (ADR 0172): procedural leaves and bark, LengthProfile crowns.
        ("Birch Small", "birch_small"),
        ("Birch Medium", "birch_medium"),
        ("Birch Large", "birch_large"),
        ("Beech Small", "beech_small"),
        ("Beech Medium", "beech_medium"),
        ("Beech Large", "beech_large"),
        ("Spruce Small", "spruce_small"),
        ("Spruce Medium", "spruce_medium"),
        ("Spruce Large", "spruce_large"),
        ("Fir Small", "fir_small"),
        ("Fir Medium", "fir_medium"),
        ("Fir Large", "fir_large"),
    ];

    /// <summary>The number of Ez Tree's own presets (the first <see cref="Names"/>); the rest are the engine's.</summary>
    public const int EzTreeCount = 15;

    /// <summary>The display names, in Ez Tree's order.</summary>
    public static IReadOnlyList<string> Names { get; } = Array.ConvertAll(Entries, static e => e.Name);

    /// <summary>The file name (without extension) of a preset, e.g. <c>oak_medium</c> for "Oak Medium".</summary>
    public static string FileName(string name) =>
        Array.Find(Entries, e => string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)).File
        ?? throw new ArgumentException($"Unknown tree preset '{name}'. Presets: {string.Join(", ", Names)}.", nameof(name));

    /// <summary>
    /// The absolute path of a preset's <c>.mfres</c>: always the engine's copy next to the application, also while the
    /// editor has a project open.
    /// </summary>
    public static string PathOf(string name) => ContentPaths.Resolve($"{Folder}/{FileName(name)}.mfres", ContentPaths.BaseDirectory);

    private static readonly Lock s_gate = new();
    private static readonly Dictionary<string, TreeOptions> s_shared = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The preset <paramref name="name"/>, one for all who only read it.</summary>
    internal static TreeOptions Shared(string name)
    {
        lock (s_gate)
        {
            if (!s_shared.TryGetValue(name, out var options))
                s_shared.Add(name, options = Load(name));
            return options;
        }
    }

    /// <summary>
    /// A fresh, editable copy of the preset <paramref name="name"/> (<see cref="TreeOptions.Clone"/>): edits never touch
    /// the preset file or other copies.
    /// </summary>
    public static TreeOptions Load(string name)
    {
        var preset = ResourceLoader.Load<TreeOptions>(PathOf(name));
        try
        {
            var copy = preset.Clone();
            copy.ResourceName = Names[Array.FindIndex(Entries, e => e.File == FileName(name))];
            return copy;
        }
        finally
        {
            preset.Release();
        }
    }
}
