using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using StbImageSharp;

namespace MainframeEngine;

/// <summary>
/// Full-screen sky backdrop rendered before all other geometry.
/// Supports procedural gradient, equirectangular panoramic, cubemap and physical (atmosphere) sky types.
/// </summary>
/// <remarks>
/// Camera data comes from the per-frame shared set 0 (<see cref="FrameContext"/>); the sky parameters are push
/// constants, and textured skies bind their image as set 1 (the physical sky its sky-view LUT). Colours are authored
/// in sRGB like every other colour in the engine; the sun (<see cref="SunColor"/> × <see cref="SunIntensity"/>) is an
/// HDR value. The same shader also renders the sky into the image-based lighting cube (<see cref="SkyRadiance"/>, ADR
/// 0150) through <see cref="DrawCapture"/>: whatever the sky's type, its lighting follows what it draws. Every input of
/// the sky shader must be in its push constants (<see cref="CaptureParams"/>): a change re-captures the lighting.
/// </remarks>
public class SkyEnvironment : IDisposable
{
    // ─── Procedural parameters ────────────────────────────────────────────────

    /// <summary>Zenith / upper sky color (procedural only).</summary>
    public Vector3 SkyColor { get; set; } = new(0.18f, 0.48f, 0.87f);
    /// <summary>Color at the horizon band (procedural only).</summary>
    public Vector3 HorizonColor { get; set; } = new(0.70f, 0.85f, 1.00f);
    /// <summary>
    /// Default <see cref="GroundColor"/> (sRGB): a muted earth tone that displays as about (95, 86, 74) at the default
    /// exposure. Calibrated for the ACES tonemap, whose toe crushes darker values: the pre-M3 default
    /// (0.15, 0.14, 0.13) displays as (15, 13, 11), an almost black void below the horizon.
    /// </summary>
    public static readonly Vector3 DefaultGroundColor = new(0.42f, 0.39f, 0.35f);

    /// <summary>Color of the ground / nadir hemisphere (procedural only).</summary>
    public Vector3 GroundColor { get; set; } = DefaultGroundColor;
    /// <summary>World-space direction toward the sun (procedural and physical).</summary>
    public Vector3 SunDirection { get; set; } = Vector3.Normalize(new(0.3f, 1f, 0.5f));
    /// <summary>Sun disk color (procedural); the sun's colour (physical), sRGB.</summary>
    public Vector3 SunColor { get; set; } = new(1.00f, 0.95f, 0.85f);
    /// <summary>Sun brightness multiplier (procedural); the sun's illuminance, a light's <c>Energy</c> (physical).</summary>
    public float SunIntensity { get; set; } = 20f;
    /// <summary>Angular radius of the sun disk in degrees. Default ≈ real sun (0.53°).</summary>
    public float SunAngularRadius { get; set; } = 0.53f;
    /// <summary>How sharply sky blends into horizon / ground. Higher = tighter band.</summary>
    public float HorizonSharpness { get; set; } = 6f;

    // ─── Physical parameters (ADR 0154) ──────────────────────────────────────

    /// <summary>
    /// The atmosphere of a <see cref="SkyEnvironmentType.Physical"/> sky. Its sun is <see cref="SunDirection"/>, with
    /// <see cref="SunColor"/> (sRGB) × <see cref="SunIntensity"/> as the sun's illuminance (a
    /// <see cref="Ecs.DirectionalLightSource"/>'s colour and energy; <see cref="SceneEnvironment"/> copies them from the world's
    /// first one).
    /// </summary>
    public PhysicalSkySettings Physical { get; set; } = new();

    // ─── Night (physical only) ────────────────────────────────────────────────

    /// <summary>The night glow's colour (sRGB): a uniform radiance added to the physical sky, lighting captures included.</summary>
    public Vector3 NightSkyColor { get; set; } = new(0.10f, 0.18f, 0.42f);
    /// <summary>The night glow's radiance; 0 (default) = off. Scaled by <see cref="NightFactor"/>.</summary>
    public float NightSkyEnergy { get; set; }
    /// <summary>The stars' brightness; 0 (default) = off. Scaled by <see cref="NightFactor"/>, never in lighting captures.</summary>
    public float StarsEnergy { get; set; }
    /// <summary>Angular radius of the moon disc in degrees (stylized: about 4.5 × the real moon's).</summary>
    public float MoonAngularRadius { get; set; } = 1.2f;
    /// <summary>World-space direction towards the moon.</summary>
    public Vector3 MoonDirection { get; set; } = Vector3.UnitY;
    /// <summary>The moon disc's colour (sRGB, already scaled by its brightness); zero (default) draws no moon.</summary>
    public Vector3 MoonColor { get; set; }
    /// <summary>Rotates the star field into the world (the sky's turn about the celestial pole).</summary>
    public Quaternion StarsRotation { get; set; } = Quaternion.Identity;
    /// <summary>How much of the night glow and stars shows: 0 by day, 1 (default) at night.</summary>
    public float NightFactor { get; set; } = 1f;

    public SkyEnvironmentType Type { get; }

    // ─── Push constants (must match SkyParams in the sky fragment shaders, 128 bytes) ───

    [StructLayout(LayoutKind.Sequential)]
    internal struct SkyParams
    {
        public Vector4 SkyColor;
        public Vector4 HorizonColor;
        public Vector4 GroundColor;
        public Vector4 SunDirection;      // xyz = direction toward the sun
        public Vector4 SunColorIntensity; // rgb = colour, a = intensity
        public Vector4 Sun;               // x = cos(angular radius), y = horizon sharpness, z = 1 capture (no sun disk), w = ray scale (CustomFov; 0 = 1)
        public Vector4 Night;             // physical: rgb = linear night glow, a = stars energy (both × NightFactor)
        public Vector4 Moon;              // physical: xyz = direction towards the moon, w = cos(moon angular radius)
    }

    // ─── Vulkan state ─────────────────────────────────────────────────────────

    private readonly IVulkanContext? _ctx;
    private Pipeline _pipeline;
    private Pipeline _capturePipeline;         // SkyRadiance's pass (colour only, RGBA16F)
    private RenderPass _captureRenderPass;
    private PipelineLayout _pipelineLayout;
    private DescriptorSetLayout _texSetLayout; // Panoramic / Cubemap / Physical only
    private DescriptorPool _descPool;
    private DescriptorSet _texSet;             // static: shared by every frame slot
    private GpuTexture? _texture;

    /// <summary>The format of the panorama or cubemap image (null for skies without one): RGBA16F for an <c>.hdr</c> panorama.</summary>
    internal Format? TextureFormat => _texture?.Image.Format;
    private PhysicalSkyLuts? _luts;            // Physical only
    private bool _disposed;

    // Set 1 binding 0: the image (Panoramic, Cubemap) or the sky-view LUT (Physical).
    private bool HasTexture => Type is SkyEnvironmentType.Panoramic or SkyEnvironmentType.Cubemap or SkyEnvironmentType.Physical;

    // ─── Constructor ──────────────────────────────────────────────────────────

    protected SkyEnvironment(
        IRenderer renderer,
        SkyEnvironmentType type,
        string? panoramicPath = null,
        string[]? cubeFacePaths = null)
    {
        Type = type;

        if (renderer is not IVulkanContext ctx) return;
        _ctx = ctx;

        switch (type)
        {
            case SkyEnvironmentType.Panoramic when panoramicPath is not null:
                _texture = HdrImage.IsHdr(panoramicPath) ? LoadHdr(ctx, panoramicPath)
                    : GpuTexture.Load(ctx, panoramicPath, TextureColorSpace.Srgb, TextureSampling.LinearClamp);
                break;
            case SkyEnvironmentType.Cubemap when cubeFacePaths is not null:
                _texture = LoadCubemap(ctx, cubeFacePaths);
                break;
            case SkyEnvironmentType.Panoramic or SkyEnvironmentType.Cubemap:
                throw new ArgumentException($"A {type} sky needs its image path(s).");
            case SkyEnvironmentType.Physical:
                _luts = new PhysicalSkyLuts(ctx);
                break;
        }

        CreatePipeline(ctx);
    }

    // ─── Public draw methods ──────────────────────────────────────────────────

    /// <summary>
    /// Records the sky's offscreen work: for a <see cref="SkyEnvironmentType.Physical"/> sky, the atmosphere LUTs that
    /// its parameters or the sun's elevation invalidated (nothing when unchanged). Call once per frame with no render
    /// pass active, before <see cref="Draw"/> (the render server does, at the start of its offscreen work); the other
    /// sky types have nothing to do.
    /// </summary>
    public void Prepare(CommandBuffer cb)
    {
        if (_luts is null || _ctx is null || !_ctx.FrameStarted) return;
        var physical = Physical;
        var atmosphere = physical.ToAtmosphere();
        _luts.Update(cb, atmosphere, ViewRadius(atmosphere, physical), SafeNormalize(SunDirection).Y);
    }

    /// <summary>
    /// Records sky draw commands into the current command buffer.
    /// Call this <em>first</em> in OnRender, before any other geometry. A physical sky draws nothing until
    /// <see cref="Prepare"/> has rendered its LUTs.
    /// </summary>
    public void Draw(ICamera camera)
    {
        ArgumentNullException.ThrowIfNull(camera);
        if (_ctx is null || !_ctx.FrameStarted || !CanDraw) return;

        var vk = _ctx.Vk;
        var cb = _ctx.CurrentCommandBuffer;
        var frame = _ctx.Frame;
        frame.EnsureCamera(camera.ViewMatrix, camera.ProjectionMatrix, camera.Position);

        PipelineBuilder.SetViewport(vk, cb, frame.Extent, flipY: true); // same Y-flip as the scene; the current view's size
        vk.CmdBindPipeline(cb, PipelineBindPoint.Graphics, _pipeline);
        frame.Bind(cb, _pipelineLayout);
        BindResources(cb, _pipelineLayout, RayScale(CustomFov, camera.ProjectionMatrix));

        // Three vertices expand into the fullscreen triangle in the vertex shader.
        vk.CmdDraw(cb, 3, 1, 0, 0);
    }

    /// <summary>
    /// Field of view the sky is drawn with in views, degrees (Godot's <c>Environment.sky_custom_fov</c>); 0 (default)
    /// uses the camera's. A narrow camera (fov 20) with 60 here shows the slice of panorama a fov-60 camera would.
    /// Only the view draw changes: the image-based lighting capture is unaffected.
    /// </summary>
    public float CustomFov { get; set; }

    /// <summary>
    /// The NDC scale that turns <paramref name="projection"/>'s view rays into those of a <paramref name="customFov"/>
    /// lens (vertical fov, degrees; the aspect stays the camera's): 1 for 0 or an orthographic projection.
    /// </summary>
    internal static float RayScale(float customFov, in Matrix4x4 projection)
    {
        if (customFov <= 0f || projection.M34 == 0f || projection.M22 == 0f)
            return 1f;
        var cameraTanHalf = 1f / MathF.Abs(projection.M22);
        return MathF.Tan(float.DegreesToRadians(Math.Clamp(customFov, 1f, 179f)) * 0.5f) / cameraTanHalf;
    }

    // ─── Drawing the sky into another pass (sky captures) ─────────────────────

    /// <summary>This sky type's fragment shader (its vertex shader is <c>Shaders/Sky/Sky.vk.vert.spv</c>).</summary>
    internal string FragmentShaderPath => FragmentShader(Type);

    /// <summary>
    /// Set 1 of the sky's pipeline layout (after the frame's set 0, with the frame's push range), or a null handle when
    /// the type binds nothing. A pipeline that draws this sky into another pass builds its layout with it.
    /// </summary>
    internal DescriptorSetLayout ResourceSetLayout => _texSetLayout;

    /// <summary>False while a physical sky's LUTs have not been rendered yet (<see cref="Prepare"/>).</summary>
    internal bool CanDraw => _luts is null || _luts.Ready;

    /// <summary>The physical sky's LUTs (tests); null for the other types.</summary>
    internal PhysicalSkyLuts? Luts => _luts;

    /// <summary>
    /// Binds set 1 (when the type has one) and pushes <c>SkyParams</c> for a pipeline whose layout is set 0 (frame) +
    /// <see cref="ResourceSetLayout"/> with the frame's push range. The caller binds the pipeline and set 0 (per view or
    /// cube face), sets the viewport and draws three vertices; nothing here depends on the target's size.
    /// </summary>
    internal unsafe void BindResources(CommandBuffer cb, PipelineLayout layout, float rayScale = 1f)
    {
        var vk = _ctx!.Vk;
        if (HasTexture)
        {
            var set = _texSet;
            vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Graphics, layout, 1, 1, &set, 0, null);
        }

        var push = CaptureParams;
        push.Sun.Z = 0f; // the sun disk is drawn in views, not in captures
        push.Sun.W = rayScale;
        vk.CmdPushConstants(cb, layout, FrameContext.PushConstantStages, 0, (uint)sizeof(SkyParams), &push);
    }

    /// <summary>
    /// The sky shader's push constants for the image-based lighting capture (<c>Sun.Z</c> = 1: no sun disk; the
    /// directional light lights with the sun). <see cref="SkyRadiance"/> re-captures when they change.
    /// </summary>
    internal SkyParams CaptureParams
    {
        get
        {
            var push = Type == SkyEnvironmentType.Physical ? PhysicalParams() : new SkyParams
            {
                SkyColor = new Vector4(SkyColor, 1f),
                HorizonColor = new Vector4(HorizonColor, 1f),
                GroundColor = new Vector4(GroundColor, 1f),
                SunDirection = new Vector4(Vector3.Normalize(SunDirection), 0f),
                SunColorIntensity = new Vector4(SunColor, SunIntensity),
                Sun = new Vector4(MathF.Cos(float.DegreesToRadians(SunAngularRadius)), HorizonSharpness, 0f, 0f),
            };
            push.Sun.Z = 1f;
            return push;
        }
    }

    /// <summary>
    /// The physical sun's illuminance in the engine's units: its linear colour × <see cref="SunIntensity"/> ×
    /// <see cref="PhysicalSkySettings.EnergyMultiplier"/>. The sky is the sky-view LUT (per unit illuminance) × π × this.
    /// </summary>
    internal Vector3 PhysicalSunIlluminance => ColorSpace.SrgbToLinear(SunColor) * (SunIntensity * Physical.EnergyMultiplier);

    // SkyParams for Sky.Physical.vk.frag (the field meanings are listed there).
    private SkyParams PhysicalParams()
    {
        var physical = Physical;
        var atmosphere = physical.ToAtmosphere();
        var sun = SafeNormalize(SunDirection);
        var illuminance = PhysicalSunIlluminance;
        var transmittance = AtmosphereModel.SunTransmittance(atmosphere, physical.AltitudeMeters, sun);
        var radius = float.DegreesToRadians(SunAngularRadius * MathF.Max(physical.SunDiskScale, 0f));
        var stars = StarsRotation;
        var night = Math.Clamp(NightFactor, 0f, 1f);
        var moon = MoonColor.X > 0f || MoonColor.Y > 0f || MoonColor.Z > 0f; // no colour, no moon disc
        return new SkyParams
        {
            SkyColor = new Vector4(ViewRadius(atmosphere, physical), atmosphere.BottomRadius, atmosphere.TopRadius, stars.X),
            HorizonColor = new Vector4(illuminance * AtmosphereModel.RadianceScale, stars.Y),
            GroundColor = moon ? new Vector4(ColorSpace.SrgbToLinear(MoonColor), 1f) : Vector4.Zero,
            SunDirection = new Vector4(sun, stars.Z),
            SunColorIntensity = new Vector4(illuminance * transmittance * AtmosphereModel.SunDiscRadiance, 1f),
            Sun = new Vector4(MathF.Cos(radius), stars.W, 0f, 0f),
            Night = new Vector4(ColorSpace.SrgbToLinear(NightSkyColor) * (NightSkyEnergy * night), StarsEnergy * night),
            Moon = moon ? new Vector4(SafeNormalize(MoonDirection), MathF.Cos(float.DegreesToRadians(MoonAngularRadius))) : Vector4.Zero,
        };
    }

    private static float ViewRadius(in AtmosphereParameters atmosphere, in PhysicalSkySettings physical) =>
        AtmosphereModel.ViewRadius(atmosphere, physical.AltitudeMeters);

    private static Vector3 SafeNormalize(Vector3 v) => v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : Vector3.UnitY;

    /// <summary>
    /// Records the sky into one cube face for <see cref="SkyRadiance"/>: inside <paramref name="renderPass"/> (one
    /// <c>R16G16B16A16_SFLOAT</c> colour attachment), with <paramref name="frameSet"/> as set 0 (a 90° camera per face).
    /// </summary>
    internal unsafe void DrawCapture(CommandBuffer cb, RenderPass renderPass, DescriptorSet frameSet, Extent2D extent, in SkyParams push)
    {
        if (_ctx is null || !CanDraw) return;
        var vk = _ctx.Vk;
        if (_capturePipeline.Handle == 0 || _captureRenderPass.Handle != renderPass.Handle)
        {
            if (_capturePipeline.Handle != 0)
                _ctx.Deletions.Enqueue(GpuDeletion.Of(_capturePipeline));
            _capturePipeline = PipelineBuilder.Create(_ctx, new PipelineState(), _pipelineLayout, renderPass,
                "Shaders/Sky/Sky.vk.vert.spv", FragmentShader(Type), [], [], "sky capture");
            _captureRenderPass = renderPass;
        }

        PipelineBuilder.SetViewport(vk, cb, extent, flipY: true);
        vk.CmdBindPipeline(cb, PipelineBindPoint.Graphics, _capturePipeline);
        var sets = stackalloc DescriptorSet[2];
        sets[0] = frameSet;
        sets[1] = _texSet;
        vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Graphics, _pipelineLayout, 0, HasTexture ? 2u : 1u, sets, 0, null);
        fixed (SkyParams* p = &push)
            vk.CmdPushConstants(cb, _pipelineLayout, FrameContext.PushConstantStages, 0, (uint)sizeof(SkyParams), p);
        vk.CmdDraw(cb, 3, 1, 0, 0);
    }

    // ─── Dispose ──────────────────────────────────────────────────────────────

    /// <summary>Releases the GPU objects through the deletion queue (safe while frames are in flight).</summary>
    public void Dispose()
    {
        if (_ctx is null || _disposed) return;
        _disposed = true;
        var deletions = _ctx.Deletions;
        deletions.Enqueue(GpuDeletion.Of(_pipeline));
        if (_capturePipeline.Handle != 0)
            deletions.Enqueue(GpuDeletion.Of(_capturePipeline));
        deletions.Enqueue(GpuDeletion.Of(_pipelineLayout));
        deletions.Enqueue(GpuDeletion.Of(_descPool));
        deletions.Enqueue(GpuDeletion.Of(_texSetLayout));
        _texture?.Dispose();
        _luts?.Dispose();
    }

    // ─── Image loading ────────────────────────────────────────────────────────

    // G6.2: a Radiance .hdr panorama as linear half floats (values above 1 light and reflect as bright as they are).
    private static GpuTexture LoadHdr(IVulkanContext ctx, string path)
    {
        var (texels, width, height) = HdrImage.DecodeHalf(ContentFiles.ReadAllBytes(ContentPaths.Resolve(path)));
        return GpuTexture.Create2DTexels(ctx, (uint)width, (uint)height, Format.R16G16B16A16Sfloat, texels,
            TextureSampling.LinearClamp);
    }

    private static GpuTexture LoadCubemap(IVulkanContext ctx, string[] facePaths)
    {
        if (facePaths.Length != 6)
            throw new ArgumentException("Cubemap requires exactly 6 face paths (+X, -X, +Y, -Y, +Z, -Z).", nameof(facePaths));

        byte[]? pixels = null;
        var size = 0;
        for (var i = 0; i < 6; i++)
        {
            var face = ImageResult.FromMemory(ContentFiles.ReadAllBytes(ContentPaths.Resolve(facePaths[i])), ColorComponents.RedGreenBlueAlpha)
                       ?? throw new InvalidDataException($"Could not decode cubemap face '{facePaths[i]}'.");
            if (face.Width != face.Height || (pixels is not null && face.Width != size))
                throw new InvalidDataException($"Cubemap faces must be square and the same size ('{facePaths[i]}' is {face.Width}x{face.Height}).");
            size = face.Width;
            pixels ??= new byte[size * size * 4 * 6];
            face.Data.CopyTo(pixels, i * size * size * 4);
        }

        return GpuTexture.CreateCube(ctx, (uint)size, pixels, TextureColorSpace.Srgb, TextureSampling.LinearClamp);
    }

    // ─── Pipeline creation ────────────────────────────────────────────────────

    private unsafe void CreatePipeline(IVulkanContext ctx)
    {
        if (HasTexture)
        {
            _texSetLayout = PipelineBuilder.CreateSetLayout(ctx,
                [new DescriptorSetLayoutBinding { Binding = 0, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit }],
                "sky texture");
            _descPool = PipelineBuilder.CreatePool(ctx, 1,
                [new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = 1 }], "sky texture");
            _texSet = PipelineBuilder.AllocateSet(ctx, _descPool, _texSetLayout, "sky texture");
            PipelineBuilder.WriteImage(ctx, _texSet, 0, _luts?.SkyViewDescriptor ?? _texture!.Descriptor);
            _pipelineLayout = ctx.Frame.CreatePipelineLayout(null, [_texSetLayout], "sky");
        }
        else
        {
            _pipelineLayout = ctx.Frame.CreatePipelineLayout(null, [], "sky");
        }

        // No vertex input (fullscreen triangle), no culling, no depth test or write: drawn first, behind everything.
        _pipeline = PipelineBuilder.Create(ctx, new PipelineState(), _pipelineLayout, ctx.RenderPass,
            "Shaders/Sky/Sky.vk.vert.spv", FragmentShader(Type), [], [], "sky");
    }

    private static string FragmentShader(SkyEnvironmentType type) => type switch
    {
        SkyEnvironmentType.Procedural => "Shaders/Sky/Sky.Procedural.vk.frag.spv",
        SkyEnvironmentType.Panoramic => "Shaders/Sky/Sky.Panoramic.vk.frag.spv",
        SkyEnvironmentType.Cubemap => "Shaders/Sky/Sky.Cubemap.vk.frag.spv",
        SkyEnvironmentType.Physical => "Shaders/Sky/Sky.Physical.vk.frag.spv",
        _ => throw new InvalidOperationException($"Unknown sky type {type}."),
    };
}
