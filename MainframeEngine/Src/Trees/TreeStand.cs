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

    /// <summary>Whether a level is seen, or casts, at any distance.</summary>
    public bool Shows(int lod, int count, bool impostor) =>
        DrawnRange(lod, count, impostor).Begin < float.MaxValue || (CastShadows && ShadowRange(lod, count, impostor).Begin is >= 0f and < float.MaxValue);

    /// <summary>Whether trees are cubes at any distance.</summary>
    public bool ShowsVoxels => HasVoxels && (VoxelRange.End <= 0f || VoxelRange.Begin < VoxelRange.End);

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

    /// <summary>How large <see cref="Chunk"/> is, in metres.</summary>
    public float ChunkSize { get; init; }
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

    /// <summary>Both. Batches of a <see cref="TreeStand"/> that are drawn alike share it.</summary>
    public SurfaceMaterials Look { get => field ??= new SurfaceMaterials(Bark, Leaves); set; }

    /// <summary>Where the trees stand when each picks its own level (ADR 0172); null when the chunk picks one.</summary>
    public Vector3[]? Origins { get; private set; }

    /// <summary>What is around each at every level, with room for the wind.</summary>
    private Aabb[] _bounds = [];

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

    private const float Slack = 0.02f; // metres: the vertex shader, which has the last word, may round to the other side of a switch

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
    /// <param name="bounds">What is around each, or nothing: then they are always drawn together.</param>
    public void PickPerTree(Vector3[] origins, float[]? heights, Aabb[] bounds) => (Origins, Heights, _bounds) = (origins, heights, bounds);

    /// <summary>Takes out the tree that stands at <paramref name="place"/>, if it is one of these.</summary>
    public bool Take(Vector3 place)
    {
        var index = TreeStand.IndexAt(Trees.Transforms, place);
        if (index < 0)
            return false;
        Trees.Transforms = TreeStand.Without(Trees.Transforms, index);
        Origins = Origins is null ? null : TreeStand.Without(Origins, index);
        Heights = Heights is null ? null : TreeStand.Without(Heights, index);
        _bounds = _bounds.Length == 0 ? _bounds : TreeStand.Without(_bounds, index);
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

    /// <inheritdoc/>
    public bool Split(Vector3 camera, in Frustum frustum, in Matrix4x4 model, bool casts, List<MultiMeshRun> runs)
    {
        if (Origins is not { } origins || _bounds.Length != origins.Length)
            return false;
        var (begin, end) = Begin >= float.MaxValue ? (float.MaxValue, float.MaxValue) : (MathF.Max(Begin - _margin, 0f), End > 0f ? End + _margin : float.PositiveInfinity);
        var (castBegin, castEnd) = HasShadowRange ? (ShadowBegin, ShadowEnd > 0f ? ShadowEnd : float.PositiveInfinity) : (begin, end);
        var up = new Vector3(model.M21, model.M22, model.M23);
        var run = default(MultiMeshRun);
        for (var i = 0; i < origins.Length; i++)
        {
            var distance = DistanceOf(i, camera, model, up);
            var (nearer, farther) = (distance - Slack, distance + Slack);
            var (drawn, shadow) = (farther >= begin && nearer < end, casts && farther >= castBegin && nearer < castEnd);
            var bounds = drawn || shadow ? _bounds[i].Transform(model) : default;
            drawn = drawn && frustum.Intersects(bounds);
            if (run.Count > 0 && (drawn, shadow) == (run.IsDrawn, run.Casts))
            {
                run = run with { Count = run.Count + 1, Bounds = run.Bounds.Merge(bounds) };
                continue;
            }

            if (run.Count > 0)
                runs.Add(run);
            run = drawn || shadow ? new MultiMeshRun(i, 1, drawn, shadow, bounds) : default;
        }

        if (run.Count > 0)
            runs.Add(run);
        return true;
    }

    private float DistanceOf(int tree, Vector3 camera, in Matrix4x4 model, Vector3 up)
    {
        var origin = Vector3.Transform(Origins![tree], model);
        return Heights is { } heights ? TreeStand.Distance(camera, origin, up * heights[tree]) : Vector3.Distance(camera, origin);
    }

    private bool AnyIn(Vector3[] origins, Vector3 camera, in Matrix4x4 model, float near2, float far2)
    {
        var up = new Vector3(model.M21, model.M22, model.M23);
        for (var i = 0; i < origins.Length; i++)
        {
            var distance = DistanceOf(i, camera, model, up);
            var d2 = distance * distance;
            if (d2 >= near2 && d2 < far2)
                return true;
        }

        return false;
    }
}

/// <summary>The trunks of a chunk: a capsule and where it stands for every tree.</summary>
internal sealed record TreeTrunks(Vector2I Chunk, CapsuleShape3D[] Shapes, Transform3D[] Places)
{
    /// <summary>All of them.</summary>
    public CompoundShape3D Solid { get; } = new(Shapes, Places);
}

/// <summary>
/// What a <see cref="Ecs.Forest"/> shows with attached entities: the placements in chunks, a <see cref="TreeBatch"/> for each species variant and level of a chunk, and its
/// trunks. It can be built on another thread.
/// </summary>
internal sealed class TreeStand
{
    private const float ImpostorChunkSize = 256f; // impostors are drawn far away, where many small chunks cost more than drawing a few trees too many

    private const float WindRoom = 0.5f; // metres that the wind may move a leaf out of the bounds of its tree

    private readonly HashSet<(int Lod, int Levels, bool Impostor)> _leftOut = []; // the levels without batches, since nothing of them shows
    private readonly Dictionary<(Material?, Material?), SurfaceMaterials> _looks = [];
    private TreeLevelMaterials? _materials; // null until a level needs a copy
    private float[] _heights = []; // of each species, its tallest variant
    private bool _built;

    /// <summary>Without the levels that never show. In chunk, species, variant, level order, and then the impostors that each tree picks itself, which are in larger chunks.</summary>
    public List<TreeBatch> Batches { get; } = [];

    /// <summary>Those that are cubes from <see cref="TreeStandSettings.VoxelDistance"/> on; empty without one.</summary>
    public List<VoxelTreeBatch> Voxels { get; } = [];

    /// <summary>What the renderer that has all of <see cref="Voxels"/> on the GPU has left here, so that it need not look for each every frame.</summary>
    public object? VoxelsKnownTo { get; set; }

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
        if (settings.Varies && _materials is null && Batches.Count > 0)
            return false; // the batches still draw the species' shared materials: they need copies
        foreach (var (lod, levels, impostor) in _leftOut)
        {
            if (settings.Shows(lod, levels, impostor))
                return false;
        }

        if (settings.ShowsVoxels != Settings.ShowsVoxels || _materials?.TryTune(settings) == false)
            return false;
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
        var impostors = new SortedDictionary<(int, int, int, int), Impostors>();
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

            AddBatches(chunk, species[s], s, v, mesh, places, impostors);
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

        foreach (var ((cz, cx, s, v), group) in impostors)
            AddImpostors(new Vector2I(cx, cz), s, v, group);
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
            if (batch.Species == tree.Species && batch.Chunk == TreePlacements.ChunkOf(tree.Position, batch.ChunkSize))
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
            Trunks[i] = new TreeTrunks(chunk, Without(trunks.Shapes, index), Without(trunks.Places, index));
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

    // The trees of one variant in a large chunk, as impostors.
    private sealed class Impostors
    {
        public required Mesh Mesh;
        public required ImpostorMaterial3D Material;
        public required int Levels;
        public required float ChunkSize;
        public readonly List<Transform3D> Places = [];
        public readonly List<float> Heights = [];
        public Aabb Bounds = Aabb.Empty, Around = Aabb.Empty;
    }

    private void AddImpostors(Vector2I chunk, int s, int v, Impostors group)
    {
        var trees = new MultiMesh { Mesh = group.Mesh, Transforms = [.. group.Places] };
        var batch = new TreeBatch
        {
            Chunk = chunk,
            ChunkSize = group.ChunkSize,
            Species = s,
            Variant = v,
            Lod = group.Levels - 1,
            LodCount = group.Levels,
            IsImpostor = true,
            HasImpostorLevel = true,
            Trees = trees,
            Bounds = group.Bounds,
            Around = group.Around,
            Bark = group.Material,
        };
        batch.PickPerTree(Array.ConvertAll(trees.Transforms, static p => p.Origin), Settings.HasVoxels ? [.. group.Heights] : null, []); // two triangles each
        (trees.CustomAabb, trees.Range) = (group.Bounds, batch);
        Add(batch);
    }

    private void AddBatches(Vector2I chunk, TreeSpecies species, int s, int v, TreeMesh mesh, Transform3D[] places, SortedDictionary<(int, int, int, int), Impostors> impostors)
    {
        var settings = Settings;
        var chunkSize = MathF.Max(settings.ChunkSize, 1f);
        var wide = (int)MathF.Max(ImpostorChunkSize / chunkSize, 1f); // chunks of an impostor chunk, along a side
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
        if (settings.ShowsVoxels)
            AddVoxels(chunk, species, s, mesh, places, bounds, around);
        Aabb[]? each = null; // one array for all levels
        for (var lod = 0; lod < levels; lod++)
        {
            var isImpostor = lod >= meshLevels;
            if (!settings.Shows(lod, levels, impostor is not null))
            {
                _leftOut.Add((lod, levels, impostor is not null));
                continue;
            }

            Material? trunk = isImpostor ? (_materials ??= TreeLevelMaterials.Take(settings)).Of(impostor!, species.ResolveLeafMaterial(mesh), HeightOf(s), levels) : LevelMaterial(bark, s, lod, levels, impostor is not null);
            var perTree = settings.LodSelection == TreeLodSelection.PerInstance && trunk is FoliageMaterial3D { InstanceVisibility: true } or ImpostorMaterial3D { InstanceVisibility: true };
            if (isImpostor && perTree && wide > 1 && trunk is ImpostorMaterial3D flat)
            {
                var place = TreePlacements.ChunkOf(places[0].Origin, chunkSize * wide);
                var key = (place.Y, place.X, s, v);
                if (!impostors.TryGetValue(key, out var group))
                    impostors.Add(key, group = new Impostors { Mesh = impostor!.Mesh, Material = flat, Levels = levels, ChunkSize = chunkSize * wide });
                group.Places.AddRange(places);
                group.Heights.AddRange(heights);
                (group.Bounds, group.Around) = (group.Bounds.Merge(bounds), group.Around.Merge(around));
                continue;
            }

            var batch = new TreeBatch
            {
                Chunk = chunk,
                ChunkSize = chunkSize,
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
                batch.PickPerTree(origins, settings.HasVoxels ? heights : null, isImpostor ? [] : each ??= Around(mesh, places));
            (trees[lod].CustomAabb, trees[lod].Range) = (bounds, batch);
            Add(batch);
        }
    }

    // What is around each tree at every level.
    private static Aabb[] Around(TreeMesh mesh, Transform3D[] places)
    {
        var levels = Aabb.Empty;
        foreach (var level in mesh.Lods)
            levels = levels.Merge(level.Bounds);
        return Array.ConvertAll(places, place =>
        {
            var tree = levels.Transform(place.ToMatrix4x4());
            return new Aabb(tree.Min - new Vector3(WindRoom), tree.Max + new Vector3(WindRoom));
        });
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
        return (_materials ??= TreeLevelMaterials.Take(Settings)).Of(foliage, HeightOf(species), lod, levels, impostor);
    }

    private float HeightOf(int species) => Settings.HasVoxels ? _heights[species] : 0f; // without cubes no level is so near that it matters

    private void Tune()
    {
        foreach (var batch in Batches)
            batch.Apply(Settings);
    }

    /// <summary>
    /// Makes what the entities that show it need, on the thread that loads it: handles, the objects of the renderer and the physics shapes. Of a tile with hundreds of batches they
    /// were the longest part of the frame in which it came. <see cref="Release"/> takes the handles back.
    /// </summary>
    public void MakeReady()
    {
        foreach (var batch in Batches)
        {
            ResourceHandle.Of(batch.Trees);
            EntityMultiMeshes.Prepare(batch.Trees, ResourceHandle.Of<Material>(batch.Look));
        }

        foreach (var trunks in Trunks)
        {
            ResourceHandle.Of<Shape3D>(trunks.Solid);
            try
            {
                JoltShapes.Get(trunks.Solid, Basis.Identity, out _);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                // The body that gets it says why.
            }
        }
    }

    private void Add(TreeBatch batch)
    {
        if (!_looks.TryGetValue((batch.Bark, batch.Leaves), out var look))
            _looks.Add((batch.Bark, batch.Leaves), look = batch.Look);
        batch.Look = look;
        Batches.Add(batch);
    }

    /// <summary>Forgets the trees, so that others may change the materials that they were drawn with.</summary>
    public void Release()
    {
        Clear();
        _built = false;
    }

    private void Clear()
    {
        foreach (var batch in Batches)
        {
            ResourceHandle.Release(batch.Trees);
            ResourceHandle.Release<Material>(batch.Look);
        }

        foreach (var trunks in Trunks)
            ResourceHandle.Release<Shape3D>(trunks.Solid);
        _looks.Clear();
        Batches.Clear();
        Voxels.Clear();
        VoxelChunks.Clear();
        VoxelsKnownTo = null;
        Trunks.Clear();
        _leftOut.Clear();
        _materials?.Release();
        _materials = null;
        ChunkCount = 0;
    }
}
