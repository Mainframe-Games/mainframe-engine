using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>
/// The colour grade and film effects (ADR 0168) as one <see cref="PostStage.AfterTonemap"/> pass after FXAA
/// (<see cref="PostEffectOrder.ColorGrade"/>; <c>Post/ColorGrade.vk.frag</c>): chromatic aberration, Godot's
/// <c>adjustment_*</c> brightness/contrast/saturation, the <see cref="PostProcessSettings.AdjustmentColorCorrection"/>
/// 3D LUT with its strength (unless it is a <see cref="LutSpace.SceneLog"/> LUT, which the tonemap applies), the vignette and temporally varying film grain (seeded by the frame number, so
/// <c>--fixed-fps</c> runs are deterministic). Enabled by <see cref="PostProcessSettings.ColorGradeEnabled"/>. Reads the
/// display-encoded LDR image, as Godot's adjustments do (they run after the tonemap's sRGB encode).
/// </summary>
/// <remarks>
/// The LUT is uploaded the first frame it is used (<see cref="Texture3DGpu"/>) and bound at set 1 through a
/// <see cref="LutSets"/> ring. Without a LUT the set binds a 2³ identity volume. Allocates nothing per frame.
/// </remarks>
internal sealed unsafe class ColorGradeEffect() : PostEffect("color grade", PostStage.AfterTonemap, PostEffectOrder.ColorGrade)
{
    private IVulkanContext _ctx = null!;
    private Sampler _sampler;
    private DescriptorSetLayout _inputLayout;
    private DescriptorPool _pool;
    private PipelineLayout _layout;
    private readonly LdrInputSets _inputs = new();
    private readonly PassPipelines _pipelines = new();
    private LutSets _luts = null!;

    public override bool IsEnabled(in PostEffectSettings settings) => settings.World.ColorGradeEnabled;

    protected override void OnCreate(PostEffectContext context)
    {
        var ctx = context.Vulkan;
        _ctx = ctx;
        var samplerInfo = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            MipmapMode = SamplerMipmapMode.Nearest,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
        };
        ctx.Vk.CreateSampler(ctx.Device, in samplerInfo, null, out _sampler).Check("vkCreateSampler (color grade)");

        var binding = new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit };
        _inputLayout = PipelineBuilder.CreateSetLayout(ctx, [binding], "color grade input");
        const uint sets = LdrInputSets.Capacity;
        _pool = PipelineBuilder.CreatePool(ctx, sets, [new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = sets }], "color grade");
        _inputs.Allocate(ctx, _pool, _inputLayout, "color grade input");
        _luts = new LutSets(ctx, "color grade");
        _layout = PipelineBuilder.CreateLayout(ctx, [_inputLayout, _luts.Layout], (uint)sizeof(GradePush), ShaderStageFlags.FragmentBit, "color grade");
    }

    /// <summary>After a resize (device idle): the LDR images are new, so every input set is rewritten on use.</summary>
    protected override void OnResize(PostEffectContext context) => _inputs.Forget();

    protected override void OnRecord(PostEffectContext context)
    {
        var vk = _ctx.Vk;
        var cb = context.CommandBuffer;
        var extent = context.Scene.Extent;
        var settings = context.Settings.World;
        var pass = context.OutputRenderPass;
        if (!_pipelines.TryGet(pass, out var pipeline))
            pipeline = _pipelines.Add(pass, PipelineBuilder.Create(_ctx, new PipelineState(), _layout, pass,
                "Shaders/Post/Fullscreen.vk.vert.spv", "Shaders/Post/ColorGrade.vk.frag.spv", [], [], "color grade"));

        var useLut = settings.DisplayLutEnabled;
        var sets = stackalloc DescriptorSet[2];
        sets[0] = _inputs.Get(_ctx, context.Scene.Ldr, _sampler);
        sets[1] = _luts.For(context.FrameNumber, settings.AdjustmentColorCorrection, ref useLut, out var lutSize);

        var flags = 0u;
        if (settings.AdjustmentEnabled)
            flags |= 1u;
        if (useLut)
            flags |= 2u;
        if (context.OutputEncodesSrgb)
            flags |= 4u;
        var push = new GradePush
        {
            RcpWidth = 1f / extent.Width,
            RcpHeight = 1f / extent.Height,
            Aspect = (float)extent.Width / extent.Height,
            Flags = flags,
            Brightness = settings.AdjustmentBrightness,
            Contrast = settings.AdjustmentContrast,
            Saturation = settings.AdjustmentSaturation,
            LutStrength = Math.Clamp(settings.AdjustmentColorCorrectionStrength, 0f, 1f),
            LutScale = (lutSize - 1f) / lutSize,
            LutOffset = 0.5f / lutSize,
            Vignette = Math.Max(settings.VignetteIntensity, 0f),
            Roundness = settings.VignetteRoundness,
            Grain = Math.Max(settings.FilmGrainIntensity, 0f),
            GrainSize = settings.FilmGrainSize,
            GrainSeed = (uint)context.FrameNumber,
            Aberration = Math.Max(settings.ChromaticAberrationIntensity, 0f),
        };

        context.BeginOutput();
        vk.CmdBindPipeline(cb, PipelineBindPoint.Graphics, pipeline);
        vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Graphics, _layout, 0, 2, sets, 0, null);
        vk.CmdPushConstants(cb, _layout, ShaderStageFlags.FragmentBit, 0, (uint)sizeof(GradePush), &push);
        PipelineBuilder.SetViewport(vk, cb, extent, flipY: false);
        vk.CmdDraw(cb, 3, 1, 0, 0);
        context.EndOutput();
    }

    /// <summary>Destroys everything (the caller has waited for the device to be idle).</summary>
    protected override void OnDispose()
    {
        var vk = _ctx.Vk;
        _pipelines.Destroy(_ctx);
        _luts.Dispose();
        vk.DestroyPipelineLayout(_ctx.Device, _layout, null);
        vk.DestroyDescriptorPool(_ctx.Device, _pool, null);
        vk.DestroyDescriptorSetLayout(_ctx.Device, _inputLayout, null);
        vk.DestroySampler(_ctx.Device, _sampler, null);
    }

    // ColorGrade.vk.frag's push block (std430).
    private struct GradePush
    {
        public float RcpWidth;
        public float RcpHeight;
        public float Aspect;
        public uint Flags;
        public float Brightness;
        public float Contrast;
        public float Saturation;
        public float LutStrength;
        public float LutScale;
        public float LutOffset;
        public float Vignette;
        public float Roundness;
        public float Grain;
        public float GrainSize;
        public uint GrainSeed;
        public float Aberration;
    }
}
