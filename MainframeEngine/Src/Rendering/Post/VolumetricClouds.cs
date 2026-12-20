using System.Numerics;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// The Volumetric cloud tier of a view's world (ADR 0297): on while the world's physical sky has clouds
/// (<see cref="Sky.CloudsActive"/>) and the render server's <see cref="RenderServer.CloudQuality"/> is
/// <see cref="CloudQuality.Volumetric"/>. The cloud field itself comes from the frame data (set 0).
/// </summary>
/// <param name="Active">The march runs (the sky then skips its Layer tier).</param>
/// <param name="PlanetRadius">The atmosphere's bottom radius (m): the layer's shells are spheres about the planet's centre.</param>
internal readonly record struct VolumetricCloudSettings(bool Active, float PlanetRadius);

/// <summary>
/// Volumetric clouds (ADR 0297, phase 2): a <see cref="PostStage.BeforeTonemap"/> effect ordered before the volumetric
/// fog. Three fullscreen raster passes after the scene pass, from the scene depth:
/// <list type="number">
/// <item><c>Post/VolumetricCloudsMarch</c> at quarter resolution: the view ray through the cloud shell (two spheres about
/// the planet's centre at the layer's base and top), from the camera below, inside or above it, ending at the scene's
/// surface. Each texel's ray goes through a point of its 4 × 4 footprint that moves every frame (an R2 sequence shifted
/// per texel, through the unjittered projection), so the history averages the footprint: the far clouds, whose rays cross
/// kilometres of field within one texel, are filtered instead of point-sampled. <see cref="Steps"/> jittered steps of the baked cloud field × a dome-shaped height profile × eroding 3D detail, each lit
/// by the sun and the moon through <see cref="LightTaps"/> taps towards them and by the sky's ambient light, then faded
/// with distance and fogged by the analytic fog at the clouds' mean depth. RGBA16F: in-scatter (rgb), transmittance (a).</item>
/// <item><c>Post/VolumetricCloudsTemporal</c> at half resolution (issue #297): each history texel gathers the march samples
/// around it weighted by the distance from their footprint points to its centre, so the history holds the clouds at twice
/// the march's resolution instead of each footprint's mean; the previous result reprojected from the texel's centre ray,
/// variance-clipped (<see cref="ClipGamma"/>) and blended (<see cref="TemporalAmount"/>, scaled by the gather's weight).</item>
/// <item><c>Post/VolumetricCloudsComposite</c>: a depth-aware 2 × upsample of the history blended into the scene colour in a render pass
/// that loads it (<see cref="BlendMode.PremultipliedKeepAlpha"/>: <c>colour · T + in-scatter</c>, the scene's alpha kept),
/// so no copy is read or written back.</item>
/// </list>
/// The field is the frame set's baked one (<see cref="CloudField.Texels"/>, <see cref="FrameContext.CloudFieldBinding"/>):
/// the march, the sky's Layer tier and the shadows share it. Timed by its GPU zone "volumetric clouds". Allocates
/// nothing per frame.
/// </summary>
internal sealed unsafe class VolumetricCloudsEffect() : PostEffect("volumetric clouds", PostStage.BeforeTonemap, PostEffectOrder.VolumetricClouds)
{
    /// <summary>March steps per ray through the shell.</summary>
    public const int Steps = 32;

    /// <summary>Taps towards each light per lit step (the march shader's <c>kLightTaps</c>).</summary>
    public const int LightTaps = 4;

    /// <summary>The detail noise's period (m) and how much it erodes the clouds' edges.</summary>
    public const float DetailScale = 1800f, DetailStrength = 0.35f;

    /// <summary>The farthest the march reaches (m): past it the distance fade has hidden the clouds.</summary>
    public const float MaxDistance = 120_000f;

    /// <summary>The history's weight.</summary>
    public const float TemporalAmount = 0.95f;

    /// <summary>The march's output, quarter resolution.</summary>
    internal static readonly PostTargetDesc MarchDesc = new("volumetric clouds march", Format.R16G16B16A16Sfloat, PostTargetScale.Quarter);

    /// <summary>
    /// The temporal clip box's half-width in standard deviations: wider than the fog's, because every texel samples a
    /// different point of its footprint each frame, so a neighbourhood's spread is the sampling's, not a change.
    /// </summary>
    public const float ClipGamma = 2f;

    /// <summary>
    /// The temporal history pair, half resolution: the temporal pass places each march sample at its point in the
    /// footprint, so the history holds the clouds at twice the march's resolution (issue #297).
    /// </summary>
    internal static readonly PostTargetDesc HistoryDesc = new("volumetric clouds", Format.R16G16B16A16Sfloat, PostTargetScale.Half);

    /// <summary>Scene pixels per texel of the march.</summary>
    public const int Scale = 4;

    /// <summary>Scene pixels per texel of the history (what the composite upsamples).</summary>
    public const int HistoryScale = 2;

    private IVulkanContext _ctx = null!;
    private RenderTarget _march = null!;
    private PostHistory<RenderTarget> _history = null!;
    private RenderTarget _first = null!; // the history pair's first target: temporal set i reads target i as last frame's
    private GpuTexture _detail = null!;
    private Sampler _pointSampler;
    private Sampler _linearSampler;
    private DescriptorSetLayout _marchSetLayout;     // 0 scene depth, 1 detail
    private DescriptorSetLayout _temporalSetLayout;  // 0 march, 1 history, 2 scene depth
    private DescriptorSetLayout _compositeSetLayout; // 0 clouds, 1 scene depth
    private RenderPass _blendPass;                   // the scene colour, loaded and blended into
    private Framebuffer _framebuffer;
    private ImageView _framebufferView;
    private Extent2D _framebufferExtent;
    private DescriptorPool _pool;
    private DescriptorSet _marchSet;
    private readonly DescriptorSet[] _temporalSets = new DescriptorSet[2];
    private readonly DescriptorSet[] _compositeSets = new DescriptorSet[2];
    private PipelineLayout _marchLayout;
    private PipelineLayout _temporalLayout;
    private PipelineLayout _compositeLayout;
    private Pipeline _marchPipeline;
    private Pipeline _temporalPipeline;
    private Pipeline _compositePipeline;
    private GpuProfiler? _gpu;

    public override bool IsEnabled(in PostEffectSettings settings) => settings.VolumetricClouds.Active;

    /// <summary>The frame the clouds were last composited (tests).</summary>
    public ulong DrawnFrame { get; private set; }

    /// <summary>Frames composited with a valid history since creation (tests).</summary>
    internal long AccumulatedFrames { get; private set; }

    /// <summary>GPU time of the last measured frame's three passes, in milliseconds (0 without timestamps).</summary>
    public double LastGpuMilliseconds => _gpu?.LastMilliseconds(GpuMarker) ?? 0;

    protected override void OnCreate(PostEffectContext context)
    {
        var ctx = context.Vulkan;
        _ctx = ctx;
        _detail = GpuTexture.Create3D(ctx, VolumetricFogEffect.NoiseSize, VolumetricFogEffect.NoiseSize, VolumetricFogEffect.NoiseSize,
            Format.R8G8B8A8Unorm, VolumetricFogEffect.Noise(), TextureSampling.LinearRepeat);
        _pointSampler = CreateSampler(ctx, Filter.Nearest);
        _linearSampler = CreateSampler(ctx, Filter.Linear);
        _march = context.Targets.Get(MarchDesc);
        _history = context.Targets.GetHistory(HistoryDesc);
        _first = _history.Previous;

        var binding = new DescriptorSetLayoutBinding { DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        DescriptorSetLayoutBinding[] three = [binding with { Binding = 0 }, binding with { Binding = 1 }, binding with { Binding = 2 }];
        _marchSetLayout = PipelineBuilder.CreateSetLayout(ctx, three.AsSpan(0, 2), "volumetric clouds march");
        _temporalSetLayout = PipelineBuilder.CreateSetLayout(ctx, three, "volumetric clouds temporal");
        _compositeSetLayout = PipelineBuilder.CreateSetLayout(ctx, three.AsSpan(0, 2), "volumetric clouds composite");
        // March + 2 temporal + 2 composite sets of at most three images.
        _pool = PipelineBuilder.CreatePool(ctx, 5, [new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = 15 }], "volumetric clouds");
        _marchSet = PipelineBuilder.AllocateSet(ctx, _pool, _marchSetLayout, "volumetric clouds march");
        for (var i = 0; i < 2; i++)
        {
            _temporalSets[i] = PipelineBuilder.AllocateSet(ctx, _pool, _temporalSetLayout, "volumetric clouds temporal");
            _compositeSets[i] = PipelineBuilder.AllocateSet(ctx, _pool, _compositeSetLayout, "volumetric clouds composite");
        }

        WriteSets(context.Scene);

        // The march and the temporal pass bind the frame set (set 0: camera, clouds, sky lighting) before their own.
        _marchLayout = ctx.Frame.CreatePipelineLayout(null, [_marchSetLayout], "volumetric clouds march");
        _marchPipeline = PipelineBuilder.Create(ctx, new PipelineState(), _marchLayout, _march.RenderPass,
            "Shaders/Post/Fullscreen.vk.vert.spv", "Shaders/Post/VolumetricCloudsMarch.vk.frag.spv", [], [], "volumetric clouds march");
        _temporalLayout = ctx.Frame.CreatePipelineLayout(null, [_temporalSetLayout], "volumetric clouds temporal");
        _temporalPipeline = PipelineBuilder.Create(ctx, new PipelineState(), _temporalLayout, _history.Current.RenderPass,
            "Shaders/Post/Fullscreen.vk.vert.spv", "Shaders/Post/VolumetricCloudsTemporal.vk.frag.spv", [], [], "volumetric clouds temporal");
        _compositeLayout = PipelineBuilder.CreateLayout(ctx, [_compositeSetLayout], (uint)sizeof(VolumetricFogEffect.CompositePush),
            ShaderStageFlags.FragmentBit, "volumetric clouds composite");
        _blendPass = CreateBlendPass(ctx);
        _compositePipeline = PipelineBuilder.Create(ctx, new PipelineState { Blend = BlendMode.PremultipliedKeepAlpha }, _compositeLayout,
            _blendPass, "Shaders/Post/Fullscreen.vk.vert.spv", "Shaders/Post/VolumetricCloudsComposite.vk.frag.spv", [], [],
            "volumetric clouds composite");
    }

    protected override void OnBeginFrame(PostEffectContext context) => _history.Advance(context.FrameNumber);

    /// <summary>After a resize (device idle): the scene's images and the pooled targets are new.</summary>
    protected override void OnResize(PostEffectContext context) => WriteSets(context.Scene);

    protected override void OnRecord(PostEffectContext context)
    {
        if (!context.HasCamera)
            return;
        var ctx = _ctx;
        var vk = ctx.Vk;
        var cb = context.CommandBuffer;
        _gpu = ctx.GpuProfiler;
        var sceneExtent = context.Scene.Extent;

        // 1. The march (quarter resolution).
        var marchPush = MarchParams(context.Settings.VolumetricClouds, _march.Extent, sceneExtent, context.FrameNumber);
        _march.Begin(cb, default);
        vk.CmdBindPipeline(cb, PipelineBindPoint.Graphics, _marchPipeline);
        var sets = stackalloc DescriptorSet[2];
        sets[0] = ctx.Frame.SetFor(context.View);
        sets[1] = _marchSet;
        vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Graphics, _marchLayout, 0, 2, sets, 0, null);
        vk.CmdPushConstants(cb, _marchLayout, FrameContext.PushConstantStages, 0, (uint)sizeof(MarchPush), &marchPush);
        PipelineBuilder.SetViewport(vk, cb, _march.Extent, flipY: false);
        vk.CmdDraw(cb, 3, 1, 0, 0);
        _march.End(cb);

        // 2. Temporal reprojection into the history's current target.
        var valid = _history.IsValid && context.Camera.HistoryValid;
        if (valid)
        {
            AccumulatedFrames++;
        }
        else
        {
            // Last frame's target may never have been written (undefined layout): clear it so the set can bind it.
            _history.Previous.Begin(cb, default);
            _history.Previous.End(cb);
        }

        var target = _history.Current;
        target.Begin(cb, default);
        vk.CmdBindPipeline(cb, PipelineBindPoint.Graphics, _temporalPipeline);
        sets[0] = ctx.Frame.SetFor(context.View);
        sets[1] = _temporalSets[ReferenceEquals(_history.Previous, _first) ? 0 : 1];
        vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Graphics, _temporalLayout, 0, 2, sets, 0, null);
        var temporalPush = new TemporalPush
        {
            Params = new Vector4(valid ? TemporalAmount : 0f, ClipGamma, target.Extent.Width, target.Extent.Height),
            Scene = new Vector4(sceneExtent.Width, sceneExtent.Height, ReprojectionDistance, Scale),
            March = new Vector4(marchPush.Ray.Y, _march.Extent.Width, _march.Extent.Height, HistoryScale),
        };
        vk.CmdPushConstants(cb, _temporalLayout, FrameContext.PushConstantStages, 0, (uint)sizeof(TemporalPush), &temporalPush);
        PipelineBuilder.SetViewport(vk, cb, target.Extent, flipY: false);
        vk.CmdDraw(cb, 3, 1, 0, 0);
        target.End(cb);
        _history.MarkWritten();
        var cloudSet = _compositeSets[ReferenceEquals(target, _first) ? 0 : 1];

        // 3. The composite (full resolution), blended straight into the scene colour: rgb·T + in-scatter, alpha kept.
        var sceneView = context.Scene.Color;
        if (sceneView.Handle != _framebufferView.Handle || sceneExtent.Width != _framebufferExtent.Width
            || sceneExtent.Height != _framebufferExtent.Height)
            CreateFramebuffer(sceneView, sceneExtent);
        var projection = context.Camera.JitteredProjection;
        var compositePush = new VolumetricFogEffect.CompositePush
        {
            Depth = new Vector4(projection.M33, projection.M43, projection.M34, projection.M44),
            Params = new Vector4(1f, target.Extent.Width, target.Extent.Height, HistoryScale),
        };
        // Earlier passes sampled the scene colour: the blend waits for them (and later reads wait for it: MoltenVK does not
        // wait on a render pass's outgoing dependency between encoders, SceneColorCopy).
        Barrier(vk, cb, AccessFlags.ShaderReadBit, AccessFlags.ColorAttachmentReadBit | AccessFlags.ColorAttachmentWriteBit,
            PipelineStageFlags.FragmentShaderBit, PipelineStageFlags.ColorAttachmentOutputBit);
        var begin = new RenderPassBeginInfo
        {
            SType = StructureType.RenderPassBeginInfo,
            RenderPass = _blendPass,
            Framebuffer = _framebuffer,
            RenderArea = new Rect2D { Extent = sceneExtent },
        };
        vk.CmdBeginRenderPass(cb, &begin, SubpassContents.Inline);
        vk.CmdBindPipeline(cb, PipelineBindPoint.Graphics, _compositePipeline);
        vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Graphics, _compositeLayout, 0, 1, &cloudSet, 0, null);
        vk.CmdPushConstants(cb, _compositeLayout, ShaderStageFlags.FragmentBit, 0, (uint)sizeof(VolumetricFogEffect.CompositePush), &compositePush);
        PipelineBuilder.SetViewport(vk, cb, sceneExtent, flipY: false);
        vk.CmdDraw(cb, 3, 1, 0, 0);
        vk.CmdEndRenderPass(cb);
        Barrier(vk, cb, AccessFlags.ColorAttachmentWriteBit, AccessFlags.ShaderReadBit,
            PipelineStageFlags.ColorAttachmentOutputBit, PipelineStageFlags.FragmentShaderBit);
        DrawnFrame = context.FrameNumber;
    }

    /// <summary>
    /// Where the temporal pass puts a sky texel to reproject it (m): the clouds are kilometres away, so the camera's own
    /// motion barely moves them and its rotation is what the reprojection follows.
    /// </summary>
    public const float ReprojectionDistance = 4000f;

    /// <summary>The march's push block: steps, the noise frame, the planet's radius and the reach; the detail noise; the sizes.</summary>
    internal static MarchPush MarchParams(in VolumetricCloudSettings settings, Extent2D march, Extent2D scene, ulong frame) => new()
    {
        Ray = new Vector4(Steps, frame % 64, settings.PlanetRadius, MaxDistance),
        Detail = new Vector4(1f / DetailScale, DetailStrength, Scale, 0f),
        Sizes = new Vector4(march.Width, march.Height, scene.Width, scene.Height),
    };

    private void WriteSets(SceneTextures scene)
    {
        var depth = Image(_pointSampler, scene.Depth, ImageLayout.DepthStencilReadOnlyOptimal);
        PipelineBuilder.WriteImage(_ctx, _marchSet, 0, depth);
        PipelineBuilder.WriteImage(_ctx, _marchSet, 1, Image(_detail.Sampler, _detail.View, ImageLayout.ShaderReadOnlyOptimal));

        // The pool hands out the same target objects after a resize (their views are new).
        var march = Image(_pointSampler, _march.GetColor(0).View, ImageLayout.ShaderReadOnlyOptimal);
        var second = ReferenceEquals(_history.Current, _first) ? _history.Previous : _history.Current;
        for (var i = 0; i < 2; i++)
        {
            var target = i == 0 ? _first : second;
            PipelineBuilder.WriteImage(_ctx, _temporalSets[i], 0, march);
            PipelineBuilder.WriteImage(_ctx, _temporalSets[i], 1, Image(_linearSampler, target.GetColor(0).View, ImageLayout.ShaderReadOnlyOptimal));
            PipelineBuilder.WriteImage(_ctx, _temporalSets[i], 2, depth);
            PipelineBuilder.WriteImage(_ctx, _compositeSets[i], 0, Image(_linearSampler, target.GetColor(0).View, ImageLayout.ShaderReadOnlyOptimal));
            PipelineBuilder.WriteImage(_ctx, _compositeSets[i], 1, depth);
        }
    }

    private static DescriptorImageInfo Image(Sampler sampler, ImageView view, ImageLayout layout) =>
        new() { Sampler = sampler, ImageView = view, ImageLayout = layout };

    private static Sampler CreateSampler(IVulkanContext ctx, Filter filter)
    {
        var info = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = filter,
            MinFilter = filter,
            MipmapMode = SamplerMipmapMode.Nearest,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
        };
        ctx.Vk.CreateSampler(ctx.Device, in info, null, out var sampler).Check("vkCreateSampler (volumetric clouds)");
        return sampler;
    }

    /// <summary>Destroys everything (the device is idle); the pool owns the targets.</summary>
    protected override void OnDispose()
    {
        var vk = _ctx.Vk;
        var device = _ctx.Device;
        vk.DestroyPipeline(device, _marchPipeline, null);
        vk.DestroyPipeline(device, _temporalPipeline, null);
        vk.DestroyPipeline(device, _compositePipeline, null);
        vk.DestroyPipelineLayout(device, _marchLayout, null);
        vk.DestroyPipelineLayout(device, _temporalLayout, null);
        vk.DestroyPipelineLayout(device, _compositeLayout, null);
        vk.DestroyDescriptorPool(device, _pool, null);
        vk.DestroyDescriptorSetLayout(device, _marchSetLayout, null);
        vk.DestroyDescriptorSetLayout(device, _temporalSetLayout, null);
        vk.DestroyDescriptorSetLayout(device, _compositeSetLayout, null);
        if (_framebuffer.Handle != 0)
            vk.DestroyFramebuffer(device, _framebuffer, null);
        vk.DestroyRenderPass(device, _blendPass, null);
        vk.DestroySampler(device, _pointSampler, null);
        vk.DestroySampler(device, _linearSampler, null);
        _detail.Dispose();
    }

    // A framebuffer over the scene colour (its view changes on a resize); the old one goes through the deletion queue.
    private void CreateFramebuffer(ImageView view, Extent2D extent)
    {
        if (_framebuffer.Handle != 0)
            _ctx.Deletions.Enqueue(GpuDeletion.Of(_framebuffer));
        var info = new FramebufferCreateInfo
        {
            SType = StructureType.FramebufferCreateInfo,
            RenderPass = _blendPass,
            AttachmentCount = 1,
            PAttachments = &view,
            Width = extent.Width,
            Height = extent.Height,
            Layers = 1,
        };
        _ctx.Vk.CreateFramebuffer(_ctx.Device, in info, null, out _framebuffer).Check("vkCreateFramebuffer (volumetric clouds)");
        _framebufferView = view;
        _framebufferExtent = extent;
    }

    // The scene colour, loaded and blended into, from and back to SHADER_READ_ONLY_OPTIMAL.
    private static RenderPass CreateBlendPass(IVulkanContext ctx)
    {
        var attachment = new AttachmentDescription
        {
            Format = SceneTextures.ColorFormat,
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
        ctx.Vk.CreateRenderPass(ctx.Device, in info, null, out var pass).Check("vkCreateRenderPass (volumetric clouds)");
        return pass;
    }

    private static void Barrier(Vk vk, CommandBuffer cb, AccessFlags src, AccessFlags dst, PipelineStageFlags srcStage, PipelineStageFlags dstStage)
    {
        var barrier = new MemoryBarrier { SType = StructureType.MemoryBarrier, SrcAccessMask = src, DstAccessMask = dst };
        vk.CmdPipelineBarrier(cb, srcStage, dstStage, 0, 1, &barrier, 0, null, 0, null);
    }

    /// <summary>VolumetricCloudsTemporal.vk.frag's push block (48 bytes; within the frame layout's 128).</summary>
    internal struct TemporalPush
    {
        /// <summary>x = the history's weight (0: none), y = clip gamma, zw = the history's size.</summary>
        public Vector4 Params;

        /// <summary>xy = the scene's size, z = the sky's reprojection distance (m), w = scene pixels per march texel.</summary>
        public Vector4 Scene;

        /// <summary>x = the march's noise frame, yz = the march's size, w = scene pixels per history texel.</summary>
        public Vector4 March;
    }

    /// <summary>VolumetricCloudsMarch.vk.frag's push block (48 bytes; within the frame layout's 128).</summary>
    internal struct MarchPush
    {
        /// <summary>x = steps, y = noise frame, z = the planet's radius (m), w = the farthest reach (m).</summary>
        public Vector4 Ray;

        /// <summary>x = 1 / detail period (1/m), y = detail strength, z = scene pixels per texel.</summary>
        public Vector4 Detail;

        /// <summary>xy = the march's size, zw = the scene's (pixels).</summary>
        public Vector4 Sizes;
    }
}
