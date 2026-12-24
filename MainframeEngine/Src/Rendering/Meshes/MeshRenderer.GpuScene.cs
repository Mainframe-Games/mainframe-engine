using System.Numerics;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>A renderer that may be able to cull on the GPU (#442).</summary>
internal interface IGpuSceneHost
{
    /// <summary>
    /// The most bytes a kernel can read of a buffer (<c>maxStorageBufferRange</c>), or 0 when the device cannot do it: it has to draw
    /// indirectly from any instance on (<c>drawIndirectFirstInstance</c>) and let a kernel bind as many buffers as <see cref="GpuCullKernels"/>
    /// do. Neither is in Vulkan's guaranteed minimum, so the CPU's culling stays for the rest.
    /// </summary>
    ulong MaxGpuSceneBuffer { get; }
}

/// <content>Views whose batched instances the GPU culls (#442, docs/rendering/gpu-scene.md).</content>
internal sealed unsafe partial class MeshRenderer
{
    private GpuScene? _scene;
    private GpuCullKernels? _cullKernels;
    private readonly List<GpuCull> _gpuCulls = [];

    /// <summary>
    /// Views that allow it (<see cref="MeshViewDraws.AllowsGpuCulling"/>) have their instances culled on the GPU, when the device can
    /// (<see cref="IGpuSceneHost"/>).
    /// </summary>
    public bool GpuCulling
    {
        get;
        set => field = value && _ctx is IGpuSceneHost { MaxGpuSceneBuffer: > 0 };
    }

    /// <summary>What was in front of what in the last frame of the main view (#444); null: nothing is tested against it.</summary>
    public DepthPyramid? Pyramid { get; set; }

    /// <summary>The scene's tables, once a view was culled on the GPU (tests).</summary>
    internal GpuScene? Scene => _scene;

    // The scene to cull the view from on the GPU, or null: it is recorded before the frame's first pass, so a view that is prepared later cannot.
    private GpuScene? SceneFor(MeshViewDraws view, RenderWorld render)
    {
        if (!GpuCulling || !view.AllowsGpuCulling || _ctx.FrameStarted)
            return null;
        _scene ??= new GpuScene(_ctx, ((IGpuSceneHost)_ctx).MaxGpuSceneBuffer);
        return _scene.Begin(render) ? _scene : null;
    }

    // Gives the sets in the chunks in view, which the culling that just ran listed, their buckets and draws.
    // False when there may be more instances in view than a buffer holds.
    private bool AddGpuBuckets(GpuScene scene, in ViewPass pass)
    {
        var cull = CullOf(ref pass.View.Gpu);
        cull.Clear();
        _gpuDrawCount = 0;
        var view = ViewOf(pass.Lens, pass.Lens.Frustum, pass.View.Origin);
        view.Decals = (uint)pass.View.Decals.Count;
        for (var k = 0; k < pass.View.Decals.Count; k++)
        {
            ref readonly var bounds = ref pass.View.Decals.BoundsOf(k);
            view.DecalLower[k] = new Vector4(bounds.Min, 0f);
            view.DecalUpper[k] = new Vector4(bounds.Max, 0f);
        }

        if (TextureRequests)
            (view.RequestNear, view.RequestLookahead) = (pass.RequestNear, TextureMipRequest.Lookahead(TextureRequestSpeed));
        cull.BeginView(_setTable.Count, view);
        for (var s = 0; s < Culling.SliceCount; s++)
        {
            foreach (var chunk in Culling.ChunksForGpu(s))
            {
                ref readonly var known = ref scene.At(chunk);
                cull.Add(chunk, known, known.Drawn);
            }
        }

        foreach (var slot in cull.SetsInView)
            AddBuckets(cull, slot, _setTable[slot]!.Draws, casts: false);
        return cull.EndView();
    }

    private GpuCull CullOf(ref GpuCull? cull)
    {
        if (cull is null)
            _gpuCulls.Add(cull = new GpuCull(_ctx, ((IGpuSceneHost)_ctx).MaxGpuSceneBuffer));
        return cull;
    }

    // The indirect draws of the view, or shadow pass, whose buckets were added last: for each draw of its sets, the mesh's levels of detail.
    private int[] _gpuDraws = new int[64];
    private int _gpuDrawCount;
    private int[] _listOfDraw = new int[8];

    private void AddBuckets(GpuCull cull, int slot, RenderSetDraw[] draws, bool casts)
    {
        var mesh = _setTable[slot]!.Mesh;
        var levels = mesh.MaxLevels;
        if (_listOfDraw.Length < draws.Length)
            _listOfDraw = new int[draws.Length * 2];
        var lists = 0;
        for (var d = 0; d < draws.Length; d++)
        {
            var same = 0;
            while (same < d && !ShareInstances(mesh, draws[same], draws[d], casts))
                same++;
            _listOfDraw[d] = same < d ? _listOfDraw[same] : lists++;
        }

        var places = _gpuDrawCount;
        _gpuDrawCount += draws.Length * levels;
        if (_gpuDraws.Length < _gpuDrawCount)
            Array.Resize(ref _gpuDraws, Math.Max(_gpuDrawCount, _gpuDraws.Length * 2));
        var buckets = cull.AddSet(slot, lists, levels);
        for (var b = 0; b < buckets.Length; b++)
        {
            var (list, level) = Math.DivRem(b, levels);
            ref var bucket = ref buckets[b];
            bucket = new GpuCullBucket { Error = float.PositiveInfinity, FirstDraw = cull.DrawCount }; // for a level that only another surface has
            for (var d = list; d < draws.Length; d++) // a list's first draw is not before it
            {
                var lods = mesh.Lods[draws[d].Surface];
                if (_listOfDraw[d] != list || level > lods.Length)
                    continue;
                var range = mesh.Range(draws[d].Surface, level);
                _gpuDraws[places + d * levels + level] = cull.AddDraw(new GpuCullDraw { IndexCount = range.IndexCount, FirstIndex = range.FirstIndex, VertexOffset = range.VertexOffset });
                bucket.Error = level == 0 ? 0f : lods[level - 1].Error;
                bucket.Decals = !casts && draws[d].Material.ReceivesDecals ? 1u : 0u;
                bucket.Draws++;
            }
        }
    }

    // Whether two draws show the same instances at the same levels of detail, with the same data.
    private static bool ShareInstances(MeshGpu mesh, in RenderSetDraw a, in RenderSetDraw b, bool casts)
    {
        if (!casts && a.Material.ReceivesDecals != b.Material.ReceivesDecals)
            return false;
        LodRange[] one = mesh.Lods[a.Surface], other = mesh.Lods[b.Surface];
        if (one.Length != other.Length)
            return false;
        for (var l = 0; l < one.Length; l++)
            if (one[l].Error != other[l].Error)
                return false;
        return true;
    }

    // One indirect draw per draw and level of detail.
    private void AddGpuDraws(in ViewPass pass)
    {
        var view = pass.View;
        var cull = view.Gpu!;
        view.UsesGpuScene = true;
        cull.Create(view.Prepassed);
        Stats.GpuInstances += cull.Tested;
        RequestGpuTextures(cull, pass);
        if (cull.BucketCount == 0)
            return;
        // The draws have no instances in the view's own buffer, but a view without any there is not drawn at all.
        view.Instances[view.Reserve(1)] = default;
        var first = 0;
        foreach (var slot in cull.SetsInView)
        {
            var set = _setTable[slot]!;
            var levels = set.Mesh.MaxLevels;
            for (var d = 0; d < set.Draws.Length; d++, first += levels)
            {
                var draw = set.Draws[d];
                var material = draw.Material;
                var pipeline = GetPipeline(material, material.ColorShaders, set.Mirrored, draw.Extra, set.Mesh.Surfaces[draw.Surface].HasStreams);
                for (var l = 0; l <= set.Mesh.Lods[draw.Surface].Length; l++)
                    view.Opaque.Add(DrawSortKey.Opaque(pipeline.Id, material.Id, set.Mesh.Id, draw.Surface, l), new MeshDrawItem
                    {
                        Mesh = set.Mesh,
                        Material = material,
                        Pipeline = pipeline,
                        Surface = draw.Surface,
                        Lod = l,
                        Mirrored = set.Mirrored,
                        Extra = draw.Extra,
                        Instances = cull.Instances,
                        PreviousInstances = cull.PreviousInstances,
                        Indirect = cull.Args,
                        IndirectBase = _gpuDraws[first + l] - draw.Surface,
                    });
            }
        }
    }

    // The textures of the instances the GPU draws, at the distances it measured a few frames ago, and the sets to measure in this one.
    private void RequestGpuTextures(GpuCull cull, in ViewPass pass)
    {
        cull.Measure(TextureRequests);
        if (cull.Distances is not { } distances)
            return;
        var lens = pass.Lens;
        var pixelsPerMetre = TextureMipRequest.PixelsPerMetre(lens.LodPixelScale, lens.LodPerspective, 1f);
        foreach (ref readonly var near in distances.Latest)
        {
            if (ReferenceEquals(_setTable[near.Set.Slot], near.Set))
                RequestTextures(near.Set.Mesh, near.Set.Materials, near.Distance, TextureMipRequest.PixelsPerMetre(lens.LodPixelScale, lens.LodPerspective, near.Distance),
                    1f / near.ScaledDistance, pixelsPerMetre);
        }

        distances.Clear();
        foreach (var slot in cull.SetsInView)
            distances.Ask(_setTable[slot]!);
    }

    private static GpuCullView ViewOf(in CullLens lens, in Frustum frustum, Vector3 origin)
    {
        var view = new GpuCullView
        {
            Camera = lens.CameraPosition,
            LodPixelScale = lens.LodPixelScale,
            Origin = origin,
            LodThreshold = lens.LodThreshold,
            Perspective = lens.LodPerspective ? 1u : 0u,
            RequestNear = -1f,
        };
        frustum.CopyPlanes(view.Planes);
        return view;
    }

    // ── Shadow passes ──────────────────────────────────────────────────────────

    // The scene to cull a shadow pass from, or null: the tables have to be the ones the view was culled with.
    private GpuScene? SceneForCasters(MeshViewDraws view, RenderWorld render) =>
        view.UsesGpuScene && view.RowVersion == render.RowVersion && _scene is { } scene && scene.UploadedFrame == _ctx.FrameNumber ? scene : null;

    // A shadow pass's buckets among those of the frame's other passes, and a run for each. Their buffers are only known after the last pass.
    private bool AddGpuCasters(GpuScene scene, MeshViewDraws view, in ShadowPass pass)
    {
        var cull = CullOf(ref view.GpuCasters);
        var from = ViewOf(view.Lens, pass.Frustum, pass.Origin);
        from.CasterPasses = pass.Coarse ? CoarsePasses : FinePasses;
        from.Light = new Vector4(pass.LightPosition, pass.LightRange);
        cull.BeginView(_setTable.Count, from);
        for (var s = 0; s < Culling.SliceCount; s++)
        {
            foreach (var chunk in Culling.ChunksForGpu(s))
            {
                ref readonly var known = ref scene.At(chunk);
                cull.Add(chunk, known, known.Casting);
            }
        }

        _gpuDrawCount = 0;
        foreach (var slot in cull.SetsInView)
            AddBuckets(cull, slot, _setTable[slot]!.Casters, casts: true);
        if (!cull.EndView())
            return false;

        // In the order of the CPU's runs, so that pipelines and materials change as rarely.
        _gpuRuns.Clear();
        var first = 0;
        foreach (var slot in cull.SetsInView)
        {
            var set = _setTable[slot]!;
            foreach (var draw in set.Casters)
            {
                for (var l = 0; l <= set.Mesh.Lods[draw.Surface].Length; l++)
                    _gpuRuns.Add(CasterKey(draw.Material.State.EffectiveCull, set.Mirrored, CasterMaterial(draw.Material)?.Id ?? 0, set.Mesh.Id, draw.Surface, l),
                        CasterRun(set, draw, l) with { OnGpu = true, IndirectBase = _gpuDraws[first + l] - draw.Surface });
                first += set.Mesh.MaxLevels;
            }
        }

        _gpuRuns.Sort();
        for (var i = 0; i < _gpuRuns.Count; i++)
            view.AddShadowRun(_gpuRuns[i]);
        return true;
    }

    private readonly DrawList<ShadowCasterRun> _gpuRuns = new(64);

    /// <summary>
    /// Records the culling of the shadow passes that <see cref="CullShadowCasters"/> left to the GPU, before the first of them is drawn (no render
    /// pass active).
    /// </summary>
    public void RecordShadowCulls(MeshViewDraws view, CommandBuffer cb)
    {
        if (view.ShadowFrame != CurrentFrame || view.GpuCasters is not { BucketCount: > 0 } cull)
            return;
        cull.Create(previous: false);
        Stats.GpuShadowInstances += cull.Tested;
        foreach (ref var run in view.ShadowRuns.AsSpan(0, view.ShadowRunCount))
            if (run.OnGpu)
                (run.Instances, run.Indirect) = (cull.Instances!, cull.Args);
        using var zone = _ctx.GpuProfiler.Zone(cb, EngineMarkers.GpuCulling);
        cull.Record(cb, _scene!, _cullKernels ??= new GpuCullKernels(_ctx));
    }

    // ── Recording ──────────────────────────────────────────────────────────────

    // Records the culling of the prepared views that left it to the GPU: with WriteInstances, while the rows are where the views saw them.
    private void RecordGpuCulls(CommandBuffer cb)
    {
        foreach (var view in _prepared)
        {
            if (!view.UsesGpuScene || IsStale(view) || view.World is not { } world || view.RowVersion != world.RowVersion)
                continue;
            using (_ctx.GpuProfiler.Zone(cb, EngineMarkers.GpuSceneUpload))
                _scene!.Upload(cb); // for the shadow passes too
            using var zone = _ctx.GpuProfiler.Zone(cb, EngineMarkers.GpuCulling);
            view.Gpu!.Record(cb, _scene, _cullKernels ??= new GpuCullKernels(_ctx), Pyramid);
        }
    }

    private void DisposeGpuScene()
    {
        foreach (var cull in _gpuCulls)
            cull.Dispose();
        _gpuCulls.Clear();
        _scene?.Dispose();
        _cullKernels?.Dispose();
    }
}
