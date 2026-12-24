using DrawingColor = System.Drawing.Color;
using System.Numerics;
using System.Runtime.CompilerServices;
using MainframeEngine.Ecs;
using Silk.NET.Vulkan;

namespace MainframeEngine;


/// <summary>Something holding GPU objects created through the <see cref="RenderServer"/>.</summary>
internal interface IRenderResourceOwner
{
    /// <summary>Destroys the GPU objects (server shutdown with the owner still alive).</summary>
    void ReleaseRenderResourcesForShutdown();
}

/// <summary>
/// Draws <see cref="World3D"/>s. Visual nodes create their GPU objects through it when they enter a tree; every
/// frame it prepares the draw lists (<see cref="PrepareFrame"/>, before the frame starts), records the shadow maps
/// (<see cref="RenderShadows"/>), offscreen views and object-ID passes (<see cref="RenderOffscreen"/>), and the
/// main view (<see cref="RenderMain"/>: sky, visuals by <see cref="VisualInstance3D.RenderPriority"/>, batched
/// meshes, then the viewport's <see cref="DebugLines"/>). <see cref="GeometryInstance3D"/>s are culled, sorted and
/// drawn in instanced batches by the <see cref="MeshRenderer"/>.
/// </summary>
/// <remarks>
/// <para>Order inside a colour pass: the environment's sky, visuals with a negative render priority (the debug
/// grid), opaque and cutout meshes (sorted pipeline → material → mesh), the remaining visuals (Spine), then
/// blended meshes back to front, then blended visuals that draw themselves (<see cref="GpuParticles3D"/>, ADR 0206).</para>
/// <para>The per-frame paths are allocation-free (picking requests allocate when made).</para>
/// </remarks>
public sealed partial class RenderServer : IServer, ITranslucentDepthAndVelocity
{
    private readonly HashSet<IRenderResourceOwner> _owners = [];
    private readonly MeshViewDraws _mainDraws = new() { AllowsGpuCulling = true };
    private readonly List<SubViewport> _subViewports = [];
    private readonly HashSet<SubViewport> _subViewportsWithTargets = [];
    private readonly List<(TaskCompletionSource<PickResult> Completion, PickResult Result)> _pickCompletions = [];
    private readonly List<Action> _regionCompletions = [];
    private readonly List<(Action<FrameCapture> Callback, FrameCapture Capture)> _captureCompletions = [];
    private bool _warnedTooManyViews;
    private ShadowSystem? _shadows;
    private SubViewport? _shadowView;      // the sub-viewport that owns the shadow maps this frame (see SubViewport.Shadows)
    private ulong _shadowViewRenderedFrame = ulong.MaxValue; // frame number its shadow maps were recorded in
    private DebugLinesRenderer? _debugLines;
    private GizmoRenderer? _gizmos;
    private ScreenGizmosRenderer? _screenGizmosRenderer;
    private MeshRenderer? _meshes;
    private ParticleRenderer? _particles;
    private Text3DRenderer? _text3D;
    private SubViewportCompositor? _compositor;
    private ObjectIdPicker? _rootPicker;
    private WaterSceneTextures? _mainWater; // ADR 0173: the main view's scene copy for refracting water
    private SceneViewport? _root;
    private bool _disposed;
    private ComputeScheduler? _compute;
    private readonly GlobalShaderParameters _globals = new();

    public RenderServer(IRenderer renderer)
    {
        Renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        ForceDepthPrepass = Environment.GetEnvironmentVariable(DepthPrepassVariable) is "1" or "on" or "true";
        _startDebugView = Environment.GetEnvironmentVariable(DebugViewVariable) switch
        {
            "velocity" => RenderDebugView.Velocity,
            "ao" or "ssao" => RenderDebugView.AmbientOcclusion,
            "indirect" => RenderDebugView.IndirectLight,
            _ => RenderDebugView.None,
        };
    }

    /// <summary>
    /// Sets the global shader parameter <paramref name="name"/> (Godot's <c>global uniform</c>, ADR 0308): every spatial
    /// shader whose <c>struct Globals</c> has a field of that name reads it from the next frame, in every pass. Setting a
    /// value that exists allocates nothing, so a game can move one every frame (a night amount, a wind gust).
    /// </summary>
    public void SetGlobalShaderParameter(string name, float value) => _globals.Set(name, new Vector4(value, 0f, 0f, 0f));

    /// <inheritdoc cref="SetGlobalShaderParameter(string, float)"/>
    public void SetGlobalShaderParameter(string name, int value) => _globals.Set(name, new Vector4(value, 0f, 0f, 0f));

    /// <inheritdoc cref="SetGlobalShaderParameter(string, float)"/>
    public void SetGlobalShaderParameter(string name, bool value) => _globals.Set(name, new Vector4(value ? 1f : 0f, 0f, 0f, 0f));

    /// <inheritdoc cref="SetGlobalShaderParameter(string, float)"/>
    public void SetGlobalShaderParameter(string name, Vector2 value) => _globals.Set(name, new Vector4(value, 0f, 0f));

    /// <inheritdoc cref="SetGlobalShaderParameter(string, float)"/>
    public void SetGlobalShaderParameter(string name, Vector3 value) => _globals.Set(name, new Vector4(value, 0f));

    /// <inheritdoc cref="SetGlobalShaderParameter(string, float)"/>
    public void SetGlobalShaderParameter(string name, Vector4 value) => _globals.Set(name, value);

    /// <summary>
    /// Sets a colour global, as authored (sRGB): a <c>[color] float3</c>/<c>float4</c> field converts it to linear, as a
    /// material's <c>[color]</c> parameter does.
    /// </summary>
    public void SetGlobalShaderParameter(string name, Color value) => _globals.Set(name, new Vector4(value.R, value.G, value.B, value.A));

    /// <summary>The value last set for <paramref name="name"/> (unused components 0), or false when it has none.</summary>
    public bool TryGetGlobalShaderParameter(string name, out Vector4 value) => _globals.TryGet(name, out value);

    /// <summary>Removes <paramref name="name"/>'s value: shaders read their own default for it (or 0) again.</summary>
    public bool RemoveGlobalShaderParameter(string name) => _globals.Remove(name);

    /// <summary>Set to <c>velocity</c>, <c>ao</c> or <c>indirect</c> to start with that <see cref="DebugView"/> (tuning, QA).</summary>
    public const string DebugViewVariable = "MAINFRAME_DEBUG_VIEW";

    private RenderDebugView _startDebugView; // applied once the Vulkan renderer exists

    public IRenderer Renderer { get; }

    /// <summary>Set to <c>1</c> to start with <see cref="ForceDepthPrepass"/> on (benchmarks, QA).</summary>
    public const string DepthPrepassVariable = "MAINFRAME_DEPTH_PREPASS";

    /// <summary>
    /// Runs the main view's depth prepass every frame (ADR 0163), even when no post effect needs it: the scene pass then
    /// tests the prepass depth and skips cutout discards. Off by default (the prepass runs when SSAO, TAA or a debug view
    /// needs it); <c>MAINFRAME_DEPTH_PREPASS=1</c> turns it on at start-up.
    /// </summary>
    public bool ForceDepthPrepass { get; set; }

    /// <summary>Jitters the main view's projection every frame even without TAA (tests: motion vectors must ignore it).</summary>
    internal bool ForceProjectionJitter { get; set; }

    /// <summary>
    /// Replaces the main view's final image with an intermediate buffer (ADR 0163): <see cref="RenderDebugView.Velocity"/>
    /// shows the motion vectors (and runs the depth prepass), <see cref="RenderDebugView.AmbientOcclusion"/> the SSAO
    /// (ADR 0165), <see cref="RenderDebugView.IndirectLight"/> the ambient term alone (ADR 0275). <c>MAINFRAME_DEBUG_VIEW</c>
    /// (<see cref="DebugViewVariable"/>) sets it at start-up. A <see cref="SubViewport"/> has its own (<see cref="SubViewport.DebugView"/>).
    /// </summary>
    public RenderDebugView DebugView
    {
        get => (Vulkan as IPostProcessHost)?.DebugView ?? RenderDebugView.None;
        set
        {
            if (Vulkan is IPostProcessHost host)
                host.DebugView = value;
        }
    }

    // The main view's lights UBO keeps its lights unless the debug view is IndirectLight (ADR 0275).
    private bool MainDirectLights => DebugView != RenderDebugView.IndirectLight;

    /// <summary>GPU time of the SSAO passes (ADR 0165) in a recent frame, in milliseconds (0 while SSAO is off or untimed).</summary>
    public double SsaoGpuMilliseconds => PostEffects?.Find<SsaoEffect>() is { IsCreated: true } ssao ? ssao.LastGpuMilliseconds : 0;

    /// <summary>
    /// GPU time of the opaque screen-space reflections in the last timed frame (ADR 0299: the "ssr pyramid", "ssr trace"
    /// and "ssr history" zones, every view's; 0 while off or without timestamps). The lit shaders' upsample runs in the
    /// scene pass.
    /// </summary>
    public double SsrGpuMilliseconds =>
        (PostEffects?.Find<SsrPyramidEffect>() is { IsCreated: true } pyramid ? pyramid.LastGpuMilliseconds : 0) +
        (PostEffects?.Find<SsrTraceEffect>() is { IsCreated: true } trace ? trace.LastGpuMilliseconds : 0) +
        (PostEffects?.Find<SsrHistoryEffect>() is { IsCreated: true } history ? history.LastGpuMilliseconds : 0);

    /// <summary>GPU time of the volumetric fog's passes (ADR 0171) in a recent frame, in milliseconds (0 while it is off or untimed).</summary>
    public double VolumetricFogGpuMilliseconds =>
        PostEffects?.Find<VolumetricFogEffect>() is { IsCreated: true } fog ? fog.LastGpuMilliseconds : 0;

    /// <summary>GPU time of the Volumetric cloud tier's passes (ADR 0297) in a recent frame, in milliseconds (0 while it is off or untimed).</summary>
    public double VolumetricCloudsGpuMilliseconds =>
        PostEffects?.Find<VolumetricCloudsEffect>() is { IsCreated: true } clouds ? clouds.LastGpuMilliseconds : 0;

    /// <summary>GPU time of the main view's auto exposure (ADR 0154/0177) in a recent frame, in milliseconds (0 while it is off or untimed).</summary>
    public double AutoExposureGpuMilliseconds =>
        PostEffects?.Find<AutoExposure>() is { IsCreated: true } exposure ? exposure.LastGpuMilliseconds : 0;

    /// <summary>The main view's post effects (ADR 0163), or null without a Vulkan renderer.</summary>
    internal PostProcessStack? PostEffects => (Vulkan as IPostProcessHost)?.PostEffects;

    private ulong _prepassFrame; // the frame RenderPrepass drew the main view's prepass in
    private long _lightSelection; // PrepareFrame's stamp for LightEnvironment.SelectLights (once per world per frame)
    private int _mainCameraId;   // the main view's camera last frame (an identity hash: no reference is kept)

    /// <summary>
    /// A camera cut (ADR 0166): forgets every view's motion history, so the next frame has no camera motion vectors and
    /// TAA starts a new history instead of blending in what the camera saw before. Call it after teleporting the camera,
    /// before the frame renders (e.g. from <c>OnProcess</c>). Switching the tree's current camera does this by itself.
    /// </summary>
    public void ResetTemporalHistory() => Vulkan?.Frame.ResetHistory();

    /// <summary>
    /// Screen-space gizmos (framebuffer pixels, sRGB), drawn after the tonemap between the 2D canvas and the UI, then
    /// cleared. Fill it any time before the frame's overlay pass; <see cref="Engine"/> clears it for frames that are
    /// not drawn.
    /// </summary>
    public ScreenGizmoBatch ScreenGizmos { get; } = new();

    /// <summary>Draws light icons/ranges for the root viewport's lights (dev overlay toggle).</summary>
    public bool ShowLightGizmos { get; set; }

    /// <summary>Draws the corner XYZ axes for the root viewport's camera (dev overlay toggle).</summary>
    public bool ShowAxisGizmo { get; set; }

    /// <summary>Pixels per layout point for the light/axis gizmos. <see cref="Engine"/> sets it each frame from the UI content scale.</summary>
    public float GizmoScale { get; set; } = 1f;

    /// <summary>The Vulkan context, when the renderer is the Vulkan backend.</summary>
    public IVulkanContext? Vulkan => Renderer as IVulkanContext;

    /// <summary>
    /// Whether worlds get shadow maps (default true). When false there is no <see cref="ShadowSystem"/>: lit
    /// pipelines bind the renderer's "no shadows" fallback set. Set it before visuals create their GPU objects.
    /// </summary>
    public bool ShadowsEnabled
    {
        get;
        set
        {
            if (value == field)
                return;
            if (!CanToggleShadows)
                throw new InvalidOperationException("ShadowsEnabled must be set before visuals create GPU resources.");
            field = value;
        }
    } = true;

    /// <summary>
    /// Whether <see cref="ShadowsEnabled"/> (and a <see cref="ShadowQuality"/> switch to or from Off) can still change: no
    /// visual has created GPU resources yet.
    /// </summary>
    internal bool CanToggleShadows => _owners.Count == 0 && _meshes is null;

    /// <summary>
    /// The shared shadow system, created on first use; null without a Vulkan renderer or when
    /// <see cref="ShadowsEnabled"/> is false.
    /// </summary>
    public ShadowSystem? Shadows
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_shadows is null && ShadowsEnabled && Vulkan is { } vk)
            {
                _shadows = new ShadowSystem(vk);
                _shadows.Apply(ShadowQualitySettings.For(ShadowQuality));
                _appliedShadowQuality = ShadowQuality;
            }

            return _shadows;
        }
    }

    /// <summary>
    /// The project-wide shadow budget (default <see cref="MainframeEngine.ShadowQuality.High"/>, the shadow system's
    /// defaults): <see cref="MainframeEngine.ShadowQuality.Off"/> turns <see cref="ShadowsEnabled"/> off (set it before
    /// visuals create GPU resources); the other levels apply <see cref="ShadowQualitySettings.For"/> to the shadow
    /// system — now, or when it is created — and may change at any time. Settings changed on <see cref="Shadows"/>
    /// afterwards are kept until the next change of quality.
    /// </summary>
    public ShadowQuality ShadowQuality
    {
        get;
        set
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown shadow quality.");
            ShadowsEnabled = value != ShadowQuality.Off; // throws (unchanged) when toggling after visuals exist
            field = value;
            if (value != ShadowQuality.Off && _shadows is not null)
            {
                _shadows.Apply(ShadowQualitySettings.For(value));
                _appliedShadowQuality = value;
            }
        }
    } = ShadowQuality.High;

    // The level last applied to the shadow system: the project's, or lower for a view (Camera3D.ShadowQualityLimit).
    private ShadowQuality _appliedShadowQuality = ShadowQuality.High;

    /// <summary>
    /// The shadow quality a view renders with (issue #303): <paramref name="project"/> (<see cref="ShadowQuality"/>), or
    /// <paramref name="camera"/>'s <see cref="Camera3D.ShadowQualityLimit"/> when lower. A view only lowers the project's
    /// level: a player's choice stays the ceiling.
    /// </summary>
    internal static ShadowQuality ViewShadowQuality(ShadowQuality project, IViewCamera? camera) =>
        camera is not null && camera.ShadowQualityLimit < project ? camera.ShadowQualityLimit : project;

    /// <summary>
    /// Screen-space reflections of refracting water (ADR 0173, <c>rendering.waterSsr</c>; default
    /// <see cref="WaterSsrQuality.Low"/>): Off reflects only the sky. Also the device tier of opaque SSR (ADR 0299,
    /// <see cref="PostProcessSettings.SsrEnabled"/>): its iteration budget, and Off turns it off. Applies from the next frame.
    /// </summary>
    public WaterSsrQuality WaterSsr
    {
        get;
        set => field = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown water SSR quality.");
    } = WaterSsrQuality.Low;

    /// <summary>
    /// How far water's screen-space reflections reach, in metres along the reflected ray (ADR 0299,
    /// <c>rendering.waterSsrMaxDistance</c>): a cap on the trace; 0 (default) traces to the screen edge. Finite and at least 0.
    /// Applies from the next frame.
    /// </summary>
    public float WaterSsrMaxDistance
    {
        get;
        set => field = value >= 0f && float.IsFinite(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The water SSR distance must be finite and at least 0.");
    }

    /// <summary>
    /// How finely volumetric fog is marched (G8e.3, ADR 0276; <c>rendering.volumetricFogQuality</c>; default
    /// <see cref="VolumetricFogQuality.High"/>: half resolution, 24 steps; Medium: quarter resolution, 12). Every view;
    /// applies from the next frame (the new tier starts its own history).
    /// </summary>
    public VolumetricFogQuality VolumetricFogQuality
    {
        get;
        set => field = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown volumetric fog quality.");
    } = VolumetricFogQuality.High;

    /// <summary>
    /// How a physical sky's clouds are drawn (ADR 0297; <c>rendering.cloudQuality</c>; default
    /// <see cref="CloudQuality.Volumetric"/>). Every view; applies from the next frame.
    /// </summary>
    public CloudQuality CloudQuality
    {
        get;
        set => field = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown cloud quality.");
    } = CloudQuality.Volumetric;

    /// <summary>
    /// The largest projected error, in pixels, a mesh level of detail may have and still draw (G6.4; Godot's
    /// <c>mesh_lod_threshold</c>, <c>rendering.meshLodThreshold</c>; default 1). Higher drops to coarser levels sooner;
    /// 0 always draws the full surfaces. Applies from the next frame.
    /// </summary>
    public float MeshLodThreshold
    {
        get;
        set
        {
            if (!(value >= 0f) || !float.IsFinite(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The mesh LOD threshold must be finite and not negative.");
            field = value;
            _meshes?.MeshLodThreshold = value;
        }
    } = 1f;

    /// <summary>
    /// The GPU culls the static meshes of the main view and of its shadow passes, and picks their levels of detail (#442, docs/rendering/gpu-scene.md), so that the
    /// CPU's part no longer grows with the number of instances in view. Off by default. Ignored on a device without
    /// <c>drawIndirectFirstInstance</c>, and while textures stream. Applies from the next frame.
    /// </summary>
    public bool GpuCulling
    {
        get;
        set
        {
            field = value;
            _meshes?.GpuCulling = value;
        }
    }

    /// <summary>
    /// Texture mip streaming (ADR 0302, docs/rendering/texture-streaming.md; <c>rendering.textureStreaming</c>; off by
    /// default): KTX2 textures with stored mips (their own files, an export's cooked files, the texture cache) and
    /// block-compressed terrain layer arrays load their tail with the scene and stream finer levels as the camera needs
    /// them, under <see cref="TextureBudgetMB"/>. Set it before the scene loads; turned off, streamed textures fill in
    /// to their full chains.
    /// </summary>
    public bool TextureStreaming
    {
        get;
        set
        {
            field = value;
            if (_meshes is { } meshes)
                meshes.Streamer.Enabled = value;
        }
    }

    /// <summary>
    /// The texture memory budget, MB (<c>rendering.textureBudgetMB</c>; default 1024; at least 16): streamed levels plus
    /// everything resident whole. Lowered at run time, streamed textures drop levels over the next frames.
    /// </summary>
    public int TextureBudgetMB
    {
        get;
        set
        {
            if (value < 16)
                throw new ArgumentOutOfRangeException(nameof(value), value, "The texture budget must be at least 16 MB.");
            field = value;
            if (_meshes is { } meshes)
                meshes.Streamer.BudgetBytes = (ulong)value << 20;
        }
    } = 1024;

    /// <summary>Texture streaming's figures of the last frame (budget, resident, streamed, unstreamed, in flight, bias).</summary>
    public TextureStreamingStats TextureStreamingStats => _meshes?.Streamer.Stats ?? default;

    /// <summary>The main view's scene copy for refracting water (ADR 0173; null until a frame drew some).</summary>
    internal WaterSceneTextures? MainWaterScene => _mainWater;

    /// <summary>The shadow system if it already exists (never creates one).</summary>
    public ShadowSystem? ExistingShadows => _shadows;

    /// <summary>Number of live GPU resource owners (nodes, environments) created through this server.</summary>
    public int ResourceOwnerCount => _owners.Count;

    /// <summary>Mesh draw counters of the current frame (instances, culled, draw calls, binds).</summary>
    public MeshDrawStats MeshStats => _meshes?.Stats ?? default;

    /// <summary>The state-hash pipeline cache of mesh pipelines (null before the first mesh is drawn).</summary>
    public PipelineStateCache? PipelineStates => _meshes?.Pipelines;

    /// <summary>GPU meshes, materials and textures currently resident.</summary>
    public (int Meshes, int Materials, int Textures) ResidentResources =>
        _meshes is null ? default : (_meshes.MeshCount, _meshes.MaterialCount, _meshes.TextureCount);

    /// <summary>Offscreen views registered (inside a tree).</summary>
    public IReadOnlyList<SubViewport> SubViewports => _subViewports;

    /// <summary>The main view's draws of the frame (tests).</summary>
    internal MeshViewDraws MainDraws => _mainDraws;

    internal MeshRenderer? Meshes
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_meshes is null && Vulkan is { } vk)
            {
                _meshes = new MeshRenderer(vk, Shadows) { MeshLodThreshold = MeshLodThreshold, GpuCulling = GpuCulling, Compute = Compute, Globals = _globals };
                _meshes.Streamer.Enabled = TextureStreaming;
                _meshes.Streamer.BudgetBytes = (ulong)TextureBudgetMB << 20;
            }
            return _meshes;
        }
    }

    /// <summary>The shared GPU side of <see cref="GpuParticles3D"/> (ADR 0206), created on first use; null without Vulkan.</summary>
    internal ParticleRenderer? Particles
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_particles is null && Vulkan is { } vk)
                _particles = new ParticleRenderer(vk, Shadows);
            return _particles;
        }
    }

    /// <summary>The batched <see cref="Label3D"/> renderer (ADR 0258), created on first use; null without Vulkan.</summary>
    internal Text3DRenderer? Text3D
    {
        get
        {
            if (_disposed)
                return null;
            if (_text3D is null && Vulkan is { } vk)
                _text3D = new Text3DRenderer(vk);
            return _text3D;
        }
    }

    /// <summary>The batched text renderer's counters this frame (ADR 0258).</summary>
    public Text3DStats Text3DStats => _text3D?.Stats ?? default;

    internal void Track(IRenderResourceOwner owner) => _owners.Add(owner);

    internal void Untrack(IRenderResourceOwner owner) => _owners.Remove(owner);

    internal void ReleaseGeometry(GeometryInstance3D node) => _meshes?.ReleaseGeometry(node);

    internal void AddSubViewport(SubViewport viewport)
    {
        if (!_subViewports.Contains(viewport))
            _subViewports.Add(viewport);
    }

    internal void RemoveSubViewport(SubViewport viewport)
    {
        _subViewports.Remove(viewport);
        if (ReferenceEquals(_shadowView, viewport))
            _shadowView = null;
    }

    // ── Frame ──────────────────────────────────────────────────────────────────

    /// <summary>
    /// Builds the frame's draw lists before it starts recording (call before <c>BeginFrame</c>; <see cref="Engine"/>
    /// does): creates and updates GPU meshes, materials and textures (their uploads join this frame's upload batch),
    /// culls and sorts the main world and every sub-viewport, and completes finished pick requests.
    /// </summary>
    public void PrepareFrame(SceneViewport root)
    {
        ArgumentNullException.ThrowIfNull(root);
        _root = root;
        if (Vulkan is not { } vk || _disposed)
            return;

        _screenGizmosRenderer ??= new ScreenGizmosRenderer(vk, ScreenGizmos);
        CollectPicks();
        _meshes?.BeginPreparation(); // rebuild even when the last frame was skipped (same predicted frame number)
        _compute?.Prepare(); // changed compute bindings: new buffers' uploads join this frame
        UpdatePostState(root, vk);
        var world = root.World3D;
        EnsureResources(world);
        _lightSelection++;
        var camera = GetRenderCamera(root, vk.SwapchainExtent);
        MoveOrigin(world, camera);
        SelectLights(world, camera);
        BeginTextureRequests(root, camera);
        _particles?.Simulator.BeginViews(); // ADR 0303: GPU emitters write instances only where a view sees them
        if (camera is not null)
            _particles?.Simulator.AddView(world, camera);
        if (world.HasGeometry && camera is not null)
            Meshes!.Prepare(_mainDraws, world, camera, collectCasters: ShadowsEnabled);
        if (world.HasLabels)
            Text3D?.Prepare(world); // ADR 0258: glyph runs and atlas pages before the frame records

        _shadowView = FindShadowView(root);
        if (_meshes is not null)
            _meshes.TextureRequestSpeed = 0f; // sub-viewports request without lookahead
        foreach (var sub in _subViewports)
        {
            if (!ShouldRender(sub) && !NeedsObjectIds(sub))
                continue;
            UpdateSubPostState(sub, vk);
            EnsureResources(sub.World3D);
            var subCamera = GetRenderCamera(sub, Extent(sub));
            if (!ReferenceEquals(sub.World3D, world)) // another look at the main world is relative to the origin that has
                MoveOrigin(sub.World3D, subCamera);
            SelectLights(sub.World3D, subCamera);
            if (subCamera is not null && ShouldRender(sub))
                _particles?.Simulator.AddView(sub.World3D, subCamera);
            if (sub.World3D.HasGeometry && subCamera is not null)
                Meshes!.Prepare(EnsureTargets(sub).Draws, sub.World3D, subCamera, collectCasters: ReferenceEquals(sub, _shadowView), Extent(sub).Height);
            if (sub.World3D.HasLabels)
                Text3D?.Prepare(sub.World3D);
        }

        _meshes?.UpdateStreaming(); // ADR 0302: every view's requests are in
    }

    /// <summary>
    /// Whether worlds get a render origin near their camera when it is far out (docs/rendering/render-origin.md). Tests turn it off to
    /// compare.
    /// </summary>
    internal bool FollowsCamera { get; set; } = true;

    /// <summary>
    /// Test hook: the origin of every world, wherever its camera is. A scene is to look the same with one and without, which shows
    /// what does not subtract it (docs/rendering/render-origin.md#tests).
    /// </summary>
    internal Vector3? ForcedOrigin { get; set; }

    private void MoveOrigin(World3D world, ICamera? camera)
    {
        if (camera is not null)
            world.RenderOrigin = ForcedOrigin ?? (FollowsCamera ? RenderOrigin.Follow(world.RenderOrigin, camera.Position) : Vector3.Zero);
    }

    /// <summary>
    /// Texture streaming phase 1 (ADR 0302): every frame, work out the finest mip level each drawn material texture and
    /// terrain layer needs (<see cref="TextureMipRequest"/>), for the dev overlay's Textures panel. Off by default (it costs
    /// a little CPU per drawn node); the panel turns it on while it is shown.
    /// </summary>
    internal bool TextureRequests { get; set; }

    // The main view's camera speed (lookahead) is tracked only while requests are on.
    private void BeginTextureRequests(SceneViewport root, ICamera? camera)
    {
        if (_meshes is not { } meshes)
            return;
        var requests = TextureRequests || TextureStreaming || meshes.Streamer.Entries.Count > 0;
        meshes.TextureRequests = requests;
        if (requests && camera is not null)
            meshes.BeginTextureRequests(camera.Position, root.Tree?.ProcessDeltaTime ?? 0f);
        else
            meshes.ResetTextureRequestCamera();
    }

    /// <summary>Fills <paramref name="report"/> with the resident textures and their latest requests (ADR 0302).</summary>
    internal void CollectTextureReport(TextureReport report)
    {
        if (_meshes is { } meshes)
            meshes.CollectTextureReport(report);
        else
        {
            report.Clear();
            report.Finish();
        }
    }

    // ADR 0217: over the UBO limits a world keeps the point and spot lights nearest the camera of the first view that
    // renders it this frame, before its shadow plan and lights UBOs read the lists. Every viewport owns its world, so the
    // selection is per view; the stamp keeps it to once per world per frame (the hysteresis compares frames).
    private void SelectLights(World3D world, ICamera? camera)
    {
        if (camera is null || world.Lights.SelectionStamp == _lightSelection)
            return;
        world.Lights.SelectionStamp = _lightSelection;
        world.Lights.SelectLights(camera.Position);
    }

    /// <summary>
    /// Writes the instances of every view the frame prepared (#363), then records the compute pre-skinning of every skinned <see cref="MeshInstance3D"/> the frame prepared (ADR 0207): each
    /// instance's joint palette goes into this frame slot's ring and a compute pass writes its posed vertices, which the
    /// shadow, prepass, picking and scene passes then draw. Call after <c>BeginFrame</c> with no render pass active, before
    /// <see cref="RenderShadows(SceneViewport)"/> (<see cref="Engine"/> does).
    /// </summary>
    public void SkinMeshes()
    {
        if (Vulkan is { FrameStarted: true } vk && !_disposed && _meshes is { } meshes)
        {
            meshes.WriteInstances(); // #363: before a game's own passes can change the tree
            using var zone = vk.GpuProfiler.Zone(vk.CurrentCommandBuffer, EngineMarkers.GpuSkinning);
            meshes.DispatchSkinning(vk.CurrentCommandBuffer);
        }
    }

    /// <summary>
    /// Records the GPU simulation of every <see cref="ParticleSimulationTarget.Gpu"/> emitter the frame queued (ADR 0303):
    /// their simulate and instance-write dispatches and their draw arguments, which the scene passes then draw. Call after
    /// <see cref="SkinMeshes"/> with no render pass active, before the <see cref="ComputeStage.BeforeShadows"/> passes
    /// (<see cref="Engine"/> does).
    /// </summary>
    public void SimulateParticles()
    {
        if (Vulkan is { FrameStarted: true } vk && !_disposed && _particles is { } particles)
            particles.Simulator.Dispatch(vk.CurrentCommandBuffer);
    }

    /// <summary>Skinned instances the last <see cref="SkinMeshes"/> dispatched (diagnostics, tests).</summary>
    public int SkinnedInstances => _meshes?.Skinner?.LastDispatchCount ?? 0;

    /// <summary>
    /// Adds <paramref name="pass"/> to <paramref name="stage"/> (docs/shaders/compute.md): it runs every frame after the passes
    /// added before it, until <see cref="RemoveComputePass"/>. Its kernel's pipeline and its buffers are created now. A
    /// later change to its bindings is picked up before the next frame.
    /// </summary>
    /// <exception cref="InvalidOperationException">The pass's setup has <see cref="ComputePass.Problems"/>, it is already
    /// added, or there is no Vulkan renderer.</exception>
    public void AddComputePass(ComputePass pass, ComputeStage stage)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var compute = Compute ?? throw new InvalidOperationException("Compute passes need the Vulkan renderer.");
        compute.Add(pass, stage);
    }

    /// <summary>Removes <paramref name="pass"/>; its descriptor sets are freed once frames in flight finish. False if it was not added.</summary>
    public bool RemoveComputePass(ComputePass pass) => _compute?.Remove(pass) ?? false;

    /// <summary>Compute dispatches the last frame recorded, both stages (diagnostics, tests).</summary>
    public int ComputeDispatches => _compute?.LastDispatchCount ?? 0;

    internal ComputeScheduler? Compute
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_compute is null && Vulkan is { } vk)
                _compute = new ComputeScheduler(vk);
            return _compute;
        }
    }

    /// <summary>
    /// Records <paramref name="stage"/>'s compute passes (no render pass active). <see cref="ComputeStage.BeforeShadows"/>
    /// first delivers the readbacks this frame slot's fence released; <see cref="ComputeStage.AfterPrepass"/> (run by
    /// <see cref="RenderPrepass"/>) ends with the frame's readback copies. <see cref="Engine"/> calls the first after
    /// <see cref="SkinMeshes"/>; it ends with the draw arguments of the GPU instance sources the frame prepared.
    /// </summary>
    public void RecordCompute(ComputeStage stage)
    {
        if (_compute is not { } compute || Vulkan is not { FrameStarted: true } vk || _disposed)
            return;
        var cb = vk.CurrentCommandBuffer;
        if (stage == ComputeStage.BeforeShadows)
            compute.DeliverReadbacks();
        compute.Record(stage, cb);
        if (stage == ComputeStage.BeforeShadows)
            _meshes?.RecordIndirectArgs(cb);
        if (stage == ComputeStage.AfterPrepass)
            compute.RecordReadbacks(cb);
    }

    // The shadow maps are shared (one set, one light-matrix ring region per frame): the main world uses them, unless it
    // has nothing to shadow; then the first rendering sub-viewport that asks for them (SubViewport.Shadows) gets them.
    private SubViewport? FindShadowView(SceneViewport root)
    {
        if (!ShadowsEnabled || root.World3D.HasVisuals)
            return null;
        foreach (var sub in _subViewports)
            if (sub.Shadows && ShouldRender(sub))
                return sub;
        return null;
    }

    /// <summary>
    /// Records the shadow maps for <paramref name="viewport"/>'s world. Call with the frame's command buffer open
    /// and no render pass active (<see cref="Engine"/> does, after <c>OnShadowPass</c>).
    /// </summary>
    /// <remarks>
    /// When the main world has nothing to shadow, the shadow maps go to the sub-viewport that asked for them
    /// (<see cref="SubViewport.Shadows"/>, e.g. the editor's view) instead.
    /// </remarks>
    public void RenderShadows(SceneViewport viewport)
    {
        ArgumentNullException.ThrowIfNull(viewport);
        if (Vulkan is not { FrameStarted: true } vk)
            return;
        if (!viewport.World3D.HasVisuals && ReferenceEquals(viewport, _root) && _shadowView is { IsLive: true } sub)
        {
            if (RenderShadows(vk, sub, sub.World3D, GetRenderCamera(sub, Extent(sub)), EnsureTargets(sub).Draws))
                _shadowViewRenderedFrame = vk.FrameNumber;
            return;
        }

        RenderShadows(vk, viewport, viewport.World3D, GetRenderCamera(viewport, vk.SwapchainExtent), _mainDraws);
    }

    // Records the shadow maps for world as seen by camera (view's); false when there was nothing to do.
    private bool RenderShadows(IVulkanContext vk, SceneViewport view, World3D world, ICamera? camera, MeshViewDraws draws)
    {
        if (!world.HasVisuals || Shadows is not { } shadows)
            return false;

        // The view's camera may lower the quality (issue #303); the shadow system changes only when the level does.
        var quality = ViewShadowQuality(ShadowQuality, view.CameraOverride is null ? view.ViewCamera : null);
        if (quality != _appliedShadowQuality)
        {
            shadows.Apply(ShadowQualitySettings.For(quality));
            _appliedShadowQuality = quality;
        }

        EnsureResources(world);
        MeshRenderer? meshes = null;
        if (world.HasGeometry && camera is not null)
        {
            meshes = Meshes!;
            meshes.Prepare(draws, world, camera, collectCasters: true); // no-op when PrepareFrame ran
        }

        // Visuals drawn one by one (Spine) have no bounds: they cast into every pass, posed for the view that collected
        // the casters (a billboarded SpineNode casts from the quad that view sees, ADR 0204).
        var unbounded = false;
        foreach (var visual in world.VisualList)
        {
            if (!visual.IsBatched && visual.CastShadows && visual.IsVisibleInTree())
            {
                visual.PrepareShadowCasting(camera);
                unbounded = true;
            }
        }

        var figures = world.SpineFigures is { HasCasters: true } any ? any : null;
        figures?.PrepareShadowCasting(camera);
        unbounded |= figures is not null;
        var casterBounds = meshes is null ? Aabb.Empty : draws.CasterBounds;
        vk.Frame.Origin = world.RenderOrigin; // the casters drawn one by one read it too
        shadows.RenderShadows(world.Lights, camera, casterBounds, new ShadowState(world.VisualList, meshes, draws, figures, unbounded),
            static (ShadowState s, in ShadowPass pass) =>
                (s.Meshes?.CullShadowCasters(s.Draws, pass) ?? false) | s.Unbounded, // always cull: it writes the instances
            static (ShadowState s, CommandBuffer cb) => s.Meshes?.RecordShadowCulls(s.Draws, cb),
            static (ShadowState s, CommandBuffer cb, in ShadowPass pass) =>
            {
                s.Meshes?.DrawShadowCasters(s.Draws, cb, pass);
                if (!s.Unbounded)
                    return;
                foreach (var visual in s.Visuals)
                {
                    if (visual.IsBatched || !visual.CastShadows || !visual.IsVisibleInTree())
                        continue;
                    if (pass.IsPoint)
                        visual.DrawShadowPoint(cb, pass.LightPosition, pass.LightRange);
                    else
                        visual.DrawShadow2D(cb);
                }

                s.Figures?.DrawShadow(cb, pass);
            });
        return true;
    }

    private readonly record struct ShadowState(List<VisualInstance3D> Visuals, MeshRenderer? Meshes, MeshViewDraws Draws, SpineFigures? Figures, bool Unbounded);

    /// <summary>
    /// Records the skies' offscreen work (<see cref="SkyEnvironment.Prepare"/>: the physical sky's LUTs), the
    /// <see cref="IPreSceneRenderer"/>s (UI panels), the offscreen views (every <see cref="SubViewport"/> in the tree) and the root view's object-ID pass when picks are pending.
    /// Call after the shadow pass, with no render pass active (<see cref="Engine"/> does).
    /// </summary>
    public void RenderOffscreen(SceneViewport root)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (Vulkan is not { FrameStarted: true } vk)
            return;
        var cb = vk.CurrentCommandBuffer;
        using var zone = vk.GpuProfiler.Zone(cb, EngineMarkers.GpuOffscreen); // G10: skies' LUTs, sub-viewports, picking
        root.World3D.ActiveEnvironment?.PrepareSky(this, cb); // ADR 0154: the physical sky's LUTs, before any pass draws a sky

        // Sky lighting first (ADR 0150): every view of a world binds its captured sky, then its reflection probes (ADR 0307).
        root.World3D.ActiveEnvironment?.UpdateSkyLighting(this, cb);
        UpdateReflectionProbes(vk, cb, root.World3D);
        foreach (var sub in _subViewports)
        {
            if (!ShouldRender(sub) || ReferenceEquals(sub.World3D, root.World3D))
                continue;
            sub.World3D.ActiveEnvironment?.PrepareSky(this, cb); // the physical sky's LUTs before its capture and its view
            sub.World3D.ActiveEnvironment?.UpdateSkyLighting(this, cb);
            UpdateReflectionProbes(vk, cb, sub.World3D);
        }

        // G11.5: world-space UI panels render into their textures before any view samples them (this frame's UI).
        vk.RecordPreScene(cb);

        var view = 1;
        foreach (var sub in _subViewports)
        {
            var colour = ShouldRender(sub);
            if (colour || NeedsObjectIds(sub))
            {
                if (view < FrameContext.MaxViews)
                {
                    view += RenderSubViewport(vk, cb, sub, view, colour);
                }
                else if (!_warnedTooManyViews)
                {
                    Log.Warning($"[Render] More than {FrameContext.MaxViews - 1} sub-viewports render per frame; the rest are skipped.");
                    _warnedTooManyViews = true;
                }
            }

            // Immediate mode, as in RenderMain: the frame's lines are consumed, or dropped when the view did not render.
            sub.ClearDebugVisuals();
        }

        // ADR 0307: one reflection probe face per world a frame, in the next free view.
        view += CaptureReflectionProbe(vk, cb, root.World3D, view);
        foreach (var sub in _subViewports)
            if (ShouldRender(sub) && !ReferenceEquals(sub.World3D, root.World3D))
                view += CaptureReflectionProbe(vk, cb, sub.World3D, view);

        vk.Frame.SetView(0, default);

        if (_rootPicker is { HasQueued: true } rootPicker && GetRenderCamera(root, vk.SwapchainExtent) is null)
            rootPicker.MissQueued(); // nothing to pick without a camera
        if (_rootPicker is { HasQueued: true } picker && GetRenderCamera(root, vk.SwapchainExtent) is { } camera)
        {
            var world = root.World3D;
            vk.Frame.Environment = world.GetFrameEnvironment();
            BindSkyLighting(vk.Frame, world, _mainDraws);
            vk.Frame.Begin(camera, world.Lights, shadows: true, MainDirectLights); // the main pass rewrites the same data
            var meshes = Meshes!;
            meshes.Prepare(_mainDraws, world, camera, collectCasters: ShadowsEnabled);
            // ADR 0174: the main view's frame set and viewport are at its render size; picks are in window pixels.
            using var pickZone = vk.GpuProfiler.Zone(cb, EngineMarkers.GpuPicking);
            picker.Render(cb, vk.RenderExtent, (meshes, _mainDraws, text: world.HasLabels ? Text3D : null, world, camera),
                static (s, c) =>
                {
                    s.meshes.DrawObjectIds(s._mainDraws, c);
                    s.text?.DrawObjectIds(s.world, s.camera, c); // ADR 0258: batched labels pick too
                },
                RenderScaling.ScaleOf(vk.RenderExtent, vk.SwapchainExtent));
        }
    }

    // colour: false renders only the object-ID pass (picks queued on a view whose colour updates are disabled). Returns
    // how many views it used: 2 for a post-processed view with debug visuals (their overlay pass has an unjittered camera).
    private int RenderSubViewport(IVulkanContext vk, CommandBuffer cb, SubViewport sub, int view, bool colour)
    {
        var extent = Extent(sub);
        var targets = EnsureTargets(sub);
        targets.Ensure(extent);
        var world = sub.World3D;
        var camera = GetRenderCamera(sub, extent);
        // ADR 0169: the view's own post-processing (its state was decided in PrepareFrame).
        var post = colour && camera is not null ? targets.Post : null;
        var prepass = post is not null && targets.Draws.Prepassed;
        var sun = post is not null ? SunFor(world, camera!, post.Settings) : default;

        var frame = vk.Frame;
        frame.SetView(view, extent);
        frame.ResetView(view);
        if (post is not null && (post.Needs & PostEffectNeeds.Jitter) != 0)
        {
            var index = TemporalJitter.SampleIndex(vk.FrameNumber);
            frame.SetViewJitter(view, TemporalJitter.NdcOffset(index, extent.Width, extent.Height), index);
        }

        post?.BeginFrame(cb, view, prepass, camera, sun); // before the view's set is bound: SSAO binds its output here
        MeshRenderer? meshes = null;
        if (camera is not null)
        {
            EnsureResources(world);
            // The shadow maps belong to the main world, unless this view owns them this frame (SubViewport.Shadows).
            // ADR 0171: while the view runs the volumetric fog, the analytic fog starts where it ends.
            // ADR 0297: while it runs the Volumetric cloud tier, the sky skips its Layer tier.
            frame.Environment = world.GetFrameEnvironment(post is { Settings.VolumetricFog.Active: true },
                post is { Settings.VolumetricClouds.Active: true });
            BindSkyLighting(frame, world, targets.Draws);
            frame.Begin(camera, world.Lights, shadows: ReferenceEquals(sub, _shadowView) && _shadowViewRenderedFrame == vk.FrameNumber,
                directLights: sub.DebugView != RenderDebugView.IndirectLight);
            meshes = world.HasGeometry ? Meshes : null;
            meshes?.Prepare(targets.Draws, world, camera, collectCasters: false, extent.Height);
        }

        if (prepass)
        {
            post!.BeginPrepass(cb);
            meshes?.DrawPrepass(targets.Draws, cb);
            post.EndPrepass(cb, view, camera!, sun);
        }

        if (colour)
        {
            var clear = sub.TransparentBg ? default : LinearClear(sub.ClearColor); // transparent black (Godot's transparent_bg)
            Span<ClearValue> clears = [new ClearValue { Color = clear }, new ClearValue { DepthStencil = DepthConvention.Clear }];
            targets.Hdr!.Begin(cb, clears, post?.SceneLoadPass ?? targets.Hdr.RenderPass);
            if (camera is not null)
            {
                DrawWorld(world, camera, meshes, targets.Draws, cb, targets.Hdr!, ref targets.WaterScene, ViewExposure(vk, post),
                    afterPost: post is not null);
                if (post is null)
                    DrawLines(vk, sub, camera, ViewExposure(vk, null));
            }

            targets.Hdr.End(cb); // explicit barrier: the compositor's tonemap samples the HDR image
        }

        var picker = targets.Picker;
        var views = 1;
        if (camera is null)
        {
            picker?.MissQueued();
        }
        else if ((sub.ObjectIds && colour) || picker is { HasQueued: true })
        {
            picker = targets.Picker ??= new ObjectIdPicker(vk, sub.Name);
            picker.Render(cb, extent, (meshes, targets.Draws, text: world.HasLabels ? Text3D : null, world, camera),
                static (s, c) =>
                {
                    s.meshes?.DrawObjectIds(s.Draws, c);
                    s.text?.DrawObjectIds(s.world, s.camera, c);
                });
        }

        if (!colour)
            return views;
        _compositor ??= new SubViewportCompositor(vk);
        if (post is not null)
        {
            post.Record(cb, view, camera, sun, _compositor);
            views += DrawAfterPost(vk, cb, sub, post, camera!, view + 1);
        }
        else
        {
            _compositor.Tonemap(cb, targets, keepAlpha: sub.TransparentBg);
        }

        if (sub.PendingCaptures is { Count: > 0 } captures)
        {
            var capture = targets.Capture ??= new SubViewportCapture(vk);
            foreach (var callback in captures)
                capture.Request(callback);
            captures.Clear();
        }

        targets.Capture?.Copy(cb, targets.Ldr!);
        targets.Presented = targets.Ldr!.GetColor(0); // ADR 0216: what materials showing the view sample from now on
        targets.RenderCount++;
        if (sub.UpdateMode == SubViewportUpdateMode.Once)
            sub.UpdateMode = SubViewportUpdateMode.Disabled;
        return views;
    }

    // ADR 0169: a post-processed sub-viewport's settings (its world's profile and lens, the current camera's lens, its own
    // anti-aliasing) and what its effects need, decided before its draws are prepared (the prepass marks them).
    private void UpdateSubPostState(SubViewport sub, IVulkanContext vk)
    {
        var targets = EnsureTargets(sub);
        if (!sub.PostProcessing || sub.TransparentBg || vk is not IPostProcessHost)
        {
            targets.RetirePost();
            targets.Draws.Prepassed = false;
            return;
        }

        if (!ShouldRender(sub))
        {
            targets.Draws.Prepassed = false; // an object-ID pass only: the post state (histories) is kept for later frames
            return;
        }

        targets.Ensure(Extent(sub));
        var post = targets.EnsurePost();
        var world = sub.World3D.ActiveEnvironment?.PostProcessSettings ?? PostProcessSettings.Default;
        if (sub.CameraOverride is null && sub.ViewCamera?.Attributes is { } attributes)
            world = attributes.ApplyTo(world);
        world = world.WithResolvedGlow();
        var contact = ContactShadowSettings.For(PrimaryShadowLight(sub.World3D.Lights),
            _shadows is { ContactShadows: true } && ReferenceEquals(sub, _shadowView));
        var settings = new PostEffectSettings(world, sub.AntiAliasing, sub.DebugView, Math.Clamp(sub.TaaSharpness, 0f, 1f))
        {
            ContactShadows = contact,
            VolumetricFog = (sub.World3D.ActiveEnvironment?.VolumetricFogSettings ?? default) with { Quality = VolumetricFogQuality },
            SsrQuality = WaterSsr,
            VolumetricClouds = sub.World3D.ActiveEnvironment?.VolumetricCloudSettings(CloudQuality) ?? default,
        };
        post.Settings = settings;
        post.ShadowDescriptors = _shadows;
        post.Needs = post.Effects.GetNeeds(settings);
        targets.Draws.Prepassed = (post.Needs & PostEffectNeeds.DepthPrepass) != 0;
    }

    // ADR 0160: the light shafts stream from the world's first directional light, seen by the view's camera.
    private static LightShaftsSun SunFor(World3D world, ICamera camera, in PostEffectSettings settings) =>
        settings.World.LightShaftsEnabled && world.Lights.DirectionalLights is [var sun, ..]
            ? LightShaftsSun.Compute(camera.ViewMatrix, camera.ProjectionMatrix, -sun.Direction)
            : default;

    // ADR 0169: the debug visuals of a post-processed view (grid, debug and overlay lines) after its effects, into its LDR
    // image against the scene depth, with an unjittered camera in their own view slot (when one is free). Returns the views
    // used (0 or 1).
    private int DrawAfterPost(IVulkanContext vk, CommandBuffer cb, SubViewport sub, SubViewportPost post, ICamera camera, int overlayView)
    {
        var world = sub.World3D;
        var any = sub.HasDebugVisuals || world.ReferenceGrids is { Any: true };
        if (!any)
        {
            foreach (var visual in world.VisualList)
            {
                if (visual.DrawsAfterPost && visual.IsVisibleInTree())
                {
                    any = true;
                    break;
                }
            }
        }

        if (!any)
            return 0;
        var frame = vk.Frame;
        var used = 0;
        if (overlayView < FrameContext.MaxViews)
        {
            frame.SetView(overlayView, Extent(sub));
            frame.ResetView(overlayView);
            frame.EnvironmentMaps = null;
            frame.Probes = null;
            frame.ReflectionProbes = null;
            frame.Decals = null;
            frame.Begin(camera, null, shadows: false);
            used = 1;
        }

        var pass = post.OverlayRenderPass;
        post.BeginOverlay(cb);
        foreach (var visual in world.VisualList)
            if (visual.DrawsAfterPost && visual.IsVisibleInTree())
                visual.DrawAfterPost(camera, pass);
        world.ReferenceGrids?.DrawAfterPost(camera, pass);
        if (sub.DebugLines.LineCount > 0)
            (_debugLines ??= new DebugLinesRenderer(vk)).DrawAfterPost(sub.DebugLines, camera, pass, overlay: false);
        if (sub.Gizmos.VertexCount > 0)
            (_gizmos ??= new GizmoRenderer(vk)).DrawAfterPost(sub.Gizmos, camera, pass, overlay: false);
        if (sub.OverlayLines.LineCount > 0)
            (_debugLines ??= new DebugLinesRenderer(vk)).DrawAfterPost(sub.OverlayLines, camera, pass, overlay: true);
        if (sub.OverlayGizmos.VertexCount > 0)
            (_gizmos ??= new GizmoRenderer(vk)).DrawAfterPost(sub.OverlayGizmos, camera, pass, overlay: true);

        post.EndOverlay(cb);
        return used;
    }

    // ADR 0163: the root world's post settings, what its enabled post effects need (the depth prepass, jitter) and the
    // projection jitter, decided before anything draws the main view this frame (PrepareFrame, again in RenderPrepass).
    private void UpdatePostState(SceneViewport root, IVulkanContext vk)
    {
        if (!root.IsTreeRoot)
            return;
        vk.PostProcess = RootPostProcess(root); // a struct copy
        var needs = PostEffectNeeds.None;
        if (vk is IPostProcessHost host)
        {
            if (_startDebugView != RenderDebugView.None)
            {
                host.DebugView = _startDebugView;
                _startDebugView = RenderDebugView.None;
            }

            host.ContactShadows = ContactShadowSettings.For(PrimaryShadowLight(root.World3D.Lights), _shadows is { ContactShadows: true });
            host.VolumetricFog = (root.World3D.ActiveEnvironment?.VolumetricFogSettings ?? default) with { Quality = VolumetricFogQuality }; // ADR 0171, 0276
            host.SsrQuality = WaterSsr; // ADR 0299: the water tier is the device's SSR tier
            host.VolumetricClouds = root.World3D.ActiveEnvironment?.VolumetricCloudSettings(CloudQuality) ?? default; // ADR 0297
            host.ShadowDescriptors = _shadows;
            needs = host.PostEffects.GetNeeds(host.PostSettings);
        }
        if (ForceDepthPrepass)
            needs |= PostEffectNeeds.DepthPrepass;
        if (ForceProjectionJitter)
            needs |= PostEffectNeeds.Jitter;
        _mainDraws.Prepassed = vk is IPostProcessHost && (needs & PostEffectNeeds.DepthPrepass) != 0;

        var frame = vk.Frame;
        if ((needs & PostEffectNeeds.Jitter) != 0)
        {
            // ADR 0174: in render pixels, with a cycle long enough for an upscaled view (16 samples at 0.75).
            var extent = vk.RenderExtent;
            var samples = RenderScaling.JitterSampleCount(RenderScaling.ScaleOf(extent, vk.SwapchainExtent));
            var index = TemporalJitter.SampleIndex(vk.FrameStarted ? vk.FrameNumber : vk.FrameNumber + 1, samples);
            frame.ProjectionJitter = TemporalJitter.NdcOffset(index, extent.Width, extent.Height);
            frame.JitterIndex = index;
        }
        else
        {
            frame.ProjectionJitter = default;
            frame.JitterIndex = 0;
        }
    }

    // The root world's environment for the main view (ADR 0171): while the main view runs the volumetric fog, the analytic
    // fog starts where the march ends; while it runs the Volumetric cloud tier, the sky skips its Layer tier (ADR 0297).
    private static FrameEnvironment MainEnvironment(World3D world, IVulkanContext vk) =>
        world.ActiveEnvironment?.GetFrameEnvironment(vk is IPostProcessHost { VolumetricFog.Active: true },
            vk is IPostProcessHost { VolumetricClouds.Active: true }) ?? default;

    // The light the shadow planner gives the cascades: the first directional light that casts shadows.
    private static DirectionalLight? PrimaryShadowLight(LightEnvironment lights)
    {
        var dirs = lights.DirectionalLights;
        var count = Math.Min(dirs.Count, ShaderLimits.MaxDirectionalLights);
        for (var i = 0; i < count; i++)
            if (dirs[i].CastsShadows)
                return dirs[i];
        return null;
    }

    // The root world's post settings (ADR 0124): its environment's, with the current camera's lens (ADR 0168:
    // Camera3D.Attributes replaces the environment's CameraAttributes). Struct copies, no allocation.
    private static PostProcessSettings RootPostProcess(SceneViewport root)
    {
        var post = root.World3D.ActiveEnvironment?.PostProcessSettings ?? PostProcessSettings.Default;
        if (root.CameraOverride is null && root.ViewCamera?.Attributes is { } attributes)
            post = attributes.ApplyTo(post);
        return post.WithResolvedGlow();
    }

    /// <summary>
    /// The main view's depth prepass and the post effects that run on it (ADR 0163). Call after
    /// <see cref="RenderOffscreen"/> and before the scene pass, with no render pass active (<see cref="Engine"/> does).
    /// When an enabled post effect needs it (SSAO, TAA, the velocity view) or <see cref="ForceDepthPrepass"/> is set,
    /// <paramref name="root"/>'s opaque and cutout geometry is drawn into the scene depth and a velocity buffer, the sky's
    /// velocity is filled in, and the <c>AfterPrepass</c> stage runs (SSAO); the scene pass then loads that depth.
    /// Otherwise it only starts the frame's post effects. Either way the <see cref="ComputeStage.AfterPrepass"/> compute
    /// passes run after it, then the frame's readback copies.
    /// </summary>
    public void RenderPrepass(SceneViewport root)
    {
        ArgumentNullException.ThrowIfNull(root);
        RenderMainPrepass(root);
        RecordCompute(ComputeStage.AfterPrepass);
    }

    private void RenderMainPrepass(SceneViewport root)
    {
        if (Vulkan is not { FrameStarted: true } vk || vk is not IPostProcessHost host || _disposed || !root.IsTreeRoot)
            return;
        UpdatePostState(root, vk);
        var camera = GetRenderCamera(root, vk.SwapchainExtent);
        var cameraId = camera is null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(camera);
        if (cameraId != _mainCameraId)
        {
            if (_mainCameraId != 0 && cameraId != 0)
                vk.Frame.ResetHistory(); // another camera: a cut (no motion vectors from the old one, a new TAA history)
            _mainCameraId = cameraId;
        }

        host.SetMainCamera(camera);
        host.TranslucentDraws = this;
        var prepass = _mainDraws.Prepassed && camera is not null;
        host.BeginPostFrame(prepass);
        if (!prepass)
            return;

        var world = root.World3D;
        EnsureResources(world);
        var frame = vk.Frame;
        frame.SetView(0, default);
        frame.Environment = MainEnvironment(world, vk);
        BindSkyLighting(frame, world, _mainDraws);
        frame.Begin(camera!, world.Lights, shadows: true, MainDirectLights); // the scene pass rewrites the same data
        MeshRenderer? meshes = null;
        if (world.HasGeometry)
        {
            meshes = Meshes!;
            meshes.Prepare(_mainDraws, world, camera!, collectCasters: ShadowsEnabled); // no-op when PrepareFrame ran
        }

        host.BeginPrepass();
        meshes?.DrawPrepass(_mainDraws, vk.CurrentCommandBuffer);
        host.EndPrepass();
        _prepassFrame = vk.FrameNumber;
        host.RecordAfterPrepass();
    }

    // Glass (#293) and the main view's batched labels: a world may hold either without the other, or no meshes at all.
    bool ITranslucentDepthAndVelocity.HasTranslucentDraws =>
        _prepassFrame == Vulkan?.FrameNumber &&
        (_meshes?.HasTranslucentDepthAndVelocity(_mainDraws) == true || _text3D?.HasDepthAndVelocity == true);

    void ITranslucentDepthAndVelocity.DrawTranslucent(CommandBuffer cb)
    {
        _meshes?.DrawTranslucentDepthAndVelocity(_mainDraws, cb); // nothing from a stale view
        _text3D?.DrawDepthAndVelocity(cb);
    }

    /// <summary>
    /// Draws <paramref name="viewport"/>'s world inside the main (HDR scene) render pass: writes the frame's shared
    /// set 0 (camera + the world's lights, <see cref="FrameContext.Begin(ICamera, LightEnvironment?)"/>), then the sky
    /// of its <see cref="WorldEnvironment"/>, the visuals and the batched meshes, then its
    /// <see cref="SceneViewport.DebugLines"/> (cleared afterwards, drawn or not). For the tree's root viewport it also
    /// queues the light and axis gizmos (<see cref="ShowLightGizmos"/>, <see cref="ShowAxisGizmo"/>) on
    /// <see cref="ScreenGizmos"/>. Nothing is drawn without an active camera.
    /// </summary>
    public void RenderMain(SceneViewport viewport)
    {
        ArgumentNullException.ThrowIfNull(viewport);
        try
        {
            if (Vulkan is not { FrameStarted: true } vk)
                return;

            // ADR 0124: the tonemap and glow of the tree's root world (a struct copy: no allocation).
            if (viewport.IsTreeRoot)
            {
                vk.PostProcess = RootPostProcess(viewport);
                vk.LightShaftsSun = default;
            }

            var camera = GetRenderCamera(viewport, vk.SwapchainExtent);
            if (viewport.IsTreeRoot)
            {
                (vk as IPostProcessHost)?.SetMainCamera(camera);
                // ADR 0163: prepassed pipelines only after this frame's prepass (a caller may skip RenderPrepass).
                if (_prepassFrame != vk.FrameNumber)
                    _mainDraws.Prepassed = false;
            }

            if (camera is null)
                return;

            var world = viewport.World3D;
            // ADR 0160: light shafts stream from the world's first directional light, the same sun as the physical sky's.
            if (viewport.IsTreeRoot && vk.PostProcess.LightShaftsEnabled && world.Lights.DirectionalLights is [var sun, ..])
                vk.LightShaftsSun = LightShaftsSun.Compute(camera.ViewMatrix, camera.ProjectionMatrix, -sun.Direction);
            EnsureResources(world);
            vk.Frame.SetView(0, default);
            vk.Frame.Environment = viewport.IsTreeRoot ? MainEnvironment(world, vk) : world.ActiveEnvironment?.FrameEnvironment ?? default;
            BindSkyLighting(vk.Frame, world, _mainDraws);
            vk.Frame.Begin(camera, world.Lights, shadows: true, !viewport.IsTreeRoot || MainDirectLights); // shared set 0: camera + lights, once per frame
            MeshRenderer? meshes = null;
            if (world.HasGeometry)
            {
                meshes = Meshes!;
                meshes.Prepare(_mainDraws, world, camera, collectCasters: ShadowsEnabled); // no-op when PrepareFrame ran
            }

            DrawWorld(world, camera, meshes, _mainDraws, vk.CurrentCommandBuffer, vk.SceneTarget, ref _mainWater,
                viewport.IsTreeRoot ? MainExposure(vk) : vk.Exposure);
            DrawLines(vk, viewport, camera, viewport.IsTreeRoot ? MainExposure(vk) : vk.Exposure);
            if (viewport.IsTreeRoot && (ShowLightGizmos || ShowAxisGizmo))
            {
                var size = new Vector2(vk.SwapchainExtent.Width, vk.SwapchainExtent.Height);
                if (ShowLightGizmos)
                    LightGizmos.Draw(ScreenGizmos, camera, size, world.Lights, GizmoScale);
                if (ShowAxisGizmo)
                    AxisGizmo.Draw(ScreenGizmos, camera, size, GizmoScale);
            }
        }
        finally
        {
            // Immediate mode: the frame's lines are consumed, or dropped when nothing could be drawn.
            viewport.ClearDebugVisuals();
        }
    }

    // The world's sky lighting for the next FrameContext.Begin: the captured cubes (set 0), the light probe volume
    // (ADR 0170) and the lights UBO's ambient energy and environment flags; and the view's decals (G6.5).
    private void BindSkyLighting(FrameContext frame, World3D world, MeshViewDraws draws)
    {
        frame.Origin = world.RenderOrigin;
        frame.Decals = draws.Decals;
        var environment = world.ActiveEnvironment;
        var maps = environment?.SkyLightingMaps;
        // ADR 0307: with captured reflection probes, binding 2 is their atlas (cube 0 the sky) instead of the sky's cube.
        var reflections = world.ReflectionAtlas is { Count: > 0 } atlas ? atlas : null;
        frame.EnvironmentMaps = reflections?.Maps ?? maps;
        frame.ReflectionProbes = reflections;
        frame.Probes = ProbeBinding(world);
        frame.TerrainMacro = MacroBinding(world);
        world.Lights.AmbientEnergy = environment?.AmbientEnergy ?? 1f;
        world.Lights.EnvironmentFlags = environment?.EnvironmentFlags(maps) ?? 0;
    }

    // The world's light probe volume on the GPU (uploaded the first frame it is used and whenever its data changes), or
    // null. No allocation once uploaded.
    private ProbeVolumeBinding? ProbeBinding(World3D world)
    {
        if ((world.ProbeVolume ?? world.EntityProbes) is not { } volume || Vulkan is not { } vk || volume.RenderData is not { } data || data.ToTexture() is not { } texture)
            return null;
        if (volume.Gpu is null || !ReferenceEquals(volume.Gpu.Texture, texture))
        {
            volume.Gpu?.Dispose(); // deletion-queued
            volume.Gpu = new Texture3DGpu(vk, texture);
            volume.TrackRenderResources(this);
        }

        var generation = volume.Gpu.Generation;
        if (!volume.Gpu.Update() || volume.Gpu.Gpu is not { } gpu)
            return null;
        // The relight's (#261) published slices: their bounce slabs; the re-bake's (#311): the whole slices (its visibility
        // changed too; whole slices upload straight from the texels). Unless the whole volume was just uploaded.
        if (volume.TakeDirtySlices(out var z0, out var z1, out var visibility) && volume.Gpu.Generation == generation)
        {
            if (visibility)
                volume.Gpu.UploadRegion(0, ProbeGrid.Slabs * data.CountY, z0, z1);
            else
                volume.Gpu.UploadRegion(data.CountY, 3 * data.CountY, z0, z1);
        }
        return ProbeVolumeBinding.For(data, gpu, volume.Gpu.Generation, volume.Energy, volume.SkyOcclusion, volume.OcclusionTintLinear);
    }

    // The world's terrain macro texture on the GPU (ADR 0175; uploaded the first frame it is used and after every re-bake),
    // or null. No allocation once uploaded. The terrain is translated, never rotated or scaled.
    private TerrainMacroBinding? MacroBinding(World3D world)
    {
        if (world.MacroGround is not { MacroTexture: { } macro } terrain || Vulkan is not { } vk)
            return null;
        if (terrain.MacroGpu is null || !ReferenceEquals(terrain.MacroGpu.Texture, macro.Texture))
        {
            terrain.MacroGpu?.Dispose(); // deletion-queued
            terrain.MacroGpu = new Texture2DArrayGpu(vk, macro.Texture, TextureColorSpace.Linear);
            terrain.TrackRenderResources(this);
        }

        if (!terrain.MacroGpu.Update() || terrain.MacroGpu.Gpu is not { } gpu)
            return null;
        var origin = terrain.Position;
        var inverse = 1f / macro.SizeMeters;
        return new TerrainMacroBinding(gpu.Descriptor, terrain.MacroGpu.Generation + ((long)RuntimeHelpers.GetHashCode(terrain) << 32),
            new Vector4(origin.X, origin.Z, inverse, inverse),
            new Vector4(origin.Y + macro.HeightMin, macro.HeightStep, macro.Resolution, 1f));
    }

    // The viewport's debug lines and gizmos (depth-tested), then its overlay lines and gizmos (always on top).
    // exposure: the view's effective exposure (gizmo lines that ignore exposure divide by it, ADR 0257).
    private void DrawLines(IVulkanContext vk, SceneViewport viewport, ICamera camera, float exposure)
    {
        if (!viewport.HasDebugVisuals)
            return;
        if (viewport.DebugLines.LineCount > 0)
            (_debugLines ??= new DebugLinesRenderer(vk)).Draw(viewport.DebugLines, camera);
        if (viewport.Gizmos.VertexCount > 0)
            (_gizmos ??= new GizmoRenderer(vk)).Draw(viewport.Gizmos, camera, overlay: false, exposure);
        if (viewport.OverlayLines.LineCount > 0)
            (_debugLines ??= new DebugLinesRenderer(vk)).Draw(viewport.OverlayLines, camera, overlay: true);
        if (viewport.OverlayGizmos.VertexCount > 0)
            (_gizmos ??= new GizmoRenderer(vk)).Draw(viewport.OverlayGizmos, camera, overlay: true, exposure);
    }

    // afterPost: a post-processed sub-viewport, whose debug visuals (DrawsAfterPost) draw after its effects instead.
    // target / scene: the view's HDR target, inside its scene pass, and its scene copy for refracting water (ADR 0173).
    /// <summary>
    /// The exposure the main view's tonemap applies this frame (manual × the world's × auto exposure, as last read back):
    /// what <see cref="Label3D.IgnoreExposure"/> and <see cref="UiPanel3D.IgnoreExposure"/> divide by (ADR 0257). 1 without Vulkan.
    /// </summary>
    public float MainViewExposure => Vulkan is { } vk ? MainExposure(vk) : 1f;

    /// <summary>The exposure the view showing <paramref name="viewport"/>'s world applies (see <see cref="MainViewExposure"/>).</summary>
    internal float ExposureOf(SceneViewport? viewport)
    {
        if (Vulkan is not { } vk)
            return 1f;
        if (viewport is SubViewport sub && !viewport.IsTreeRoot)
            return ViewExposure(vk, sub.Targets?.Post);
        return MainExposure(vk);
    }

    private static float MainExposure(IVulkanContext vk) => (vk as IPostProcessHost)?.EffectiveExposure ?? vk.Exposure;

    private static float ViewExposure(IVulkanContext vk, SubViewportPost? post) => post?.EffectiveExposure ?? vk.Exposure;

    // exposure: the view's effective exposure (IgnoreExposure labels divide by it, ADR 0257).
    private void DrawWorld(World3D world, ICamera camera, MeshRenderer? meshes, MeshViewDraws draws, CommandBuffer cb,
        RenderTarget target, ref WaterSceneTextures? scene, float exposure, bool afterPost = false)
    {
        world.ActiveEnvironment?.DrawSky(this, camera);
        if (!afterPost)
            world.ReferenceGrids?.Draw(camera);
        var opaqueDrawn = meshes is null;
        var transparentVisuals = false;
        foreach (var visual in world.VisualList)
        {
            if (visual.IsBatched || !visual.IsVisibleInTree() || (afterPost && visual.DrawsAfterPost))
                continue;
            if (visual.DrawsTransparent)
            {
                transparentVisuals = true; // ADR 0206: blended particles go after the blended meshes
                continue;
            }

            if (!opaqueDrawn && visual.RenderPriority >= 0)
            {
                meshes!.DrawOpaque(draws, cb);
                opaqueDrawn = true;
            }

            visual.Draw(camera, world.Lights);
        }

        if (world.SpineFigures is { Any: true } figures)
        {
            if (!opaqueDrawn)
                meshes!.DrawOpaque(draws, cb); // which their edges blend over
            opaqueDrawn = true;
            figures.Draw(camera, world.Lights);
        }

        world.EntityParticles?.Draw(camera, blended: false);
        if (meshes is not null)
        {
            if (!opaqueDrawn)
                meshes.DrawOpaque(draws, cb);

            // ADR 0173: refracting water reads what the opaque half drew: split the scene pass around a scene copy.
            if (draws.SceneReaders > 0 && target.Depth is { } depth)
            {
                scene ??= new WaterSceneTextures(Vulkan!, meshes.SceneSetLayout, depth.Format, target.Description.Name);
                scene.SplitScenePass(cb, target);
                draws.Scene = scene;
            }

            meshes.WaterSsr = WaterSsr;
            meshes.WaterSsrMaxDistance = WaterSsrMaxDistance;
            meshes.DrawTransparent(draws, cb);
        }

        if (transparentVisuals)
        {
            foreach (var visual in world.VisualList)
                if (!visual.IsBatched && visual.DrawsTransparent && visual.IsVisibleInTree() && !(afterPost && visual.DrawsAfterPost))
                    visual.Draw(camera, world.Lights);
        }

        world.EntityParticles?.Draw(camera, blended: true);

        // ADR 0258: the batched labels last (cutouts, blended back to front, then no-depth-test ones on top).
        if (world.HasLabels)
            Text3D?.Draw(world, camera, cb, exposure, mainView: ReferenceEquals(draws, _mainDraws) && draws.Prepassed);

        // #486: water's depth last, so the blended draws above tested the depth without the surface.
        meshes?.DrawDepthAfterBlended(draws, cb);
        draws.Scene = null;
    }

    // ── Picking ────────────────────────────────────────────────────────────────

    /// <summary>
    /// What is under pixel (<paramref name="x"/>, <paramref name="y"/>) of the main view (framebuffer pixels, origin
    /// top-left): the next frame renders an object-ID pass and copies the pixel; the task completes on the render
    /// thread once that frame has finished on the GPU (a couple of frames later). Never stalls a frame.
    /// </summary>
    public Task<PickResult> PickAsync(int x, int y)
    {
        var completion = new TaskCompletionSource<PickResult>();
        if (RootPicker() is { } picker)
            picker.Request(x, y, completion);
        else
            completion.SetResult(PickResult.Miss);
        return completion.Task;
    }

    /// <summary>Queues a pick of the main view and returns a handle to poll with <see cref="TryGetPickResult(PickHandle, out PickResult)"/>.</summary>
    public PickHandle RequestPick(int x, int y) => RootPicker()?.Request(x, y, null) ?? default;

    /// <summary>The result of <see cref="RequestPick(int, int)"/> once ready (true once per handle).</summary>
    public bool TryGetPickResult(PickHandle handle, out PickResult result)
    {
        result = default;
        return _rootPicker is not null && _rootPicker.TryTake(handle, out result);
    }

    internal Task<PickResult> PickAsync(SubViewport viewport, int x, int y)
    {
        var completion = new TaskCompletionSource<PickResult>();
        if (Vulkan is { } vk && !_disposed)
            (EnsureTargets(viewport).Picker ??= new ObjectIdPicker(vk, viewport.Name)).Request(x, y, completion);
        else
            completion.SetResult(PickResult.Miss);
        return completion.Task;
    }

    internal Task<PickResult[]> PickRegionAsync(SubViewport viewport, int x, int y, int width, int height)
    {
        if (Vulkan is not { } vk || _disposed)
            return Task.FromResult<PickResult[]>([]);
        var completion = new TaskCompletionSource<PickResult[]>();
        (EnsureTargets(viewport).Picker ??= new ObjectIdPicker(vk, viewport.Name)).RequestRegion(x, y, width, height, completion);
        return completion.Task;
    }

    internal PickHandle RequestPick(SubViewport viewport, int x, int y) =>
        Vulkan is { } vk && !_disposed ? (EnsureTargets(viewport).Picker ??= new ObjectIdPicker(vk, viewport.Name)).Request(x, y, null) : default;

    internal PickHandle RequestPickRegion(SubViewport viewport, int x, int y, int width, int height) =>
        Vulkan is { } vk && !_disposed
            ? (EnsureTargets(viewport).Picker ??= new ObjectIdPicker(vk, viewport.Name)).RequestRegion(x, y, width, height)
            : default;

    internal static bool TryGetPickRegionResult(SubViewport viewport, PickHandle handle, List<Node> nodes) =>
        viewport.Targets?.Picker is { } picker && picker.TryTakeRegion(handle, nodes);

    internal static bool TryGetPickResult(SubViewport viewport, PickHandle handle, out PickResult result)
    {
        result = default;
        return viewport.Targets?.Picker is { } picker && picker.TryTake(handle, out result);
    }

    private ObjectIdPicker? RootPicker() =>
        _rootPicker ??= Vulkan is { } vk && !_disposed ? new ObjectIdPicker(vk, "main view") : null;

    // Results are gathered first and completed afterwards: awaiting code continues inline (no synchronization
    // context) and may pick again or change the tree.
    private void CollectPicks()
    {
        _rootPicker?.Collect(_root?.Tree, _root?.Tree?.WorldOrNull, _pickCompletions, _regionCompletions);
        foreach (var sub in _subViewportsWithTargets)
        {
            sub.Targets?.Picker?.Collect(sub.Tree, sub.CanvasEntities?.World ?? sub.Tree?.WorldOrNull, _pickCompletions, _regionCompletions);
            sub.Targets?.Capture?.Collect(_captureCompletions);
        }

        if (_captureCompletions.Count > 0)
        {
            var captures = _captureCompletions.ToArray();
            _captureCompletions.Clear();
            foreach (var (callback, capture) in captures)
                callback(capture);
        }

        if (_regionCompletions.Count > 0)
        {
            var regions = _regionCompletions.ToArray();
            _regionCompletions.Clear();
            foreach (var finish in regions)
                finish();
        }

        if (_pickCompletions.Count == 0)
            return;
        var completions = _pickCompletions.ToArray();
        _pickCompletions.Clear();
        foreach (var (completion, result) in completions)
            completion.TrySetResult(result);
    }

    private static bool NeedsObjectIds(SubViewport sub) => sub.IsLive && sub.Targets?.Picker is { HasQueued: true };

    /// <summary>A freed sub-viewport (its targets are already disposed).</summary>
    internal void ForgetSubViewport(SubViewport viewport)
    {
        _subViewports.Remove(viewport);
        _subViewportsWithTargets.Remove(viewport);
    }

    // ── Helpers ────────────────────────────────────────────────────────────────

    private static bool ShouldRender(SubViewport sub) =>
        !sub.Disable3D && sub.UpdateMode != SubViewportUpdateMode.Disabled && sub.Width > 0 && sub.Height > 0 && sub is { IsLive: true, HasNoCamera: false };

    private static Extent2D Extent(SubViewport sub) => new((uint)Math.Max(1, sub.Width), (uint)Math.Max(1, sub.Height));

    private SubViewportTargets EnsureTargets(SubViewport sub)
    {
        if (sub.Targets is null)
        {
            _compositor ??= new SubViewportCompositor(Vulkan!);
            sub.Targets = new SubViewportTargets(Vulkan!, _compositor, sub.Name);
            sub.TargetsOwner = this;
            _subViewportsWithTargets.Add(sub);
        }

        return sub.Targets;
    }

    private static ClearColorValue LinearClear(System.Drawing.Color c)
    {
        var linear = ColorSpace.SrgbToLinear(new Vector3(c.R, c.G, c.B) / 255f);
        return new ClearColorValue(linear.X, linear.Y, linear.Z, c.A / 255f);
    }

    /// <summary>
    /// The camera <see cref="RenderMain"/> uses for <paramref name="viewport"/>: its <see cref="SceneViewport.CameraOverride"/>,
    /// else the 3D camera, then the 2D one.
    /// </summary>
    public static ICamera? GetRenderCamera(SceneViewport viewport, Extent2D extent)
    {
        ArgumentNullException.ThrowIfNull(viewport);
        var aspect = extent.Height == 0 ? 1f : (float)extent.Width / extent.Height;
        if (viewport.CameraOverride is { } overrideCamera)
        {
            if (overrideCamera is PerspectiveCamera perspective)
                perspective.AspectRatio = aspect;
            return overrideCamera;
        }

        if (viewport.ViewCamera is { } camera3D)
            return camera3D.SyncRenderCamera(aspect);
        if (viewport.ActiveCamera2D is { } camera2D)
            return camera2D.SyncRenderCamera(new Vector2(extent.Width, extent.Height));
        return viewport.EntityCamera2D?.SyncRenderCamera();
    }

    // Visuals that entered the tree before the server existed (or while it was absent) get resources lazily.
    private void EnsureResources(World3D world)
    {
        foreach (var visual in world.VisualList)
            if (!visual.HasRenderResources)
                visual.EnsureRenderResources(this);
    }

    /// <summary>
    /// Releases what nodes still hold (nodes not freed before shutdown), the offscreen views' targets, the mesh
    /// renderer, then the shadow system.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        foreach (var owner in _owners.ToArray())
            owner.ReleaseRenderResourcesForShutdown();
        _owners.Clear();
        _debugLines?.Dispose();
        _debugLines = null;
        _gizmos?.Dispose();
        _gizmos = null;
        _screenGizmosRenderer?.Dispose();
        _screenGizmosRenderer = null;
        foreach (var sub in _subViewportsWithTargets)
        {
            sub.Targets?.Dispose();
            sub.Targets = null;
        }

        _subViewportsWithTargets.Clear();
        _subViewports.Clear();
        _rootPicker?.Dispose();
        _rootPicker = null;
        _mainWater?.Dispose();
        _mainWater = null;
        _mainDraws.Clear();
        _compositor?.Dispose();
        _compositor = null;
        _compute?.Dispose();
        _compute = null;
        _meshes?.Dispose();
        _meshes = null;
        _particles?.Dispose();
        _particles = null;
        _text3D?.Dispose();
        _text3D = null;
        _shadows?.Dispose();
        _shadows = null;
        _disposed = true;
    }
}
