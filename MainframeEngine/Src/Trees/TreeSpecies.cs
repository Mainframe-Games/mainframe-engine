using MainframeEngine.Trees;

namespace MainframeEngine;

/// <summary>
/// One kind of tree in a <see cref="Ecs.Forest"/>: its options (or a preset), the seeds of its variants and its style,
/// or baked variants (<see cref="Baked"/>, from <see cref="Bake"/>) that skip the generator. Placements pick a
/// variant by a hash of their position, so a forest of one species still varies.
/// </summary>
[EditorIcon("tree")]
public sealed class TreeSpecies : Resource
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(Material?, Material?), SurfaceMaterials> _looks = [];
    private int _version;
    private int _presetVersion;
    private TreeMesh[] _generated = [];
    private TreeOptions? _presetOptions;
    private string? _presetName;
    private (TreeOptions? Options, int Version, int[] Seeds, TreeStyle Style, string Preset) _generatedFor;

    /// <summary>The generator's inputs; null: the preset named by <see cref="Preset"/>.</summary>
    [Export]
    public TreeOptions? Options
    {
        get;
        set
        {
            field = value;
            _version++;
        }
    }

    /// <summary>A <see cref="TreePresets"/> name, used when <see cref="Options"/> is null.</summary>
    [Export]
    public string Preset
    {
        get;
        set
        {
            field = value;
            _version++;
        }
    } = string.Empty;

    /// <summary>The seed of each variant; empty: one variant with the options' own seed.</summary>
    [Export]
    public int[] Seeds
    {
        get;
        set
        {
            field = value;
            _version++;
        }
    } = [];

    [Export]
    public TreeStyle Style
    {
        get;
        set
        {
            field = value;
            _version++;
        }
    }

    /// <summary>Baked variants: when not empty, these are the variants and nothing is generated.</summary>
    [Export]
    public TreeMesh[] Baked
    {
        get;
        set
        {
            field = value;
            _version++;
        }
    } = [];

    /// <summary>Replaces the bark material (null: <see cref="TreeMaterials.Bark"/>).</summary>
    [Export]
    public Material? BarkMaterial
    {
        get;
        set
        {
            field = value;
            _version++;
        }
    }

    /// <summary>Replaces the leaf material (null: <see cref="TreeMaterials.Leaves"/>).</summary>
    [Export]
    public Material? LeafMaterial
    {
        get;
        set
        {
            field = value;
            _version++;
        }
    }

    /// <summary>How many variants placements choose from (at least 1).</summary>
    public int VariantCount => Baked.Length > 0 ? Baked.Length : Math.Max(1, Seeds.Length);

    /// <summary>The options: <see cref="Options"/>, else a copy of the preset, else the first baked variant's.</summary>
    public TreeOptions? ResolveOptions()
    {
        if (Options is { } options)
            return options;
        if (!string.IsNullOrEmpty(Preset))
        {
            if (_presetOptions is null || _presetName != Preset)
            {
                _presetOptions = TreePresets.Load(Preset);
                _presetName = Preset;
                _presetVersion = _presetOptions.Version;
            }

            return _presetOptions;
        }

        return Baked.Length > 0 ? Baked[0].Options : null;
    }

    /// <summary>
    /// Variant <paramref name="index"/>: the baked mesh, or the tree generated for <c>Seeds[index]</c> (generated on first
    /// use and kept until the options, seeds or style change). Null without options.
    /// </summary>
    public TreeMesh? GetVariant(int index, TreeGenerator? generator = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, VariantCount);
        if (Baked.Length > 0)
            return Baked[index];
        lock (_gate) // tiles of a land are made on several workers, with the same trees
            return Generated(index, generator);
    }

    private TreeMesh? Generated(int index, TreeGenerator? generator)
    {
        if (ResolveOptions() is not { } options)
            return null;

        var stamp = (Options, options.Version, Seeds, Style, Preset);
        if (_generated.Length != VariantCount || _generatedFor != stamp)
        {
            _generated = new TreeMesh[VariantCount];
            _generatedFor = stamp;
        }

        if (_generated[index] is null)
        {
            var seed = SeedOf(index, options);
            _generated[index] = Options is null && options.Version == _presetVersion
                ? TreeMesh.OfPreset(Preset, seed, Style, generator) // which others may have generated
                : TreeMesh.Generate(options, seed, Style, generator);
        }

        return _generated[index];
    }

    /// <summary>
    /// Generates every variant from the options or the preset and makes them its <see cref="Baked"/>, so a game that loads them never runs the generator. Each keeps a copy
    /// of the options: a later edit makes the bake <see cref="TreeBakeStatus.Stale"/>. Save them with <see cref="ResourceSaver"/> to give them files of their own.
    /// </summary>
    /// <returns>The variants, one for each of <see cref="Seeds"/>.</returns>
    public TreeMesh[] Bake()
    {
        if (OwnOptions() is not { } options)
            throw new InvalidOperationException("The species has no options or preset to bake.");
        var generator = new TreeGenerator();
        var variants = new TreeMesh[Math.Max(1, Seeds.Length)];
        for (var i = 0; i < variants.Length; i++)
        {
            variants[i] = TreeMesh.Generate(options, SeedOf(i, options), Style, generator);
            variants[i].Options = options.Clone();
        }

        return Baked = variants;
    }

    /// <summary>Whether <see cref="Baked"/> is what the options, seeds and style generate now. A species with nothing but a bake is up to date.</summary>
    public TreeBakeStatus GetBakeStatus()
    {
        if (Baked.Length == 0)
            return TreeBakeStatus.NotBaked;
        if (OwnOptions() is not { } options)
            return TreeBakeStatus.UpToDate;
        if (Baked.Length != Math.Max(1, Seeds.Length))
            return TreeBakeStatus.Stale;
        for (var i = 0; i < Baked.Length; i++)
        {
            if (!Baked[i].IsCurrentFor(options, SeedOf(i, options), Style))
                return TreeBakeStatus.Stale;
        }

        return TreeBakeStatus.UpToDate;
    }

    private TreeOptions? OwnOptions() => Options is null && string.IsNullOrEmpty(Preset) ? null : ResolveOptions();

    private int SeedOf(int variant, TreeOptions options) => Seeds.Length > 0 ? Seeds[variant] : options.Seed;

    /// <summary>Changes with every property and with an edit of the options.</summary>
    internal int Version => _version + ((Options ?? _presetOptions)?.Version ?? 0);

    /// <summary>Bark and leaves of a level of detail, for the one handle of a <see cref="Ecs.MeshInstance"/>.</summary>
    internal SurfaceMaterials LookOf(TreeMesh variant, int lod)
    {
        var key = (ResolveBarkMaterial(variant), ResolveLeafMaterial(variant, lod));
        if (!_looks.TryGetValue(key, out var look))
            _looks.Add(key, look = new SurfaceMaterials(key.Item1, key.Item2));
        return look;
    }

    /// <summary>The bark material of this species' variants.</summary>
    public Material? ResolveBarkMaterial(TreeMesh variant) =>
        BarkMaterial ?? ((ResolveOptions() ?? variant.Options) is { } options ? TreeMaterials.Bark(options, variant.Style) : null);

    /// <summary>The leaf material of this species' variants at level of detail <paramref name="lod"/>.</summary>
    public Material? ResolveLeafMaterial(TreeMesh variant, int lod = 0) =>
        LeafMaterial ?? ((ResolveOptions() ?? variant.Options) is { } options ? TreeMaterials.Leaves(options, variant.Style, lod) : null);
}

/// <summary>Whether what is <see cref="TreeSpecies.Baked"/> matches the options, seeds and style (<see cref="TreeSpecies.GetBakeStatus"/>).</summary>
public enum TreeBakeStatus : byte
{
    /// <summary>Nothing is baked: the trees are generated.</summary>
    NotBaked,

    /// <summary>The bake is what the options, seeds and style generate.</summary>
    UpToDate,

    /// <summary>The options, seeds, style or generator changed since the bake: bake again.</summary>
    Stale,
}
