namespace MainframeEngine;

/// <summary>
/// Where in the frame a <see cref="PostEffect"/> runs (ADR 0163, docs/rendering/post-processing.md). Stages run in this
/// order; inside a stage, effects run by <see cref="PostEffect.Order"/>.
/// </summary>
internal enum PostStage
{
    /// <summary>
    /// After the depth prepass, before the lit scene pass: <see cref="SceneTextures.Depth"/> and
    /// <see cref="SceneTextures.Velocity"/> hold the opaque geometry, nothing is lit yet. SSAO runs here; its output is
    /// bound for the lit shaders at set 0, binding 5 (<see cref="FrameContext.AmbientOcclusionBinding"/>).
    /// </summary>
    AfterPrepass,

    /// <summary>
    /// After the scene pass, on the linear HDR colour: TAA, auto exposure, glow, light shafts (and later depth of field).
    /// An effect that produces a new HDR image writes it back with <see cref="PostEffectContext.CopyToSceneColor"/>, so the
    /// effects after it and the tonemap read it.
    /// </summary>
    BeforeTonemap,

    /// <summary>
    /// After the tonemap, on the display-encoded LDR image, before the 2D canvas, gizmos and UI: FXAA (and later
    /// sharpening). Each effect draws a fullscreen pass from <see cref="SceneTextures.Ldr"/> into
    /// <see cref="PostEffectContext.BeginOutput"/>'s target; the last one draws into the swapchain.
    /// </summary>
    AfterTonemap,
}

/// <summary>What a <see cref="PostEffect"/> needs from the frame while it is enabled (the union of every enabled effect's).</summary>
[Flags]
internal enum PostEffectNeeds
{
    None = 0,

    /// <summary>The depth prepass: opaque and cutout depth before lighting (<see cref="PostStage.AfterPrepass"/>).</summary>
    DepthPrepass = 1,

    /// <summary>The prepass's screen-space motion vectors (<see cref="SceneTextures.Velocity"/>); implies the prepass.</summary>
    Velocity = 2 | DepthPrepass,

    /// <summary>A sub-pixel Halton (2, 3) projection jitter every frame (<see cref="TemporalJitter"/>): TAA.</summary>
    Jitter = 4,
}

/// <summary>
/// The engine's effect orders inside each <see cref="PostStage"/> (lower first). Leave gaps: game-defined effects will be
/// placed between them.
/// </summary>
internal static class PostEffectOrder
{
    // AfterPrepass
    public const int Ssao = 100;
    public const int ContactShadows = 200;

    /// <summary>ADR 0299: the opaque SSR chain's depth pyramid, from the prepass depth (after SSAO and contact shadows).</summary>
    public const int SsrPyramid = 300;

    /// <summary>ADR 0299: the opaque SSR trace at half resolution, over the pyramid (after it).</summary>
    public const int SsrTrace = 310;

    /// <summary>ADR 0444: screen-space GI, over the pyramid's image; last, it binds the occlusion image again with the light.</summary>
    public const int Ssgi = 320;

    // BeforeTonemap: the volumetric fog first (ADR 0171: TAA then smooths it with the scene), depth of field (ADR 0174:
    // at render resolution, before the upscale), then TAA (everything after it reads the resolved, jitter-free image; with
    // TAAU it also upscales), the spatial upscale, then exposure, which glow reads.
    public const int VolumetricClouds = 40; // ADR 0297: the clouds are far, the fog near
    public const int VolumetricFog = 50;

    /// <summary>ADR 0299: the opaque SSR chain's colour history (the lit, fogged scene before depth of field and TAA).</summary>
    public const int SsrHistory = 60;
    public const int DepthOfField = 75;
    public const int Taa = 100;

    /// <summary>
    /// ADR 0174: the spatial upscale (bilinear, FSR 1's EASU) from the render to the output resolution. Every
    /// <see cref="PostStage.BeforeTonemap"/> effect ordered after <see cref="Taa"/> runs at the output resolution
    /// (<see cref="PostEffectContext.IsOutputResolution"/>), as does every <see cref="PostStage.AfterTonemap"/> one.
    /// </summary>
    public const int Upscale = 110;

    public const int AutoExposure = 200;
    public const int Glow = 300;
    public const int LightShafts = 400;

    // AfterTonemap
    public const int Sharpen = 50;
    public const int Fxaa = 100;

    /// <summary>ADR 0168: the colour grade and film effects, after anti-aliasing (grain is not smoothed away).</summary>
    public const int ColorGrade = 150;

    /// <summary>Debug views replace the final image, so they run last.</summary>
    public const int DebugView = 1000;
}

/// <summary>What the frame's post effects decide on: the root world's settings and the renderer's.</summary>
/// <param name="World">The tree's root <see cref="SceneEnvironment"/>'s settings (<see cref="IVulkanContext.PostProcess"/>).</param>
/// <param name="AntiAliasing">The project's anti-aliasing (<see cref="IVulkanContext.AntiAliasing"/>).</param>
/// <param name="DebugView">A renderer debug view (<see cref="RenderServer.DebugView"/>).</param>
/// <param name="TaaSharpness">The sharpen after TAA (<see cref="IVulkanContext.TaaSharpness"/>; 0 = none).</param>
internal readonly record struct PostEffectSettings(PostProcessSettings World, AntiAliasing AntiAliasing, RenderDebugView DebugView,
    float TaaSharpness = 0f)
{
    /// <summary>The primary light's contact shadows (ADR 0167; off by default).</summary>
    public ContactShadowSettings ContactShadows { get; init; }

    /// <summary>The view's world's volumetric fog (ADR 0171; off by default).</summary>
    public VolumetricFogSettings VolumetricFog { get; init; }

    /// <summary>The view's world's Volumetric cloud tier (ADR 0297; off by default).</summary>
    public VolumetricCloudSettings VolumetricClouds { get; init; }

    /// <summary>
    /// The device tier of screen-space reflections (ADR 0299, <see cref="RenderServer.WaterSsr"/>): the opaque trace's
    /// budget as water's; <see cref="WaterSsrQuality.Off"/> turns <see cref="PostProcessSettings.SsrEnabled"/> off.
    /// </summary>
    public WaterSsrQuality SsrQuality { get; init; } = WaterSsrQuality.High;

    /// <summary>
    /// ADR 0174: the view renders below its output size (<see cref="IVulkanContext.Scaling3DScale"/> under 1), so an
    /// upscale runs at <see cref="PostEffectOrder.Upscale"/> (or TAA's resolve upscales). Sub-viewports never do.
    /// </summary>
    public bool Upscaling { get; init; }

    /// <summary>The upscale's mode (<see cref="IVulkanContext.Scaling3DMode"/>) while <see cref="Upscaling"/>.</summary>
    public Scaling3DMode Scaling3DMode { get; init; }

    /// <summary>RCAS's attenuation in stops after an FSR 1 upscale (<see cref="IVulkanContext.FsrSharpness"/>).</summary>
    public float FsrSharpness { get; init; }

    /// <summary>The engine's defaults: its own tonemap, no anti-aliasing, no debug view (no post effect runs).</summary>
    public static PostEffectSettings Default => new(PostProcessSettings.Default, AntiAliasing.None, RenderDebugView.None);

    /// <summary>
    /// The world asks for something beyond the engine's own tonemap (ADR 0124): the post tonemap pass runs. SSAO
    /// (ADR 0165) screen-space reflections (ADR 0299) and screen-space GI (ADR 0444) act on the lit scene itself, so their settings do not count.
    /// </summary>
    public bool PostTonemap => World.WithoutSsao().WithoutSsr().WithoutSsgi() != PostProcessSettings.Default;
}

/// <summary>
/// A post-processing effect (ADR 0163): a stage, an order inside it, an enable rule read from the frame's settings,
/// lazily created GPU resources resized with the scene, and <see cref="OnRecord"/>, which records its passes. Effects are
/// registered on the renderer's <see cref="PostProcessStack"/> (one per view; today only the main view has one), so an
/// effect instance is that view's state: TAA's history, auto exposure's adapted luminance.
/// </summary>
/// <remarks>
/// <para>Internal for now with a public-ready shape: a game-defined effect (Godot's <c>CompositorEffect</c>) would
/// subclass it and be added to a world's compositor; see docs/rendering/post-processing.md.</para>
/// <para>Every callback runs on the render thread with the frame's command buffer open and no render pass active (an
/// <see cref="PostStage.AfterTonemap"/> effect begins its output pass through the context). Per-frame code must not
/// allocate.</para>
/// </remarks>
internal abstract class PostEffect : IDisposable
{
    private bool _disposed;

    protected PostEffect(string name, PostStage stage, int order)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        if (!Enum.IsDefined(stage))
            throw new ArgumentOutOfRangeException(nameof(stage), stage, "Unknown post stage.");
        Name = name;
        Stage = stage;
        Order = order;
        GpuMarker = EngineMarkers.Gpu(name);
    }

    public string Name { get; }

    /// <summary>The effect's GPU zone (G10: the stack times each effect's recording under its name).</summary>
    public ProfilerMarker GpuMarker { get; }
    public PostStage Stage { get; }
    public int Order { get; }

    /// <summary>What the effect needs while enabled (the stack turns on the prepass, velocity and jitter for it).</summary>
    public virtual PostEffectNeeds Needs => PostEffectNeeds.None;

    /// <summary>Whether the effect runs this frame (read from the settings: cheap, no side effects).</summary>
    public abstract bool IsEnabled(in PostEffectSettings settings);

    /// <summary>True once <see cref="OnCreate"/> has run (the first frame the effect was enabled).</summary>
    public bool IsCreated { get; private set; }

    /// <summary>Creates GPU resources, the first frame the effect is enabled (the scene's size is <see cref="PostEffectContext.Scene"/>).</summary>
    protected virtual void OnCreate(PostEffectContext context)
    {
    }

    /// <summary>
    /// The start of every frame the effect is enabled, before any pass of the view (the frame set is not bound yet):
    /// declare per-frame bindings — an SSAO effect binds its output here with <see cref="FrameContext.SetAmbientOcclusion"/>
    /// — and advance histories. The camera is not filled in yet.
    /// </summary>
    protected virtual void OnBeginFrame(PostEffectContext context)
    {
    }

    /// <summary>After a resize (device idle): resize targets, rewrite the descriptor sets that sample the scene's images.</summary>
    protected virtual void OnResize(PostEffectContext context)
    {
    }

    /// <summary>Records the effect's passes for this frame.</summary>
    protected abstract void OnRecord(PostEffectContext context);

    /// <summary>Destroys GPU resources (the device is idle).</summary>
    protected virtual void OnDispose()
    {
    }

    internal void Create(PostEffectContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsCreated)
            return;
        OnCreate(context);
        IsCreated = true;
    }

    internal void BeginFrame(PostEffectContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Create(context);
        OnBeginFrame(context);
    }

    internal void Resize(PostEffectContext context)
    {
        if (IsCreated && !_disposed)
            OnResize(context);
    }

    internal void Record(PostEffectContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Create(context);
        OnRecord(context);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        if (IsCreated)
            OnDispose();
    }

    public override string ToString() => $"{Name} ({Stage}, {Order})";
}
