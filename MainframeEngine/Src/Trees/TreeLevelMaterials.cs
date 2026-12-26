using System.Runtime.InteropServices;

namespace MainframeEngine;

/// <summary>
/// The copies of the species' materials that know which trees a level draws. <see cref="TreeStand"/>s with the same settings share them: a land has a forest on each of
/// its tiles, and copies of its own for each would be tens of thousands of materials.
/// </summary>
internal sealed class TreeLevelMaterials
{
    private static readonly Dictionary<TreeStandSettings, WeakReference<TreeLevelMaterials>> s_all = [];
    private static readonly Lock s_gate = new();

    private readonly Dictionary<(Material Source, int Version, float Height, bool Impostor, int Lod, int Levels), FoliageMaterial3D> _foliage = [];
    private readonly Dictionary<(TreeImpostor Source, Material? Leaves, int Version, float Height, int Levels), (ImpostorMaterial3D Material, bool Flat)> _impostors = [];
    private readonly Lock _gate = new();
    private TreeStandSettings _settings;
    private int _users; // under s_gate

    private TreeLevelMaterials(in TreeStandSettings settings) => _settings = settings;

    /// <summary>Those for <paramref name="settings"/>. Whoever takes them gives them back with <see cref="Release"/>; a stand that is only forgotten costs no more than a <see cref="TryTune"/> that is refused.</summary>
    public static TreeLevelMaterials Take(in TreeStandSettings settings)
    {
        lock (s_gate)
        {
            if (s_all.TryGetValue(settings, out var known) && known.TryGetTarget(out var materials))
            {
                materials._users++;
                return materials;
            }

            foreach (var (key, other) in s_all)
            {
                if (!other.TryGetTarget(out _))
                    s_all.Remove(key); // which a loop over a dictionary allows
            }

            materials = new TreeLevelMaterials(settings) { _users = 1 };
            s_all[settings] = new WeakReference<TreeLevelMaterials>(materials);
            return materials;
        }
    }

    public void Release()
    {
        lock (s_gate)
            _users--;
    }

    /// <summary>Gives them the numbers of other settings; false when another stand draws with them too.</summary>
    public bool TryTune(in TreeStandSettings settings)
    {
        lock (s_gate)
        {
            if (_users > 1)
                return false;
            if (s_all.TryGetValue(_settings, out var known) && known.TryGetTarget(out var materials) && materials == this)
                s_all.Remove(_settings);
            ref var other = ref CollectionsMarshal.GetValueRefOrAddDefault(s_all, settings, out _);
            if (other is null || !other.TryGetTarget(out _))
                other = new WeakReference<TreeLevelMaterials>(this);
            _settings = settings;
        }

        lock (_gate)
        {
            foreach (var (key, material) in _foliage)
                Tune(material, key.Lod, key.Levels, key.Impostor, key.Height);
            foreach (var (key, (material, flat)) in _impostors)
                Tune(material, key.Levels, key.Height, flat);
        }

        return true;
    }

    /// <summary>The copy of <paramref name="source"/> for a level.</summary>
    /// <param name="source">The material of the species.</param>
    /// <param name="height">How tall the species is.</param>
    /// <param name="lod">Which level.</param>
    /// <param name="levels">How many there are.</param>
    /// <param name="impostor">Whether the last of them is an impostor.</param>
    public FoliageMaterial3D Of(FoliageMaterial3D source, float height, int lod, int levels, bool impostor)
    {
        lock (_gate)
        {
            ref var copy = ref CollectionsMarshal.GetValueRefOrAddDefault(_foliage, (source, source.Version, height, impostor, lod, levels), out var known);
            if (known)
                return copy!;
            copy = (FoliageMaterial3D)source.Duplicate();
            copy.ResourceName = $"{source.ResourceName} (level {lod})";
            copy.InstanceVisibility = _settings.LodSelection == TreeLodSelection.PerInstance;
            Tune(copy, lod, levels, impostor, height);
            return copy;
        }
    }

    /// <summary>The material of <paramref name="impostor"/>, the last of <paramref name="levels"/>, for trees with <paramref name="leafMaterial"/>.</summary>
    public ImpostorMaterial3D Of(TreeImpostor impostor, Material? leafMaterial, float height, int levels)
    {
        lock (_gate)
        {
            ref var known = ref CollectionsMarshal.GetValueRefOrAddDefault(_impostors, (impostor, leafMaterial, leafMaterial?.Version ?? 0, height, levels), out var exists);
            if (exists)
                return known.Material;
            var material = impostor.CreateMaterial();
            // Only foliage materials pick their level and vary per tree: a LowPoly tree's flat materials do neither, so its
            // impostor switches with the chunk and keeps the meshes' colour.
            var leaves = leafMaterial as FoliageMaterial3D;
            if (leaves is not null)
            {
                material.Translucency = leaves.Translucency;
                material.TranslucencyColor = leaves.TranslucencyColor;
                material.TranslucencyScatter = leaves.TranslucencyScatter;
                material.LeafRoughness = leaves.Roughness;
            }
            else
            {
                material.Translucency = 0f;
                material.LeafRoughness = (leafMaterial as StandardMaterial3D)?.Roughness ?? material.LeafRoughness;
            }

            material.InstanceVisibility = leaves is not null && _settings.LodSelection == TreeLodSelection.PerInstance;
            Tune(material, levels, height, leaves is null);
            known = (material, leaves is null);
            return material;
        }
    }

    private void Tune(FoliageMaterial3D foliage, int lod, int levels, bool impostor, float height)
    {
        (foliage.InstanceVisibilityBegin, foliage.InstanceVisibilityEnd) = Drawn(lod, levels, impostor);
        (foliage.InstanceShadowBegin, foliage.InstanceShadowEnd) = _settings.ShadowRange(lod, levels, impostor);
        foliage.InstanceVisibilityMargin = MathF.Max(_settings.LodFadeMargin, 0f);
        foliage.InstanceHeight = height;
        foliage.InstanceValueJitter = _settings.InstanceValueJitter;
        foliage.InstanceHueJitter = _settings.InstanceHueJitter;
    }

    private void Tune(ImpostorMaterial3D far, int levels, float height, bool flat)
    {
        (far.InstanceVisibilityBegin, far.InstanceVisibilityEnd) = Drawn(levels - 1, levels, true);
        (far.InstanceShadowBegin, far.InstanceShadowEnd) = _settings.ShadowRange(levels - 1, levels, true);
        far.InstanceVisibilityMargin = MathF.Max(_settings.LodFadeMargin, 0f);
        far.InstanceHeight = height;
        far.InstanceValueJitter = flat ? 0f : _settings.InstanceValueJitter;
        far.InstanceHueJitter = flat ? 0f : _settings.InstanceHueJitter;
        far.ShadowDensity = _settings.ImpostorShadowDensity;
    }

    private (float Begin, float End) Drawn(int lod, int levels, bool impostor)
    {
        var (begin, end) = _settings.DrawnRange(lod, levels, impostor);
        return (begin == float.MaxValue ? 0f : begin, end == float.MaxValue ? 0f : end);
    }
}
