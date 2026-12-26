using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;

namespace MainframeEngine;

/// <summary>std140 camera block at set 0, binding 0 (<c>include/frame.slang</c>, 1264 bytes).</summary>
/// <remarks>
/// With a projection jitter (TAA, ADR 0163) <see cref="Projection"/>, <see cref="ViewProjection"/> and
/// <see cref="InverseProjection"/> are the jittered matrices the view rasterises with; <see cref="PreviousViewProjection"/>
/// is last frame's <b>unjittered</b> one, and <see cref="Jitter"/> holds both frames' offsets, so a shader recovers the
/// unjittered clip position as <c>clip.xy − jitter.xy · clip.w</c> (<c>unjitterClip</c> in <c>frame.slang</c>).
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public struct FrameData
{
    public Matrix4x4 View;
    public Matrix4x4 Projection;
    public Matrix4x4 ViewProjection;
    public Matrix4x4 InverseProjection;

    /// <summary>Inverse of the view matrix without its translation (camera-relative rays: the sky).</summary>
    public Matrix4x4 InverseViewRotation;

    /// <summary>xyz = camera world position, w = unused.</summary>
    public Vector4 CameraPosition;

    /// <summary>Render-target width, height, 1/width, 1/height in pixels.</summary>
    public Vector4 Viewport;

    /// <summary>x = near plane, y = far plane (recovered from the projection), z = time in seconds, w = exposure.</summary>
    public Vector4 Clip;

    /// <summary>xyz = world direction the wind blows towards (normalized), w = strength (see <see cref="FrameEnvironment"/>).</summary>
    public Vector4 Wind;

    /// <summary>x = frequency (Hz), y = turbulence, z = noise scale (m).</summary>
    public Vector4 WindParams;

    /// <summary>rgb = linear fog light colour, a = 1 when fog is enabled.</summary>
    public Vector4 FogColor;

    /// <summary>x = density, y = fog base height, z = height density, w = sun scatter.</summary>
    public Vector4 FogParams;

    /// <summary>Last frame's unjittered view-projection (ADR 0163: motion vectors); this frame's when there is no history.</summary>
    public Matrix4x4 PreviousViewProjection;

    /// <summary>xy = this frame's projection jitter, zw = last frame's, in NDC (+Y up); zero without TAA.</summary>
    public Vector4 Jitter;

    /// <summary>
    /// x = last frame's time in seconds (<see cref="Clip"/>.z a frame ago), y = 1 when the previous-frame fields hold last
    /// frame's values (0: first frame of the view, they repeat this frame's), z = the jitter sample index, w = unused.
    /// </summary>
    public Vector4 Temporal;

    /// <summary>Last frame's <see cref="Wind"/> (foliage motion vectors evaluate the wind at both times).</summary>
    public Vector4 PreviousWind;

    /// <summary>Last frame's <see cref="WindParams"/>.</summary>
    public Vector4 PreviousWindParams;

    /// <summary>
    /// How the lit shaders apply the screen-space ambient occlusion at set 0 binding 5 (ADR 0165): x =
    /// <see cref="PostProcessSettings.SsaoLightAffect"/>, y = <see cref="PostProcessSettings.SsaoAoChannelAffect"/>, z = 1
    /// while an SSAO image is bound, w unused. Zero without SSAO (and in offscreen views), which with the white image makes
    /// <c>ambient_occlusion.slang</c>'s terms exactly 1. Set by <see cref="FrameContext.SetAmbientOcclusion"/>.
    /// </summary>
    public Vector4 AmbientOcclusion;

    /// <summary>
    /// The light probe volume bound at set 0 binding 6 (ADR 0170): xyz = probe (0, 0, 0)'s position (terrain-following:
    /// y unused), w = 1 + the sky occlusion strength (<see cref="Ecs.LightProbes.SkyOcclusion"/>) while one is bound. All five
    /// probe vectors are zero without a volume (<see cref="ProbeVolumeBinding"/>).
    /// </summary>
    public Vector4 ProbeOrigin;

    /// <summary>xyz = 1 / probe spacing (1/m), w = layout (0 box, 1 terrain-following).</summary>
    public Vector4 ProbeSpacing;

    /// <summary>Probes along x, y (layers) and z; w = the bounce energy.</summary>
    public Vector4 ProbeCounts;

    /// <summary>Terrain-following: the heights above the ground of layers 0–3 (m).</summary>
    public Vector4 ProbeLayers0;

    /// <summary>Layers 4–7.</summary>
    public Vector4 ProbeLayers1;

    /// <summary>xyz = the volume's <see cref="Ecs.LightProbes.OcclusionTint"/> (linear), w = how many cascades follow the first.</summary>
    public Vector4 ProbeTint;

    /// <summary>The cascades of the voxel GI after the first (ADR 0448): xyz = probe (0, 0, 0)'s position, w = 1 / probe spacing (1/m).</summary>
    public Vector4 ProbeCascade1;

    /// <inheritdoc cref="ProbeCascade1"/>
    public Vector4 ProbeCascade2;

    /// <summary>
    /// ADR 0174: the material textures' LOD bias, log2 of the render scale (<see cref="RenderScaling.MipBias"/>; −0.42 at
    /// 0.75, 0 at native and in every view but an upscaled main view), so textures keep the output resolution's sharpness.
    /// </summary>
    public float MipBias;

    /// <summary>exp2(<see cref="MipBias"/>): the factor the material shaders apply to their UV gradients (<c>SampleGrad</c>).</summary>
    public float MipScale;

    /// <summary>
    /// <see cref="SceneEnvironment.FogAerialPerspective"/>: 0 = the fog's own colour, 1 = the sky's radiance in the view
    /// direction (<c>fogLight</c> in <c>fog.slang</c>).
    /// </summary>
    public float FogAerial;

    /// <summary>
    /// The volumetric fog's start height (#310, <see cref="FrameEnvironment.FogStartHeight"/>): the analytic fog leaves
    /// out the march's stretch from where each ray drops below it. <see cref="float.MaxValue"/> without one.
    /// </summary>
    public float FogStartHeight;

    /// <summary>
    /// The world's terrain macro texture at set 0 binding 7 (ADR 0175, <see cref="TerrainGround.MacroTexture"/>): xy = the
    /// world XZ of its corner, zw = 1 / its world size. Zero without one (<see cref="TerrainMacroBinding"/>).
    /// </summary>
    public Vector4 TerrainMacroRect;

    /// <summary>x = the height of code 0 (m), y = metres per height code step, z = texels per side, w = 1 while bound.</summary>
    public Vector4 TerrainMacroHeight;

    /// <summary>
    /// The cloud layer (ADR 0297, <c>include/clouds.slang</c>): x = base height (world Y, m), y = thickness (m), z =
    /// coverage, w = density (extinction per metre). The six cloud rows are <see cref="FrameEnvironment.Clouds"/>, zero
    /// without clouds.
    /// </summary>
    public Vector4 CloudLayer;

    /// <summary>xy = the drift offset (m, wrapped to the field's period), z = 1 / scale (1/m), w = shadow strength.</summary>
    public Vector4 CloudField;

    /// <summary>rgb = the sun's illuminance at the clouds (linear), w = 1 when the Volumetric tier draws them (the sky skips its layer).</summary>
    public Vector4 CloudSun;

    /// <summary>xyz = world direction towards the sun.</summary>
    public Vector4 CloudSunDirection;

    /// <summary>rgb = the moon's illuminance at the clouds (linear).</summary>
    public Vector4 CloudMoon;

    /// <summary>xyz = world direction towards the moon.</summary>
    public Vector4 CloudMoonDirection;

    /// <summary>
    /// Opaque screen-space reflections at set 0 binding 10 (ADR 0299, <c>include/ssr.slang</c>): x = the trace's iteration
    /// budget, y = its thickness (m), z = the distance cap (m, 0 = the screen edge), w = the chain's levels while it holds
    /// a valid history (0: off, the shaders keep the sky's or the probes' reflection). Set by
    /// <see cref="FrameContext.SetScreenReflections"/>.
    /// </summary>
    public Vector4 ScreenReflections;

    /// <summary>x = the roughness the reflections start fading out at, y = the roughness they are gone at; zw unused.</summary>
    public Vector4 ScreenReflectionsFade;

    /// <summary>
    /// The world's reflection probes (ADR 0307, <c>reflectionProbe</c> in <c>environment.slang</c>): x = the probes in
    /// <see cref="ReflectionProbes"/>, y = the mask of box-projected ones (bit i: probe i); zw unused. Zero without probes
    /// and in a probe's own capture. Set from <see cref="FrameContext.ReflectionProbes"/>.
    /// </summary>
    public Vector4 ReflectionProbeInfo;

    /// <summary>Three rows per probe, smaller boxes first (<see cref="ReflectionProbeRows"/>).</summary>
    public ReflectionProbeRows ReflectionProbes;

    /// <summary>
    /// xyz = the place every position a shader gets is relative to (<see cref="FrameContext.Origin"/>,
    /// docs/rendering/render-origin.md), for the patterns that are fixed to the world; w unused.
    /// </summary>
    public Vector4 RenderOrigin;

    /// <summary>Bytes in the std140 block.</summary>
    public const int Size = 6 * 64 + 33 * 16 + ReflectionProbeRows.Size;

    /// <summary>Fills the block from a camera's matrices.</summary>
    public static FrameData From(in Matrix4x4 view, in Matrix4x4 projection, Vector3 cameraPosition, Extent2D extent,
        float time, float exposure) => From(view, projection, cameraPosition, extent, time, exposure, default);

    /// <summary>Fills the block from a camera's matrices and the world's wind and fog (no motion: the previous frame is this one).</summary>
    public static FrameData From(in Matrix4x4 view, in Matrix4x4 projection, Vector3 cameraPosition, Extent2D extent,
        float time, float exposure, in FrameEnvironment environment) =>
        From(view, projection, cameraPosition, extent, time, exposure, environment,
            FrameTemporal.Still(view * projection, time, environment));

    /// <summary>
    /// Fills the block from a camera's matrices, the world's wind and fog and the view's temporal data (ADR 0163). The
    /// projection is jittered by <paramref name="temporal"/>'s <see cref="FrameTemporal.Jitter"/>
    /// (<see cref="TemporalJitter.Apply"/>); everything else about it is unchanged.
    /// </summary>
    public static FrameData From(in Matrix4x4 view, in Matrix4x4 projection, Vector3 cameraPosition, Extent2D extent,
        float time, float exposure, in FrameEnvironment environment, in FrameTemporal temporal)
    {
        var jittered = TemporalJitter.Apply(projection, temporal.Jitter);
        Matrix4x4.Invert(jittered, out var invProj);
        var viewRotation = view;
        viewRotation.M41 = viewRotation.M42 = viewRotation.M43 = 0f;
        Matrix4x4.Invert(viewRotation, out var invViewRotation);
        var (near, far) = ClipPlanes(projection);
        float w = Math.Max(1u, extent.Width), h = Math.Max(1u, extent.Height);
        return new FrameData
        {
            View = view,
            Projection = jittered,
            ViewProjection = view * jittered,
            InverseProjection = invProj,
            InverseViewRotation = invViewRotation,
            CameraPosition = new Vector4(cameraPosition, 0f),
            Viewport = new Vector4(w, h, 1f / w, 1f / h),
            Clip = new Vector4(near, far, time, exposure),
            Wind = environment.Wind,
            WindParams = environment.WindParams,
            FogColor = environment.FogColor,
            FogParams = environment.FogParams,
            FogAerial = environment.FogAerial,
            FogStartHeight = environment.FogStartHeight,
            PreviousViewProjection = temporal.PreviousViewProjection,
            Jitter = new Vector4(temporal.Jitter, temporal.PreviousJitter.X, temporal.PreviousJitter.Y),
            Temporal = new Vector4(temporal.PreviousTime, temporal.HistoryValid ? 1f : 0f, temporal.JitterIndex, 0f),
            PreviousWind = temporal.PreviousEnvironment.Wind,
            PreviousWindParams = temporal.PreviousEnvironment.WindParams,
            MipScale = 1f,
            CloudLayer = environment.Clouds.Layer,
            CloudField = environment.Clouds.Field,
            CloudSun = environment.Clouds.Sun,
            CloudSunDirection = environment.Clouds.SunDirection,
            CloudMoon = environment.Clouds.Moon,
            CloudMoonDirection = environment.Clouds.MoonDirection,
        };
    }

    /// <summary>
    /// Near and far planes of a main-view projection with reversed depth (<see cref="DepthConvention.Reverse"/>, ADR
    /// 0288): perspective (<c>M34 = −1</c>: <c>M33 = n/(f−n)</c>, <c>M43 = n·f/(f−n)</c>) or orthographic
    /// (<c>M33 = 1/(f−n)</c>, <c>M43 = f/(f−n)</c>).
    /// </summary>
    public static (float Near, float Far) ClipPlanes(in Matrix4x4 projection)
    {
        if (projection.M34 != 0f)
        {
            var near = projection.M43 / (projection.M33 + 1f);
            var far = projection.M43 / projection.M33;
            return (near, far);
        }

        if (projection.M33 == 0f)
            return (0f, 1f);
        var f = projection.M43 / projection.M33;
        return (f - 1f / projection.M33, f);
    }
}

/// <summary>
/// <see cref="FrameData.ReflectionProbes"/>: probe i is rows 3i (xyz = box min, w = its cube in the radiance array),
/// 3i + 1 (xyz = box max, w = blend distance) and 3i + 2 (xyz = capture position, w = intensity); <c>frame.slang</c>'s
/// <c>reflectionProbes</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Size = Size)]
public struct ReflectionProbeRows
{
    /// <summary>Rows per probe.</summary>
    public const int RowsPerProbe = 3;

    /// <summary>Rows in the block.</summary>
    public const int Rows = RowsPerProbe * ShaderLimits.MaxReflectionProbes;

    /// <summary>Bytes in the block.</summary>
    public const int Size = Rows * 16;

    private Vector4 _first;

    /// <summary>The rows.</summary>
    [System.Diagnostics.CodeAnalysis.UnscopedRef]
    public Span<Vector4> AsSpan() => MemoryMarshal.CreateSpan(ref _first, Rows);
}

/// <summary>
/// The wind, fog and cloud parts of <see cref="FrameData"/>, packed for the shaders (see <c>include/frame.slang</c>).
/// Default: no wind, no fog, no clouds. <c>FogStartHeight</c> is the volumetric fog's start height while the view runs it
/// (#310, <see cref="SceneEnvironment.VolumetricFogStartHeight"/>), <see cref="float.MaxValue"/> otherwise.
/// </summary>
public readonly record struct FrameEnvironment(Vector4 Wind, Vector4 WindParams, Vector4 FogColor, Vector4 FogParams,
    float FogAerial = 0f, CloudFrameData Clouds = default, float FogStartHeight = float.MaxValue);

/// <summary>
/// The temporal part of <see cref="FrameData"/> (ADR 0163): last frame's unjittered view-projection, time and wind, and
/// both frames' projection jitter (NDC). <see cref="FrameContext"/> keeps it per view (<see cref="ViewHistory"/>).
/// </summary>
public readonly record struct FrameTemporal(
    Matrix4x4 PreviousViewProjection,
    Vector2 Jitter,
    Vector2 PreviousJitter,
    float PreviousTime,
    bool HistoryValid,
    int JitterIndex,
    FrameEnvironment PreviousEnvironment)
{
    /// <summary>No history: the previous frame is this one, no jitter.</summary>
    public static FrameTemporal Still(in Matrix4x4 viewProjection, float time, in FrameEnvironment environment) =>
        new(viewProjection, Vector2.Zero, Vector2.Zero, time, false, 0, environment);
}

/// <summary>
/// One view's camera history across frames (ADR 0163): what <see cref="FrameContext"/> wrote for it this frame and last
/// frame. <see cref="Record"/> is called on every camera write; the first write of a frame moves "current" to "previous"
/// when it came from the frame before, so writing a view twice in a frame (the picking pass, then the main pass) keeps
/// last frame's values. A view not written the frame before has no history: "previous" follows "current" (no motion).
/// </summary>
internal struct ViewHistory
{
    /// <summary>The frame the current values were written in (0: never).</summary>
    public ulong Frame;

    public Matrix4x4 ViewProjection;
    public Vector2 Jitter;
    public float Time;
    public FrameEnvironment Environment;

    /// <summary>The render origin <see cref="ViewProjection"/> is relative to.</summary>
    public Vector3 Origin;

    /// <summary>Last frame's, for positions relative to this frame's <see cref="Origin"/>.</summary>
    public Matrix4x4 PreviousViewProjection;
    public Vector2 PreviousJitter;
    public float PreviousTime;
    public FrameEnvironment PreviousEnvironment;

    /// <summary>True when the previous values are last frame's (false on the view's first frame or after a gap).</summary>
    public bool HistoryValid;

    /// <summary>Records this frame's unjittered <paramref name="viewProjection"/>, jitter, time and wind for frame <paramref name="frame"/>.</summary>
    public void Record(ulong frame, in Matrix4x4 viewProjection, Vector2 jitter, float time, in FrameEnvironment environment, Vector3 origin = default)
    {
        if (Frame != frame)
        {
            HistoryValid = Frame != 0 && Frame + 1 == frame;
            if (HistoryValid)
            {
                PreviousViewProjection = RenderOrigin.Rebase(ViewProjection, Origin, origin);
                PreviousJitter = Jitter;
                PreviousTime = Time;
                PreviousEnvironment = Environment;
            }

            Frame = frame;
        }

        ViewProjection = viewProjection;
        Origin = origin;
        Jitter = jitter;
        Time = time;
        Environment = environment;
        if (HistoryValid)
            return;
        PreviousViewProjection = viewProjection;
        PreviousJitter = jitter;
        PreviousTime = time;
        PreviousEnvironment = environment;
    }

    /// <summary>Forgets the history: the next frame has no motion (camera cuts, resizes).</summary>
    public void Reset() => this = default;

    /// <summary>The temporal block for this frame (jitter sample <paramref name="jitterIndex"/>).</summary>
    public readonly FrameTemporal ToTemporal(int jitterIndex) =>
        new(PreviousViewProjection, Jitter, PreviousJitter, PreviousTime, HistoryValid, jitterIndex, PreviousEnvironment);
}

/// <summary>
/// The per-frame shared descriptor set 0: camera (<see cref="FrameData"/>, binding 0) and lights (the
/// <see cref="LightEnvironment"/> UBO, binding 1), written once per frame and view into the frame slot's buffer and
/// bound by every scene pipeline — instead of each object writing and binding its own copies — and the sky's
/// image-based lighting (ADR 0150, <c>include/environment.slang</c>): binding 2 the prefiltered radiance cube, binding 3
/// the irradiance cube (the view's world's <see cref="SkyRadiance"/>, or a black 1×1 cube) and binding 4 the
/// <see cref="BrdfLut"/>; binding 5 the screen-space occlusion of the main view (ADR 0163, 0170:
/// <c>include/ambient_occlusion.slang</c>: AO, the contact shadow, GTAO's bent normal; <see cref="SetAmbientOcclusion"/>,
/// else a white 1×1 image); binding 6 the view's world's light probe volume (ADR 0170, <c>include/probes.slang</c>:
/// <see cref="Probes"/>, else a 1×1×1 zero volume); binding 11 the view's clustered lights (ADR 0306,
/// <c>include/light_clusters.slang</c>: a storage buffer <see cref="LightClusters"/> fills, else a zero header). Set 1 is the shadow
/// set (<see cref="ShadowSystem"/> or the renderer's fallback); per-material data is set 2 and per-instance data
/// comes from the instance buffer (or push constants).
/// </summary>
/// <remarks>
/// <para><b>Views.</b> A frame can render several views (the main viewport, offscreen <see cref="SubViewport"/>s,
/// the object-ID pass): each has its own camera, lights and target extent. <see cref="CurrentView"/> (0 = the main
/// view, sized to the swapchain) selects which copy <see cref="Begin"/>, the <c>Ensure*</c> methods,
/// <see cref="Bind"/> and <see cref="Extent"/> refer to; the render server switches it around offscreen views
/// with <see cref="SetView"/>.</para>
/// <para>Call <see cref="Begin"/> once per frame (and view) before drawing. Renderer-owned drawers (sky, grid,
/// Spine) also call the <c>Ensure*</c> methods with the camera they were given, which write the data only if
/// nothing has this frame, so games that never call <see cref="Begin"/> keep working.</para>
/// <para>Pipelines built with <see cref="CreatePipelineLayout"/> share set 0 (and set 1 when they take the shadow
/// set) and the <see cref="PushConstantSize"/>-byte push range, so their layouts are compatible: set 0 bound once
/// stays bound across pipeline switches.</para>
/// </remarks>
public sealed unsafe class FrameContext : IDisposable
{
    public const uint FrameSetIndex = 0;
    public const uint ShadowSetIndex = 1;

    /// <summary>The push-constant range every scene pipeline declares (vertex + fragment), the spec minimum.</summary>
    public const uint PushConstantSize = 128;
    public const ShaderStageFlags PushConstantStages = ShaderStageFlags.VertexBit | ShaderStageFlags.FragmentBit;

    /// <summary>Views a frame can render (main view + offscreen views).</summary>
    public const int MaxViews = 8;

    private const int Slots = IVulkanContext.MaxFramesInFlight;

    private readonly IVulkanContext _ctx;
    private readonly ulong _lightsOffset;
    private readonly ulong _viewStride;
    private readonly GpuBuffer[] _buffers = new GpuBuffer[Slots];
    private readonly DescriptorSet[] _sets = new DescriptorSet[Slots * MaxViews];
    private readonly DescriptorSet[] _leanSets = new DescriptorSet[Slots * MaxViews]; // the lean variant: without bindings 7 and 10
    private readonly DescriptorPool _pool;
    private readonly ulong[] _cameraFrame = new ulong[Slots * MaxViews];
    private readonly ulong[] _lightsFrame = new ulong[Slots * MaxViews];
    private readonly long[] _environmentIds = new long[Slots * MaxViews]; // EnvironmentMaps.Id bound (0 = the fallback)
    private readonly long[] _occlusionIds = new long[Slots * MaxViews];   // ambient occlusion id bound at binding 5 (0 = white)
    private readonly long[] _probeIds = new long[Slots * MaxViews];       // probe volume id bound at binding 6 (0 = none)
    private readonly ulong[] _occlusionImages = new ulong[Slots * MaxViews]; // the image views bound there (ids are per effect)
    private readonly ulong[] _probeImages = new ulong[Slots * MaxViews];
    private readonly long[] _macroIds = new long[Slots * MaxViews];       // terrain macro id bound at binding 7 (0 = none)
    private readonly ulong[] _macroImages = new ulong[Slots * MaxViews];
    private readonly ulong[] _decalBuffers = new ulong[Slots * MaxViews]; // decal UBO bound at binding 8 (G6.5)
    private readonly long[] _decalAtlasIds = new long[Slots * MaxViews];  // decal atlas id bound at binding 9 (-1 = the fallback)
    private readonly GpuBuffer _noDecals;
    // ADR 0306: the clustered lights per slot and view, allocated the first time the view has any; else _noClusters.
    private readonly GpuBuffer?[] _clusterBuffers = new GpuBuffer?[Slots * MaxViews];
    private readonly GpuBuffer _noClusters;
    private readonly LightClusters _clusters = new();
    private readonly Matrix4x4[] _clusterView = new Matrix4x4[MaxViews];       // the view and (jittered) projection
    private readonly Matrix4x4[] _clusterProjection = new Matrix4x4[MaxViews]; // WriteCamera wrote this frame
    private readonly ViewHistory[] _history = new ViewHistory[MaxViews];
    private readonly GpuImage _blackCube;
    private readonly ImageView _blackCubeArray; // binding 2's view of it (ADR 0307: the radiance is a cube array)
    private readonly GpuImage _brdfLut;
    private readonly GpuImage _white;
    private readonly ImageView _whiteArray; // _white as a one-layer array: binding 5

    private readonly GpuTexture _noProbes;
    private readonly GpuTexture _noMacro;
    private readonly GpuTexture _cloudField;
    private readonly Sampler _iblSampler;
    // Per view (ADR 0169: a post-processed sub-viewport has its own SSAO, contact shadows and jitter; view 0 is the main view).
    private readonly DescriptorImageInfo[] _occlusion = new DescriptorImageInfo[MaxViews];
    private readonly long[] _occlusionId = new long[MaxViews];
    private readonly Vector4[] _occlusionParams = new Vector4[MaxViews]; // FrameData.AmbientOcclusion
    private readonly DescriptorImageInfo[] _frameOcclusion = new DescriptorImageInfo[MaxViews]; // latched at the view's first bind of the frame
    private readonly long[] _frameOcclusionId = new long[MaxViews];
    private readonly ulong[] _occlusionFrame = new ulong[MaxViews];
    // ADR 0299: the opaque SSR chain per view, latched with the occlusion.
    private readonly DescriptorImageInfo[] _reflection = new DescriptorImageInfo[MaxViews];
    private readonly long[] _reflectionId = new long[MaxViews];
    private readonly Vector4[] _reflectionParams = new Vector4[MaxViews]; // FrameData.ScreenReflections
    private readonly Vector4[] _reflectionFade = new Vector4[MaxViews];   // FrameData.ScreenReflectionsFade
    private readonly DescriptorImageInfo[] _frameReflection = new DescriptorImageInfo[MaxViews];
    private readonly long[] _frameReflectionId = new long[MaxViews];
    private readonly long[] _reflectionIds = new long[Slots * MaxViews];     // the chain id bound at binding 10 (0 = the fallback)
    private readonly ulong[] _reflectionImages = new ulong[Slots * MaxViews];
    private readonly Vector2[] _jitter = new Vector2[MaxViews];
    private readonly int[] _jitterIndex = new int[MaxViews];
    private Extent2D _viewExtent;
    private bool _disposed;

    internal FrameContext(IVulkanContext ctx)
    {
        _ctx = ctx;
        ctx.Vk.GetPhysicalDeviceProperties(ctx.PhysicalDevice, out var props);
        var alignment = Math.Max(256ul, props.Limits.MinUniformBufferOffsetAlignment);
        _lightsOffset = FreeListBlock.AlignUp(FrameData.Size, alignment);
        _viewStride = FreeListBlock.AlignUp(_lightsOffset + LightEnvironment.UboSize, alignment);

        ReadOnlySpan<DescriptorSetLayoutBinding> bindings =
        [
            new() { Binding = 0, DescriptorType = DescriptorType.UniformBuffer, DescriptorCount = 1, StageFlags = PushConstantStages },
            new() { Binding = 1, DescriptorType = DescriptorType.UniformBuffer, DescriptorCount = 1, StageFlags = PushConstantStages },
            new() { Binding = 2, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = 3, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = 4, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = AmbientOcclusionBinding, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = ProbeVolumeBinding, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = TerrainMacroBinding, DescriptorType = DescriptorType.SampledImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = DecalBinding, DescriptorType = DescriptorType.UniformBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = DecalAtlasBinding, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = ScreenReflectionBinding, DescriptorType = DescriptorType.SampledImage, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = CloudFieldBinding, DescriptorType = DescriptorType.CombinedImageSampler, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
            new() { Binding = ClusteredLightsBinding, DescriptorType = DescriptorType.StorageBuffer, DescriptorCount = 1, StageFlags = ShaderStageFlags.FragmentBit },
        ];
        SetLayout = PipelineBuilder.CreateSetLayout(ctx, bindings, "frame set 0");
        Span<DescriptorSetLayoutBinding> leanBindings = stackalloc DescriptorSetLayoutBinding[bindings.Length - SampledImageBindings];
        var w = 0;
        foreach (var binding in bindings)
        {
            if (binding.DescriptorType != DescriptorType.SampledImage)
                leanBindings[w++] = binding;
        }
        LeanSetLayout = PipelineBuilder.CreateSetLayout(ctx, leanBindings, "frame set 0 (lean)");
        const int sets = 2 * Slots * MaxViews; // each slot and view: the set and its lean variant
        _pool = PipelineBuilder.CreatePool(ctx, sets,
        [
            new DescriptorPoolSize { Type = DescriptorType.UniformBuffer, DescriptorCount = UniformBindings * sets },
            new DescriptorPoolSize { Type = DescriptorType.CombinedImageSampler, DescriptorCount = ImageBindings * sets },
            new DescriptorPoolSize { Type = DescriptorType.SampledImage, DescriptorCount = SampledImageBindings * sets },
            new DescriptorPoolSize { Type = DescriptorType.StorageBuffer, DescriptorCount = StorageBindings * sets },
        ], "frame set 0");

        // Image-based lighting: one linear, mipmapped, clamped sampler for the cubes and the LUT.
        var samplerInfo = new SamplerCreateInfo
        {
            SType = StructureType.SamplerCreateInfo,
            MagFilter = Filter.Linear,
            MinFilter = Filter.Linear,
            MipmapMode = SamplerMipmapMode.Linear,
            AddressModeU = SamplerAddressMode.ClampToEdge,
            AddressModeV = SamplerAddressMode.ClampToEdge,
            AddressModeW = SamplerAddressMode.ClampToEdge,
            MaxLod = 16f,
        };
        ctx.Vk.CreateSampler(ctx.Device, in samplerInfo, null, out _iblSampler).Check("vkCreateSampler (image-based lighting)");
        _blackCube = GpuImage.Create(ctx, new GpuImageDesc(1, 1, Format.R16G16B16A16Sfloat, ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit)
        {
            ArrayLayers = 6,
            Flags = ImageCreateFlags.CreateCubeCompatibleBit,
            ViewType = ImageViewType.TypeCube,
        });
        ctx.Uploads.UploadImage(_blackCube, new byte[6 * 8]);
        _blackCubeArray = _blackCube.CreateView(ImageViewType.TypeCubeArray, 0, 6);
        _brdfLut = GpuImage.Create(ctx, new GpuImageDesc(BrdfLut.Size, BrdfLut.Size, Format.R16G16Sfloat,
            ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit));
        ctx.Uploads.UploadImage(_brdfLut, BrdfLut.ToHalfPixels());
        // Binding 5 without screen-space AO: no occlusion (every channel 1, so a shader may read any of them).
        _white = GpuImage.Create(ctx, new GpuImageDesc(1, 1, Format.R8G8B8A8Unorm, ImageUsageFlags.SampledBit | ImageUsageFlags.TransferDstBit));
        ctx.Uploads.UploadImage(_white, [255, 255, 255, 255]);
        _whiteArray = _white.CreateView(ImageViewType.Type2DArray, 0, 1);
        ctx.Uploads.FlushIfRecording();
        // Binding 6 without a probe volume: a zero volume the shaders never read (probesActive() is false).
        _noProbes = GpuTexture.Create3D(ctx, 1, 1, 1, Format.R16G16B16A16Sfloat, new byte[8], TextureSampling.LinearClamp);
        // Binding 7 without a terrain macro texture: a 1×1, two-layer array the shaders never read (terrainMacroActive() is false).
        _noMacro = GpuTexture.Create2DArray(ctx, 1, 1, TerrainMacroTexture.Layers, new byte[4 * TerrainMacroTexture.Layers],
            TextureColorSpace.Linear, TextureSampling.LinearClamp);
        // Binding 12: the baked cloud field (ADR 0297), the same for every view; read only while a world has clouds.
        _cloudField = GpuTexture.Create2DTexels(ctx, CloudField.TextureSize, CloudField.TextureSize, Format.R16Unorm,
            MemoryMarshal.AsBytes(CloudField.Texels()), TextureSampling.LinearRepeat);
        // Binding 8 without decals: a zeroed UBO (count 0; no instance has a decal bit). Binding 9: the white image.
        _noDecals = GpuBuffer.Create(ctx, DecalSelection.UboSize, BufferUsageFlags.UniformBufferBit, GpuMemoryUsage.Dynamic);
        _noDecals.MappedSpan.Clear();
        // Binding 11 without clustered lights: a header whose light count is 0 (the shaders read nothing else).
        _noClusters = GpuBuffer.Create(ctx, LightClusters.HeaderSize, BufferUsageFlags.StorageBufferBit, GpuMemoryUsage.Dynamic);
        _noClusters.MappedSpan.Clear();

        for (var slot = 0; slot < Slots; slot++)
        {
            _buffers[slot] = GpuBuffer.Create(ctx, _viewStride * MaxViews, BufferUsageFlags.UniformBufferBit, GpuMemoryUsage.Dynamic);
            _buffers[slot].MappedSpan.Clear();
            for (var view = 0; view < MaxViews; view++)
            {
                var index = slot * MaxViews + view;
                _sets[index] = PipelineBuilder.AllocateSet(ctx, _pool, SetLayout, "frame set 0");
                _leanSets[index] = PipelineBuilder.AllocateSet(ctx, _pool, LeanSetLayout, "frame set 0 (lean)");
                PipelineBuilder.WriteSampledImage(ctx, _sets[index], ScreenReflectionBinding, NoReflectionDescriptor);
                PipelineBuilder.WriteSampledImage(ctx, _sets[index], TerrainMacroBinding, NoMacroDescriptor);
                foreach (var set in (ReadOnlySpan<DescriptorSet>)[_sets[index], _leanSets[index]])
                {
                    var baseOffset = (ulong)view * _viewStride;
                    PipelineBuilder.WriteUniformBuffer(ctx, set, 0, _buffers[slot].Descriptor(baseOffset, FrameData.Size));
                    PipelineBuilder.WriteUniformBuffer(ctx, set, 1, _buffers[slot].Descriptor(baseOffset + _lightsOffset, LightEnvironment.UboSize));
                    PipelineBuilder.WriteImage(ctx, set, 2, FallbackRadianceDescriptor);
                    PipelineBuilder.WriteImage(ctx, set, 3, FallbackCubeDescriptor);
                    PipelineBuilder.WriteImage(ctx, set, 4, BrdfLutDescriptor);
                    PipelineBuilder.WriteImage(ctx, set, AmbientOcclusionBinding, NoOcclusionDescriptor);
                    PipelineBuilder.WriteImage(ctx, set, ProbeVolumeBinding, NoProbesDescriptor);
                    PipelineBuilder.WriteUniformBuffer(ctx, set, DecalBinding, _noDecals.Descriptor(0, DecalSelection.UboSize));
                    PipelineBuilder.WriteImage(ctx, set, DecalAtlasBinding, NoDecalAtlasDescriptor);
                    PipelineBuilder.WriteImage(ctx, set, CloudFieldBinding, CloudFieldDescriptor);
                    PipelineBuilder.WriteStorageBuffer(ctx, set, ClusteredLightsBinding, NoClustersDescriptor);
                }
                _decalBuffers[index] = _noDecals.Handle.Handle;
                _decalAtlasIds[index] = -1;
            }
        }
    }

    /// <summary>
    /// Layout of set 0 (binding 0 camera, binding 1 lights, bindings 2–4 image-based lighting, binding 5 screen-space
    /// occlusion, binding 6 the light probe volume, binding 7 the terrain macro texture, binding 8 the view's decals,
    /// binding 9 the decal atlas, binding 10 the SSR chain, binding 11 the clustered lights (ADR 0306), binding 12 the
    /// cloud field).
    /// </summary>
    public DescriptorSetLayout SetLayout { get; }

    /// <summary>
    /// Set 0 without its sampled images (<see cref="TerrainMacroBinding"/>, <see cref="ScreenReflectionBinding"/>), for
    /// refracting water and terrain splat (ADR 0299), which read neither: every pipeline layout counts its bindings, and
    /// water's scene copy (set 3: the chain and the fp32 depth) or the splat set's five arrays would otherwise take their
    /// fragment stage to 18 or 17 sampled images. Bound with <see cref="BindLean"/>; the rest of the set is the same.
    /// </summary>
    public DescriptorSetLayout LeanSetLayout { get; }

    /// <summary>Image-based-lighting bindings of set 0 (radiance cube, irradiance cube, BRDF LUT).</summary>
    internal const int EnvironmentBindings = 3;

    /// <summary>
    /// Combined image-sampler bindings of set 0: the image-based lighting, the screen-space occlusion, the probe volume,
    /// the decal atlas and the cloud field.
    /// </summary>
    internal const int ImageBindings = EnvironmentBindings + 4;

    /// <summary>Sampled-image bindings of set 0 (no sampler of their own): the terrain macro texture and the SSR chain.</summary>
    internal const int SampledImageBindings = 2;

    /// <summary>
    /// Set 0's opaque screen-space reflection binding (<c>ssrScene</c> in <c>include/ssr.slang</c>, ADR 0299): one
    /// two-layer <c>R16G16B16A16_SFLOAT</c> half-resolution array (<see cref="ScreenSpaceReflections"/>): layer 0 rgb last
    /// frame's colour, a this frame's nearest linear depth; layer 1 this frame's traced reflections. Read with
    /// <c>Load</c>. One binding keeps the mesh fragment stage at 16 sampled images.
    /// </summary>
    public const uint ScreenReflectionBinding = 10;

    /// <summary>
    /// The 1×1 array bound at <see cref="ScreenReflectionBinding"/> without SSR: binding 7's (never read: the w of
    /// <see cref="FrameData.ScreenReflections"/> is 0).
    /// </summary>
    internal DescriptorImageInfo NoReflectionDescriptor => NoMacroDescriptor;

    /// <summary>Uniform-buffer bindings of set 0: the camera, the lights and the decals.</summary>
    internal const int UniformBindings = 3;

    /// <summary>Set 0's decal UBO binding (<c>decalData</c> in <c>include/decals.slang</c>, G6.5): the view's <see cref="DecalSelection"/>.</summary>
    public const uint DecalBinding = 8;

    /// <summary>Set 0's decal atlas binding (<c>decalAtlas</c> in <c>include/decals.slang</c>, G6.5): <see cref="DecalAtlas"/>.</summary>
    public const uint DecalAtlasBinding = 9;

    /// <summary>
    /// The decals the next <see cref="Begin(ICamera, LightEnvironment?, bool)"/> binds for the current view (null: none).
    /// The render server sets the view's own before each <c>Begin</c>; the mesh renderer fills it when it prepares the view.
    /// </summary>
    internal DecalSelection? Decals { get; set; }

    /// <summary>Set 0's screen-space ambient occlusion binding (<c>ssaoTexture</c> in <c>include/ambient_occlusion.slang</c>).</summary>
    public const uint AmbientOcclusionBinding = 5;

    /// <summary>
    /// Set 0's light probe volume binding (<c>probeVolume</c> in <c>include/probes.slang</c>, ADR 0170): the view's world's
    /// <see cref="Ecs.LightProbeBake"/> as a 3D texture. It replaced ADR 0167's contact-shadow binding, whose shadow now
    /// rides in the screen-space occlusion image's green channel (<see cref="AmbientOcclusionBinding"/>).
    /// </summary>
    public const uint ProbeVolumeBinding = 6;

    /// <summary>
    /// Set 0's terrain macro texture binding (<c>terrainMacro</c> in <c>include/terrain_macro.slang</c>, ADR 0175): the view's
    /// world's <see cref="TerrainGround.MacroTexture"/>, a <see cref="DescriptorType.SampledImage"/> without a sampler of its
    /// own (the material shaders sample it with theirs), so it costs a sampled image (MoltenVK allows 256 per stage on
    /// Apple GPUs) but none of the 16 samplers that bound the fragment stage.
    /// </summary>
    public const uint TerrainMacroBinding = 7;

    /// <summary>
    /// Set 0's cloud field binding (<c>cloudFieldMap</c> in <c>include/clouds.slang</c>, ADR 0297): <see cref="CloudField.Texels"/>
    /// with a linear, repeating sampler, so the cloud shadow and the sky's layer cost one hardware bilinear tap instead of
    /// the noise. Binding 10 is the screen-space reflections' (ADR 0299); 11 the clustered lights' (ADR 0306).
    /// </summary>
    public const uint CloudFieldBinding = 12;

    /// <summary>
    /// Set 0's clustered lights binding (<c>clusterData</c> in <c>include/light_clusters.slang</c>, ADR 0306): a storage
    /// buffer with the view's unshadowed point and spot lights binned into froxels (<see cref="LightClusters"/>), or a
    /// header with no lights.
    /// </summary>
    public const uint ClusteredLightsBinding = 11;

    /// <summary>Storage-buffer bindings of set 0: the clustered lights.</summary>
    internal const int StorageBindings = 1;

    /// <summary>The header with no lights bound at <see cref="ClusteredLightsBinding"/> without clustered lights.</summary>
    internal DescriptorBufferInfo NoClustersDescriptor => _noClusters.Descriptor(0, LightClusters.HeaderSize);

    /// <summary>The baked cloud field bound at <see cref="CloudFieldBinding"/> (every set 0, the sky captures' too).</summary>
    internal DescriptorImageInfo CloudFieldDescriptor => _cloudField.Descriptor;

    /// <summary>The 1×1 array bound at <see cref="TerrainMacroBinding"/> without a terrain macro texture.</summary>
    internal DescriptorImageInfo NoMacroDescriptor => _noMacro.Descriptor;

    /// <summary>
    /// The terrain macro texture the next <see cref="Begin(ICamera, LightEnvironment?, bool)"/> binds for the current view
    /// (null: none). The render server sets it from the view's world before each <c>Begin</c>, like <see cref="Probes"/>.
    /// </summary>
    internal TerrainMacroBinding? TerrainMacro { get; set; }

    /// <summary>The white 1×1, one-layer array bound at <see cref="AmbientOcclusionBinding"/> without screen-space occlusion.</summary>
    internal DescriptorImageInfo NoOcclusionDescriptor => new()
    {
        Sampler = _iblSampler,
        ImageView = _whiteArray,
        ImageLayout = ImageLayout.ShaderReadOnlyOptimal,
    };

    /// <summary>The white 1×1 image bound at <see cref="DecalAtlasBinding"/> without decals.</summary>
    private DescriptorImageInfo NoDecalAtlasDescriptor => NoOcclusionDescriptor with { ImageView = _white.View };

    /// <summary>The 1×1×1 volume bound at <see cref="ProbeVolumeBinding"/> without a probe volume.</summary>
    internal DescriptorImageInfo NoProbesDescriptor => _noProbes.Descriptor;

    /// <summary>
    /// The probe volume the next <see cref="Begin(ICamera, LightEnvironment?, bool)"/> binds for the current view (null:
    /// none). The render server sets it from the view's world before each <c>Begin</c>, like <see cref="EnvironmentMaps"/>.
    /// </summary>
    internal ProbeVolumeBinding? Probes { get; set; }

    /// <summary>
    /// The view the post effects' per-frame bindings apply to (<see cref="SetAmbientOcclusion(in DescriptorImageInfo, long)"/>,
    /// the clears): 0, the main view, except while a post-processed sub-viewport starts its
    /// effects (ADR 0169).
    /// </summary>
    internal int PostView
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value, MaxViews);
            field = value;
        }
    }

    /// <summary>
    /// <see cref="PostView"/>'s (the main view's) screen-space ambient occlusion from the next
    /// <see cref="Begin(ICamera, LightEnvironment?, bool)"/> on: <paramref name="image"/> (in <c>SHADER_READ_ONLY_OPTIMAL</c>
    /// whenever a lit pass reads it) identified by <paramref name="id"/> (any non-zero value that changes when the image
    /// does, e.g. after a resize). The renderer clears it at the start of every frame; an SSAO effect sets it again in its
    /// <c>OnBeginFrame</c>, before the frame's first <c>Begin</c> of the view (a later change applies next frame: a set
    /// already bound is never rewritten). Offscreen views bind the white image unless they are post-processed.
    /// </summary>
    internal void SetAmbientOcclusion(in DescriptorImageInfo image, long id) => SetAmbientOcclusion(image, id, 0f, 0f);

    /// <summary>
    /// <see cref="SetAmbientOcclusion(in DescriptorImageInfo, long)"/>, with how the lit shaders apply it (ADR 0165,
    /// <see cref="FrameData.AmbientOcclusion"/>, written by the main view's camera writes from now on):
    /// <paramref name="lightAffect"/> darkens direct light too, <paramref name="aoChannelAffect"/> multiplies with a
    /// material's own AO instead of taking the darker of the two.
    /// </summary>
    internal void SetAmbientOcclusion(in DescriptorImageInfo image, long id, float lightAffect, float aoChannelAffect)
    {
        ArgumentOutOfRangeException.ThrowIfZero(id);
        var view = PostView;
        _occlusion[view] = image;
        _occlusionId[view] = id;
        _occlusionParams[view] = new Vector4(Math.Clamp(lightAffect, 0f, 1f), Math.Clamp(aoChannelAffect, 0f, 1f), 1f, 0f);
    }

    /// <summary>
    /// What <see cref="PostView"/> binds at <see cref="AmbientOcclusionBinding"/> now (the white array when nothing was set
    /// this frame): the screen-space GI copies it into layer 0 of its own image (ADR 0444).
    /// </summary>
    internal DescriptorImageInfo AmbientOcclusionImage => _occlusionId[PostView] == 0 ? NoOcclusionDescriptor : _occlusion[PostView];

    /// <summary>
    /// Replaces <see cref="PostView"/>'s occlusion image with <paramref name="image"/>, a two-layer array whose layer 1 is
    /// the light of the surfaces on screen (ADR 0444), applied × <paramref name="intensity"/>. How the occlusion applies
    /// stays as the effects before set it.
    /// </summary>
    internal void SetScreenLight(in DescriptorImageInfo image, long id, float intensity)
    {
        ArgumentOutOfRangeException.ThrowIfZero(id);
        var view = PostView;
        _occlusion[view] = image;
        _occlusionId[view] = id;
        _occlusionParams[view].W = MathF.Max(intensity, 0f);
    }

    /// <summary>
    /// <see cref="PostView"/>'s opaque screen-space reflections from the next <see cref="Begin(ICamera, LightEnvironment?, bool)"/>
    /// on (ADR 0299): the chain <paramref name="image"/> identified by <paramref name="id"/>, with the trace's
    /// <see cref="FrameData.ScreenReflections"/> and <see cref="FrameData.ScreenReflectionsFade"/>. Cleared at the start of
    /// every frame, like <see cref="SetAmbientOcclusion(in DescriptorImageInfo, long)"/>, and latched with it.
    /// </summary>
    internal void SetScreenReflections(in DescriptorImageInfo image, long id, Vector4 trace, Vector4 fade)
    {
        ArgumentOutOfRangeException.ThrowIfZero(id);
        var view = PostView;
        _reflection[view] = image;
        _reflectionId[view] = id;
        _reflectionParams[view] = trace;
        _reflectionFade[view] = fade;
    }

    /// <summary>Binds the fallback at <see cref="ScreenReflectionBinding"/> again (opaque SSR off).</summary>
    internal void ClearScreenReflections() => ClearReflections(PostView);

    private void ClearReflections(int view)
    {
        _reflection[view] = default;
        _reflectionId[view] = 0;
        _reflectionParams[view] = default;
        _reflectionFade[view] = default;
    }

    /// <summary>Binds the white image at <see cref="AmbientOcclusionBinding"/> again (screen-space AO off).</summary>
    internal void ClearAmbientOcclusion()
    {
        var view = PostView;
        _occlusion[view] = default;
        _occlusionId[view] = 0;
        _occlusionParams[view] = default;
    }

    /// <summary>
    /// An offscreen view starts a frame (ADR 0169): no screen-space occlusion or jitter until its post effects
    /// set them (<see cref="PostView"/>, <see cref="SetViewJitter"/>). The render server calls it for every view it renders.
    /// </summary>
    internal void ResetView(int view)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(view);
        _occlusion[view] = default;
        _occlusionId[view] = 0;
        _occlusionParams[view] = default;
        ClearReflections(view);
        _jitter[view] = default;
        _jitterIndex[view] = 0;
    }

    /// <summary>
    /// The projection jitter of <paramref name="view"/> (view 0: <see cref="ProjectionJitter"/> and <see cref="JitterIndex"/>):
    /// a post-processed sub-viewport with TAA jitters its own view (ADR 0169).
    /// </summary>
    internal void SetViewJitter(int view, Vector2 jitter, int index)
    {
        _jitter[view] = jitter;
        _jitterIndex[view] = index;
    }

    /// <summary>The jitter sample index of <paramref name="view"/> this frame.</summary>
    internal int ViewJitterIndex(int view) => _jitterIndex[view];

    /// <summary>
    /// Sub-pixel offset (NDC, +Y up) added to the main view's projection on every camera write (TAA, ADR 0163):
    /// <see cref="FrameData.Projection"/> and the matrices derived from it are jittered, the camera's own matrices (culling,
    /// shadows, UI, light shafts) are not. Zero unless a post effect asks for jitter; the render server sets it before
    /// each frame. Offscreen views are jittered only when post-processed with TAA (<see cref="SetViewJitter"/>, ADR 0169).
    /// </summary>
    public Vector2 ProjectionJitter
    {
        get => _jitter[0];
        set => _jitter[0] = value;
    }

    /// <summary>The jitter sample index written to <see cref="FrameData.Temporal"/>.z with <see cref="ProjectionJitter"/>.</summary>
    public int JitterIndex
    {
        get => _jitterIndex[0];
        set => _jitterIndex[0] = value;
    }

    /// <summary>The jittered view-projection that the current view's camera block has this frame, relative to <see cref="Origin"/>.</summary>
    internal Matrix4x4 CurrentViewProjection => _clusterView[CurrentView] * _clusterProjection[CurrentView];

    /// <summary>The camera history of <paramref name="view"/> (written by every camera write; see <see cref="ViewHistory"/>).</summary>
    internal ref readonly ViewHistory History(int view) => ref _history[view];

    /// <summary>Forgets every view's history: the next frame has no camera motion (resize, camera cut).</summary>
    public void ResetHistory() => Array.Clear(_history);

    /// <summary>
    /// The sky lighting the next <see cref="Begin(ICamera, LightEnvironment?, bool)"/> binds for the current view (null:
    /// the black fallback cube). The render server sets it from the view's world before each <c>Begin</c>.
    /// </summary>
    internal EnvironmentMaps? EnvironmentMaps { get; set; }

    /// <summary>The black 1×1 cube bound at binding 3 (irradiance) when a view has no sky lighting.</summary>
    internal DescriptorImageInfo FallbackCubeDescriptor => new()
    {
        Sampler = _iblSampler,
        ImageView = _blackCube.View,
        ImageLayout = ImageLayout.ShaderReadOnlyOptimal,
    };

    /// <summary>The black cube as a one-cube array, bound at binding 2 (the radiance array, ADR 0307) without sky lighting.</summary>
    internal DescriptorImageInfo FallbackRadianceDescriptor => new()
    {
        Sampler = _iblSampler,
        ImageView = _blackCubeArray,
        ImageLayout = ImageLayout.ShaderReadOnlyOptimal,
    };

    /// <summary>The black cube's view (a reflection probe atlas's irradiance in a world without sky lighting).</summary>
    internal ImageView FallbackCubeView => _blackCube.View;

    /// <summary>
    /// The reflection probes the next camera writes put in <see cref="FrameData.ReflectionProbes"/> for the current view
    /// (null: none). The render server sets it from the view's world before each <c>Begin</c>, with
    /// <see cref="EnvironmentMaps"/> holding the atlas they index (ADR 0307); null in a probe's own capture.
    /// </summary>
    internal ReflectionProbeAtlas? ReflectionProbes { get; set; }

    /// <summary>The split-sum BRDF table (<see cref="BrdfLut"/>, binding 4).</summary>
    internal DescriptorImageInfo BrdfLutDescriptor => new()
    {
        Sampler = _iblSampler,
        ImageView = _brdfLut.View,
        ImageLayout = ImageLayout.ShaderReadOnlyOptimal,
    };

    /// <summary>The view the frame is currently drawing (0 = main view); see <see cref="SetView"/>.</summary>
    public int CurrentView { get; private set; }

    /// <summary>
    /// Pixel size of the current view's target: the main view's render size (<see cref="IVulkanContext.RenderExtent"/>,
    /// ADR 0174: the swapchain's at native resolution) or the offscreen view's.
    /// </summary>
    public Extent2D Extent => CurrentView == 0 ? _ctx.RenderExtent : _viewExtent;

    /// <summary>Set 0 for the frame and view being recorded.</summary>
    public DescriptorSet CurrentSet => _sets[Index];

    private int Index => _ctx.FrameSlot * MaxViews + CurrentView;

    /// <summary>Set 0 of <paramref name="view"/> for the frame being recorded (post effects that read the camera and lights).</summary>
    internal DescriptorSet SetFor(int view) => _sets[_ctx.FrameSlot * MaxViews + Math.Clamp(view, 0, MaxViews - 1)];

    /// <summary>Time in seconds written to <see cref="FrameData.Clip"/>.z by <see cref="Begin"/>.</summary>
    public float Time { get; set; }

    /// <summary>
    /// The current view's <see cref="World3D.RenderOrigin"/>: camera and lights are given in the world's coordinates and written relative
    /// to it. The render server sets it with <see cref="EnvironmentMaps"/>.
    /// </summary>
    internal Vector3 Origin { get; set; }

    /// <summary>Wind and fog written into <see cref="FrameData"/> by later camera writes (the render server sets the world's).</summary>
    public FrameEnvironment Environment { get; set; }

    /// <summary>
    /// Switches the view later calls refer to: 0 is the main view; 1 .. <see cref="MaxViews"/> - 1 are offscreen
    /// views of <paramref name="extent"/> pixels (ignored for view 0).
    /// </summary>
    public void SetView(int view, Extent2D extent)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(view);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(view, MaxViews);
        CurrentView = view;
        _viewExtent = extent;
    }

    /// <summary>Writes this frame's camera and lights for the current view. Call once per frame before the main-pass draws.</summary>
    public void Begin(ICamera camera, LightEnvironment? lights) => Begin(camera, lights, shadows: true);

    /// <summary>
    /// <see cref="Begin(ICamera, LightEnvironment?)"/>; <paramref name="shadows"/> false tells the lit shaders not to
    /// sample shadow maps (offscreen views of another world).
    /// </summary>
    public void Begin(ICamera camera, LightEnvironment? lights, bool shadows) => Begin(camera, lights, shadows, directLights: true);

    /// <summary>
    /// <see cref="Begin(ICamera, LightEnvironment?, bool)"/>; <paramref name="directLights"/> false writes the lights block
    /// without its lights (<see cref="RenderDebugView.IndirectLight"/>, ADR 0275).
    /// </summary>
    public void Begin(ICamera camera, LightEnvironment? lights, bool shadows, bool directLights)
    {
        ArgumentNullException.ThrowIfNull(camera);
        WriteCamera(camera.ViewMatrix, camera.ProjectionMatrix, camera.Position);
        if (lights is not null)
            WriteLights(lights, camera.Position, shadows, directLights);
        BindEnvironment();
    }

    // Points bindings 2 and 3 of this frame slot's and view's set at EnvironmentMaps when they changed, binding 5 at the
    // screen-space occlusion and binding 6 at the probe volume. The slot's earlier frame has finished (FrameStarted), and a view shows one world per frame,
    // so the set is not bound yet.
    private void BindEnvironment()
    {
        if (!_ctx.FrameStarted)
            return;
        var index = Index;
        var view = CurrentView;
        Latch(view);

        var reflectionId = _frameReflectionId[view];
        var reflectionImage = reflectionId == 0 ? 0 : _frameReflection[view].ImageView.Handle;
        if (_reflectionIds[index] != reflectionId || _reflectionImages[index] != reflectionImage)
        {
            _reflectionIds[index] = reflectionId;
            _reflectionImages[index] = reflectionImage;
            PipelineBuilder.WriteSampledImage(_ctx, _sets[index], ScreenReflectionBinding, reflectionId == 0 ? NoReflectionDescriptor : _frameReflection[view]);
        }

        var occlusionId = _frameOcclusionId[view];
        var occlusionImage = occlusionId == 0 ? 0 : _frameOcclusion[view].ImageView.Handle;
        if (_occlusionIds[index] != occlusionId || _occlusionImages[index] != occlusionImage)
        {
            _occlusionIds[index] = occlusionId;
            _occlusionImages[index] = occlusionImage;
            WriteImageBoth(index, AmbientOcclusionBinding, occlusionId == 0 ? NoOcclusionDescriptor : _frameOcclusion[view]);
        }

        // The probe volume: per world, like the sky maps (a view shows one world per frame, so the set is not bound yet).
        var probes = Probes;
        var probeId = probes?.Id ?? 0;
        var probeImage = probes is { } p ? p.Image.ImageView.Handle : 0;
        if (_probeIds[index] != probeId || _probeImages[index] != probeImage)
        {
            _probeIds[index] = probeId;
            _probeImages[index] = probeImage;
            WriteImageBoth(index, ProbeVolumeBinding, probes is { } bound ? bound.Image : NoProbesDescriptor);
        }

        // The terrain macro texture: per world, like the probes (ADR 0175).
        var macro = TerrainMacro;
        var macroId = macro?.Id ?? 0;
        var macroImage = macro is { } m ? m.Image.ImageView.Handle : 0;
        if (_macroIds[index] != macroId || _macroImages[index] != macroImage)
        {
            _macroIds[index] = macroId;
            _macroImages[index] = macroImage;
            PipelineBuilder.WriteSampledImage(_ctx, _sets[index], TerrainMacroBinding, macro is { } boundMacro ? boundMacro.Image : NoMacroDescriptor);
        }

        // The view's decals (G6.5): its own UBO once it has selected any, and the atlas their tiles refer to.
        var decals = Decals;
        var decalBuffer = decals is { Count: > 0 } ? decals.BufferFor(_ctx, _ctx.FrameSlot) : _noDecals;
        if (_decalBuffers[index] != decalBuffer.Handle.Handle)
        {
            _decalBuffers[index] = decalBuffer.Handle.Handle;
            WriteUniformBufferBoth(index, DecalBinding, decalBuffer.Descriptor(0, DecalSelection.UboSize));
        }

        var atlas = decals is { Count: > 0, Atlas.Descriptor: { } } ? decals.Atlas : null;
        var atlasId = atlas?.Id ?? -1;
        if (_decalAtlasIds[index] != atlasId)
        {
            _decalAtlasIds[index] = atlasId;
            WriteImageBoth(index, DecalAtlasBinding, atlas?.Descriptor ?? NoDecalAtlasDescriptor);
        }

        var maps = EnvironmentMaps;
        var id = maps?.Id ?? 0;
        if (_environmentIds[index] == id)
            return;
        _environmentIds[index] = id;

        var images = stackalloc DescriptorImageInfo[2];
        if (maps is null)
        {
            images[0] = FallbackRadianceDescriptor;
            images[1] = FallbackCubeDescriptor;
        }
        else
        {
            images[0] = new DescriptorImageInfo { Sampler = _iblSampler, ImageView = maps.Radiance, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
            images[1] = new DescriptorImageInfo { Sampler = _iblSampler, ImageView = maps.Irradiance, ImageLayout = ImageLayout.ShaderReadOnlyOptimal };
        }

        var writes = stackalloc WriteDescriptorSet[2];
        for (var i = 0; i < 2; i++)
        {
            writes[i] = new WriteDescriptorSet
            {
                SType = StructureType.WriteDescriptorSet,
                DstSet = i == 0 ? _sets[index] : _leanSets[index],
                DstBinding = 2,
                DescriptorCount = 2,
                DescriptorType = DescriptorType.CombinedImageSampler,
                PImageInfo = images,
            };
        }
        _ctx.Vk.UpdateDescriptorSets(_ctx.Device, 2, writes, 0, null);
    }

    // A binding of this slot's and view's set 0 and of its lean variant.
    private void WriteImageBoth(int index, uint binding, DescriptorImageInfo image)
    {
        PipelineBuilder.WriteImage(_ctx, _sets[index], binding, image);
        PipelineBuilder.WriteImage(_ctx, _leanSets[index], binding, image);
    }

    private void WriteUniformBufferBoth(int index, uint binding, DescriptorBufferInfo buffer)
    {
        PipelineBuilder.WriteUniformBuffer(_ctx, _sets[index], binding, buffer);
        PipelineBuilder.WriteUniformBuffer(_ctx, _leanSets[index], binding, buffer);
    }

    // Latched once per frame: a set bound earlier this frame is never rewritten (a change applies next frame).
    private void Latch(int view)
    {
        if (_occlusionFrame[view] == _ctx.FrameNumber)
            return;
        _occlusionFrame[view] = _ctx.FrameNumber;
        _frameOcclusion[view] = _occlusion[view];
        _frameOcclusionId[view] = _occlusionId[view];
        _frameReflection[view] = _reflection[view];
        _frameReflectionId[view] = _reflectionId[view];
    }

    /// <summary>Writes the camera block for this frame and view (overwrites anything written earlier this frame).</summary>
    public void WriteCamera(in Matrix4x4 view, in Matrix4x4 projection, Vector3 position)
    {
        if (!_ctx.FrameStarted) return;
        var index = Index;
        var current = CurrentView;
        var relativeView = RenderOrigin.View(view, position, Origin);
        ref var history = ref _history[current];
        history.Record(_ctx.FrameNumber, relativeView * projection, _jitter[current], Time, Environment, Origin);
        var temporal = history.ToTemporal(_jitterIndex[current]);
        var data = FrameData.From(relativeView, projection, position - Origin, Extent, Time, _ctx.Exposure, Environment, temporal);
        data.RenderOrigin = new Vector4(Origin, 0f);
        data.CloudField -= new Vector4(Origin.X, Origin.Z, 0f, 0f); // the drift that keeps the clouds over their place in the world
        data.AmbientOcclusion = _occlusionParams[current];
        Latch(current);
        if (_frameReflectionId[current] != 0)
        {
            data.ScreenReflections = _reflectionParams[current];
            data.ScreenReflectionsFade = _reflectionFade[current];
        }
        if (current == 0)
        {
            // ADR 0174: an upscaled main view samples textures at the output resolution's level of detail.
            var scale = RenderScaling.ScaleOf(_ctx.RenderExtent, _ctx.SwapchainExtent);
            if (scale < 1f)
            {
                data.MipBias = RenderScaling.MipBias(scale);
                data.MipScale = scale;
            }
        }
        if (Probes is { } probes)
        {
            data.ProbeOrigin = probes.Origin - new Vector4(Origin, 0f);
            data.ProbeSpacing = probes.Spacing;
            data.ProbeCounts = probes.Counts;
            data.ProbeLayers0 = probes.Layers0;
            data.ProbeLayers1 = probes.Layers1;
            data.ProbeTint = probes.Tint;
            data.ProbeCascade1 = probes.Cascade1 - new Vector4(Origin, 0f);
            data.ProbeCascade2 = probes.Cascade2 - new Vector4(Origin, 0f);
        }
        if (TerrainMacro is { } macro)
        {
            data.TerrainMacroRect = macro.Rect - new Vector4(Origin.X, Origin.Z, 0f, 0f);
            data.TerrainMacroHeight = macro.Height;
        }
        if (ReflectionProbes is { Count: > 0 } reflections)
        {
            data.ReflectionProbeInfo = reflections.Info;
            data.ReflectionProbes = reflections.Rows;
            foreach (ref var row in data.ReflectionProbes.AsSpan()[..(reflections.Count * ReflectionProbeRows.RowsPerProbe)])
                row -= new Vector4(Origin, 0f); // box corners and capture positions
        }
        _buffers[_ctx.FrameSlot].Write(data, (ulong)CurrentView * _viewStride);
        _cameraFrame[index] = _ctx.FrameNumber;
        _clusterView[current] = relativeView;
        _clusterProjection[current] = data.Projection;
        if (_clusterBuffers[index] is { } clusters)
            LightClusters.WriteEmpty(clusters.MappedSpan); // until WriteLights bins this frame's lights for this camera
    }

    /// <summary>Writes the lights block for this frame and view.</summary>
    public void WriteLights(LightEnvironment lights, Vector3 cameraPosition) => WriteLights(lights, cameraPosition, shadows: true);

    /// <summary>Writes the lights block; <paramref name="shadows"/> false disables shadow-map sampling for this view.</summary>
    public void WriteLights(LightEnvironment lights, Vector3 cameraPosition, bool shadows) => WriteLights(lights, cameraPosition, shadows, directLights: true);

    /// <summary>Writes the lights block; <paramref name="directLights"/> false leaves the lights out (only the ambient header).</summary>
    public void WriteLights(LightEnvironment lights, Vector3 cameraPosition, bool shadows, bool directLights)
    {
        ArgumentNullException.ThrowIfNull(lights);
        if (!_ctx.FrameStarted) return;
        var offset = (int)((ulong)CurrentView * _viewStride + _lightsOffset);
        lights.WriteUbo(_buffers[_ctx.FrameSlot].MappedSpan.Slice(offset, LightEnvironment.UboSize), cameraPosition, shadows, directLights, Origin);
        _lightsFrame[Index] = _ctx.FrameNumber;
        WriteClusters(lights, directLights);
    }

    // ADR 0306: bins the unshadowed lights for the camera WriteCamera wrote this frame. The view's buffer is made (and
    // bound at binding 11) the first time it has any; the slot's earlier frame has finished, so the set is not in use.
    private void WriteClusters(LightEnvironment lights, bool directLights)
    {
        var index = Index;
        var buffer = _clusterBuffers[index];
        var camera = _cameraFrame[index] == _ctx.FrameNumber;
        if (buffer is null)
        {
            if (!directLights || !camera || !LightClusters.HasCandidates(lights))
                return;
            buffer = GpuBuffer.Create(_ctx, LightClusters.BufferSize, BufferUsageFlags.StorageBufferBit, GpuMemoryUsage.Dynamic);
            _clusterBuffers[index] = buffer;
            PipelineBuilder.WriteStorageBuffer(_ctx, _sets[index], ClusteredLightsBinding, buffer.Descriptor(0, LightClusters.BufferSize));
            PipelineBuilder.WriteStorageBuffer(_ctx, _leanSets[index], ClusteredLightsBinding, buffer.Descriptor(0, LightClusters.BufferSize));
        }

        var view = CurrentView;
        if (directLights && camera)
            _clusters.Build(lights, _clusterView[view], _clusterProjection[view], buffer.MappedSpan, Origin);
        else
            LightClusters.WriteEmpty(buffer.MappedSpan);
    }

    /// <summary>Writes the camera block unless something already did this frame (for the current view).</summary>
    public void EnsureCamera(in Matrix4x4 view, in Matrix4x4 projection, Vector3 position)
    {
        if (_ctx.FrameStarted && _cameraFrame[Index] != _ctx.FrameNumber)
            WriteCamera(view, projection, position);
    }

    /// <summary>Writes the lights block unless something already did this frame (for the current view).</summary>
    public void EnsureLights(LightEnvironment lights, Vector3 cameraPosition)
    {
        if (_ctx.FrameStarted && _lightsFrame[Index] != _ctx.FrameNumber)
            WriteLights(lights, cameraPosition);
    }

    /// <summary>True once this frame's camera block has been written for the current view.</summary>
    public bool HasCameraThisFrame => _ctx.FrameStarted && _cameraFrame[Index] == _ctx.FrameNumber;

    /// <summary>Binds set 0 (and, when given, the shadow set as set 1) for pipelines made with <see cref="CreatePipelineLayout"/>.</summary>
    public void Bind(CommandBuffer cb, PipelineLayout layout, IShadowDescriptors? shadows = null)
    {
        var sets = stackalloc DescriptorSet[2];
        sets[0] = CurrentSet;
        var count = 1u;
        if (shadows is not null)
            sets[count++] = shadows.GetMainSet();
        _ctx.Vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Graphics, layout, FrameSetIndex, count, sets, 0, null);
    }

    /// <summary>
    /// Binds the lean variant of set 0 (<see cref="LeanSetLayout"/>) and the shadow set for a pipeline layout made with
    /// <c>lean: true</c>. Sets bound with the normal layout are disturbed: bind them again afterwards.
    /// </summary>
    public void BindLean(CommandBuffer cb, PipelineLayout layout, IShadowDescriptors? shadows)
    {
        var sets = stackalloc DescriptorSet[2];
        sets[0] = _leanSets[Index];
        var count = 1u;
        if (shadows is not null)
            sets[count++] = shadows.GetMainSet();
        _ctx.Vk.CmdBindDescriptorSets(cb, PipelineBindPoint.Graphics, layout, FrameSetIndex, count, sets, 0, null);
    }

    /// <summary>
    /// A scene pipeline layout: set 0 = frame (its <see cref="LeanSetLayout"/> variant with <paramref name="lean"/>),
    /// set 1 = <paramref name="shadows"/>' layout (when given), then <paramref name="extraSets"/>; one
    /// <see cref="PushConstantSize"/>-byte vertex+fragment push range.
    /// </summary>
    internal PipelineLayout CreatePipelineLayout(IShadowDescriptors? shadows, ReadOnlySpan<DescriptorSetLayout> extraSets, string what,
        bool lean = false)
    {
        var layouts = stackalloc DescriptorSetLayout[2 + extraSets.Length];
        var count = 0;
        layouts[count++] = lean ? LeanSetLayout : SetLayout;
        if (shadows is not null)
            layouts[count++] = shadows.MainDescSetLayout;
        foreach (var extra in extraSets)
            layouts[count++] = extra;
        return PipelineBuilder.CreateLayout(_ctx, new ReadOnlySpan<DescriptorSetLayout>(layouts, count),
            PushConstantSize, PushConstantStages, what);
    }

    /// <summary>Destroys the set and buffers through the deletion queue.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var buffer in _buffers)
            buffer.Dispose();
        _blackCube.Dispose();
        _brdfLut.Dispose();
        _white.Dispose();
        _noProbes.Dispose();
        _noMacro.Dispose();
        _cloudField.Dispose();
        _noDecals.Dispose();
        _noClusters.Dispose();
        foreach (var clusters in _clusterBuffers)
            clusters?.Dispose();
        _ctx.Deletions.Enqueue(GpuDeletion.Of(_iblSampler));
        _ctx.Deletions.Enqueue(GpuDeletion.Of(_pool));
        _ctx.Deletions.Enqueue(GpuDeletion.Of(SetLayout));
        _ctx.Deletions.Enqueue(GpuDeletion.Of(LeanSetLayout));
    }
}

/// <summary>
/// A light probe volume as set 0 sees it (ADR 0170): the 3D texture at <see cref="FrameContext.ProbeVolumeBinding"/> and
/// <see cref="FrameData"/>'s probe fields. <see cref="Id"/> changes whenever the texture does.
/// </summary>
internal readonly record struct ProbeVolumeBinding(DescriptorImageInfo Image, long Id, Vector4 Origin, Vector4 Spacing, Vector4 Counts,
    Vector4 Layers0, Vector4 Layers1, Vector4 Tint)
{
    /// <summary>The further cascades of the voxel GI (ADR 0448): xyz = probe (0, 0, 0)'s position, w = 1 / spacing. <see cref="Tint"/>.W counts them.</summary>
    public Vector4 Cascade1 { get; init; }

    /// <inheritdoc cref="Cascade1"/>
    public Vector4 Cascade2 { get; init; }

    /// <summary>
    /// The binding of <paramref name="data"/>'s grid uploaded as <paramref name="texture"/>, with the bounce scaled by
    /// <paramref name="energy"/>, the sky occlusion by <paramref name="skyOcclusion"/> (0..1) and the occluded sky light
    /// that remains tinted by <paramref name="occlusionTint"/> (linear; null: white).
    /// </summary>
    public static ProbeVolumeBinding For(LightProbeData data, GpuTexture texture, long id, float energy, float skyOcclusion = 1f,
        Vector3? occlusionTint = null)
    {
        var grid = data.Grid;
        var layers = grid.LayerHeights;
        var last = layers.Length > 0 ? layers[^1] : 0f;
        Span<float> table = stackalloc float[8];
        for (var i = 0; i < 8; i++)
            table[i] = i < layers.Length ? layers[i] : last;
        return new ProbeVolumeBinding(texture.Descriptor, id,
            new Vector4(grid.Origin, 1f + Math.Clamp(skyOcclusion, 0f, 1f)),
            new Vector4(1f / grid.Spacing.X, 1f / grid.Spacing.Y, 1f / grid.Spacing.Z, grid.Layout == ProbeLayout.TerrainFollowing ? 1f : 0f),
            new Vector4(grid.CountX, grid.CountY, grid.CountZ, Math.Max(energy, 0f)),
            new Vector4(table[0], table[1], table[2], table[3]),
            new Vector4(table[4], table[5], table[6], table[7]),
            new Vector4(Vector3.Max(occlusionTint ?? Vector3.One, Vector3.Zero), 0f));
    }
}

/// <summary>
/// A terrain macro texture as set 0 sees it (ADR 0175): the array at <see cref="FrameContext.TerrainMacroBinding"/> and
/// <see cref="FrameData"/>'s two macro rows. <see cref="Id"/> changes whenever the texture does.
/// </summary>
internal readonly record struct TerrainMacroBinding(DescriptorImageInfo Image, long Id, Vector4 Rect, Vector4 Height);
