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

    /// <summary>The scene's tables, once a view was culled on the GPU (tests).</summary>
    internal GpuScene? Scene => _scene;

    // The scene to cull the view from on the GPU, or null: it is recorded before the frame's first pass, so a view that is prepared later cannot.
    // Texture requests want every instance in view on the CPU.
    private GpuScene? SceneFor(MeshViewDraws view, RenderWorld render)
    {
        if (!GpuCulling || !view.AllowsGpuCulling || _ctx.FrameStarted || TextureRequests)
            return null;
        _scene ??= new GpuScene(_ctx, ((IGpuSceneHost)_ctx).MaxGpuSceneBuffer);
        return _scene.Begin(render) ? _scene : null;
    }

    // Gives every draw and level of detail of the sets in the chunks in view, which the culling that just ran listed, a bucket.
    // False when there may be more instances in view than a buffer holds.
    private bool AddGpuBuckets(GpuScene scene, MeshViewDraws view)
    {
        if (view.Gpu is not { } cull)
            _gpuCulls.Add(view.Gpu = cull = new GpuCull(_ctx, ((IGpuSceneHost)_ctx).MaxGpuSceneBuffer));
        cull.Begin(_setTable.Count);
        for (var s = 0; s < Culling.SliceCount; s++)
            foreach (var chunk in Culling.ChunksForGpu(s))
                cull.Add(chunk, scene.At(chunk));
        foreach (var slot in cull.SetsInView)
        {
            var set = _setTable[slot]!;
            var levels = set.Mesh.MaxLevels;
            var buckets = cull.AddSet(slot, set.Draws.Length, levels);
            for (var d = 0; d < set.Draws.Length; d++)
            {
                var draw = set.Draws[d];
                for (var l = 0; l < levels; l++)
                    buckets[d * levels + l] = Bucket(set.Mesh, draw.Surface, l, draw.Material.ReceivesDecals);
            }
        }

        return cull.End(view.Prepassed);
    }

    // One indirect draw per bucket.
    private void AddGpuDraws(in ViewPass pass)
    {
        var view = pass.View;
        var cull = view.Gpu!;
        Stats.GpuInstances += cull.Tested;
        if (cull.BucketCount == 0)
            return;
        view.GpuView = ViewOf(pass);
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
                        IndirectBase = first + l - draw.Surface,
                    });
            }
        }
    }

    private static GpuCullBucket Bucket(MeshGpu mesh, int surface, int level, bool decals)
    {
        var levels = mesh.Lods[surface];
        if (level > levels.Length)
            return new GpuCullBucket { Error = float.PositiveInfinity }; // another surface has more
        var range = mesh.Range(surface, level);
        return new GpuCullBucket
        {
            IndexCount = range.IndexCount,
            FirstIndex = range.FirstIndex,
            VertexOffset = range.VertexOffset,
            Error = level == 0 ? 0f : levels[level - 1].Error,
            Decals = decals ? 1u : 0u,
        };
    }

    private static GpuCullView ViewOf(in ViewPass pass)
    {
        ref readonly var lens = ref pass.Lens;
        var view = new GpuCullView
        {
            Camera = lens.CameraPosition,
            LodPixelScale = lens.LodPixelScale,
            Origin = pass.View.Origin,
            LodThreshold = lens.LodThreshold,
            Perspective = lens.LodPerspective ? 1u : 0u,
            Decals = (uint)pass.View.Decals.Count,
        };
        lens.Frustum.CopyPlanes(view.Planes);
        for (var k = 0; k < pass.View.Decals.Count; k++)
        {
            ref readonly var bounds = ref pass.View.Decals.BoundsOf(k);
            view.DecalLower[k] = new Vector4(bounds.Min, 0f);
            view.DecalUpper[k] = new Vector4(bounds.Max, 0f);
        }

        return view;
    }

    // Records the culling of the prepared views that left it to the GPU: with WriteInstances, while the rows are where the views saw them.
    private void RecordGpuCulls(CommandBuffer cb)
    {
        var uploaded = false;
        foreach (var view in _prepared)
        {
            if (view.Gpu is not { BucketCount: > 0 } cull || IsStale(view) || view.World is not { } world || view.RowVersion != world.RowVersion)
                continue;
            using var zone = _ctx.GpuProfiler.Zone(cb, EngineMarkers.GpuCulling);
            if (!uploaded)
                _scene!.Upload(cb);
            uploaded = true;
            cull.Record(cb, _scene!, _cullKernels ??= new GpuCullKernels(_ctx), ref view.GpuView);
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
