using DrawingColor = System.Drawing.Color;
using System.Drawing;
using Silk.NET.Vulkan;

namespace MainframeEngine;


/// <summary>When a <see cref="SubViewport"/> renders.</summary>
public enum SubViewportUpdateMode : byte
{
    /// <summary>Every frame.</summary>
    Always,

    /// <summary>Never (the last image stays).</summary>
    Disabled,

    /// <summary>On the next frame, then switches to <see cref="Disabled"/>.</summary>
    Once,
}

/// <summary>
/// An offscreen view (Godot's <c>SubViewport</c>): its children live in their own <see cref="SceneViewport.World3D"/>
/// and are rendered with the sub-viewport's camera into its own targets before the main pass — HDR colour + depth
/// (<see cref="SceneImage"/>, <see cref="DepthImage"/>), the tonemapped sRGB-encoded result (<see cref="ColorImage"/>,
/// usable as a texture, e.g. in the UI) and, with <see cref="ObjectIds"/>, an
/// object-ID target for picking. The editor viewport is one of these.
/// </summary>
/// <remarks>
/// Limits: there is one set of shadow maps, used by the main world; a sub-viewport world is lit without shadows unless
/// it sets <see cref="Shadows"/> and the main world has nothing to shadow (the editor). At most
/// <see cref="FrameContext.MaxViews"/> - 1 sub-viewports render per frame.
/// </remarks>
[EditorIcon("device-desktop")]
public class SubViewport : SceneViewport
{
    private RenderServer? _server;

    /// <summary>The tree that an <see cref="OffscreenView"/> has this drawn for, in which it is no node; null otherwise.</summary>
    internal SceneTree? DrawnFor { get; private set; }

    /// <summary>In a tree, or drawn for one.</summary>
    internal bool IsLive => IsInsideTree || DrawnFor is not null;

    /// <summary>It is not drawn for now, and its picture stays: the entity it is seen through has no camera to use.</summary>
    internal bool HasNoCamera { get; set; }

    /// <summary>The canvas renderer that has its picture when it is 2D.</summary>
    internal VulkanCanvasRenderer? CanvasRenderer => (Tree ?? DrawnFor)?.Servers.Get<CanvasServer>()?.Renderer;

    /// <summary>Has it drawn from now on without being in the tree; null for no longer, which lets go of the picture.</summary>
    internal void DrawFor(SceneTree? tree)
    {
        if (ReferenceEquals(tree, DrawnFor))
            return;
        _server?.RemoveSubViewport(this);
        DrawnFor = tree;
        _server = tree?.Servers.Render;
        _server?.AddSubViewport(this);
        if (tree is null)
            ReleaseTargets();
    }

    private void ReleaseTargets()
    {
        Targets?.Dispose();
        Targets = null;
        TargetsOwner?.ForgetSubViewport(this);
        TargetsOwner = null;
    }

    /// <summary>Size of the targets in pixels.</summary>
    [Export(Range = "1,8192,1")]
    public int Width { get; set; } = 512;

    [Export(Range = "1,8192,1")]
    public int Height { get; set; } = 512;

    /// <summary>Background where nothing is drawn (sRGB); the world's sky draws over it.</summary>
    [Export]
    public DrawingColor ClearColor { get; set; } = DrawingColor.FromArgb(255, 46, 46, 51);

    [Export]
    public SubViewportUpdateMode UpdateMode { get; set; }

    /// <summary>
    /// No 3D (Godot's <c>disable_3d</c>): the view is 2D only — the canvas server draws its canvas into its own target
    /// (<see cref="GetTexture"/>) before the main canvas, and the render server skips its 3D passes.
    /// </summary>
    [Export]
    public bool Disable3D { get; set; }

    /// <summary>
    /// The view clears to transparent black (Godot's <c>transparent_bg</c>) instead of its clear colour: a 2D view's
    /// canvas, and a 3D view's scene, whose alpha the tonemap then keeps (ADR 0136) — rendered objects over a
    /// transparent background, e.g. item icons saved with <see cref="CaptureImage"/>.
    /// </summary>
    [Export]
    public bool TransparentBg { get; set; }

    /// <summary>
    /// Copies the view's image (tonemapped, sRGB-encoded RGBA8, the size of the view) to the CPU after it next renders
    /// and passes it to <paramref name="onCaptured"/> on the main thread a frame or two later (Godot's
    /// <c>get_texture().get_image()</c>; ADR 0136). The view must render: <see cref="UpdateMode"/> Always or Once.
    /// Nothing is delivered outside a renderer (headless).
    /// </summary>
    public void CaptureImage(Action<FrameCapture> onCaptured)
    {
        ArgumentNullException.ThrowIfNull(onCaptured);
        (PendingCaptures ??= []).Add(onCaptured);
    }

    /// <summary>Captures requested before the render server picked them up.</summary>
    internal List<Action<FrameCapture>>? PendingCaptures { get; private set; }

    /// <summary>
    /// The view's colour as a texture (Godot's <c>get_texture()</c>) for canvas items and 3D materials (ADR 0216); one per view.
    /// </summary>
    public Texture2D GetTexture() => _texture ??= Texture2D.FromViewport(this);

    private Texture2D? _texture;

    /// <summary><see cref="GetTexture"/> if somebody asked for it.</summary>
    internal Texture2D? TextureOrNull => _texture;

    /// <summary>
    /// Render shadow maps for this view's world. The engine has one set of shadow maps: the main world uses it whenever it
    /// has visuals; otherwise the first rendering sub-viewport with this set gets it (the editor's view of the edited
    /// scene). Other sub-viewports are lit without shadows.
    /// </summary>
    [Export]
    public bool Shadows { get; set; }

    /// <summary>Also render the object-ID target every frame (hover/picking in tools). Picks work without it.</summary>
    [Export]
    public bool ObjectIds { get; set; }

    /// <summary>
    /// Run the post-processing of the view's world (ADR 0169): its <see cref="SceneEnvironment.PostProcess"/> profile and
    /// lens — SSAO, auto exposure, glow, light shafts, depth of field, the tonemap curve, the colour grade, film effects —
    /// and <see cref="AntiAliasing"/>, with the view's own effect instances and histories. Debug visuals (the
    /// <see cref="Ecs.ReferenceGrid"/>, <see cref="SceneViewport.DebugLines"/>, <see cref="SceneViewport.OverlayLines"/>) are drawn
    /// after the effects, neither graded nor blurred. Off by default: the view gets the engine tonemap alone. Ignored with
    /// <see cref="TransparentBg"/> (the post chain writes opaque images). The editor's scene view turns it on.
    /// </summary>
    [Export]
    public bool PostProcessing { get; set; }

    /// <summary>
    /// A renderer debug view for this view (ADR 0275; not saved): <see cref="RenderDebugView.Velocity"/> and
    /// <see cref="RenderDebugView.AmbientOcclusion"/> replace its final image while its post-processing runs
    /// (<see cref="PostProcessing"/>), <see cref="RenderDebugView.IndirectLight"/> draws it without direct lights. The
    /// editor's View menu sets it on a scene's view; the main window's is <see cref="RenderServer.DebugView"/>.
    /// </summary>
    public RenderDebugView DebugView { get; set; }

    /// <summary>
    /// The view's anti-aliasing when <see cref="PostProcessing"/> is on (Godot's <c>screen_space_aa</c> / <c>use_taa</c>
    /// per viewport; the main view uses <c>rendering.antiAliasing</c>). TAA jitters only this view.
    /// </summary>
    [Export]
    public AntiAliasing AntiAliasing { get; set; }

    /// <summary>The sharpen after TAA (0–1; 0 = none), like <c>rendering.taaSharpness</c> for the main view.</summary>
    [Export(Range = "0,1,0.01")]
    public float TaaSharpness { get; set; } = IVulkanContext.DefaultTaaSharpness;

    /// <summary>The render server's state for this view (targets, draw lists).</summary>
    internal SubViewportTargets? Targets { get; set; }

    /// <summary>The server that created <see cref="Targets"/> (told when the view is freed).</summary>
    internal RenderServer? TargetsOwner { get; set; }

    /// <summary>Tonemapped, sRGB-encoded colour (<c>R8G8B8A8_UNORM</c>, sampled); null until first rendered.</summary>
    public GpuImage? ColorImage => Targets?.Ldr?.GetColor(0);

    /// <summary>
    /// The render target holding <see cref="ColorImage"/> (null until first rendered). It is resized in place, so it
    /// can be published once to the game UI (<see cref="UiServer.RegisterTexture(string, RenderTarget, int, UiTextureConversion)"/>,
    /// <c>engine://name</c>) and followed across resizes.
    /// </summary>
    public RenderTarget? ColorTarget => Targets?.Ldr;

    /// <summary>Linear HDR colour (<c>R16G16B16A16_SFLOAT</c>, sampled); null until first rendered.</summary>
    public GpuImage? SceneImage => Targets?.Hdr?.GetColor(0);

    /// <summary>Depth of the colour pass (sampled); null until first rendered.</summary>
    public GpuImage? DepthImage => Targets?.Hdr?.Depth;

    /// <summary>The object-ID target (<c>R32_UINT</c>, transfer source); null until an ID pass ran.</summary>
    public GpuImage? ObjectIdImage => Targets?.Picker?.Target?.GetColor(0);

    /// <summary>Times the view has been rendered.</summary>
    public long RenderCount => Targets?.RenderCount ?? 0;

    /// <summary>
    /// What is under pixel (<paramref name="x"/>, <paramref name="y"/>) of the view (origin top-left), read back
    /// from the GPU a couple of frames later without stalling. Completes on the render thread.
    /// </summary>
    public Task<PickResult> PickAsync(int x, int y) =>
        _server?.PickAsync(this, x, y) ?? Task.FromResult(PickResult.Miss);

    /// <summary>Queues a pick and returns a handle to poll with <see cref="TryGetPickResult"/>.</summary>
    public PickHandle RequestPick(int x, int y) => _server?.RequestPick(this, x, y) ?? default;

    /// <summary>
    /// Queues a rectangle pick (view pixels, origin top-left; clamped to the view): every entity that shows in
    /// it — the visible meshes, not those hidden behind others — read back a couple of frames later like
    /// <see cref="RequestPick"/>, through one transient GPU buffer (editor box selection). Poll with
    /// <see cref="TryGetPickRegionResult"/>.
    /// </summary>
    public PickHandle RequestPickRegion(int x, int y, int width, int height) =>
        _server?.RequestPickRegion(this, x, y, width, height) ?? default;

    /// <summary>What is in a rectangle, as <see cref="RequestPickRegion"/>, for an <see cref="OffscreenView"/>.</summary>
    internal Task<PickResult[]> PickRegionAsync(int x, int y, int width, int height) =>
        _server?.PickRegionAsync(this, x, y, width, height) ?? Task.FromResult<PickResult[]>([]);

    /// <summary>
    /// Appends the distinct entities of a <see cref="RequestPickRegion"/> to <paramref name="entities"/> once it is ready
    /// (true only once; those despawned meanwhile are left out).
    /// </summary>
    public bool TryGetPickRegionResult(PickHandle handle, List<Ecs.Entity> entities)
    {
        ArgumentNullException.ThrowIfNull(entities);
        return _server is not null && RenderServer.TryGetPickRegionResult(this, handle, entities);
    }

    /// <summary>The result of <see cref="RequestPick"/> once it is ready (taken: true only once).</summary>
    public bool TryGetPickResult(PickHandle handle, out PickResult result)
    {
        result = default;
        return _server is not null && RenderServer.TryGetPickResult(this, handle, out result);
    }

    /// <summary>
    /// How the subtree behaves while the tree is in <see cref="SceneTree.EditMode"/> (the editor's Simulate, G7.5):
    /// <see cref="ViewportSimulation.Running"/> runs it as a game — every process and lifecycle callback, game scripts
    /// included, and its physics spaces step — and <see cref="ViewportSimulation.Paused"/> pauses that subtree alone.
    /// Input is never dispatched to it. Set it before adding children (their enter and ready callbacks follow it); a
    /// change while inside the tree (Running ↔ Paused) applies to the subtree at once. Not saved.
    /// </summary>
    public ViewportSimulation Simulation
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            if (Tree is not { } tree)
                return;
            tree.UpdateSimulation(this);
            PropagateSimulation();
        }
    }

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        _server = Tree?.Servers.Render;
        _server?.AddSubViewport(this);
        Tree?.UpdateSimulation(this);
    }

    protected override void OnExitTree()
    {
        _server?.RemoveSubViewport(this);
        _server = null;
        Tree?.RemoveSimulation(this);
        base.OnExitTree();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            ReleaseTargets();

        base.Dispose(disposing);
    }
}

/// <summary>
/// GPU state of a <see cref="SubViewport"/>: HDR scene target (compatible with the main scene pass, so every scene
/// pipeline draws into it), the LDR tonemapped target, an optional object-ID picker, the tonemap descriptor set and, with
/// <see cref="SubViewport.PostProcessing"/>, the view's post-processing (<see cref="Post"/>, ADR 0169).
/// </summary>
internal sealed class SubViewportTargets : IDisposable
{
    private readonly IVulkanContext _ctx;
    private readonly SubViewportCompositor _compositor;
    private DescriptorSet _tonemapSet;
    private bool _disposed;

    public SubViewportTargets(IVulkanContext ctx, SubViewportCompositor compositor, string name)
    {
        _ctx = ctx;
        _compositor = compositor;
        Name = name;
    }

    public string Name { get; }
    public RenderTarget? Hdr { get; private set; }
    public RenderTarget? Ldr { get; private set; }
    public ObjectIdPicker? Picker { get; set; }
    public SubViewportCapture? Capture { get; set; }
    public MeshViewDraws Draws { get; } = new();
    public long RenderCount { get; set; }

    /// <summary>
    /// The LDR colour image the view last finished drawing, or null before its first frame and from a resize until the view
    /// draws again: what 3D materials sample (ADR 0216), always in <c>SHADER_READ_ONLY_OPTIMAL</c> when they do.
    /// </summary>
    public GpuImage? Presented { get; set; }

    /// <summary>The view's post-processing at its current size (null while <see cref="SubViewport.PostProcessing"/> is off).</summary>
    public SubViewportPost? Post { get; private set; }

    /// <summary>The view's scene copy for refracting water (ADR 0173), created the first frame it draws some.</summary>
    public WaterSceneTextures? WaterScene;

    /// <summary>The view's post-processing for its current size: a new one after a resize (the old one is retired).</summary>
    public SubViewportPost EnsurePost()
    {
        var extent = Hdr!.Extent;
        if (Post is { } post && post.Extent.Width == extent.Width && post.Extent.Height == extent.Height)
            return post;
        RetirePost();
        return Post = new SubViewportPost(_ctx, this);
    }

    /// <summary>Drops the post-processing; it is disposed once the frames that used it have finished.</summary>
    public void RetirePost()
    {
        if (Post is null)
            return;
        _ctx.Deletions.EnqueueDispose(Post);
        Post = null;
    }
    public DescriptorSet TonemapSet => _tonemapSet;

    /// <summary>Creates or resizes the targets; rewrites the tonemap set when images change.</summary>
    public void Ensure(Extent2D extent)
    {
        var changed = false;
        if (Hdr is null)
        {
            Hdr = new RenderTarget(_ctx, new RenderTargetDesc($"{Name} (HDR)",
                [RenderTargetAttachment.Sampled(VulkanRenderer.SceneColorFormat)], MeshRenderer.FindDepthFormat(_ctx), SampleDepth: true), extent);
            Ldr = new RenderTarget(_ctx, SubViewportCompositor.LdrTargetDesc(Name), extent);
            changed = true;
        }
        else
        {
            changed |= Hdr.Resize(extent);
            changed |= Ldr!.Resize(extent);
        }

        if (!changed)
            return;

        // The old image is on its way to the deletion queue: materials prepared from now on wait for the new one, those
        // prepared earlier this frame keep sampling the old one, which outlives the frame.
        Presented = null;
        _compositor.FreeSet(_tonemapSet);
        _tonemapSet = _compositor.AllocateSet(Hdr.GetColor(0).View);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        // The retired post keeps these targets until the deletion queue disposes it, frames later: drop the last frame's
        // draws now, so they do not keep the view's nodes (game code's, across an editor code reload) alive.
        Draws.Clear();
        RetirePost();
        WaterScene?.Dispose();
        WaterScene = null;
        _compositor.FreeSet(_tonemapSet);
        _tonemapSet = default;
        Picker?.Dispose();
        Picker = null;
        Capture?.Dispose();
        Capture = null;
        Hdr?.Dispose();
        Ldr?.Dispose();
        Hdr = Ldr = null;
        Presented = null;
    }
}
