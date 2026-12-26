using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>How a <see cref="TreeStand"/> is cut up, drawn and stood on: the settings of a <see cref="Ecs.Forest"/>.</summary>
internal readonly record struct TreeStandSettings
{
    public float ChunkSize { get; init; }
    public float Lod1Distance { get; init; }
    public float Lod2Distance { get; init; }
    public float MaxDistance { get; init; }
    public float ImpostorDistance { get; init; }
    public float VoxelDistance { get; init; }
    public float ShadowLod1Distance { get; init; }
    public float ImpostorShadowDensity { get; init; }
    public int ImpostorFrames { get; init; }
    public int ImpostorResolution { get; init; }
    public TreeLodSelection LodSelection { get; init; }
    public float LodFadeMargin { get; init; }
    public float InstanceValueJitter { get; init; }
    public float InstanceHueJitter { get; init; }
    public bool CastShadows { get; init; }
    public int ShadowMaxLod { get; init; }
    public int ShadowCoarseLod { get; init; }
    public bool Collision { get; init; }

    public bool HasImpostors => ImpostorDistance > 0f;

    public bool HasVoxels => VoxelDistance > 0f;

    /// <summary>The distances between which trees are cubes: up to the impostors, or to the end.</summary>
    public (float Begin, float End) VoxelRange => (VoxelDistance, HasImpostors ? ImpostorDistance : MaxDistance);

    public bool Varies => InstanceValueJitter > 0f || InstanceHueJitter > 0f;

    /// <summary>The distances between which level <paramref name="lod"/> of <paramref name="count"/> is drawn (<see cref="TreeMesh.LodRange"/>); with an impostor, the last mesh level ends where the impostor begins.</summary>
    public (float Begin, float End) LevelRange(int lod, int count, bool impostor)
    {
        if (!impostor)
            return TreeMesh.LodRange(lod, count, Lod1Distance, Lod2Distance, MaxDistance);
        if (lod == count - 1)
            return (ImpostorDistance, MaxDistance);
        var (begin, end) = TreeMesh.LodRange(lod, count - 1, Lod1Distance, Lod2Distance, ImpostorDistance);
        return begin < ImpostorDistance ? (begin, end <= 0f ? ImpostorDistance : MathF.Min(end, ImpostorDistance)) : (float.MaxValue, float.MaxValue);
    }

    /// <summary>As <see cref="LevelRange"/>, but where a mesh level is seen: it ends where the cubes begin. Its shadow stays, since cubes cast none.</summary>
    public (float Begin, float End) DrawnRange(int lod, int count, bool impostor)
    {
        var (begin, end) = LevelRange(lod, count, impostor);
        if (!HasVoxels || (impostor && lod == count - 1) || begin == float.MaxValue)
            return (begin, end);
        return begin < VoxelDistance ? (begin, end <= 0f ? VoxelDistance : MathF.Min(end, VoxelDistance)) : (float.MaxValue, float.MaxValue);
    }

    /// <summary>
    /// The distances between which a level casts into the shadow passes near the camera, when they are not those of <see cref="DrawnRange"/>; −1 otherwise. An end of 0 is
    /// none.
    /// </summary>
    public (float Begin, float End) ShadowRange(int lod, int count, bool impostor)
    {
        if (IsCoarseShadowLevel(lod))
            return (ShadowHandOff(count, impostor), 0f);
        return HasVoxels || ShadowLod1Distance > 0f ? CastRange(lod, count, impostor) : (-1f, -1f);
    }

    /// <summary>As <see cref="LevelRange"/>, but for shadows: level 1 may begin elsewhere (<see cref="Ecs.Forest.ShadowLod1Distance"/>).</summary>
    private (float Begin, float End) CastRange(int lod, int count, bool impostor) =>
        (ShadowLod1Distance > 0f ? this with { Lod1Distance = MathF.Min(ShadowLod1Distance, Lod2Distance) } : this).LevelRange(lod, count, impostor);

    /// <summary>
    /// Where the coarse level takes over in the shadow passes near the camera, for a variant of <paramref name="levels"/> levels (the last an impostor or not): the end of the
    /// coarsest finer level that casts (up to <see cref="ShadowMaxLod"/>), so each tree casts one level at every distance (ADR 0179); 0 when no finer level casts. With the
    /// default levels the impostor takes over at <see cref="Lod2Distance"/>, not at <see cref="ImpostorDistance"/>.
    /// </summary>
    public float ShadowHandOff(int levels, bool impostor)
    {
        var last = Math.Min(Math.Min(ShadowMaxLod, ShadowCoarseLod - 1), levels - 1);
        var handOff = 0f;
        for (var lod = 0; lod <= last; lod++)
        {
            var (begin, end) = CastRange(lod, levels, impostor);
            if (begin == float.MaxValue)
                continue; // an empty level (its switches coincide)
            if (end <= 0f)
                return float.MaxValue; // a finer level casts at every distance: the coarse level never takes over
            handOff = MathF.Max(handOff, end);
        }

        return handOff;
    }

    public bool IsCoarseShadowLevel(int lod) => ShadowCoarseLod >= 0 && lod == ShadowCoarseLod;

    /// <summary>Whether what was built for <paramref name="other"/> only needs new numbers, not new batches.</summary>
    public bool BuildsSame(in TreeStandSettings other) =>
        ChunkSize == other.ChunkSize && HasImpostors == other.HasImpostors && HasVoxels == other.HasVoxels && LodSelection == other.LodSelection && Collision == other.Collision &&
        (!HasImpostors || (ImpostorFrames == other.ImpostorFrames && ImpostorResolution == other.ImpostorResolution));
}

/// <summary>The trees of one species variant in one chunk at one level of detail, drawn together.</summary>
internal sealed class TreeBatch : IMultiMeshRange
{
    public Vector2I Chunk { get; init; }
    public int Species { get; init; }
    public int Variant { get; init; }
    public int Lod { get; init; }

    /// <summary>Levels of the variant, its impostor included.</summary>
    public int LodCount { get; init; }
    public bool IsImpostor { get; init; }
    public bool HasImpostorLevel { get; init; }
    public MultiMesh Trees { get; init; } = new();

    /// <summary>What is around all levels, so that they measure one distance and switch together.</summary>
    public Aabb Bounds { get; init; } = Aabb.Empty;

    /// <summary>For surface 0: the bark, or the impostor.</summary>
    public Material? Bark { get; init; }
    public Material? Leaves { get; init; }

    /// <summary>Where the trees stand when each picks its own level (ADR 0172); null when the chunk picks one.</summary>
    public Vector3[]? Origins { get; private set; }

    /// <summary>How far each reaches up from there, when distances are to the nearest point of that line (<see cref="TreeStand.Distance"/>); null when they are to the origin.</summary>
    public float[]? Heights { get; private set; }

    public float Begin { get; set; }
    public float End { get; set; }
    public bool CastsShadows { get; private set; }
    public ShadowCasterLod CasterLod { get; private set; }

    /// <summary>From where it casts into the shadow passes near the camera (ADR 0179: the coarse level; with cubes, the others too); negative: where it is drawn.</summary>
    public float ShadowBegin { get; private set; } = -1f;

    /// <summary>To where; 0 or less: no end.</summary>
    public float ShadowEnd { get; private set; } = -1f;

    /// <inheritdoc/>
    public bool HasShadowRange => ShadowBegin >= 0f;

    private float _margin;

    /// <summary><see cref="Bounds"/> with the lines that distances are measured to, which are as tall as the tallest variant.</summary>
    public Aabb Around { get; init; } = Aabb.Empty;

    /// <inheritdoc/>
    public MultiMeshReach Reach
    {
        get
        {
            var (near, far) = Begin >= float.MaxValue ? (float.MaxValue, 0f) : (MathF.Max(Begin - _margin, 0f), End > 0f ? End + _margin : float.PositiveInfinity);
            if (CastsShadows && HasShadowRange && ShadowBegin < float.MaxValue)
                (near, far) = (MathF.Min(near, ShadowBegin), MathF.Max(far, ShadowEnd > 0f ? ShadowEnd : float.PositiveInfinity));
            return new MultiMeshReach(Around, near, far);
        }
    }

    /// <summary>Lets each tree pick its own level.</summary>
    /// <param name="origins">Where they stand.</param>
    /// <param name="heights">How far each reaches up, or null.</param>
    public void PickPerTree(Vector3[] origins, float[]? heights) => (Origins, Heights) = (origins, heights);

    /// <summary>Takes out the tree that stands at <paramref name="place"/>, if it is one of these.</summary>
    public bool Take(Vector3 place)
    {
        var index = TreeStand.IndexAt(Trees.Transforms, place);
        if (index < 0)
            return false;
        Trees.Transforms = TreeStand.Without(Trees.Transforms, index);
        Origins = Origins is null ? null : TreeStand.Without(Origins, index);
        Heights = Heights is null ? null : TreeStand.Without(Heights, index);
        return true;
    }

    public void Apply(in TreeStandSettings settings)
    {
        (Begin, End) = settings.DrawnRange(Lod, LodCount, HasImpostorLevel);
        _margin = MathF.Max(settings.LodFadeMargin, 0f);
        (ShadowBegin, ShadowEnd) = settings.ShadowRange(Lod, LodCount, HasImpostorLevel);
        if (settings.ShadowCoarseLod < 0)
            (CastsShadows, CasterLod) = (settings.CastShadows && Lod <= settings.ShadowMaxLod, ShadowCasterLod.All);
        else if (Lod == settings.ShadowCoarseLod)
            (CastsShadows, CasterLod) = (settings.CastShadows, ShadowCasterLod.Coarse);
        else
            (CastsShadows, CasterLod) = (settings.CastShadows && Lod < settings.ShadowCoarseLod && Lod <= settings.ShadowMaxLod, ShadowCasterLod.Fine);
    }

    /// <summary>Whether a tree of it is in the range of the level and its fades (exact, so a chunk draws only the levels its trees use), or the middle of the chunk.</summary>
    public bool IsDrawn(Vector3 camera, in Matrix4x4 model, in Aabb bounds)
    {
        if (Origins is not { } origins)
            return VisibilityRange.Holds(Vector3.Distance(camera, bounds.Center), Begin, End);
        if (Begin >= float.MaxValue)
            return false;
        var near = Begin > 0f ? MathF.Max(Begin - _margin, 0f) : 0f;
        var far = End > 0f ? End + _margin : float.PositiveInfinity;
        return AnyIn(origins, camera, model, near * near, far * far);
    }

    /// <summary>Whether a tree of it, or the middle of the chunk, is in the range of its shadow. The vertex shader switches each tree exactly there.</summary>
    public bool Casts(Vector3 camera, in Matrix4x4 model, in Aabb bounds) => Origins is { } origins
        ? AnyIn(origins, camera, model, ShadowBegin * ShadowBegin, ShadowEnd > 0f ? ShadowEnd * ShadowEnd : float.PositiveInfinity)
        : VisibilityRange.Holds(Vector3.Distance(camera, bounds.Center), ShadowBegin, ShadowEnd);

    private bool AnyIn(Vector3[] origins, Vector3 camera, in Matrix4x4 model, float near2, float far2)
    {
        var up = new Vector3(model.M21, model.M22, model.M23);
        for (var i = 0; i < origins.Length; i++)
        {
            var origin = Vector3.Transform(origins[i], model);
            var distance = Heights is { } heights ? TreeStand.Distance(camera, origin, up * heights[i]) : Vector3.Distance(camera, origin);
            var d2 = distance * distance;
            if (d2 >= near2 && d2 < far2)
                return true;
        }

        return false;
    }
}

/// <summary>The trunks of a chunk: a capsule and where it stands for every tree.</summary>
internal sealed record TreeTrunks(Vector2I Chunk, CapsuleShape3D[] Shapes, Transform3D[] Places);

/// <summary>
/// What a <see cref="Ecs.Forest"/> shows with attached entities: the placements in chunks, a <see cref="TreeBatch"/> for each species variant and level of a chunk, and its
/// trunks. It can be built on another thread.
/// </summary>
internal sealed class TreeStand
{
    private readonly Dictionary<(FoliageMaterial3D, int, bool, int), FoliageMaterial3D> _levelMaterials = [];
    private readonly Dictionary<TreeImpostor, ImpostorMaterial3D> _impostorMaterials = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<ImpostorMaterial3D> _flatImpostors = new(ReferenceEqualityComparer.Instance); // of LowPoly trees: no variation per tree
    private readonly Dictionary<Material, (int Species, int Lod, int Levels, bool Impostor)> _levels = new(ReferenceEqualityComparer.Instance);
    private float[] _heights = []; // of each species, its tallest variant
    private bool _built;

    /// <summary>In chunk, species, variant, level order.</summary>
    public List<TreeBatch> Batches { get; } = [];

    /// <summary>Those that are cubes from <see cref="TreeStandSettings.VoxelDistance"/> on; empty without one.</summary>
    public List<VoxelTreeBatch> Voxels { get; } = [];

    /// <summary>The chunks of <see cref="Voxels"/>, so that those too far away are not looked at one by one.</summary>
    public List<VoxelTreeChunk> VoxelChunks { get; } = [];

    public List<TreeTrunks> Trunks { get; } = [];

    /// <summary>Chunks with at least one tree.</summary>
    public int ChunkCount { get; private set; }

    public TreeStandSettings Settings { get; private set; }

    /// <summary>
    /// How far a tree is: to the nearest point of the line from <paramref name="origin"/> along <paramref name="up"/>, its height. High above the ground the crowns beside the
    /// camera are near and their roots are not. <c>instanceDistance</c> in <c>include/foliage.slang</c> is the same.
    /// </summary>
    internal static float Distance(Vector3 camera, Vector3 origin, Vector3 up)
    {
        var toCamera = camera - origin;
        var along = Math.Clamp(Vector3.Dot(toCamera, up) / MathF.Max(up.LengthSquared(), 1e-12f), 0f, 1f);
        return (toCamera - up * along).Length();
    }

    /// <summary>Takes new settings; false when they need another <see cref="Build"/>, which is then up to the caller.</summary>
    public bool Apply(in TreeStandSettings settings)
    {
        if (_built && settings == Settings)
            return true;
        if (!_built || !settings.BuildsSame(Settings))
            return false;
        if (settings.Varies && _levelMaterials.Count == 0 && _impostorMaterials.Count == 0 && Batches.Count > 0)
            return false; // the batches still draw the species' shared materials: they need copies
        Settings = settings;
        Tune();
        return true;
    }

    /// <summary>Generates the variants and makes every batch and the trunks. The old ones are forgotten.</summary>
    /// <param name="species">What <see cref="TreePlacement.Species"/> refers to.</param>
    /// <param name="placements">The trees, <see cref="TreePlacements.Stride"/> numbers each.</param>
    /// <param name="settings">How.</param>
    /// <param name="progress">Told how much is done, 0 to 1: half for the variants, half for the batches, whose first use of a variant bakes its impostor.</param>
    public void Build(TreeSpecies[] species, float[] placements, in TreeStandSettings settings, Action<float>? progress = null)
    {
        Clear();
        Settings = settings;
        _built = true;
        var count = placements.Length / TreePlacements.Stride;
        if (count == 0 || species.Length == 0)
            return;

        var variants = Generate(species, progress);
        _heights = Array.ConvertAll(variants, static kind => kind.Max(static mesh => mesh?.Lods[0].Bounds.Max.Y) ?? 0f);
        var buckets = new SortedDictionary<(int Cz, int Cx, int Species, int Variant), List<int>>();
        var chunks = new HashSet<Vector2I>();
        for (var i = 0; i < count; i++)
        {
            var p = TreePlacements.PlacementAt(placements, i);
            if ((uint)p.Species >= (uint)species.Length || variants[p.Species].Length == 0)
                continue;
            var variant = TreePlacements.VariantOf(p.Position, variants[p.Species].Length);
            if (variants[p.Species][variant] is null)
                continue;
            var chunk = TreePlacements.ChunkOf(p.Position, MathF.Max(settings.ChunkSize, 1f));
            chunks.Add(chunk);
            var key = (chunk.Y, chunk.X, p.Species, variant);
            if (!buckets.TryGetValue(key, out var list))
                buckets.Add(key, list = []);
            list.Add(i);
        }

        ChunkCount = chunks.Count;
        var trunks = new Dictionary<Vector2I, (List<CapsuleShape3D> Shapes, List<Transform3D> Places)>();
        var done = 0;
        foreach (var ((cz, cx, s, v), indices) in buckets)
        {
            progress?.Invoke(0.5f + 0.5f * done++ / buckets.Count);
            var mesh = variants[s][v]!;
            var chunk = new Vector2I(cx, cz);
            var places = new Transform3D[indices.Count];
            for (var k = 0; k < places.Length; k++)
            {
                var p = TreePlacements.PlacementAt(placements, indices[k]);
                places[k] = Transform3D.FromTrs(p.Position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, p.Yaw), new Vector3(p.Scale));
            }

            AddBatches(chunk, species[s], s, v, mesh, places);
            if (!settings.Collision || mesh.TrunkShape is not { } trunk)
                continue;
            if (!trunks.TryGetValue(chunk, out var solid))
                trunks.Add(chunk, solid = ([], []));
            foreach (var index in indices)
            {
                var p = TreePlacements.PlacementAt(placements, index);
                solid.Shapes.Add(trunk);
                solid.Places.Add(Transform3D.FromTrs(p.Position + new Vector3(0f, trunk.Height * 0.5f * p.Scale, 0f), Quaternion.Identity, new Vector3(p.Scale)));
            }
        }

        foreach (var (chunk, solid) in trunks)
            Trunks.Add(new TreeTrunks(chunk, [.. solid.Shapes], [.. solid.Places]));
        Tune();
    }

    /// <summary>
    /// Takes one tree out of the batches, the cubes and the trunks; the others stay as they are.
    /// </summary>
    /// <param name="tree">Where it stood.</param>
    /// <returns>Which of <see cref="Trunks"/> is another one now, or −1.</returns>
    public int Take(in TreePlacement tree)
    {
        var chunk = TreePlacements.ChunkOf(tree.Position, MathF.Max(Settings.ChunkSize, 1f));
        foreach (var batch in Batches)
        {
            if (batch.Chunk == chunk && batch.Species == tree.Species)
                batch.Take(tree.Position);
        }

        foreach (var voxels in Voxels)
        {
            if (IndexAt(voxels.Places, tree.Position) is >= 0 and var index)
                voxels.Places = Without(voxels.Places, index);
        }

        for (var i = 0; i < Trunks.Count; i++)
        {
            var trunks = Trunks[i];
            if (trunks.Chunk != chunk)
                continue;
            var index = Array.FindIndex(trunks.Places, Above(tree.Position));
            if (index < 0)
                return -1;
            Trunks[i] = trunks with { Shapes = Without(trunks.Shapes, index), Places = Without(trunks.Places, index) };
            return i;
        }

        return -1;

        static Predicate<Transform3D> Above(Vector3 root) => place => place.Origin.X == root.X && place.Origin.Z == root.Z;
    }

    /// <summary>The first of <paramref name="places"/> that is exactly at <paramref name="origin"/>, or −1.</summary>
    internal static int IndexAt(Transform3D[] places, Vector3 origin)
    {
        for (var i = 0; i < places.Length; i++)
        {
            if (places[i].Origin == origin)
                return i;
        }

        return -1;
    }

    internal static T[] Without<T>(T[] all, int index) => [.. all.AsSpan(0, index), .. all.AsSpan(index + 1)];

    private static TreeMesh?[][] Generate(TreeSpecies[] species, Action<float>? progress)
    {
        var generator = new Trees.TreeGenerator();
        var variants = new TreeMesh?[species.Length][];
        var total = 0;
        foreach (var kind in species)
            total += kind?.VariantCount ?? 0;
        var done = 0;
        for (var s = 0; s < species.Length; s++)
        {
            variants[s] = species[s] is { } kind ? new TreeMesh?[kind.VariantCount] : [];
            for (var v = 0; v < variants[s].Length; v++)
            {
                variants[s][v] = species[s].GetVariant(v, generator);
                progress?.Invoke(0.5f * ++done / Math.Max(1, total));
            }
        }

        return variants;
    }

    private void AddBatches(Vector2I chunk, TreeSpecies species, int s, int v, TreeMesh mesh, Transform3D[] places)
    {
        var settings = Settings;
        var bark = species.ResolveBarkMaterial(mesh);
        var impostor = settings.HasImpostors
            ? mesh.GetImpostor(bark, species.ResolveLeafMaterial(mesh), new TreeImpostorOptions
            {
                Frames = Math.Clamp(settings.ImpostorFrames, 2, 16),
                CellSize = Math.Clamp(settings.ImpostorResolution, 16, 512),
            })
            : null;
        var meshLevels = mesh.Lods.Length;
        var levels = meshLevels + (impostor is null ? 0 : 1);
        var origins = Array.ConvertAll(places, static p => p.Origin);
        var heights = Array.ConvertAll(places, p => p.Basis.Y.Length() * _heights[s]);
        var trees = new MultiMesh[levels];
        var bounds = Aabb.Empty;
        for (var lod = 0; lod < levels; lod++)
        {
            trees[lod] = new MultiMesh { Mesh = lod < meshLevels ? mesh.Lods[lod] : impostor!.Mesh, Transforms = places }; // one array for all levels
            bounds = bounds.Merge(trees[lod].GetAabb());
        }

        var around = bounds;
        for (var i = 0; i < places.Length; i++)
            around = around.Encapsulate(origins[i]).Encapsulate(origins[i] + Vector3.UnitY * heights[i]);
        if (settings.HasVoxels)
            AddVoxels(chunk, species, s, mesh, places, bounds, around);
        for (var lod = 0; lod < levels; lod++)
        {
            var isImpostor = lod >= meshLevels;
            Material? trunk = isImpostor ? ImpostorMaterial(impostor!, species, s, mesh, lod, levels) : LevelMaterial(bark, s, lod, levels, impostor is not null);
            var perTree = settings.LodSelection == TreeLodSelection.PerInstance && trunk is FoliageMaterial3D { InstanceVisibility: true } or ImpostorMaterial3D { InstanceVisibility: true };
            var batch = new TreeBatch
            {
                Chunk = chunk,
                Species = s,
                Variant = v,
                Lod = lod,
                LodCount = levels,
                IsImpostor = isImpostor,
                HasImpostorLevel = impostor is not null,
                Trees = trees[lod],
                Bounds = bounds,
                Around = around,
                Bark = trunk,
                Leaves = isImpostor ? null : LevelMaterial(species.ResolveLeafMaterial(mesh, lod), s, lod, levels, impostor is not null),
            };
            if (perTree)
                batch.PickPerTree(origins, settings.HasVoxels ? heights : null);
            (trees[lod].CustomAabb, trees[lod].Range) = (bounds, batch);
            Batches.Add(batch);
        }
    }

    // The same trees as cubes. They switch with their finest leaves, or trunks where there are none.
    private void AddVoxels(Vector2I chunk, TreeSpecies species, int s, TreeMesh mesh, Transform3D[] places, in Aabb bounds, in Aabb around)
    {
        if (VoxelChunks.Count > 0 && VoxelChunks[^1] is var last && last.Chunk == chunk)
            VoxelChunks[^1] = last with { Around = last.Around.Merge(around), Count = last.Count + 1 };
        else
            VoxelChunks.Add(new VoxelTreeChunk(chunk, around, Voxels.Count, 1));
        var (bark, leaves) = (species.ResolveBarkMaterial(mesh), species.ResolveLeafMaterial(mesh));
        Voxels.Add(new VoxelTreeBatch
        {
            Voxels = mesh.GetVoxels(bark, leaves),
            Places = places,
            Bounds = bounds,
            Bark = bark,
            Leaves = leaves,
            Height = _heights[s],
            PerTree = Settings.LodSelection == TreeLodSelection.PerInstance && (leaves ?? bark) is FoliageMaterial3D,
        });
    }

    // When each tree picks its level (ADR 0172), or its colour (ADR 0175): a copy of the material, which draws only the trees in the level's range.
    private Material? LevelMaterial(Material? material, int species, int lod, int levels, bool impostor)
    {
        var perInstance = Settings.LodSelection == TreeLodSelection.PerInstance;
        if ((!perInstance && !Settings.Varies) || material is not FoliageMaterial3D foliage)
            return material;
        var key = (foliage, species, impostor, lod);
        if (!_levelMaterials.TryGetValue(key, out var copy))
        {
            copy = (FoliageMaterial3D)foliage.Duplicate();
            copy.ResourceName = $"{foliage.ResourceName} (level {lod})";
            copy.InstanceVisibility = perInstance;
            _levelMaterials.Add(key, copy);
        }

        _levels[copy] = (species, lod, levels, impostor);
        return copy;
    }

    private ImpostorMaterial3D ImpostorMaterial(TreeImpostor impostor, TreeSpecies species, int s, TreeMesh mesh, int lod, int levels)
    {
        if (!_impostorMaterials.TryGetValue(impostor, out var material))
        {
            material = impostor.CreateMaterial();
            var leafMaterial = species.ResolveLeafMaterial(mesh);
            // Only foliage materials pick their level and vary per tree: a LowPoly tree's flat materials do neither, so its
            // impostor switches with the chunk and keeps the meshes' colour.
            var perTree = leafMaterial is FoliageMaterial3D;
            if (leafMaterial is FoliageMaterial3D leaves)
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
                _flatImpostors.Add(material);
            }

            material.InstanceVisibility = perTree && Settings.LodSelection == TreeLodSelection.PerInstance;
            _impostorMaterials.Add(impostor, material);
        }

        _levels[material] = (s, lod, levels, true);
        return material;
    }

    // The numbers of the settings, on the batches and on the materials that are its own.
    private void Tune()
    {
        var settings = Settings;
        foreach (var batch in Batches)
            batch.Apply(settings);

        var margin = MathF.Max(settings.LodFadeMargin, 0f);
        foreach (var (material, (species, lod, levels, impostor)) in _levels)
        {
            var (begin, end) = settings.DrawnRange(lod, levels, impostor);
            begin = begin == float.MaxValue ? 0f : begin;
            end = end == float.MaxValue ? 0f : end;
            var (shadowBegin, shadowEnd) = settings.ShadowRange(lod, levels, impostor);
            var height = settings.HasVoxels ? _heights[species] : 0f; // without cubes no level is so near that it matters
            switch (material)
            {
                case FoliageMaterial3D foliage:
                    foliage.InstanceVisibilityBegin = begin;
                    foliage.InstanceVisibilityEnd = end;
                    foliage.InstanceVisibilityMargin = margin;
                    foliage.InstanceHeight = height;
                    foliage.InstanceShadowBegin = shadowBegin;
                    foliage.InstanceShadowEnd = shadowEnd;
                    foliage.InstanceValueJitter = settings.InstanceValueJitter;
                    foliage.InstanceHueJitter = settings.InstanceHueJitter;
                    break;
                case ImpostorMaterial3D far:
                    far.InstanceVisibilityBegin = begin;
                    far.InstanceVisibilityEnd = end;
                    far.InstanceVisibilityMargin = margin;
                    far.InstanceHeight = height;
                    far.InstanceShadowBegin = shadowBegin;
                    far.InstanceShadowEnd = shadowEnd;
                    var flat = _flatImpostors.Contains(far);
                    far.InstanceValueJitter = flat ? 0f : settings.InstanceValueJitter;
                    far.InstanceHueJitter = flat ? 0f : settings.InstanceHueJitter;
                    far.ShadowDensity = settings.ImpostorShadowDensity;
                    break;
            }
        }
    }

    private void Clear()
    {
        Batches.Clear();
        Voxels.Clear();
        VoxelChunks.Clear();
        Trunks.Clear();
        _levelMaterials.Clear();
        _impostorMaterials.Clear();
        _flatImpostors.Clear();
        _levels.Clear();
        ChunkCount = 0;
    }
}
