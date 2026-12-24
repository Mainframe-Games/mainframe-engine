using System.Numerics;

namespace MainframeEngine;

/// <summary>A colour draw or a caster of a <see cref="RenderSet"/>.</summary>
internal readonly record struct RenderSetDraw(MaterialGpu Material, int Surface, bool Extra);

/// <summary>
/// A mesh with the materials it is drawn with (#362): instances that share one are culled into the same batches. Kept by the
/// nodes that show it, and found by its content, so equal nodes share a set whoever made them.
/// </summary>
internal sealed class RenderSet
{
    /// <summary>Its place in the renderer's table and in <see cref="RenderCulling"/>'s, reused after its release.</summary>
    public int Slot { get; init; }
    public int RefCount { get; set; }
    public required MeshGpu Mesh { get; init; }
    public required MaterialGpu?[] Materials { get; init; }
    public required MeshExtraPass[] Extras { get; init; }
    public bool Mirrored { get; init; }

    /// <summary>The generation of <see cref="Mesh"/> that <see cref="Draws"/> and <see cref="Casters"/> were listed from.</summary>
    public int MeshGeneration { get; set; } = -1;
    public ulong PreparedFrame { get; set; }
    public bool OneByOne { get; set; }
    public RenderSetDraw[] Draws { get; set; } = [];
    public RenderSetDraw[] Casters { get; set; } = [];

    /// <summary>What sets are looked up by.</summary>
    internal readonly struct Key(MeshGpu mesh, MaterialGpu?[] materials, MeshExtraPass[] extras, bool mirrored) : IEquatable<Key>
    {
        private readonly MeshGpu _mesh = mesh;
        private readonly MaterialGpu?[] _materials = materials;
        private readonly MeshExtraPass[] _extras = extras;
        private readonly bool _mirrored = mirrored;

        public bool Equals(Key other) =>
            ReferenceEquals(_mesh, other._mesh) && _mirrored == other._mirrored && _materials.AsSpan().SequenceEqual(other._materials)
            && _extras.AsSpan().SequenceEqual(other._extras);

        public override bool Equals(object? obj) => obj is Key other && Equals(other);

        public override int GetHashCode()
        {
            var hash = _mesh.Id * 2 + (_mirrored ? 1 : 0);
            foreach (var material in _materials)
                hash = HashCode.Combine(hash, material?.Id ?? 0);
            foreach (var extra in _extras)
                hash = HashCode.Combine(hash, extra.Surface, extra.Material.Id);
            return hash;
        }
    }
}

/// <summary>Draws from the render world in batches (#362, docs/rendering/render-world.md).</summary>
internal sealed unsafe partial class MeshRenderer
{
    private readonly Dictionary<RenderSet.Key, RenderSet> _sets = [];
    private readonly List<RenderSet?> _setTable = []; // by RenderSet.Slot
    private readonly Stack<int> _freeSets = new();
    private byte[] _usedMeshes = [];
    private int _meshChanges; // meshes whose geometry changed so far

    /// <summary>The culling of every view and shadow pass (tests read its batches).</summary>
    internal RenderCulling Culling { get; } = new();

    /// <summary>The set in place <paramref name="slot"/> (tests).</summary>
    internal RenderSet SetAt(int slot) => _setTable[slot]!;

    // ── Sets ───────────────────────────────────────────────────────────────────

    // The set of a node whose mesh and materials are resolved.
    private RenderSet SetFor(GeometryInstance3D node, MeshGpu mesh, bool mirrored)
    {
        if (node.GpuSet is { } current)
        {
            if (current.Mirrored == mirrored && current.MeshGeneration == mesh.Generation)
                return current;
            ReleaseSet(node);
        }

        return node.GpuSet = AcquireSet(mesh, node.GpuMaterials, node.GpuExtraPasses, mirrored);
    }

    // The set with this content. ReleaseSet gives it back.
    private RenderSet AcquireSet(MeshGpu mesh, MaterialGpu?[] materials, MeshExtraPass[] extras, bool mirrored)
    {
        var key = new RenderSet.Key(mesh, materials, extras, mirrored);
        if (!_sets.TryGetValue(key, out var set))
        {
            set = new RenderSet
            {
                Slot = _freeSets.TryPop(out var slot) ? slot : _setTable.Count,
                Mesh = mesh,
                Materials = materials,
                Extras = extras,
                Mirrored = mirrored,
            };
            if (set.Slot == _setTable.Count)
                _setTable.Add(set);
            else
                _setTable[set.Slot] = set;
            _sets.Add(key, set);
        }

        set.RefCount++;
        PrepareSet(set);
        return set;
    }

    private void ReleaseSet(GeometryInstance3D node)
    {
        if (node.GpuSet is not { } set)
            return;
        node.GpuSet = null;
        ReleaseSet(set);
    }

    private void ReleaseSet(RenderSet set)
    {
        if (--set.RefCount > 0)
            return;
        _sets.Remove(new RenderSet.Key(set.Mesh, set.Materials, set.Extras, set.Mirrored));
        _setTable[set.Slot] = null;
        _freeSets.Push(set.Slot);
        Culling.SetInfo(set.Slot, default);
    }

    // Refreshes a set's materials once per frame; true when that changed what culling knows of it.
    private bool PrepareSet(RenderSet set)
    {
        var mesh = set.Mesh;
        if (set.PreparedFrame == CurrentFrame && set.MeshGeneration == mesh.Generation)
            return false;
        set.PreparedFrame = CurrentFrame;
        PrepareMaterials(set.Materials, set.Extras, CurrentFrame);

        var surfaces = mesh.Surfaces;
        var oneByOne = false;
        var casters = 0;
        var same = set.MeshGeneration == mesh.Generation;
        for (var s = 0; s < surfaces.Length; s++)
        {
            if (surfaces[s].IndexCount == 0 || set.Materials[s] is not { } material)
                continue;
            if (material.NeedsStreams)
                mesh.EnsureStreams();
            oneByOne |= material.State.IsTransparent;
            if (!material.State.CastsShadows)
                continue;
            same = same && casters < set.Casters.Length && set.Casters[casters].Surface == s;
            casters++;
        }

        foreach (var extra in set.Extras)
        {
            if (surfaces[extra.Surface].IndexCount == 0)
                continue;
            if (extra.Material.NeedsStreams)
                mesh.EnsureStreams();
            oneByOne |= extra.Material.State.IsTransparent;
        }

        if (same && casters == set.Casters.Length && oneByOne == set.OneByOne)
            return false;
        Describe(set, oneByOne);
        return true;
    }

    // Lists the set's draws and casters again. Only on change, so the allocations are not per frame.
    private void Describe(RenderSet set, bool oneByOne)
    {
        var mesh = set.Mesh;
        var draws = new List<RenderSetDraw>();
        var casters = new List<RenderSetDraw>();
        for (var s = 0; s < mesh.Surfaces.Length; s++)
        {
            if (mesh.Surfaces[s].IndexCount == 0 || set.Materials[s] is not { } material)
                continue;
            draws.Add(new RenderSetDraw(material, s, Extra: false));
            if (material.State.CastsShadows)
                casters.Add(new RenderSetDraw(material, s, Extra: false));
        }

        foreach (var extra in set.Extras)
            if (mesh.Surfaces[extra.Surface].IndexCount != 0)
                draws.Add(new RenderSetDraw(extra.Material, extra.Surface, Extra: true));

        set.MeshGeneration = mesh.Generation;
        set.OneByOne = oneByOne;
        set.Draws = [.. draws];
        set.Casters = [.. casters];
        Culling.SetInfo(set.Slot, new RenderSetInfo
        {
            Draws = Array.ConvertAll(set.Draws, d => mesh.Lods[d.Surface]),
            Casters = Array.ConvertAll(set.Casters, d => mesh.Lods[d.Surface]),
            Levels = mesh.MaxLevels,
            OneByOne = oneByOne,
        });
    }

    // Prepares the sets the culling just touched; true when one turned out different, so that it has to run again.
    private bool PrepareTouchedSets()
    {
        var changed = false;
        foreach (var slot in Culling.TouchedSets)
            changed |= PrepareSet(_setTable[slot]!);
        return changed;
    }

    // ── Meshes ─────────────────────────────────────────────────────────────────

    // Brings a mesh up to date once per frame.
    private void UpdateMesh(MeshGpu mesh, ulong frame)
    {
        if (mesh.PreparedFrame == frame)
            return;
        mesh.PreparedFrame = frame;
        var generation = mesh.Generation;
        var had = mesh.HasGeometry;
        mesh.HasGeometry = mesh.Update();
        if (mesh.Generation != generation || mesh.HasGeometry != had)
            _meshChanges++;
    }

    // Updates each mesh in use once per frame, and has the instances of a changed one read again.
    private void CheckMeshes(RenderWorld render, ulong frame)
    {
        if (render.MeshesVersion != render.Version)
        {
            if (_usedMeshes.Length < _meshTable.Count)
                _usedMeshes = new byte[Math.Max(_meshTable.Count, _usedMeshes.Length * 2)];
            Culling.FindMeshes(render, _usedMeshes);
            render.MeshesVersion = render.Version;
            render.Meshes.Clear();
            for (var slot = 0; slot < _meshTable.Count; slot++)
            {
                if (_usedMeshes[slot] == 0)
                    continue;
                _usedMeshes[slot] = 0;
                render.Meshes.Add(slot);
            }
        }

        foreach (var slot in render.Meshes)
            UpdateMesh(_meshTable[slot]!, frame);

        if (render.SeenMeshChanges == _meshChanges)
            return;
        render.SeenMeshChanges = _meshChanges;
        const RenderInstanceFlags drawn = RenderInstanceFlags.Visible | RenderInstanceFlags.Ready;
        foreach (var chunk in render.Instances)
        {
            foreach (ref readonly var instance in chunk.ReadColumn<RenderInstance>())
            {
                if (!instance.IsEntity && (instance.Flags & drawn) == drawn && _meshTable[instance.Mesh] is { } mesh
                    && (mesh.Generation != instance.MeshGeneration || !mesh.HasGeometry))
                    render.MarkDirty(render.NodeAt(instance.Node));
            }
        }
    }

    // ── Views ──────────────────────────────────────────────────────────────────

    // Every instance of the world into the view: in batches from the columns, one by one where those do not say enough.
    private void AddInstances(RenderWorld render, in ViewPass pass)
    {
        var view = pass.View;
        var lens = pass.Lens;
        using var held = render.Instances.GetEnumerator(); // a node's own range test must not change the world while rows are in use
        var scene = SceneFor(view, render);
        do
            Culling.CullView(render, lens, scene);
        while (PrepareTouchedSets() || (scene is not null && !AddGpuBuckets(scene, pass) && (scene = null) is null)); // too many: the CPU again

        Stats.Instances += Culling.Instances;
        Stats.Culled += Culling.Culled;
        Stats.OutOfRange += Culling.OutOfRange;
        view.CasterBounds = Culling.CasterBounds;
        view.CasterCount = Culling.CasterCount;

        var batches = Culling.Batches;
        foreach (ref var batch in batches)
        {
            if (batch.Count == 0)
                continue;
            var draw = _setTable[batch.Set]!.Draws[batch.Draw];
            batch.Decals = draw.Material.ReceivesDecals;
            batch.ReportsLod = !draw.Extra && _setTable[batch.Set]!.Mesh.MaxLevels > 1;
        }

        view.Rows.CopyFrom(Culling.Rows);
        var count = Culling.Assign();
        var first = view.Reserve(count);
        fixed (PlacedInstance* instances = view.Instances)
            Culling.PlaceView(instances + first, view.Decals);
        Stats.DecalInstances += Culling.DecalInstances;
        foreach (ref readonly var batch in batches)
        {
            if (batch.Count == 0)
                continue;
            var set = _setTable[batch.Set]!;
            var draw = set.Draws[batch.Draw];
            var material = draw.Material;
            var pipeline = GetPipeline(material, material.ColorShaders, set.Mirrored, draw.Extra, set.Mesh.Surfaces[draw.Surface].HasStreams);
            view.Opaque.Add(DrawSortKey.Opaque(pipeline.Id, material.Id, set.Mesh.Id, draw.Surface, batch.Lod), new MeshDrawItem
            {
                Mesh = set.Mesh,
                Material = material,
                Pipeline = pipeline,
                Surface = draw.Surface,
                Lod = batch.Lod,
                Mirrored = set.Mirrored,
                Extra = draw.Extra,
                First = first + batch.First,
                Count = batch.Count,
            });
            Stats.SurfaceInstances += batch.Count;
            if (batch.Lod != 0 && !draw.Extra)
                Stats.LodSurfaceInstances += batch.Count;
        }

        if (scene is not null)
            AddGpuDraws(pass);
        for (var s = 0; s < Culling.SliceCount; s++)
        {
            if (TextureRequests)
            {
                foreach (var row in Culling.RowsOf(s))
                {
                    ref readonly var instance = ref Culling.Rows.Instance(row);
                    RequestTextures(instance.IsEntity ? null : render.NodeAt(instance.Node), _meshTable[instance.Mesh]!, _setTable[instance.Set]!.Materials, Culling.Rows.Model(row), Culling.Rows.Bounds(row),
                        lens.CameraPosition, lens.LodPixelScale, lens.LodPerspective, pass.RequestNear);
                }
            }

            foreach (var (row, colourOnly) in Culling.OneByOne(s))
            {
                ref readonly var instance = ref Culling.Rows.Instance(row);
                if (instance.IsEntity)
                {
                    AddFromRow(row, instance, colourOnly, pass);
                    continue;
                }

                var node = render.NodeAt(instance.Node);
                if ((instance.Flags & RenderInstanceFlags.PerFrame) != 0)
                {
                    AddFromNode(node, pass);
                    continue;
                }

                ref readonly var bounds = ref Culling.Rows.Bounds(row);
                ref readonly var range = ref Culling.Rows.Range(row);
                var inRange = colourOnly || node.IsInVisibilityRange(lens.CameraPosition, bounds);
                var fade = inRange && !colourOnly ? node.GetVisibilityFade(lens.CameraPosition, bounds) : new Vector2(1f, 0f);
                PrepareMaterials(node.GpuMaterials, node.GpuExtraPasses, CurrentFrame);
                AddInstance(pass, LookOf(node, instance.Node, pass, bounds, inRange, casts: !colourOnly), _meshTable[instance.Mesh]!, Culling.Rows.Model(row), bounds, null,
                    (instance.Flags & RenderInstanceFlags.Mirrored) != 0, inRange, fade, range.MaxScale, range.LodBias, row);
            }
        }

        Culling.Release();
    }

    // ── Shadow passes ──────────────────────────────────────────────────────────

    // The casters of the view's render world in one pass: culls, writes and adds their runs. False when there are none.
    private bool CullBatchedCasters(MeshViewDraws view, in ShadowPass pass)
    {
        if (view.CasterCount == 0 || view.World is not { } render)
            return false;
        var scene = SceneForCasters(view, render);
        var runs = view.ShadowRunCount;
        do
            Culling.CullCasters(render, view.Lens, pass, scene);
        while (PrepareTouchedSets() || (scene is not null && !AddGpuCasters(scene, view, pass) && (scene = null) is null)); // too many: the CPU again
        var onGpu = view.ShadowRunCount > runs;

        var batches = Culling.Batches;
        for (var i = 0; i < batches.Length; i++)
        {
            ref readonly var batch = ref batches[i];
            if (batch.Count == 0)
                continue;
            var set = _setTable[batch.Set]!;
            var draw = set.Casters[batch.Draw];
            Culling.Order(i, CasterKey(draw.Material.State.EffectiveCull, set.Mirrored, CasterMaterial(draw.Material)?.Id ?? 0, set.Mesh.Id, draw.Surface, batch.Lod));
        }

        var order = Culling.AssignOrdered(out var count);
        if (scene is null)
            Stats.ShadowCulled += view.CasterCount - count;
        Stats.ShadowInstances += count;
        if (count == 0)
        {
            Culling.Release();
            return onGpu;
        }

        var data = _instances.Allocate(count, out var buffer, out var first);
        fixed (MeshInstanceData* target = data)
            Culling.PlaceCasters(target);
        var firstRun = view.ShadowRunCount;
        foreach (var index in order)
        {
            ref readonly var batch = ref batches[index];
            var set = _setTable[batch.Set]!;
            var draw = set.Casters[batch.Draw];
            var run = CasterRun(set, draw, batch.Lod) with
            {
                Instances = buffer,
                FirstInstance = first + (uint)batch.First,
                InstanceCount = (uint)batch.Count,
            };
            // Sets that cast alike (one mesh in several opaque materials) share a draw.
            if (view.ShadowRunCount > firstRun && CastsAlike(view.ShadowRuns[view.ShadowRunCount - 1], run))
                view.ShadowRuns[view.ShadowRunCount - 1].InstanceCount += run.InstanceCount;
            else
                view.AddShadowRun(run);
        }

        Culling.Release();
        return true;
    }

    // One caster draw of a set, without its instances.
    private static ShadowCasterRun CasterRun(RenderSet set, in RenderSetDraw draw, int lod) => new()
    {
        Mesh = set.Mesh,
        Cutout = CasterMaterial(draw.Material),
        Foliage = draw.Material.FoliageCaster,
        Impostor = draw.Material.ImpostorCaster,
        Spatial = draw.Material.SpatialCaster,
        Surface = draw.Surface,
        Lod = lod,
        Cull = draw.Material.State.EffectiveCull,
        Mirrored = set.Mirrored,
    };

    private static bool CastsAlike(in ShadowCasterRun a, in ShadowCasterRun b) =>
        ReferenceEquals(a.Mesh, b.Mesh) && a.Surface == b.Surface && a.Lod == b.Lod && a.Cull == b.Cull && a.Mirrored == b.Mirrored
        && ReferenceEquals(a.Cutout, b.Cutout);

    // The material a caster binds in the shadow pass: cutout, foliage, impostor and spatial (ADR 0205) ones; null for opaque casters.
    private static MaterialGpu? CasterMaterial(MaterialGpu material) =>
        material.State.Alpha == AlphaMode.Cutout || material.FoliageCaster || material.ImpostorCaster || material.SpatialCaster ? material : null;
}
