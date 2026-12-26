using System.Numerics;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// Screen-space global illumination (ADR 0444, docs/rendering/screen-space-gi.md), the last
/// <see cref="PostStage.AfterPrepass"/> effect, enabled by <see cref="PostProcessSettings.SsgiEnabled"/>. Fullscreen passes
/// after the prepass, before the lit scene pass:
/// <list type="number">
/// <item><c>Post/Ssgi</c> at half resolution: one bounce of diffuse light from the surfaces on screen, with a visibility
/// bitmask, read from last frame's colour (<see cref="ScreenSpaceReflections"/>' history).</item>
/// <item><c>Post/SsgiDenoise</c> twice at half resolution: depth-aware blurs, texels 1 and then 4 apart.</item>
/// <item><c>Post/SsgiUpsample</c> at full resolution into a two-layer image: layer 0 a copy of what SSAO and the contact
/// shadows bound at set 0 binding 5, layer 1 the light and its view depth. It takes their place at that binding, so no
/// shader needs another image (the terrain splat's fragment stage has 16 already).</item>
/// </list>
/// On a frame without a history (the first, a resize) the binding stays as it was. Allocates nothing per frame.
/// </summary>
internal sealed unsafe class SsgiEffect(ScreenSpaceReflections chain) : PostEffect("ssgi", PostStage.AfterPrepass, PostEffectOrder.Ssgi)
{
    /// <summary>The most the radius may cover on screen, as a fraction of the image height.</summary>
    public const float MaxRadiusFraction = 1f / 3f;

    /// <summary>The denoise's and the upsample's depth tolerance, relative to the depth.</summary>
    public const float DenoiseTolerance = 0.02f, UpsampleTolerance = 0.06f;

    private const Format LightFormat = Format.R16G16B16A16Sfloat;

    /// <summary>The gathered light (rgb) and its linear depth (a) at half resolution.</summary>
    public static readonly PostTargetDesc LightTarget = new("ssgi light", LightFormat, PostTargetScale.Half);

    /// <summary>The light after the first blur.</summary>
    public static readonly PostTargetDesc DenoiseTarget = new("ssgi denoise", LightFormat, PostTargetScale.Half);

    private readonly DescriptorSet[] _occlusionSets = new DescriptorSet[IVulkanContext.MaxFramesInFlight];
    private readonly ulong[] _occlusionViews = new ulong[IVulkanContext.MaxFramesInFlight];
    private IVulkanContext _ctx = null!;
    private RenderTarget _light = null!;
    private RenderTarget _denoise = null!;
    private DescriptorSetLayout _setLayout;
    private DescriptorPool _pool;
    private DescriptorSet _historySet;  // the chain's layer 0
    private DescriptorSet _depthSet;    // the prepass depth
    private DescriptorSet _lightSet;    // the light target (gathered, then denoised twice)
    private DescriptorSet _denoiseSet;  // the denoise target
    private PipelineLayout _gatherLayout;
    private PipelineLayout _denoiseLayout;
    private PipelineLayout _upsampleLayout;
    private Pipeline _gatherPipeline;
    private Pipeline _denoisePipeline;
    private Pipeline _upsamplePipeline;
    private RenderPass _outputPass;
    private GpuImage? _output; // full resolution, two layers
    private Framebuffer _outputFramebuffer;
    private Extent2D _outputExtent;
    private DescriptorImageInfo _source; // what the output's layer 0 copies this frame
    private int _chainGeneration = -1;
    private long _outputId;
    private ulong _boundFrame;

    public override PostEffectNeeds Needs => PostEffectNeeds.DepthPrepass;

    public override bool IsEnabled(in PostEffectSettings settings) => settings.World.SsgiEnabled;

    /// <summary>The frame whose light the image at binding 5 holds (0: never drawn).</summary>
    public ulong DrawnFrame { get; private set; }

    /// <summary>GPU time of the passes in the last timed frame (every view's summed; 0 without timestamps).</summary>
    public double LastGpuMilliseconds => IsCreated ? _ctx.GpuProfiler.LastMilliseconds(GpuMarker) : 0;

    protected override void OnCreate(PostEffectContext context)
    {
        var ctx = context.Vulkan;
        _ctx = ctx;
        chain.Acquire(ctx);
        _light = context.Targets.Get(LightTarget);
        _denoise = context.Targets.Get(DenoiseTarget);
        _setLayout = PipelineBuilder.CreateSetLayout(ctx,
            [new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit }],
            "ssgi");
        var sets = 4 + (uint)_occlusionSets.Length;
        _pool = PipelineBuilder.CreatePool(ctx, sets, [new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = sets }], "ssgi");
        _historySet = PipelineBuilder.AllocateSet(ctx, _pool, _setLayout, "ssgi history");
        _depthSet = PipelineBuilder.AllocateSet(ctx, _pool, _setLayout, "ssgi depth");
        _lightSet = PipelineBuilder.AllocateSet(ctx, _pool, _setLayout, "ssgi light");
        _denoiseSet = PipelineBuilder.AllocateSet(ctx, _pool, _setLayout, "ssgi denoise");
        for (var i = 0; i < _occlusionSets.Length; i++)
            _occlusionSets[i] = PipelineBuilder.AllocateSet(ctx, _pool, _setLayout, "ssgi occlusion");

        _gatherLayout = ctx.Frame.CreatePipelineLayout(null, [_setLayout, _setLayout], "ssgi");
        _denoiseLayout = ctx.Frame.CreatePipelineLayout(null, [_setLayout], "ssgi denoise");
        _upsampleLayout = ctx.Frame.CreatePipelineLayout(null, [_setLayout, _setLayout, _setLayout], "ssgi upsample");
        _outputPass = RenderTarget.CreateRenderPass(ctx, new RenderTargetDesc("ssgi output",
            [RenderTargetAttachment.Sampled(LightFormat), RenderTargetAttachment.Sampled(LightFormat)], null));
        const string vertex = "Shaders/Post/Fullscreen.vk.vert.spv";
        _gatherPipeline = PipelineBuilder.Create(ctx, new PipelineState(), _gatherLayout, _light.RenderPass, vertex, "Shaders/Post/Ssgi.vk.frag.spv", [], [], "ssgi");
        _denoisePipeline = PipelineBuilder.Create(ctx, new PipelineState(), _denoiseLayout, _denoise.RenderPass, vertex, "Shaders/Post/SsgiDenoise.vk.frag.spv", [], [], "ssgi denoise");
        _upsamplePipeline = PipelineBuilder.Create(ctx, new PipelineState { ColorAttachments = 2 }, _upsampleLayout, _outputPass, vertex, "Shaders/Post/SsgiUpsample.vk.frag.spv", [], [], "ssgi upsample");
        CreateSized(context.Scene);
    }

    protected override void OnResize(PostEffectContext context) => CreateSized(context.Scene);

    /// <summary>With a history: takes over binding 5 for this frame's lit shaders (the passes write the image before them).</summary>
    protected override void OnBeginFrame(PostEffectContext context)
    {
        if (!context.Scene.HasPrepass || !chain.HasHistory(context.FrameNumber))
            return;
        var frame = context.Vulkan.Frame;
        _source = frame.AmbientOcclusionImage;
        frame.SetScreenLight(new DescriptorImageInfo
        {
            Sampler = context.Scene.LinearSampler,
            ImageView = _output!.View,
            ImageLayout = ImageLayout.ShaderReadOnlyOptimal,
        }, _outputId, context.Settings.World.SsgiIntensity);
        _boundFrame = context.FrameNumber;
    }

    protected override void OnRecord(PostEffectContext context)
    {
        if (_boundFrame != context.FrameNumber)
            return;
        WriteChangedSets(context.Vulkan.FrameSlot);
        var push = Parameters(context.Settings.World, context.Scene.Extent);
        var cb = context.CommandBuffer;
        var sets = stackalloc DescriptorSet[4];
        sets[0] = context.Vulkan.Frame.SetFor(context.View);

        sets[1] = _historySet;
        sets[2] = _depthSet;
        _light.Begin(cb, default);
        Draw(cb, _gatherPipeline, _gatherLayout, sets, 3, push, _light.Extent);
        _light.End(cb);

        sets[1] = _lightSet;
        push.Filter.Z = 1f;
        _denoise.Begin(cb, default);
        Draw(cb, _denoisePipeline, _denoiseLayout, sets, 2, push, _denoise.Extent);
        _denoise.End(cb);

        sets[1] = _denoiseSet;
        push.Filter.Z = 4f;
        _light.Begin(cb, default); // both half targets share a format: one pipeline
        Draw(cb, _denoisePipeline, _denoiseLayout, sets, 2, push, _light.Extent);
        _light.End(cb);

        sets[1] = _lightSet;
        sets[2] = _depthSet;
        sets[3] = _occlusionSets[context.Vulkan.FrameSlot];
        BeginOutput(cb);
        Draw(cb, _upsamplePipeline, _upsampleLayout, sets, 4, push, _outputExtent);
        EndOutput(cb);
        DrawnFrame = context.FrameNumber;
    }

    /// <summary>The passes' push block for <paramref name="settings"/> and a scene of <paramref name="scene"/> pixels.</summary>
    internal static Push Parameters(in PostProcessSettings settings, Extent2D scene) => new()
    {
        March = new Vector4(MathF.Max(settings.SsgiRadius, 0.01f), MathF.Max(MaxRadiusFraction * scene.Height, 4f), MathF.Max(settings.SsgiThickness, 0.01f), 0f),
        Filter = new Vector4(DenoiseTolerance, UpsampleTolerance, 1f, 0f),
    };

    private void Draw(CommandBuffer cb, Pipeline pipeline, PipelineLayout layout, DescriptorSet* sets, uint count, Push push, Extent2D extent)
    {
        var vk = _ctx.Vk;
        vk.CmdBindPipeline(cb, PipelineBindPoint.Graphics, pipeline);
        vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Graphics, layout, 0, count, sets, 0, null);
        vk.CmdPushConstants(cb, layout, FrameContext.PushConstantStages, 0, (uint)sizeof(Push), &push);
        PipelineBuilder.SetViewport(vk, cb, extent, flipY: false);
        vk.CmdDraw(cb, 3, 1, 0, 0);
    }

    // The chain is created and resized by its own effects, and the occlusion comes from whichever effect ran last. The
    // history set changes only after a resize (the device was idle), the occlusion set belongs to this frame slot.
    private void WriteChangedSets(int slot)
    {
        if (_chainGeneration != chain.Generation)
        {
            _chainGeneration = chain.Generation;
            PipelineBuilder.WriteImage(_ctx, _historySet, 0, chain.HistoryImage);
        }

        if (_occlusionViews[slot] != _source.ImageView.Handle)
        {
            _occlusionViews[slot] = _source.ImageView.Handle;
            PipelineBuilder.WriteImage(_ctx, _occlusionSets[slot], 0, _source);
        }
    }

    private void CreateSized(SceneTextures scene)
    {
        DestroySized();
        _outputExtent = scene.Extent;
        _output = GpuImage.Create(_ctx, new GpuImageDesc(_outputExtent.Width, _outputExtent.Height, LightFormat,
            ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit)
        { ArrayLayers = 2, ViewType = ImageViewType.Type2DArray });
        var views = stackalloc ImageView[2];
        views[0] = _output.CreateView(ImageViewType.Type2D, 0, 1);
        views[1] = _output.CreateView(ImageViewType.Type2D, 1, 1);
        var info = new FramebufferCreateInfo
        {
            SType = StructureType.FramebufferCreateInfo,
            RenderPass = _outputPass,
            AttachmentCount = 2,
            PAttachments = views,
            Width = _outputExtent.Width,
            Height = _outputExtent.Height,
            Layers = 1,
        };
        _ctx.Vk.CreateFramebuffer(_ctx.Device, in info, null, out _outputFramebuffer).Check("vkCreateFramebuffer (ssgi)");
        _outputId++;

        PipelineBuilder.WriteImage(_ctx, _depthSet, 0, Image(scene.PointSampler, scene.Depth, ImageLayout.DepthStencilReadOnlyOptimal));
        PipelineBuilder.WriteImage(_ctx, _lightSet, 0, Image(scene.PointSampler, _light.GetColor(0).View, ImageLayout.ShaderReadOnlyOptimal));
        PipelineBuilder.WriteImage(_ctx, _denoiseSet, 0, Image(scene.PointSampler, _denoise.GetColor(0).View, ImageLayout.ShaderReadOnlyOptimal));
        _occlusionViews.AsSpan().Clear();
        _chainGeneration = -1;
    }

    private void BeginOutput(CommandBuffer cb)
    {
        var clears = stackalloc ClearValue[2];
        clears[0] = default;
        clears[1] = default;
        var begin = new RenderPassBeginInfo
        {
            SType = StructureType.RenderPassBeginInfo,
            RenderPass = _outputPass,
            Framebuffer = _outputFramebuffer,
            RenderArea = new Rect2D { Extent = _outputExtent },
            ClearValueCount = 2,
            PClearValues = clears,
        };
        _ctx.Vk.CmdBeginRenderPass(cb, &begin, SubpassContents.Inline);
    }

    // An explicit barrier before the lit shaders sample both layers (MoltenVK, see RenderTarget.End).
    private void EndOutput(CommandBuffer cb)
    {
        _ctx.Vk.CmdEndRenderPass(cb);
        var barrier = new ImageMemoryBarrier
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
            DstAccessMask = AccessFlags.ShaderReadBit,
            OldLayout = ImageLayout.ShaderReadOnlyOptimal,
            NewLayout = ImageLayout.ShaderReadOnlyOptimal,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = _output!.Handle,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, 1, 0, 2),
        };
        _ctx.Vk.CmdPipelineBarrier(cb, PipelineStageFlags.ColorAttachmentOutputBit, PipelineStageFlags.FragmentShaderBit,
            0, 0, null, 0, null, 1, &barrier);
    }

    private static DescriptorImageInfo Image(Sampler sampler, ImageView view, ImageLayout layout) =>
        new() { Sampler = sampler, ImageView = view, ImageLayout = layout };

    private void DestroySized()
    {
        if (_output is null)
            return;
        _ctx.Deletions.Enqueue(GpuDeletion.Of(_outputFramebuffer));
        _output.Dispose();
        _output = null;
    }

    protected override void OnDispose()
    {
        DestroySized();
        var deletions = _ctx.Deletions;
        deletions.Enqueue(GpuDeletion.Of(_gatherPipeline));
        deletions.Enqueue(GpuDeletion.Of(_denoisePipeline));
        deletions.Enqueue(GpuDeletion.Of(_upsamplePipeline));
        deletions.Enqueue(GpuDeletion.Of(_gatherLayout));
        deletions.Enqueue(GpuDeletion.Of(_denoiseLayout));
        deletions.Enqueue(GpuDeletion.Of(_upsampleLayout));
        deletions.Enqueue(GpuDeletion.Of(_outputPass));
        deletions.Enqueue(GpuDeletion.Of(_pool));
        deletions.Enqueue(GpuDeletion.Of(_setLayout));
        chain.Release();
    }

    /// <summary><c>include/ssgi.slang</c>'s push block (32 bytes).</summary>
    internal struct Push
    {
        /// <summary>Radius (m), the most it covers on screen (pixels), thickness (m), unused.</summary>
        public Vector4 March;

        /// <summary>Denoise tolerance, upsample tolerance, the denoise's tap spacing (texels), unused.</summary>
        public Vector4 Filter;
    }
}
