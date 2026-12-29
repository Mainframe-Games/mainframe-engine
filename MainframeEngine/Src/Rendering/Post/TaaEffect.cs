using System.Numerics;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// Temporal anti-aliasing (ADR 0166; <c>Post/Taa.vk.frag</c>): a <see cref="PostStage.BeforeTonemap"/> effect, first in
/// the stage, enabled by <see cref="AntiAliasing.Taa"/>. It needs the prepass's motion vectors and the Halton (2, 3)
/// projection jitter. Each frame one fullscreen pass resolves the jittered HDR scene colour against last frame's result:
/// <list type="bullet">
/// <item>the current image is reconstructed at the pixel centre from the 3 × 3 jittered samples around it, weighted by
/// each sample's distance (<see cref="FilterFalloff"/>: narrow, so the history converges to the pixel's own area; TAAU
/// will reuse the shape at a render scale below 1);</item>
/// <item>the history is reprojected with the velocity of the closest depth in the 3 × 3 (edges move with the
/// foreground) and read with a 5-tap Catmull–Rom filter;</item>
/// <item>it is dropped where no history texel around that spot saw this pixel's last-frame view depth (disocclusion:
/// the background behind a swaying branch), and then the pixel shows a softer reconstruction until it builds up;</item>
/// <item>it is clipped towards the neighbourhood's variance box in YCoCg (Salvi, γ = 1.25, inside its min/max), widened to
/// the temporal moments' mean ± <see cref="TemporalSpread"/> σ where the history texel saw this pixel's depth (thin
/// detail that aliases coherently would otherwise be clipped to one colour every other frame and flicker);</item>
/// <item>both are blended in Karis' luminance-weighted space (<c>c / (1 + exposure · luma)</c>, which keeps bright sky
/// through needles from flickering) with feedback <see cref="FeedbackStill"/>, falling to <see cref="FeedbackMoving"/>
/// as the pixel moves faster and to <see cref="FeedbackReactive"/> where water marks the scene alpha.</item>
/// </list>
/// The result (linear HDR; alpha holds its view depth for the next frame's disocclusion test) goes to the ping-pong
/// history's current target and back into the scene colour (<see cref="PostEffectContext.CopyToSceneColor"/>), so auto
/// exposure, glow, light shafts and the tonemap read the resolved image. History resets on the first frame, a resize, a
/// frame without a resolve, a camera cut (<see cref="RenderServer.ResetTemporalHistory"/>, a new main camera) and a view
/// without motion history. Allocates nothing per frame.
/// </summary>
internal sealed unsafe class TaaEffect() : PostEffect("taa", PostStage.BeforeTonemap, PostEffectOrder.Taa)
{
    /// <summary>The history's weight for a still pixel: about 1 / (1 − 0.94) ≈ 17 frames, two jitter cycles.</summary>
    public const float FeedbackStill = 0.94f;

    /// <summary>The history's weight for a pixel moving <see cref="MovingPixels"/> or more per frame.</summary>
    public const float FeedbackMoving = 0.88f;

    /// <summary>
    /// The history's weight on reactive pixels (ADR 0166): water marks the scene alpha (<see cref="BlendMode.AlphaReactive"/>)
    /// because its flow animates without motion vectors of its own; more history would smear the ripples along the flow.
    /// </summary>
    public const float FeedbackReactive = 0.2f;

    /// <summary>
    /// The temporal moments' history weight (<c>kMomentFeedback</c> in Taa.vk.frag): low, so a real change (a shadow
    /// sweeping over still ground, a swaying stalk) leaves the variance within a frame or two, while the jitter cycle's
    /// own spread stays in it. Measured on taa-flicker, taa-foliage, taa-ghost and spatial-shaders-taa.
    /// </summary>
    public const float MomentFeedback = 0.5f;

    /// <summary>How many temporal standard deviations around the temporal mean the clip box reaches (<c>kTemporalSpread</c>).</summary>
    public const float TemporalSpread = 0.75f;

    /// <summary>
    /// How much of the feedback goes where the history fetch falls between texels (all of this at half a texel), so the
    /// blur of resampling does not build up under slow motion (Hoppe et al.); a still camera fetches texel centres. The
    /// shader's <c>kResampleCut</c>.
    /// </summary>
    public const float ResampleCut = 0.3f;

    /// <summary>The history fetch's cubic (B = 0, C = this; Catmull-Rom is 0.5). The shader's <c>kHistorySharpness</c>.</summary>
    public const float HistorySharpness = 0.75f;

    /// <summary>Screen motion (pixels per frame) at which the feedback reaches <see cref="FeedbackMoving"/>.</summary>
    public const float MovingPixels = 8f;

    /// <summary>
    /// Relative difference between the history's stored view depth and this pixel's last-frame depth beyond which the
    /// history is dropped as disoccluded.
    /// </summary>
    public const float DepthTolerance = 0.15f;

    /// <summary>
    /// The reconstruction filter's falloff: exp(−2.29 d²) is the Gaussian fit of a Blackman–Harris window Unreal uses;
    /// this is that over a width of 0.75 pixels.
    /// </summary>
    public const float FilterFalloff = -2.29f / (0.75f * 0.75f);

    /// <summary>
    /// TAAU (ADR 0174): the reconstruction's falloff when the input is <paramref name="ratio"/> times sparser than the output
    /// (output / input pixels): the native width of 0.75 output pixels divided by the ratio squared (0.42 at a scale of
    /// 0.75), at least <see cref="UpscaleMinFilterWidth"/>. Each frame then contributes mostly the samples that landed near
    /// the output pixel, and the longer Halton cycle fills in the rest through the history. Measured against a 4× supersampled frame (taa-edges, taa-foliage):
    /// better than the native width (+0.7 dB, +0.1 dB) and far better than one grown with the spacing (−1 dB, −0.3 dB).
    /// </summary>
    public static float UpscaleFilterFalloff(float ratio)
    {
        var width = MathF.Max(0.75f / MathF.Pow(MathF.Max(1f, ratio), 2f), UpscaleMinFilterWidth);
        return -2.29f / (width * width);
    }

    /// <summary>The narrowest TAAU reconstruction, in output pixels (scales below about 0.73).</summary>
    public const float UpscaleMinFilterWidth = 0.4f;

    /// <summary>
    /// The history pair in the target pool: linear HDR, alpha = view depth; the second attachment holds the temporal
    /// moments of the reconstructed colour (YCoCg mean, variance in alpha) that widen the clip box.
    /// </summary>
    internal static readonly PostTargetDesc HistoryDesc = new("taa", SceneTextures.ColorFormat) { SecondFormat = Format.R16G16B16A16Sfloat };

    /// <summary>
    /// ADR 0304 (<see cref="IVulkanContext.TaaSupersampledHistory"/>, opt-in): the history pair at twice the output
    /// on each side. Every frame resamples the history, and each resample between texels blurs it; at 2× that blur is a
    /// quarter of an output pixel's, so moving edges stay sharp (Unreal's <c>r.TemporalAA.HistoryScreenPercentage</c> 200).
    /// The resolve then writes 2 × 2 history texels per output pixel and the copy into the scene colour averages them.
    /// </summary>
    internal static readonly PostTargetDesc SupersampledHistoryDesc = HistoryDesc with { Scale = PostTargetScale.Double };

    // TaaParams flags (Taa.vk.frag).
    internal const uint FlagHistoryValid = 1, FlagDepthRejection = 2, FlagUpscale = 4, FlagSupersampled = 8;


    // Its passes' own GPU zones inside the effect's (the profiler; Demo traces).
    private static readonly ProfilerMarker TranslucentMarker = EngineMarkers.Gpu("taa translucent depth");
    private static readonly ProfilerMarker ResolveMarker = EngineMarkers.Gpu("taa resolve");
    private static readonly ProfilerMarker CopyMarker = EngineMarkers.Gpu("taa copy");

    private IVulkanContext _ctx = null!;
    private PostHistory<RenderTarget> _history = null!;
    private RenderTarget _first = null!; // the pair's targets: set i reads target i as last frame's
    private bool _supersampled;
    private Sampler _pointSampler;
    private Sampler _linearSampler;
    private DescriptorSetLayout _setLayout;
    private DescriptorPool _pool;
    private readonly DescriptorSet[] _sets = new DescriptorSet[2];
    private PipelineLayout _layout;
    private Pipeline _pipeline;
    private ulong _writtenScene;    // the views the sets were written for (rewritten after a resize)
    private ulong _writtenVelocity;
    private bool _setsDirty = true;

    /// <summary>Frames resolved with a valid history since creation (tests).</summary>
    internal long AccumulatedFrames { get; private set; }

    /// <summary>Frames that started a new history (first frame, resize, camera cut; tests).</summary>
    internal long ResetFrames { get; private set; }

    public override PostEffectNeeds Needs => PostEffectNeeds.Velocity | PostEffectNeeds.Jitter;

    public override bool IsEnabled(in PostEffectSettings settings) => settings.AntiAliasing == AntiAliasing.Taa;

    protected override void OnCreate(PostEffectContext context)
    {
        var ctx = context.Vulkan;
        _ctx = ctx;
        // ADR 0174: at the output resolution; ADR 0304: twice it. Read once, when TAA first runs.
        _supersampled = ctx.TaaSupersampledHistory;
        _history = context.OutputTargets.GetHistory(_supersampled ? SupersampledHistoryDesc : HistoryDesc);
        _first = _history.Previous;
        _pointSampler = CreateSampler(ctx, Filter.Nearest);
        _linearSampler = CreateSampler(ctx, Filter.Linear); // the Catmull–Rom taps are bilinear
        var binding = new DescriptorSetLayoutBinding { DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        _setLayout = PipelineBuilder.CreateSetLayout(ctx,
            [binding with { Binding = 0 }, binding with { Binding = 1 }, binding with { Binding = 2 }, binding with { Binding = 3 }, binding with { Binding = 4 }],
            "taa");
        _pool = PipelineBuilder.CreatePool(ctx, 2, [new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = 10 }], "taa");
        for (var i = 0; i < _sets.Length; i++)
            _sets[i] = PipelineBuilder.AllocateSet(ctx, _pool, _setLayout, "taa");
        _layout = PipelineBuilder.CreateLayout(ctx, [_setLayout], (uint)sizeof(TaaParams), ShaderStageFlags.FragmentBit, "taa");
        // Both history targets have the same render pass (same format, same attachment): one pipeline serves both.
        _pipeline = PipelineBuilder.Create(ctx, new PipelineState { ColorAttachments = 2 }, _layout, _history.Current.RenderPass,
            "Shaders/Post/Fullscreen.vk.vert.spv", "Shaders/Post/Taa.vk.frag.spv", [], [], "taa resolve");
    }

    protected override void OnBeginFrame(PostEffectContext context) => _history.Advance(context.FrameNumber);

    /// <summary>After a resize (device idle): the scene's images and the history are new; the sets are rewritten on use.</summary>
    protected override void OnResize(PostEffectContext context) => _setsDirty = true;

    protected override void OnRecord(PostEffectContext context)
    {
        using (_ctx.GpuProfiler.Zone(context.CommandBuffer, TranslucentMarker))
            context.RecordTranslucentDepthAndVelocity(); // #293: glass is reprojected by its own motion
        var scene = context.Scene;
        // No motion vectors (a frame without the prepass) or no camera: nothing to resolve; the history lapses.
        if (!scene.HasPrepass || scene.Velocity.Handle == 0 || !context.HasCamera)
            return;

        if (_setsDirty || _writtenScene != scene.Color.Handle || _writtenVelocity != scene.Velocity.Handle)
            WriteSets(scene); // only after creation or a resize: no frame in flight binds these sets

        var cb = context.CommandBuffer;
        var vk = _ctx.Vk;
        var valid = _history.IsValid && context.Camera.HistoryValid;
        if (valid)
        {
            AccumulatedFrames++;
        }
        else
        {
            ResetFrames++;
            // Last frame's target may never have been written (undefined layout): clear it so the set can bind it.
            _history.Previous.Begin(cb, default);
            _history.Previous.End(cb);
        }

        var target = _history.Current;
        var resolve = _ctx.GpuProfiler.Zone(cb, ResolveMarker);
        target.Begin(cb, default);
        vk.CmdBindPipeline(cb, PipelineBindPoint.Graphics, _pipeline);
        var set = _sets[ReferenceEquals(_history.Previous, _first) ? 0 : 1];
        vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Graphics, _layout, 0, 1, &set, 0, null);
        var push = Params(context.Camera, scene.RenderExtent, scene.OutputExtent, context.Exposure, valid, _supersampled);
        vk.CmdPushConstants(cb, _layout, ShaderStageFlags.FragmentBit, 0, (uint)sizeof(TaaParams), &push);
        PipelineBuilder.SetViewport(vk, cb, target.Extent, flipY: false);
        vk.CmdDraw(cb, 3, 1, 0, 0);
        target.End(cb);
        resolve.Dispose();
        _history.MarkWritten();
        using (_ctx.GpuProfiler.Zone(cb, CopyMarker))
            context.CopyToOutputColor(target.GetColor(0).View); // the scene colour itself at native resolution
    }

    /// <summary>
    /// The resolve's push block for <paramref name="camera"/> at <paramref name="extent"/>: the jitter in pixels (where
    /// the geometry moved: x right, y down) and NDC, and the two depth rows that give a pixel's view depth now and last
    /// frame from its NDC position and depth.
    /// </summary>
    internal static TaaParams Params(in PostCamera camera, Extent2D extent, float exposure, bool historyValid) =>
        Params(camera, extent, extent, exposure, historyValid);

    /// <summary>
    /// The resolve's push block for a render size of <paramref name="input"/> and an output size of
    /// <paramref name="output"/> (ADR 0174: TAAU when the input is smaller): the jitter in input pixels, the history's
    /// size the reconstruction is measured in (twice the output when <paramref name="supersampled"/>, ADR 0304), and the
    /// flags.
    /// </summary>
    internal static TaaParams Params(in PostCamera camera, Extent2D input, Extent2D output, float exposure, bool historyValid,
        bool supersampled = false)
    {
        var inverse = camera.InverseViewProjection;
        var toPrevious = inverse * camera.PreviousViewProjection;
        float inputWidth = Math.Max(1u, input.Width), inputHeight = Math.Max(1u, input.Height);
        var scale = supersampled ? 2f : 1f; // the history's pixels per output pixel
        float width = Math.Max(1u, output.Width) * scale, height = Math.Max(1u, output.Height) * scale;
        var upscale = input.Width != output.Width || input.Height != output.Height;
        return new TaaParams
        {
            DepthCurrent = new Vector4(inverse.M14, inverse.M24, inverse.M34, inverse.M44),
            DepthPrevious = new Vector4(toPrevious.M14, toPrevious.M24, toPrevious.M34, toPrevious.M44),
            JitterPixels = new Vector2(camera.Jitter.X * inputWidth * 0.5f, -camera.Jitter.Y * inputHeight * 0.5f),
            JitterNdc = camera.Jitter,
            OutputSize = new Vector2(width, height),
            RcpOutputSize = new Vector2(1f / width, 1f / height),
            FeedbackStill = FeedbackStill,
            FeedbackMoving = FeedbackMoving,
            MovingPixels = MovingPixels * scale, // the shader measures motion in history pixels
            Exposure = exposure > 0f && float.IsFinite(exposure) ? exposure : IVulkanContext.DefaultExposure,
            DepthTolerance = DepthTolerance,
            Flags = (historyValid ? FlagHistoryValid : 0u) | FlagDepthRejection | (upscale ? FlagUpscale : 0u) |
                    (supersampled ? FlagSupersampled : 0u),
            FilterFalloff = upscale || supersampled ? UpscaleFilterFalloff(width / inputWidth) : FilterFalloff,
            FeedbackReactive = FeedbackReactive,
        };
    }

    /// <summary>
    /// The view depth of a point from its unjittered NDC position and depth, through <see cref="TaaParams.DepthCurrent"/>
    /// (now) or <see cref="TaaParams.DepthPrevious"/> (last frame): what <c>Taa.vk.frag</c> computes (tests),
    /// before it limits them to what a half float holds.
    /// </summary>
    internal static (float Now, float Previous) ViewDepths(in TaaParams p, Vector3 ndc)
    {
        var h = new Vector4(ndc, 1f);
        var inverseW = Vector4.Dot(h, p.DepthCurrent);
        return (1f / inverseW, Vector4.Dot(h, p.DepthPrevious) / inverseW);
    }

    private void WriteSets(SceneTextures scene)
    {
        var second = ReferenceEquals(_history.Current, _first) ? _history.Previous : _history.Current;
        WriteSet(_sets[0], scene, _first);
        WriteSet(_sets[1], scene, second);
        _writtenScene = scene.Color.Handle;
        _writtenVelocity = scene.Velocity.Handle;
        _setsDirty = false;
    }

    private void WriteSet(DescriptorSet set, SceneTextures scene, RenderTarget previous)
    {
        PipelineBuilder.WriteImage(_ctx, set, 0, new DescriptorImageInfo { Sampler = _pointSampler, ImageView = scene.Color, ImageLayout = ImageLayout.ShaderReadOnlyOptimal });
        PipelineBuilder.WriteImage(_ctx, set, 1, new DescriptorImageInfo { Sampler = _linearSampler, ImageView = previous.GetColor(0).View, ImageLayout = ImageLayout.ShaderReadOnlyOptimal });
        PipelineBuilder.WriteImage(_ctx, set, 2, new DescriptorImageInfo { Sampler = _pointSampler, ImageView = scene.Velocity, ImageLayout = ImageLayout.ShaderReadOnlyOptimal });
        PipelineBuilder.WriteImage(_ctx, set, 3, new DescriptorImageInfo { Sampler = _pointSampler, ImageView = scene.Depth, ImageLayout = ImageLayout.DepthStencilReadOnlyOptimal });
        PipelineBuilder.WriteImage(_ctx, set, 4, new DescriptorImageInfo { Sampler = _linearSampler, ImageView = previous.GetColor(1).View, ImageLayout = ImageLayout.ShaderReadOnlyOptimal });
    }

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
        ctx.Vk.CreateSampler(ctx.Device, in info, null, out var sampler).Check("vkCreateSampler (taa)");
        return sampler;
    }

    /// <summary>Destroys everything (the caller has waited for the device to be idle); the pool owns the history.</summary>
    protected override void OnDispose()
    {
        var vk = _ctx.Vk;
        vk.DestroyPipeline(_ctx.Device, _pipeline, null);
        vk.DestroyPipelineLayout(_ctx.Device, _layout, null);
        vk.DestroyDescriptorPool(_ctx.Device, _pool, null);
        vk.DestroyDescriptorSetLayout(_ctx.Device, _setLayout, null);
        vk.DestroySampler(_ctx.Device, _pointSampler, null);
        vk.DestroySampler(_ctx.Device, _linearSampler, null);
    }
}

/// <summary>Taa.vk.frag's push block (96 bytes, scalar offsets as declared).</summary>
internal struct TaaParams
{
    /// <summary>Column 3 of the unjittered inverse view-projection: view depth = 1 / dot((ndc, depth, 1), this).</summary>
    public Vector4 DepthCurrent;

    /// <summary>Column 3 of inverse view-projection × last frame's: last frame's view depth = dot(p, this) / dot(p, DepthCurrent).</summary>
    public Vector4 DepthPrevious;

    /// <summary>This frame's jitter in pixels: where the geometry moved (x right, y down).</summary>
    public Vector2 JitterPixels;

    /// <summary>This frame's jitter in NDC (+Y up).</summary>
    public Vector2 JitterNdc;

    /// <summary>The history's size in pixels: the output's, or twice it (<see cref="TaaEffect.FlagSupersampled"/>).</summary>
    public Vector2 OutputSize;

    public Vector2 RcpOutputSize;
    public float FeedbackStill;
    public float FeedbackMoving;
    public float MovingPixels;
    public float Exposure;
    public float DepthTolerance;
    public uint Flags;

    /// <summary>The reconstruction filter: a sample's weight is exp(FilterFalloff · d²), d its distance in history pixels.</summary>
    public float FilterFalloff;

    /// <summary>The history's weight on fully reactive pixels (the scene alpha 0: water).</summary>
    public float FeedbackReactive;
}
