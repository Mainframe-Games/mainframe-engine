using System.Numerics;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// A view's opaque screen-space reflection chain (ADR 0299, docs/rendering/screen-space-reflections.md): one two-layer
/// <c>R16G16B16A16_SFLOAT</c> array at half the render resolution with every level down to 1 texel, bound at set 0
/// binding 10 (<see cref="FrameContext.ScreenReflectionBinding"/>) for the lit PBR shaders (<c>include/ssr.slang</c>).
/// <list type="bullet">
/// <item>Layer 0 alpha: this frame's Hi-Z pyramid, the nearest linear view depth (m) of each texel's footprint, written
/// after the prepass by <see cref="SsrPyramidEffect"/> (<c>Post/SsrPyramidFirst</c>, then <c>Water/SceneDownsample</c>'s
/// minimum).</item>
/// <item>Layer 0 rgb: last frame's lit HDR colour, box-filtered down the chain, written before the tonemap by
/// <see cref="SsrHistoryEffect"/> (<c>Water/SceneDownsample</c>'s mean): what a reflection ray that hits shows.</item>
/// <item>Layer 1: this frame's reflections, traced per half-resolution texel by <see cref="SsrTraceEffect"/>
/// (<c>Post/SsrTrace</c>: rgb the colour × the confidence, a the confidence), box-filtered down the chain
/// (<c>Post/SsrResolveDown</c>); the lit shaders upsample it with depth-aware weights, at a level for their roughness.</item>
/// </list>
/// Layer 0's halves write with a colour mask (<see cref="BlendMode.AlphaOnly"/>, <see cref="BlendMode.RgbOnly"/>) and a
/// loading render pass, so one binding serves all three: more would put water's fragment stage past the 16 sampled
/// images of MoltenVK and the Android baseline. Shared by the effects of one <see cref="PostProcessStack"/> (each view
/// keeps its own history); allocates nothing per frame.
/// </summary>
internal sealed unsafe class ScreenSpaceReflections : IDisposable
{
    /// <summary>The chain's format: layer 0 rgb last frame's HDR colour, alpha this frame's linear view depth; layer 1 the reflections.</summary>
    public const Format ChainFormat = Format.R16G16B16A16Sfloat;

    /// <summary>The chain's layers: 0 the history and the pyramid, 1 the traced reflections.</summary>
    public const int Layers = 2;

    private const int MaxViews = Layers * WaterSceneTextures.MaxMips;
    private readonly ImageView[] _mipViews = new ImageView[MaxViews]; // [layer * MaxMips + mip]
    private readonly Framebuffer[] _framebuffers = new Framebuffer[MaxViews];
    private readonly Extent2D[] _mipExtents = new Extent2D[WaterSceneTextures.MaxMips];
    private readonly DescriptorSet[] _downSets = new DescriptorSet[MaxViews];
    private IVulkanContext _ctx = null!;
    private int _users;
    private RenderPass _pass;
    private DescriptorSetLayout _setLayout;
    private PipelineLayout _firstLayout;
    private PipelineLayout _downLayout;
    private Pipeline _pyramidFirst;
    private Pipeline _pyramidDown;
    private Pipeline _historyDown;
    private PipelineLayout _traceLayout;
    private Pipeline _trace;
    private Pipeline _resolveDown;
    private ImageView _layer0View;
    private DescriptorSet _traceSet;
    private ulong _boundFrame;
    private Sampler _pointSampler;
    private GpuImage? _chain;
    private DescriptorPool _pool;
    private DescriptorSet _depthSet;
    private DescriptorSet _colorSet;
    private ulong _depthView;
    private ulong _colorView;
    private bool _fresh;
    private long _id;
    private ulong _historyFrame;
    private long _historyId;

    /// <summary>Levels in the chain (0 before the first frame).</summary>
    public int MipCount { get; private set; }

    /// <summary>Level 0's size: half the render size, at least 1 × 1.</summary>
    public Extent2D Extent { get; private set; }

    /// <summary>Times the chain was (re)created (tests).</summary>
    public int Generation { get; private set; }

    /// <summary>The frame whose colour the chain's rgb holds (0: none yet).</summary>
    public ulong HistoryFrame => _historyFrame;

    /// <summary>
    /// The trace settings of <see cref="FrameData.ScreenReflections"/> for a device tier: the water trace's iteration budget
    /// and thickness (<see cref="MeshRenderer.WaterScenePush.SsrSettings(WaterSsrQuality)"/>), the distance cap and the
    /// chain's <paramref name="levels"/>.
    /// </summary>
    public static Vector4 Trace(WaterSsrQuality quality, float maxDistance, int levels)
    {
        var tier = MeshRenderer.WaterScenePush.SsrSettings(quality);
        return tier.X > 0f ? new Vector4(tier.X, tier.W, MathF.Max(maxDistance, 0f), levels) : Vector4.Zero;
    }

    /// <summary>The fade of <see cref="FrameData.ScreenReflectionsFade"/>: from three quarters of the cutoff to the cutoff.</summary>
    public static Vector4 Fade(float roughnessCutoff)
    {
        var cutoff = Math.Clamp(roughnessCutoff, 0f, 1f);
        return new Vector4(cutoff * 0.75f, cutoff, 0f, 0f);
    }

    /// <summary>Whether a frame enables the effects: <see cref="PostProcessSettings.SsrEnabled"/> on a device tier that is not Off.</summary>
    public static bool Enabled(in PostEffectSettings settings) => settings.World.SsrEnabled && settings.SsrQuality != WaterSsrQuality.Off;

    /// <summary>
    /// Whether a frame needs layer 0 (the pyramid and the colour history): the reflections, or screen-space GI (ADR 0444),
    /// which gathers its light from the same history.
    /// </summary>
    public static bool ChainEnabled(in PostEffectSettings settings) => Enabled(settings) || settings.World.SsgiEnabled;

    /// <summary>Layer 0 with every level, and a point sampler (screen-space GI reads the history).</summary>
    public DescriptorImageInfo HistoryImage => Image(_layer0View, ImageLayout.ShaderReadOnlyOptimal);

    /// <summary>Whether the chain holds last frame's colour in <paramref name="frame"/>.</summary>
    public bool HasHistory(ulong frame) => _historyId == _id && _historyFrame != 0 && _historyFrame + 1 == frame;

    /// <summary>Creates the pipelines the first time one of the two effects is created.</summary>
    public void Acquire(IVulkanContext ctx)
    {
        if (_users++ > 0)
            return;
        _ctx = ctx;
        _pass = CreatePass(ctx);
        var point = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Nearest,
            MinFilter = Filter.Nearest,
            MipmapMode = SamplerMipmapMode.Nearest,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
        };
        ctx.Vk.CreateSampler(ctx.Device, in point, null, out _pointSampler).Check("vkCreateSampler (ssr)");
        _setLayout = PipelineBuilder.CreateSetLayout(ctx,
            [new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit }],
            "ssr");
        _firstLayout = PipelineBuilder.CreateLayout(ctx, [_setLayout], (uint)sizeof(Vector4), ShaderStageFlags.FragmentBit, "ssr pyramid");
        _downLayout = PipelineBuilder.CreateLayout(ctx, [_setLayout], 0, 0, "ssr downsample");
        const string vertex = "Shaders/Post/Fullscreen.vk.vert.spv";
        const string down = "Shaders/Water/SceneDownsample.vk.frag.spv";
        _pyramidFirst = PipelineBuilder.Create(ctx, new PipelineState { Blend = BlendMode.AlphaOnly }, _firstLayout, _pass, vertex,
            "Shaders/Post/SsrPyramidFirst.vk.frag.spv", [], [], "ssr pyramid");
        _pyramidDown = PipelineBuilder.Create(ctx, new PipelineState { Blend = BlendMode.AlphaOnly }, _downLayout, _pass, vertex, down, [], [], "ssr pyramid down");
        _historyDown = PipelineBuilder.Create(ctx, new PipelineState { Blend = BlendMode.RgbOnly }, _downLayout, _pass, vertex, down, [], [], "ssr history");
        _traceLayout = ctx.Frame.CreatePipelineLayout(null, [_setLayout, _setLayout], "ssr trace");
        _trace = PipelineBuilder.Create(ctx, new PipelineState(), _traceLayout, _pass, vertex, "Shaders/Post/SsrTrace.vk.frag.spv", [], [], "ssr trace");
        _resolveDown = PipelineBuilder.Create(ctx, new PipelineState(), _downLayout, _pass, vertex,
            "Shaders/Post/SsrResolveDown.vk.frag.spv", [], [], "ssr trace down");
    }

    /// <summary>
    /// (Re)creates the chain when the scene's size or images changed. Call before binding or recording; a new chain
    /// holds no history.
    /// </summary>
    public void Ensure(SceneTextures scene)
    {
        var depth = scene.Depth.Handle;
        var color = scene.Color.Handle;
        var extent = new Extent2D(Math.Max(1u, scene.Extent.Width >> 1), Math.Max(1u, scene.Extent.Height >> 1));
        if (_chain is not null && extent.Width == Extent.Width && extent.Height == Extent.Height && depth == _depthView && color == _colorView)
            return;

        DestroySized();
        Extent = extent;
        _depthView = depth;
        _colorView = color;
        MipCount = WaterSceneTextures.MipsFor(extent.Width, extent.Height);
        _chain = GpuImage.Create(_ctx, new GpuImageDesc(extent.Width, extent.Height, ChainFormat,
            ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit)
        { MipLevels = (uint)MipCount, ArrayLayers = Layers, ViewType = ImageViewType.Type2DArray }, dedicated: false);
        _layer0View = _chain.CreateView(ImageViewType.Type2D, 0, 1, 0, (uint)MipCount);
        for (var layer = 0; layer < Layers; layer++)
        {
            for (var mip = 0; mip < MipCount; mip++)
            {
                _mipExtents[mip] = new Extent2D(Math.Max(1u, extent.Width >> mip), Math.Max(1u, extent.Height >> mip));
                var index = layer * WaterSceneTextures.MaxMips + mip;
                _mipViews[index] = _chain.CreateView(ImageViewType.Type2D, (uint)layer, 1, (uint)mip, 1);
                var view = _mipViews[index];
                var info = new FramebufferCreateInfo
                {
                    SType = StructureType.FramebufferCreateInfo,
                    RenderPass = _pass,
                    AttachmentCount = 1,
                    PAttachments = &view,
                    Width = _mipExtents[mip].Width,
                    Height = _mipExtents[mip].Height,
                    Layers = 1,
                };
                _ctx.Vk.CreateFramebuffer(_ctx.Device, in info, null, out _framebuffers[index]).Check("vkCreateFramebuffer (ssr)");
            }
        }

        const int sets = 3 + MaxViews;
        _pool = PipelineBuilder.CreatePool(_ctx, sets, [new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = sets }], "ssr");
        _depthSet = PipelineBuilder.AllocateSet(_ctx, _pool, _setLayout, "ssr depth");
        PipelineBuilder.WriteImage(_ctx, _depthSet, 0, Image(scene.Depth, ImageLayout.DepthStencilReadOnlyOptimal));
        _colorSet = PipelineBuilder.AllocateSet(_ctx, _pool, _setLayout, "ssr colour");
        PipelineBuilder.WriteImage(_ctx, _colorSet, 0, Image(scene.Color, ImageLayout.ShaderReadOnlyOptimal));
        _traceSet = PipelineBuilder.AllocateSet(_ctx, _pool, _setLayout, "ssr trace");
        PipelineBuilder.WriteImage(_ctx, _traceSet, 0, Image(_layer0View, ImageLayout.ShaderReadOnlyOptimal));
        for (var layer = 0; layer < Layers; layer++)
        {
            for (var mip = 1; mip < MipCount; mip++)
            {
                var index = layer * WaterSceneTextures.MaxMips + mip;
                _downSets[index] = PipelineBuilder.AllocateSet(_ctx, _pool, _setLayout, "ssr downsample");
                PipelineBuilder.WriteImage(_ctx, _downSets[index], 0, Image(_mipViews[index - 1], ImageLayout.ShaderReadOnlyOptimal));
            }
        }

        _fresh = true;
        _id++;
        Generation++;
    }

    /// <summary>
    /// Binds the chain for the view's lit shaders this frame (<see cref="FrameContext.SetScreenReflections"/>) when its rgb
    /// holds last frame's colour at this size; otherwise they keep the sky's or the probes' reflection this frame.
    /// </summary>
    public bool Bind(PostEffectContext context)
    {
        Ensure(context.Scene);
        if (!Enabled(context.Settings) || !HasHistory(context.FrameNumber))
            return false;
        var world = context.Settings.World;
        var image = new DescriptorImageInfo { ImageView = _chain!.View, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        context.Vulkan.Frame.SetScreenReflections(image, _id,
            Trace(context.Settings.SsrQuality, world.SsrMaxDistance, MipCount), Fade(world.SsrRoughnessCutoff));
        _boundFrame = context.FrameNumber;
        return true;
    }

    /// <summary>
    /// Records this frame's reflections into layer 1 (after the pyramid): the half-resolution trace, then its levels.
    /// Only when the chain is bound this frame (it holds last frame's colour).
    /// </summary>
    public void RecordTrace(PostEffectContext context)
    {
        if (_boundFrame != context.FrameNumber)
            return;
        var cb = context.CommandBuffer;
        var sets = stackalloc DescriptorSet[3];
        sets[0] = context.Vulkan.Frame.SetFor(context.View);
        sets[1] = _traceSet;
        sets[2] = _depthSet;
        Pass(cb, 1, 0, _trace, _traceLayout, sets, 3, null);
        for (var mip = 1; mip < MipCount; mip++)
            Pass(cb, 1, mip, _resolveDown, _downLayout, _downSets[WaterSceneTextures.MaxMips + mip], null);
    }

    /// <summary>Records this frame's depth pyramid into the chain's alpha (after the prepass).</summary>
    public void RecordPyramid(PostEffectContext context)
    {
        Ensure(context.Scene);
        var cb = context.CommandBuffer;
        BeginWrite(cb);
        var m = context.Camera.JitteredProjection;
        var push = new Vector4(m.M33, m.M43, m.M34, m.M44);
        Pass(cb, 0, 0, _pyramidFirst, _firstLayout, _depthSet, &push);
        for (var mip = 1; mip < MipCount; mip++)
            Pass(cb, 0, mip, _pyramidDown, _downLayout, _downSets[mip], null);
    }

    /// <summary>Records this frame's colour into the chain's rgb (before the tonemap): next frame's history.</summary>
    public void RecordHistory(PostEffectContext context)
    {
        Ensure(context.Scene);
        var cb = context.CommandBuffer;
        BeginWrite(cb);
        Pass(cb, 0, 0, _historyDown, _downLayout, _colorSet, null);
        for (var mip = 1; mip < MipCount; mip++)
            Pass(cb, 0, mip, _historyDown, _downLayout, _downSets[mip], null);
        _historyFrame = context.FrameNumber;
        _historyId = _id;
    }

    // Before a half is written: a new chain leaves UNDEFINED, and the writes wait for every earlier read (MoltenVK ignores
    // render-pass external dependencies).
    private void BeginWrite(CommandBuffer cb)
    {
        var barrier = new ImageMemoryBarrier
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = _fresh ? 0 : AccessFlags.ColorAttachmentWriteBit,
            DstAccessMask = AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit,
            OldLayout = _fresh ? ImageLayout.Undefined : ImageLayout.ShaderReadOnlyOptimal,
            NewLayout = ImageLayout.ShaderReadOnlyOptimal,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = _chain!.Handle,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, 0, (uint)MipCount, 0, Layers),
        };
        _fresh = false;
        _ctx.Vk.CmdPipelineBarrier(cb, PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ColorAttachmentOutputBit,
            PipelineStageFlags.ColorAttachmentOutputBit, 0, 0, null, 0, null, 1, &barrier);
    }

    private void Pass(CommandBuffer cb, int layer, int mip, Pipeline pipeline, PipelineLayout layout, DescriptorSet source, Vector4* push) =>
        Pass(cb, layer, mip, pipeline, layout, &source, 1, push);

    private void Pass(CommandBuffer cb, int layer, int mip, Pipeline pipeline, PipelineLayout layout, DescriptorSet* sets, uint setCount, Vector4* push)
    {
        var vk = _ctx.Vk;
        var begin = new RenderPassBeginInfo
        {
            SType = StructureType.RenderPassBeginInfo,
            RenderPass = _pass,
            Framebuffer = _framebuffers[layer * WaterSceneTextures.MaxMips + mip],
            RenderArea = new Rect2D { Extent = _mipExtents[mip] },
        };
        vk.CmdBeginRenderPass(cb, &begin, SubpassContents.Inline);
        PipelineBuilder.SetViewport(vk, cb, _mipExtents[mip], flipY: false);
        vk.CmdBindPipeline(cb, PipelineBindPoint.Graphics, pipeline);
        vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Graphics, layout, 0, setCount, sets, 0, null);
        if (push is not null)
            vk.CmdPushConstants(cb, layout, ShaderStageFlags.FragmentBit, 0, (uint)sizeof(Vector4), push);
        vk.CmdDraw(cb, 3, 1, 0, 0);
        vk.CmdEndRenderPass(cb);

        // The next level and the lit shaders sample this one: an explicit barrier (MoltenVK, see RenderTarget.End).
        var barrier = new ImageMemoryBarrier
        {
            SType = StructureType.ImageMemoryBarrier,
            SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
            DstAccessMask = AccessFlags.ShaderReadBit,
            OldLayout = ImageLayout.ShaderReadOnlyOptimal,
            NewLayout = ImageLayout.ShaderReadOnlyOptimal,
            SrcQueueFamilyIndex = Vk.QueueFamilyIgnored,
            DstQueueFamilyIndex = Vk.QueueFamilyIgnored,
            Image = _chain!.Handle,
            SubresourceRange = new ImageSubresourceRange(ImageAspectFlags.ColorBit, (uint)mip, 1, (uint)layer, 1),
        };
        vk.CmdPipelineBarrier(cb, PipelineStageFlags.ColorAttachmentOutputBit, PipelineStageFlags.FragmentShaderBit,
            0, 0, null, 0, null, 1, &barrier);
    }

    private DescriptorImageInfo Image(ImageView view, ImageLayout layout) => new() { Sampler = _pointSampler, ImageView = view, ImageLayout = layout };

    // One colour attachment whose other channels are kept (LOAD), sampleable before and after.
    private static RenderPass CreatePass(IVulkanContext ctx)
    {
        var attachment = new AttachmentDescription
        {
            Format = ChainFormat,
            Samples = SampleCountFlags.Count1Bit,
            LoadOp = AttachmentLoadOp.Load,
            StoreOp = AttachmentStoreOp.Store,
            StencilLoadOp = AttachmentLoadOp.DontCare,
            StencilStoreOp = AttachmentStoreOp.DontCare,
            InitialLayout = ImageLayout.ShaderReadOnlyOptimal,
            FinalLayout = ImageLayout.ShaderReadOnlyOptimal,
        };
        var colorRef = new AttachmentReference(0, ImageLayout.ColorAttachmentOptimal);
        var subpass = new SubpassDescription
        {
            PipelineBindPoint = PipelineBindPoint.Graphics,
            ColorAttachmentCount = 1,
            PColorAttachments = &colorRef,
        };
        var dependencies = stackalloc SubpassDependency[2];
        dependencies[0] = new SubpassDependency
        {
            SrcSubpass = Vk.SubpassExternal,
            DstSubpass = 0,
            SrcStageMask = PipelineStageFlags.FragmentShaderBit | PipelineStageFlags.ColorAttachmentOutputBit,
            SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
            DstStageMask = PipelineStageFlags.ColorAttachmentOutputBit,
            DstAccessMask = AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit,
        };
        dependencies[1] = new SubpassDependency
        {
            SrcSubpass = 0,
            DstSubpass = Vk.SubpassExternal,
            SrcStageMask = PipelineStageFlags.ColorAttachmentOutputBit,
            SrcAccessMask = AccessFlags.ColorAttachmentWriteBit,
            DstStageMask = PipelineStageFlags.FragmentShaderBit,
            DstAccessMask = AccessFlags.ShaderReadBit,
        };
        var info = new RenderPassCreateInfo
        {
            SType = StructureType.RenderPassCreateInfo,
            AttachmentCount = 1,
            PAttachments = &attachment,
            SubpassCount = 1,
            PSubpasses = &subpass,
            DependencyCount = 2,
            PDependencies = dependencies,
        };
        ctx.Vk.CreateRenderPass(ctx.Device, in info, null, out var pass).Check("vkCreateRenderPass (ssr)");
        return pass;
    }

    // The size-dependent objects, through the deletion queue (frames in flight may still read them).
    private void DestroySized()
    {
        if (_chain is null)
            return;
        var deletions = _ctx.Deletions;
        for (var layer = 0; layer < Layers; layer++)
        {
            for (var mip = 0; mip < MipCount; mip++)
            {
                var index = layer * WaterSceneTextures.MaxMips + mip;
                deletions.Enqueue(GpuDeletion.Of(_framebuffers[index]));
                _framebuffers[index] = default;
                _mipViews[index] = default; // owned by the image
                _downSets[index] = default;
            }
        }

        _layer0View = default; // owned by the image

        deletions.Enqueue(GpuDeletion.Of(_pool));
        _pool = default;
        _chain.Dispose();
        _chain = null;
        MipCount = 0;
    }

    /// <summary>Releases one effect's use; the last destroys everything (the device is idle).</summary>
    public void Release()
    {
        if (_users == 0 || --_users > 0)
            return;
        Dispose();
    }

    public void Dispose()
    {
        if (_ctx is null || _pass.Handle == 0)
            return;
        DestroySized();
        var deletions = _ctx.Deletions;
        deletions.Enqueue(GpuDeletion.Of(_pyramidFirst));
        deletions.Enqueue(GpuDeletion.Of(_pyramidDown));
        deletions.Enqueue(GpuDeletion.Of(_historyDown));
        deletions.Enqueue(GpuDeletion.Of(_trace));
        deletions.Enqueue(GpuDeletion.Of(_resolveDown));
        deletions.Enqueue(GpuDeletion.Of(_traceLayout));
        deletions.Enqueue(GpuDeletion.Of(_firstLayout));
        deletions.Enqueue(GpuDeletion.Of(_downLayout));
        deletions.Enqueue(GpuDeletion.Of(_setLayout));
        deletions.Enqueue(GpuDeletion.Of(_pass));
        deletions.Enqueue(GpuDeletion.Of(_pointSampler));
        _pass = default;
    }
}

/// <summary>
/// ADR 0299: this frame's Hi-Z pyramid of the prepass depth into the view's <see cref="ScreenSpaceReflections"/> chain
/// (<see cref="PostStage.AfterPrepass"/>), and the chain bound for the lit shaders when it holds last frame's colour.
/// Enabled by <see cref="PostProcessSettings.SsrEnabled"/> on a device tier that is not Off, or by screen-space GI.
/// </summary>
internal sealed class SsrPyramidEffect(ScreenSpaceReflections chain) : PostEffect("ssr pyramid", PostStage.AfterPrepass, PostEffectOrder.SsrPyramid)
{
    private IVulkanContext? _ctx;

    public ScreenSpaceReflections Chain => chain;

    public override PostEffectNeeds Needs => PostEffectNeeds.DepthPrepass;

    public override bool IsEnabled(in PostEffectSettings settings) => ScreenSpaceReflections.ChainEnabled(settings);

    /// <summary>GPU time of the pyramid passes in the last timed frame (every view's summed; 0 without timestamps).</summary>
    public double LastGpuMilliseconds => _ctx is null ? 0 : _ctx.GpuProfiler.LastMilliseconds(GpuMarker);

    /// <summary>True when the lit shaders read the chain this frame (it held last frame's colour).</summary>
    public bool BoundThisFrame { get; private set; }

    protected override void OnCreate(PostEffectContext context)
    {
        _ctx = context.Vulkan;
        chain.Acquire(context.Vulkan);
    }

    protected override void OnBeginFrame(PostEffectContext context) =>
        BoundThisFrame = context.Scene.HasPrepass && chain.Bind(context);

    protected override void OnRecord(PostEffectContext context)
    {
        if (context.HasCamera && context.Scene.HasPrepass)
            chain.RecordPyramid(context);
    }

    protected override void OnDispose() => chain.Release();
}

/// <summary>
/// ADR 0299: this frame's reflections traced at half resolution into layer 1 of the view's
/// <see cref="ScreenSpaceReflections"/> chain (<see cref="PostStage.AfterPrepass"/>, after the pyramid), when the chain
/// is bound this frame.
/// </summary>
internal sealed class SsrTraceEffect(ScreenSpaceReflections chain) : PostEffect("ssr trace", PostStage.AfterPrepass, PostEffectOrder.SsrTrace)
{
    private IVulkanContext? _ctx;

    public override PostEffectNeeds Needs => PostEffectNeeds.DepthPrepass;

    public override bool IsEnabled(in PostEffectSettings settings) => ScreenSpaceReflections.Enabled(settings);

    /// <summary>GPU time of the trace passes in the last timed frame (every view's summed; 0 without timestamps).</summary>
    public double LastGpuMilliseconds => _ctx is null ? 0 : _ctx.GpuProfiler.LastMilliseconds(GpuMarker);

    protected override void OnCreate(PostEffectContext context)
    {
        _ctx = context.Vulkan;
        chain.Acquire(context.Vulkan);
    }

    protected override void OnRecord(PostEffectContext context)
    {
        if (context.HasCamera && context.Scene.HasPrepass)
            chain.RecordTrace(context);
    }

    protected override void OnDispose() => chain.Release();
}

/// <summary>
/// ADR 0299: the lit scene colour into the view's <see cref="ScreenSpaceReflections"/> chain before the tonemap
/// (<see cref="PostStage.BeforeTonemap"/>, after the volumetric fog, before depth of field and TAA): next frame's
/// reflections read it.
/// </summary>
internal sealed class SsrHistoryEffect(ScreenSpaceReflections chain) : PostEffect("ssr history", PostStage.BeforeTonemap, PostEffectOrder.SsrHistory)
{
    private IVulkanContext? _ctx;

    public override PostEffectNeeds Needs => PostEffectNeeds.DepthPrepass;

    public override bool IsEnabled(in PostEffectSettings settings) => ScreenSpaceReflections.ChainEnabled(settings);

    /// <summary>GPU time of the history passes in the last timed frame (every view's summed; 0 without timestamps).</summary>
    public double LastGpuMilliseconds => _ctx is null ? 0 : _ctx.GpuProfiler.LastMilliseconds(GpuMarker);

    protected override void OnCreate(PostEffectContext context)
    {
        _ctx = context.Vulkan;
        chain.Acquire(context.Vulkan);
    }

    protected override void OnRecord(PostEffectContext context)
    {
        if (context.HasCamera && context.Scene.HasPrepass)
            chain.RecordHistory(context);
    }

    protected override void OnDispose() => chain.Release();
}
