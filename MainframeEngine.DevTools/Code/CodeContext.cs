using System.Reflection;
using System.Runtime.Loader;

namespace MainframeEngine.DevTools;

/// <summary>A new build of a game's assemblies, beside the running ones. They refer to each other; everything else, the engine above all, is the running game's.</summary>
internal sealed class CodeContext(IReadOnlyDictionary<string, string> files, int generation) : AssemblyLoadContext($"Game code #{generation}", isCollectible: true)
{
    private readonly Dictionary<string, Assembly> _loaded = new(StringComparer.Ordinal);

    /// <summary>One of the assemblies, by its name.</summary>
    public Assembly LoadGame(string name)
    {
        if (_loaded.TryGetValue(name, out var known))
            return known;
        var path = files[name];
        using var image = new MemoryStream(File.ReadAllBytes(path)); // in memory: the next build writes the file again
        var symbols = Path.ChangeExtension(path, ".pdb");
        if (!File.Exists(symbols))
            return _loaded[name] = LoadFromStream(image);
        using var pdb = new MemoryStream(File.ReadAllBytes(symbols));
        return _loaded[name] = LoadFromStream(image, pdb);
    }

    protected override Assembly? Load(AssemblyName assemblyName) => files.ContainsKey(assemblyName.Name!) ? LoadGame(assemblyName.Name!) : null;
}
