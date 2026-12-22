using System.Numerics;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// The volumetric fog of a view's world (ADR 0171; <see cref="WorldEnvironment"/>'s <c>VolumetricFog*</c> exports, Godot's
/// names), packed for <see cref="VolumetricFogEffect"/>: colours linear, values clamped. <see cref="Height"/> and
/// <see cref="HeightDensity"/> are the height fog's (<see cref="WorldEnvironment.FogHeight"/>,
/// <see cref="WorldEnvironment.FogHeightDensity"/>): the volumetric density has the same shape.
/// </summary>
internal readonly record struct VolumetricFogSettings(
    bool Enabled,
    float Density,
    Vector3 Albedo,
    Vector3 Emission,
    float Anisotropy,
    float Length,
    float DetailSpread,
    float AmbientInject,
    float SkyAffect,
    bool TemporalReprojection,
    float TemporalReprojectionAmount,
    float NoiseScale,
    float NoiseStrength,
    float Height,
    float HeightDensity)
{
    /// <summary>The march runs: enabled with some density over some length.</summary>
    public bool Active => Enabled && Density > 0f && Length > 0f;

    /// <summary>The march's resolution and steps (the render server's <see cref="RenderServer.VolumetricFogQuality"/>, ADR 0276).</summary>
    public VolumetricFogQuality Quality { get; init; } = VolumetricFogQuality.High;

    /// <summary>
    /// The world height the march starts below (#310, <see cref="WorldEnvironment.VolumetricFogStartHeight"/>); null: at
    /// the camera.
    /// </summary>
    public float? StartHeight { get; init; }

    /// <summary>
    /// How much of the analytic fog's light (its colour per direction, without the sun scatter) each step adds (#486,
    /// <see cref="WorldEnvironment.VolumetricFogAnalyticLight"/>): 0..1, 0 without the analytic fog.
    /// </summary>
    public float AnalyticLight { get; init; }

    /// <summary><see cref="StartHeight"/> for the shaders: <see cref="float.MaxValue"/> without one (every camera is below it).</summary>
    public float PackedStartHeight => StartHeight ?? float.MaxValue;

    /// <summary>
    /// Where a ray from height <paramref name="originY"/> with unit direction y <paramref name="directionY"/> enters the
    /// march's volume, the air below <paramref name="startHeight"/>: 0 from inside it, ∞ for a ray that never reaches it
    /// (what <c>fogVolumeEntry</c> in <c>fog.slang</c> computes).
    /// </summary>
    public static float Entry(float originY, float directionY, float startHeight) =>
        originY <= startHeight ? 0f : directionY < 0f ? (originY - startHeight) / -directionY : float.PositiveInfinity;
}

/// <summary>
/// Volumetric fog lit by the sun through its shadow maps (ADR 0171, G8e.3): a <see cref="PostStage.BeforeTonemap"/>
/// effect, first in the stage (before TAA, which then smooths it with the scene), enabled by
/// <see cref="WorldEnvironment.VolumetricFogEnabled"/>. Three fullscreen raster passes, after the scene pass, from the
/// scene depth (no prepass needed):
/// <list type="number">
/// <item><c>Post/VolumetricFogMarch</c> at half resolution (quarter at <see cref="VolumetricFogQuality.Medium"/>, ADR
/// 0276): along each texel's centre ray (unjittered) from the camera (or, with a
/// <see cref="VolumetricFogSettings.StartHeight"/>, from where the ray drops below it: #310) to the surface (or
/// <see cref="VolumetricFogSettings.Length"/> further), <see cref="Steps"/> steps
/// (<see cref="MediumSteps"/> at Medium) spaced by the detail spread and offset per pixel
/// (and per frame, with temporal reprojection) by interleaved gradient noise. Per step the height fog's density × the
/// density × a wind-drifted 32³ noise; the sun's visibility from one comparison tap of its cascade (or the far shadow);
/// Henyey–Greenstein in-scattering, the sky's ambient light (× ambient inject) and emission, integrated as Hillaire
/// (2015) does. RGBA16F: in-scattered light (rgb), transmittance (a).</item>
/// <item><c>Post/VolumetricFogTemporal</c> at the march's resolution (with temporal reprojection): the previous result
/// reprojected from the texel's centre ray through last frame's view-projection, clipped to the 3 × 3 neighbourhood's
/// variance box, blended by the reprojection amount; a ping-pong history in the pool.</item>
/// <item><c>Post/VolumetricFogComposite</c> at full resolution: a depth-aware upsample, <c>colour · T + in-scatter</c>
/// (the sky × <see cref="VolumetricFogSettings.SkyAffect"/>), written back with
/// <see cref="PostEffectContext.CopyToSceneColor"/>.</item>
/// </list>
/// The march binds the view's frame set (set 0: camera, lights, sky irradiance) and the shadow set (set 1), so it reads
/// exactly what the lit shaders read. Beyond the length the analytic fog takes over (<c>applyFog</c> starts there:
/// <see cref="WorldEnvironment.GetFrameEnvironment"/>). Each quality has its own march and history targets and sets
/// (made the first time it is used), so switching tiers starts a new history. Allocates nothing per frame.
/// </summary>
internal sealed unsafe class VolumetricFogEffect() : PostEffect("volumetric fog", PostStage.BeforeTonemap, PostEffectOrder.VolumetricFog)
{
    /// <summary>March steps per ray (the proposal's High).</summary>
    public const int Steps = 24;

    /// <summary>March steps per ray at <see cref="VolumetricFogQuality.Medium"/> (ADR 0276).</summary>
    public const int MediumSteps = 12;

    /// <summary>The noise volume's size (texels per side; it tiles).</summary>
    public const int NoiseSize = 32;

    /// <summary>The variance box's half-width for the history clip, in standard deviations.</summary>
    public const float ClipGamma = 1.5f;

    /// <summary>The march's output: in-scattered radiance (rgb) and transmittance (a), half resolution.</summary>
    internal static readonly PostTargetDesc MarchDesc = new("volumetric fog march", Format.R16G16B16A16Sfloat, PostTargetScale.Half);

    /// <summary>The temporal history pair.</summary>
    internal static readonly PostTargetDesc HistoryDesc = new("volumetric fog", Format.R16G16B16A16Sfloat, PostTargetScale.Half);

    /// <summary><see cref="MarchDesc"/> at <see cref="VolumetricFogQuality.Medium"/>: quarter resolution.</summary>
    internal static readonly PostTargetDesc MarchMediumDesc = new("volumetric fog march medium", Format.R16G16B16A16Sfloat, PostTargetScale.Quarter);

    /// <summary><see cref="HistoryDesc"/> at <see cref="VolumetricFogQuality.Medium"/>.</summary>
    internal static readonly PostTargetDesc HistoryMediumDesc = new("volumetric fog medium", Format.R16G16B16A16Sfloat, PostTargetScale.Quarter);

    /// <summary>Scene pixels per texel of the fog's targets at <paramref name="quality"/>: 2 (half resolution) or 4 (quarter).</summary>
    public static int ScaleFor(VolumetricFogQuality quality) => quality == VolumetricFogQuality.Medium ? 4 : 2;

    /// <summary>The march's steps at <paramref name="quality"/>.</summary>
    public static int StepsFor(VolumetricFogQuality quality) => quality == VolumetricFogQuality.Medium ? MediumSteps : Steps;

    // One quality's march and history targets and the sets that read them.
    private sealed class Tier
    {
        public RenderTarget March = null!;
        public PostHistory<RenderTarget> History = null!;
        public RenderTarget First = null!; // the history pair's first target: temporal set i reads target i as last frame's
        public DescriptorSet MarchSet;
        public readonly DescriptorSet[] TemporalSets = new DescriptorSet[2];
        public readonly DescriptorSet[] CompositeSets = new DescriptorSet[3]; // fog = history 0, history 1, the march
    }

    /// <summary>The fogged scene before it is copied back.</summary>
    internal static readonly PostTargetDesc CompositeDesc = new("volumetric fog composite", SceneTextures.ColorFormat);

    private static byte[]? s_noise;

    private IVulkanContext _ctx = null!;
    private readonly Tier?[] _tiers = new Tier?[2]; // by VolumetricFogQuality
    private GpuTexture _noise = null!;
    private Sampler _pointSampler;
    private Sampler _linearSampler;
    private DescriptorSetLayout _marchSetLayout;    // 0 scene depth, 1 noise
    private DescriptorSetLayout _temporalSetLayout; // 0 march, 1 history, 2 scene depth
    private DescriptorSetLayout _compositeSetLayout; // 0 scene colour, 1 fog, 2 scene depth
    private DescriptorPool _pool;
    private IShadowDescriptors? _shadows;
    private PipelineLayout _marchLayout;
    private PipelineLayout _temporalLayout;
    private PipelineLayout _compositeLayout;
    private Pipeline _marchPipeline;
    private Pipeline _temporalPipeline;
    private Pipeline _compositePipeline;

    public override bool IsEnabled(in PostEffectSettings settings) => settings.VolumetricFog.Active;

    /// <summary>The frame the fog was last composited (tests).</summary>
    public ulong DrawnFrame { get; private set; }

    /// <summary>Frames composited with a valid history since creation (tests).</summary>
    internal long AccumulatedFrames { get; private set; }

    /// <summary>Frames that started a new history (tests).</summary>
    internal long ResetFrames { get; private set; }

    /// <summary>
    /// GPU time of the last measured frame's three passes, in milliseconds (0 without timestamps): a read-through to the
    /// effect's GPU zone (<see cref="GpuProfiler.LastMilliseconds"/>, G10).
    /// </summary>
    public double LastGpuMilliseconds => _gpu?.LastMilliseconds(GpuMarker) ?? 0;

    private GpuProfiler? _gpu;

    protected override void OnCreate(PostEffectContext context)
    {
        var ctx = context.Vulkan;
        _ctx = ctx;
        var composite = context.Targets.Get(CompositeDesc);
        _noise = GpuTexture.Create3D(ctx, NoiseSize, NoiseSize, NoiseSize, Format.R8G8B8A8Unorm, Noise(), TextureSampling.LinearRepeat);
        _pointSampler = CreateSampler(ctx, Filter.Nearest);
        _linearSampler = CreateSampler(ctx, Filter.Linear);

        var binding = new DescriptorSetLayoutBinding { DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        _marchSetLayout = PipelineBuilder.CreateSetLayout(ctx, [binding with { Binding = 0 }, binding with { Binding = 1 }], "volumetric fog march");
        _temporalSetLayout = PipelineBuilder.CreateSetLayout(ctx,
            [binding with { Binding = 0 }, binding with { Binding = 1 }, binding with { Binding = 2 }], "volumetric fog temporal");
        _compositeSetLayout = PipelineBuilder.CreateSetLayout(ctx,
            [binding with { Binding = 0 }, binding with { Binding = 1 }, binding with { Binding = 2 }], "volumetric fog composite");
        // Two tiers × (march + 2 temporal + 3 composite sets; 2 + 6 + 9 images).
        _pool = PipelineBuilder.CreatePool(ctx, 12, [new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = 34 }], "volumetric fog");
        var tier = TierFor(context, context.Settings.VolumetricFog.Quality);

        // The temporal pass binds the frame set (set 0: this and last frame's matrices); the march also the shadow set.
        _temporalLayout = ctx.Frame.CreatePipelineLayout(null, [_temporalSetLayout], "volumetric fog temporal");
        _temporalPipeline = PipelineBuilder.Create(ctx, new PipelineState(), _temporalLayout, tier.History.Current.RenderPass,
            "Shaders/Post/Fullscreen.vk.vert.spv", "Shaders/Post/VolumetricFogTemporal.vk.frag.spv", [], [], "volumetric fog temporal");
        _compositeLayout = PipelineBuilder.CreateLayout(ctx, [_compositeSetLayout], (uint)sizeof(CompositePush), ShaderStageFlags.FragmentBit, "volumetric fog composite");
        _compositePipeline = PipelineBuilder.Create(ctx, new PipelineState(), _compositeLayout, composite.RenderPass,
            "Shaders/Post/Fullscreen.vk.vert.spv", "Shaders/Post/VolumetricFogComposite.vk.frag.spv", [], [], "volumetric fog composite");
        EnsureMarchPipeline(ShadowsFor(context), tier.March.RenderPass);
    }

    // The tier's targets and sets, made on first use (every tier's targets share a format, so the pipelines fit all).
    private Tier TierFor(PostEffectContext context, VolumetricFogQuality quality)
    {
        var index = quality == VolumetricFogQuality.Medium ? 0 : 1;
        if (_tiers[index] is { } existing)
            return existing;
        var medium = quality == VolumetricFogQuality.Medium;
        var tier = new Tier
        {
            March = context.Targets.Get(medium ? MarchMediumDesc : MarchDesc),
            History = context.Targets.GetHistory(medium ? HistoryMediumDesc : HistoryDesc),
        };
        tier.First = tier.History.Previous;
        tier.MarchSet = PipelineBuilder.AllocateSet(_ctx, _pool, _marchSetLayout, "volumetric fog march");
        for (var i = 0; i < tier.TemporalSets.Length; i++)
            tier.TemporalSets[i] = PipelineBuilder.AllocateSet(_ctx, _pool, _temporalSetLayout, "volumetric fog temporal");
        for (var i = 0; i < tier.CompositeSets.Length; i++)
            tier.CompositeSets[i] = PipelineBuilder.AllocateSet(_ctx, _pool, _compositeSetLayout, "volumetric fog composite");
        WriteSets(tier, context.Scene);
        return _tiers[index] = tier;
    }

    protected override void OnBeginFrame(PostEffectContext context)
    {
        if (context.Settings.VolumetricFog.TemporalReprojection)
            TierFor(context, context.Settings.VolumetricFog.Quality).History.Advance(context.FrameNumber);
    }

    /// <summary>After a resize (device idle): the scene's images and the pooled targets are new.</summary>
    protected override void OnResize(PostEffectContext context)
    {
        foreach (var tier in _tiers)
            if (tier is not null)
                WriteSets(tier, context.Scene);
    }

    protected override void OnRecord(PostEffectContext context)
    {
        if (!context.HasCamera)
            return;
        var settings = context.Settings.VolumetricFog;
        var ctx = _ctx;
        var vk = ctx.Vk;
        var cb = context.CommandBuffer;
        var tier = TierFor(context, settings.Quality);
        var march = tier.March;
        EnsureMarchPipeline(ShadowsFor(context), march.RenderPass);
        _gpu = ctx.GpuProfiler;

        // 1. The march (half resolution).
        var temporal = settings.TemporalReprojection;
        var marchPush = MarchParams(settings, march.Extent, context.Scene.Extent, temporal ? context.FrameNumber : (ulong?)null);
        var history = tier.History;
        march.Begin(cb, default);
        vk.CmdBindPipeline(cb, PipelineBindPoint.Graphics, _marchPipeline);
        var sets = stackalloc DescriptorSet[3];
        sets[0] = ctx.Frame.SetFor(context.View);
        sets[1] = _shadows!.GetMainSet();
        sets[2] = tier.MarchSet;
        vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Graphics, _marchLayout, 0, 3, sets, 0, null);
        vk.CmdPushConstants(cb, _marchLayout, FrameContext.PushConstantStages, 0, (uint)sizeof(MarchPush), &marchPush);
        PipelineBuilder.SetViewport(vk, cb, march.Extent, flipY: false);
        vk.CmdDraw(cb, 3, 1, 0, 0);
        march.End(cb);

        // 2. Temporal reprojection (half resolution) into the history's current target.
        var fogSet = tier.CompositeSets[2];
        if (temporal)
        {
            var valid = history.IsValid && context.Camera.HistoryValid;
            if (valid)
            {
                AccumulatedFrames++;
            }
            else
            {
                ResetFrames++;
                // Last frame's target may never have been written (undefined layout): clear it so the set can bind it.
                history.Previous.Begin(cb, default);
                history.Previous.End(cb);
            }

            var target = history.Current;
            var previousIndex = ReferenceEquals(history.Previous, tier.First) ? 0 : 1;
            target.Begin(cb, default);
            vk.CmdBindPipeline(cb, PipelineBindPoint.Graphics, _temporalPipeline);
            sets[0] = ctx.Frame.SetFor(context.View);
            sets[1] = tier.TemporalSets[previousIndex];
            vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Graphics, _temporalLayout, 0, 2, sets, 0, null);
            var temporalPush = new TemporalPush
            {
                Params = new Vector4(valid ? settings.TemporalReprojectionAmount : 0f, ClipGamma, target.Extent.Width, target.Extent.Height),
                Scene = new Vector4(context.Scene.Extent.Width, context.Scene.Extent.Height, settings.Length, ScaleFor(settings.Quality)),
            };
            vk.CmdPushConstants(cb, _temporalLayout, FrameContext.PushConstantStages, 0, (uint)sizeof(TemporalPush), &temporalPush);
            PipelineBuilder.SetViewport(vk, cb, target.Extent, flipY: false);
            vk.CmdDraw(cb, 3, 1, 0, 0);
            target.End(cb);
            history.MarkWritten();
            fogSet = tier.CompositeSets[ReferenceEquals(target, tier.First) ? 0 : 1];
        }

        // 3. The composite (full resolution), then back into the scene colour.
        var composite = context.Targets.Get(CompositeDesc);
        var projection = context.Camera.JitteredProjection;
        var compositePush = new CompositePush
        {
            Depth = new Vector4(projection.M33, projection.M43, projection.M34, projection.M44),
            Params = new Vector4(settings.SkyAffect, march.Extent.Width, march.Extent.Height, ScaleFor(settings.Quality)),
        };
        composite.Begin(cb, default);
        vk.CmdBindPipeline(cb, PipelineBindPoint.Graphics, _compositePipeline);
        vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Graphics, _compositeLayout, 0, 1, &fogSet, 0, null);
        vk.CmdPushConstants(cb, _compositeLayout, ShaderStageFlags.FragmentBit, 0, (uint)sizeof(CompositePush), &compositePush);
        PipelineBuilder.SetViewport(vk, cb, composite.Extent, flipY: false);
        vk.CmdDraw(cb, 3, 1, 0, 0);
        composite.End(cb);
        context.CopyToSceneColor(composite.GetColor(0).View);
        DrawnFrame = context.FrameNumber;
    }

    /// <summary>
    /// The march's push block: scattering and extinction, emission and anisotropy, the ray (length, spread, steps, the
    /// noise frame: −1 = a fixed per-pixel offset), the height profile and ambient, the density noise and the target sizes.
    /// </summary>
    internal static MarchPush MarchParams(in VolumetricFogSettings settings, Extent2D march, Extent2D scene, ulong? frame) => new()
    {
        Scattering = new Vector4(settings.Albedo * settings.Density, settings.Density),
        Emission = new Vector4(settings.Emission * settings.Density, settings.Anisotropy),
        Ray = new Vector4(settings.Length, settings.DetailSpread, StepsFor(settings.Quality), frame is { } f ? f % 64 : -1f),
        Height = new Vector4(settings.Height, settings.HeightDensity, settings.AmbientInject, settings.PackedStartHeight),
        Noise = new Vector4(1f / settings.NoiseScale, settings.NoiseStrength, ScaleFor(settings.Quality), settings.AnalyticLight),
        Sizes = new Vector4(march.Width, march.Height, scene.Width, scene.Height),
    };

    /// <summary>The Henyey–Greenstein phase function (per steradian; integrates to 1 over the sphere) for <paramref name="cosTheta"/>
    /// between the view ray and the direction towards the light (what the march evaluates).</summary>
    public static float HenyeyGreenstein(float g, float cosTheta)
    {
        var g2 = g * g;
        var denominator = 1f + g2 - 2f * g * cosTheta;
        return (1f - g2) / (4f * MathF.PI * denominator * MathF.Sqrt(denominator));
    }

    /// <summary>Where step <paramref name="i"/> of <paramref name="steps"/> ends along a ray of <paramref name="length"/>
    /// metres with detail spread <paramref name="spread"/>: <c>length · ((i + 1) / steps)^spread</c>.</summary>
    public static float StepEnd(int i, int steps, float length, float spread) => length * MathF.Pow((i + 1f) / steps, spread);

    /// <summary>
    /// The 32³ density noise (RGBA8, the value in every channel): three octaves of tileable value noise with smoothstep
    /// interpolation (periods 4, 8 and 16 cells), stretched to [0, 1]. Deterministic; computed once per process.
    /// </summary>
    internal static byte[] Noise()
    {
        if (s_noise is { } cached)
            return cached;
        const int n = NoiseSize;
        var values = new float[n * n * n];
        float min = float.MaxValue, max = float.MinValue;
        for (var z = 0; z < n; z++)
            for (var y = 0; y < n; y++)
                for (var x = 0; x < n; x++)
                {
                    var v = 0.5f * ValueNoise(x, y, z, 4) + 0.3f * ValueNoise(x, y, z, 8) + 0.2f * ValueNoise(x, y, z, 16);
                    values[(z * n + y) * n + x] = v;
                    min = MathF.Min(min, v);
                    max = MathF.Max(max, v);
                }

        var bytes = new byte[n * n * n * 4];
        var scale = max > min ? 1f / (max - min) : 0f;
        for (var i = 0; i < values.Length; i++)
        {
            var b = (byte)Math.Clamp((int)MathF.Round((values[i] - min) * scale * 255f), 0, 255);
            bytes[i * 4] = bytes[i * 4 + 1] = bytes[i * 4 + 2] = bytes[i * 4 + 3] = b;
        }

        return s_noise = bytes;
    }

    // Value noise with `cells` lattice cells across the volume (tiling: the lattice wraps), smoothstep-interpolated.
    private static float ValueNoise(int x, int y, int z, int cells)
    {
        var size = (float)NoiseSize / cells;
        float fx = x / size, fy = y / size, fz = z / size;
        int x0 = (int)fx, y0 = (int)fy, z0 = (int)fz;
        float tx = Smooth(fx - x0), ty = Smooth(fy - y0), tz = Smooth(fz - z0);
        var result = 0f;
        for (var c = 0; c < 8; c++)
        {
            int dx = c & 1, dy = (c >> 1) & 1, dz = c >> 2;
            var w = (dx == 1 ? tx : 1f - tx) * (dy == 1 ? ty : 1f - ty) * (dz == 1 ? tz : 1f - tz);
            result += w * Lattice((x0 + dx) % cells, (y0 + dy) % cells, (z0 + dz) % cells, cells);
        }

        return result;

        static float Smooth(float t) => t * t * (3f - 2f * t);
    }

    private static float Lattice(int x, int y, int z, int cells)
    {
        var h = (uint)(x * 73856093) ^ (uint)(y * 19349663) ^ (uint)(z * 83492791) ^ (uint)(cells * 2654435761);
        h ^= h >> 13;
        h *= 0x5bd1e995;
        h ^= h >> 15;
        return (h & 0xFFFF) / 65535f;
    }

    // The shadow set the march binds: the render server's shadow system, or the renderer's "no shadows" fallback.
    private static IShadowDescriptors ShadowsFor(PostEffectContext context) =>
        context.Shadows ?? ShadowFallback.Resolve(null, context.Vulkan);

    // The march's layout includes the shadow set's (its immutable samplers differ between the shadow system and the
    // fallback): rebuilt when the shadow descriptors change (the old objects go to the deletion queue).
    private void EnsureMarchPipeline(IShadowDescriptors shadows, RenderPass renderPass)
    {
        if (ReferenceEquals(shadows, _shadows) && _marchPipeline.Handle != 0)
            return;
        if (_marchPipeline.Handle != 0)
        {
            _ctx.Deletions.Enqueue(GpuDeletion.Of(_marchPipeline));
            _ctx.Deletions.Enqueue(GpuDeletion.Of(_marchLayout));
        }

        _shadows = shadows;
        _marchLayout = _ctx.Frame.CreatePipelineLayout(shadows, [_marchSetLayout], "volumetric fog march");
        _marchPipeline = PipelineBuilder.Create(_ctx, new PipelineState(), _marchLayout, renderPass,
            "Shaders/Post/Fullscreen.vk.vert.spv", "Shaders/Post/VolumetricFogMarch.vk.frag.spv", [], [], "volumetric fog march");
    }

    private void WriteSets(Tier tier, SceneTextures scene)
    {
        var depth = Image(_pointSampler, scene.Depth, ImageLayout.DepthStencilReadOnlyOptimal);
        PipelineBuilder.WriteImage(_ctx, tier.MarchSet, 0, depth);
        PipelineBuilder.WriteImage(_ctx, tier.MarchSet, 1, Image(_noise.Sampler, _noise.View, ImageLayout.ShaderReadOnlyOptimal));

        // The pool hands out the same target objects after a resize (their views are new).
        var march = Image(_pointSampler, tier.March.GetColor(0).View, ImageLayout.ShaderReadOnlyOptimal);
        var second = ReferenceEquals(tier.History.Current, tier.First) ? tier.History.Previous : tier.History.Current;
        for (var i = 0; i < 2; i++)
        {
            var previous = i == 0 ? tier.First : second;
            PipelineBuilder.WriteImage(_ctx, tier.TemporalSets[i], 0, march);
            PipelineBuilder.WriteImage(_ctx, tier.TemporalSets[i], 1, Image(_linearSampler, previous.GetColor(0).View, ImageLayout.ShaderReadOnlyOptimal));
            PipelineBuilder.WriteImage(_ctx, tier.TemporalSets[i], 2, depth);
        }

        var color = Image(_pointSampler, scene.Color, ImageLayout.ShaderReadOnlyOptimal);
        for (var i = 0; i < tier.CompositeSets.Length; i++)
        {
            var fog = i < 2 ? Image(_pointSampler, (i == 0 ? tier.First : second).GetColor(0).View, ImageLayout.ShaderReadOnlyOptimal) : march;
            PipelineBuilder.WriteImage(_ctx, tier.CompositeSets[i], 0, color);
            PipelineBuilder.WriteImage(_ctx, tier.CompositeSets[i], 1, fog);
            PipelineBuilder.WriteImage(_ctx, tier.CompositeSets[i], 2, depth);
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
        ctx.Vk.CreateSampler(ctx.Device, in info, null, out var sampler).Check("vkCreateSampler (volumetric fog)");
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
        vk.DestroySampler(device, _pointSampler, null);
        vk.DestroySampler(device, _linearSampler, null);
        _noise.Dispose();
    }

    /// <summary>VolumetricFogMarch.vk.frag's push block (96 bytes; within the frame layout's 128).</summary>
    internal struct MarchPush
    {
        /// <summary>rgb = albedo × density (scattering per metre), a = density (extinction per metre).</summary>
        public Vector4 Scattering;

        /// <summary>rgb = emission × density, a = Henyey–Greenstein g.</summary>
        public Vector4 Emission;

        /// <summary>x = length (m), y = detail spread, z = steps, w = noise frame (−1: fixed per pixel).</summary>
        public Vector4 Ray;

        /// <summary>x = fog height (m), y = height density (1/m), z = ambient inject, w = the start height (m; #310,
        /// <see cref="float.MaxValue"/> without one).</summary>
        public Vector4 Height;

        /// <summary>x = 1 / noise scale (1/m), y = noise strength, z = scene pixels per march texel, w = analytic light (#486).</summary>
        public Vector4 Noise;

        /// <summary>xy = the march's size, zw = the scene's (pixels).</summary>
        public Vector4 Sizes;
    }

    /// <summary>VolumetricFogTemporal.vk.frag's push block.</summary>
    internal struct TemporalPush
    {
        /// <summary>x = the history's weight (0: none), y = clip gamma, zw = the target's size.</summary>
        public Vector4 Params;

        /// <summary>xy = the scene's size, z = length (m).</summary>
        public Vector4 Scene;
    }

    /// <summary>VolumetricFogComposite.vk.frag's push block.</summary>
    internal struct CompositePush
    {
        /// <summary>M33, M43, M34, M44 of the jittered projection (view depth from a depth value).</summary>
        public Vector4 Depth;

        /// <summary>x = sky affect, yz = the fog image's size.</summary>
        public Vector4 Params;
    }
}
