using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Baked sky occlusion and bounce light for a region (ADR 0170, G8e.1; Unreal's volumetric lightmap + sky occlusion, a
/// static cousin of Godot's <c>LightmapGI</c> probes): a grid of probes, each storing how much of the sky it sees in every
/// direction (SH L1) and the light bounced to it off the terrain, trees, rocks and props (SH L1 RGB). Every lit surface in
/// the world samples the probes at its position (trilinear), so shade under a canopy sees a tenth of the sky an open
/// glade sees and takes the green-brown of what surrounds it; reflections there are occluded too. The first visible
/// volume with data in a world is used.
/// </summary>
/// <remarks>
/// <para><b>Baking.</b> <see cref="Bake"/> (the editor's Bake Lighting button, or code) traces the world on the CPU,
/// every core (<see cref="ProbeBaker"/>): the terrain's height field, trees as branch capsules plus a leaf-density grid,
/// <see cref="GIMode.Static"/> meshes, the first directional light and the sky. The result is <see cref="Data"/>; save it
/// with <see cref="LightProbeData.Save"/> (a <c>.mfres</c> plus a <c>.mfprobes</c> file). A bake is for one sun direction;
/// moving the sun far, or a boulder, makes it stale. With <see cref="Relight"/> the bounce follows a
/// <see cref="MainframeEngine.DayNightCycle"/> instead (ADR 0300).</para>
/// <para><b>Changed geometry.</b> <see cref="Invalidate"/> re-bakes only the probes near a region that changed (a building
/// placed or removed), in the background and spread over frames (#311, ADR 0310).</para>
/// <para><b>Stale bakes.</b> <see cref="LightProbeData.BakeHash"/> hashes everything the bake read. With
/// <see cref="BakeWhenStale"/>, a volume whose data is missing or does not match the scene bakes in the background when
/// it is ready (generated levels, like the Forest's valley). A stale bake keeps rendering until the new one replaces it;
/// a missing one renders without probes until it is done.</para>
/// <para><b>Layout.</b> <see cref="ProbeLayout.Box"/>: a grid over <see cref="Size"/> around the node at
/// <see cref="ProbeSpacing"/>. <see cref="ProbeLayout.TerrainFollowing"/>: an XZ grid over <see cref="Size"/> with
/// <see cref="LayerHeights"/> above the terrain under each column. The grid is axis-aligned: the node's rotation is
/// ignored.</para>
/// </remarks>
[Tool]
[EditorIcon("bulb")]
public sealed class LightProbeVolume : Node3D, ILightProbes, IRenderResourceOwner, IProbeBakeOwner
{
    private RenderServer? _server;
    private World3D? _world;
    private readonly ProbeBaking _baking;
    private MainframeEngine.DayNightCycle? _cycle;

    /// <summary>A volume of 32 by 16 by 32 m without a bake.</summary>
    public LightProbeVolume() => _baking = new ProbeBaking(this);

    /// <summary>What the entities have as a resource.</summary>
    internal LightProbeBakeSettings BakeSettings { get; } = new();

    /// <summary>The box the probes fill, centred on the node (metres).</summary>
    [Export]
    public Vector3 Size { get; set; } = new(32f, 16f, 32f);

    [Export]
    public ProbeLayout Layout
    {
        get => BakeSettings.Layout;
        set => BakeSettings.Layout = value;
    }

    /// <summary>Metres between probes (terrain-following: Y unused).</summary>
    [Export]
    public Vector3 ProbeSpacing
    {
        get => BakeSettings.ProbeSpacing;
        set => BakeSettings.ProbeSpacing = value;
    }

    /// <summary>Terrain-following: the layers' heights above the ground (metres, increasing, at most eight).</summary>
    [Export]
    public float[] LayerHeights
    {
        get => BakeSettings.LayerHeights;
        set => BakeSettings.LayerHeights = value;
    }

    /// <summary>Terrain-following: the terrain to follow (empty: the first <see cref="Terrain3D"/> in the scene).</summary>
    [Export]
    public NodePath Terrain { get; set; } = "";

    /// <summary>
    /// Terrain-following: the ground height at world (x, z), for a ground that is not a <see cref="Terrain3D"/> (a generated
    /// mesh, a heightmap). Wins over <see cref="Terrain"/>. Code only (a delegate is not serialised); sampled on the main
    /// thread once per column when a bake starts and when the bake hash is checked, never on a worker. Null: the terrain,
    /// else flat layers at the node's height (with a warning).
    /// </summary>
    public Func<float, float, float>? GroundHeight
    {
        get => BakeSettings.GroundHeight;
        set => BakeSettings.GroundHeight = value;
    }

    /// <summary>Rays per probe for the sky visibility.</summary>
    [Export(Range = "16,4096,1")]
    public int RaysPerProbe
    {
        get => BakeSettings.RaysPerProbe;
        set => BakeSettings.RaysPerProbe = value;
    }

    /// <summary>Bounce passes (0: sky occlusion only).</summary>
    [Export(Range = "0,8,1")]
    public int Bounces
    {
        get => BakeSettings.Bounces;
        set => BakeSettings.Bounces = value;
    }

    /// <summary>Scales the bounce light (an art control; 1 is physical).</summary>
    [Export(Range = "0,4,0.01")]
    public float Energy { get; set; } = 1f;

    /// <summary>
    /// How much of the baked sky occlusion applies (an art control, Unreal's sky light occlusion strength): 1 is the bake,
    /// 0 the sky light everywhere as without a volume (the bounce still adds).
    /// </summary>
    [Export(Range = "0,1,0.01")]
    public float SkyOcclusion { get; set; } = 1f;

    /// <summary>
    /// The colour of the occluded sky light that <see cref="SkyOcclusion"/> below 1 leaves (sRGB; Unreal's sky light
    /// occlusion tint): under a canopy, the light its leaves scatter in place of the blocked sky. White: the sky's own
    /// colour.
    /// </summary>
    [Export]
    public System.Drawing.Color OcclusionTint { get; set; } = System.Drawing.Color.White;

    /// <summary><see cref="OcclusionTint"/> in linear RGB (what the shaders read).</summary>
    internal Vector3 OcclusionTintLinear => ColorSpace.SrgbToLinear(new Vector3(OcclusionTint.R, OcclusionTint.G, OcclusionTint.B) / 255f);

    /// <summary>The bake (null: none yet; the world renders as without a volume).</summary>
    [Export]
    public LightProbeData? Data
    {
        get;
        set
        {
            field = value;
            _baking.DataChanged();
        }
    }

    /// <summary>
    /// Relight the bounce as a <see cref="MainframeEngine.DayNightCycle"/>'s sun moves (#261, ADR 0300): the bake keeps
    /// its rays' hits and the sun's visibility along the cycle's path, its hash leaves out the time of day, and the volume
    /// re-integrates the bounce on the job workers, <see cref="RelightProbesPerFrame"/> probes a frame. Needs a cycle
    /// (<see cref="DayNightCycle"/>); without one the volume warns and stays static. The relight data lives in memory, so a
    /// relightable volume bakes when it loads (<see cref="BakeWhenStale"/>).
    /// </summary>
    [Export]
    public bool Relight
    {
        get => BakeSettings.Relight;
        set => BakeSettings.Relight = value;
    }

    /// <summary>Relight: rays per probe kept for the relight (memory ≈ 16 bytes per hit; about 60 % of rays hit outdoors).</summary>
    [Export(Range = "8,64,1")]
    public int RelightRays
    {
        get => BakeSettings.RelightRays;
        set => BakeSettings.RelightRays = value;
    }

    /// <summary>Relight: probes re-integrated per frame (whole z slices; a sweep of the grid takes CountZ / slices frames).</summary>
    [Export(Range = "64,65536,1")]
    public int RelightProbesPerFrame
    {
        get => BakeSettings.RelightProbesPerFrame;
        set => BakeSettings.RelightProbesPerFrame = value;
    }

    /// <summary>Relight: the cycle whose sun the bounce follows (empty: the first <see cref="MainframeEngine.DayNightCycle"/> in the scene).</summary>
    [Export]
    public NodePath DayNightCycle
    {
        get;
        set
        {
            field = value;
            _cycle = null;
        }
    } = "";

    /// <summary>Bake in the background when ready if <see cref="Data"/> is missing or stale (levels generated at load).</summary>
    [Export]
    public bool BakeWhenStale { get; set; }

    /// <summary>
    /// <see cref="Invalidate"/>: probes traced per batch on the job workers, a batch at most every frame (the next waits
    /// for the last, so a slow batch stretches over frames instead of stalling one).
    /// </summary>
    [Export(Range = "1,65536,1")]
    public int RebakeProbesPerFrame
    {
        get => BakeSettings.RebakeProbesPerFrame;
        set => BakeSettings.RebakeProbesPerFrame = value;
    }

    /// <summary>A bake in the background is running.</summary>
    public bool IsBaking => _baking.IsBaking;

    /// <summary>An <see cref="Invalidate"/>d region has probes not yet re-baked.</summary>
    public bool IsRebaking => _baking.IsRebaking;

    /// <summary>Raised on the main thread when every <see cref="Invalidate"/>d region is re-baked.</summary>
    [Signal]
    public event Action? Rebaked;

    /// <summary>
    /// Geometry changed inside <paramref name="region"/> (world space; a building placed, removed or moved: call for its old
    /// and new bounds): re-bake the probes near it (#311, ADR 0310). The volume takes the probes inside the region grown
    /// by its height (where it can shade the sky down to 45°) plus one probe spacing (the blur and the trilinear filter)
    /// on every side, captures the scene on its next process, builds the bake's scene on a task and traces those probes on
    /// the job workers, <see cref="RebakeProbesPerFrame"/> at a time: sky visibility first (published as soon as it is
    /// done), then the bounce passes. Regions that arrive meanwhile wait for the next capture. A volume with no
    /// <see cref="Data"/> ignores it (its first bake sees the geometry); one with a bake in the background re-bakes after
    /// it lands. With <see cref="Relight"/> the region's relight rays are re-recorded and the relight takes over. The
    /// <see cref="LightProbeData.BakeHash"/> is kept: a re-bake is not a full bake, so the data stays stale for the editor.
    /// </summary>
    public void Invalidate(Aabb region)
    {
        _baking.Invalidate(region);
        SetProcess(true);
    }

    /// <summary>The probes <see cref="Invalidate"/>(<paramref name="region"/>) re-bakes are those inside this box.</summary>
    public static Aabb RebakeRegion(Aabb region, ProbeGrid grid) => ProbeBaking.RebakeRegion(region, grid);

    /// <summary>Progress of the running bake, 0 … 1.</summary>
    public float BakeProgress => _baking.Progress;

    /// <summary>Why the last background bake failed (null when it did not).</summary>
    public string? LastBakeError => _baking.LastError;

    /// <summary>The last bake this node made (null before one).</summary>
    public ProbeBakeResult? LastBake => _baking.LastBake;

    /// <summary>Raised on the main thread when a background bake finished and its data is in <see cref="Data"/>.</summary>
    [Signal]
    public event Action? Baked;

    // ── Render-server state ───────────────────────────────────────────────────────────────────────────────────
    internal Texture3DGpu? Gpu { get; set; }

    Texture3DGpu? ILightProbes.Gpu
    {
        get => Gpu;
        set => Gpu = value;
    }

    LightProbeData? ILightProbes.RenderData => RenderData;

    Vector3 ILightProbes.OcclusionTintLinear => OcclusionTintLinear;

    void ILightProbes.TrackRenderResources(RenderServer server) => TrackRenderResources(server);

    bool ILightProbes.TakeDirtySlices(out int z0, out int z1, out bool visibility) => TakeDirtySlices(out z0, out z1, out visibility);

    /// <summary>The probe grid this node's settings describe (ground heights come from the bake).</summary>
    public ProbeGrid ResolveGrid() => _baking.ResolveGrid();

    /// <summary>The bake's settings from the exports.</summary>
    public ProbeBakeSettings ResolveSettings() => _baking.ResolveSettings();

    /// <summary>The cycle the relight follows: <see cref="DayNightCycle"/>, else the first in the scene (null: none).</summary>
    internal MainframeEngine.DayNightCycle? FindCycle() =>
        _cycle is { Tree: { } tree } known && ReferenceEquals(tree, Tree) ? known : _cycle = MainframeEngine.DayNightCycle.Find(this, DayNightCycle);

    /// <inheritdoc cref="ProbeBaking.PrepareBake"/>
    internal (ProbeBakeScene Scene, ProbeGrid Grid, string Hash) PrepareBake() => _baking.PrepareBake();

    /// <summary>
    /// The hash a bake of the scene as it is now would store (<see cref="LightProbeData.BakeHash"/>): its inputs hashed
    /// without building the bake's proxies, so checking a committed bake is cheap. Reads nodes: call on the main thread.
    /// </summary>
    public string CurrentBakeHash() => _baking.CurrentBakeHash();

    /// <summary>
    /// True when <see cref="Data"/> has coefficients baked from the scene as it is now (and, relighting, the relight data
    /// the bake keeps in memory).
    /// </summary>
    public bool IsBakeCurrent() => _baking.IsBakeCurrent();

    /// <summary>
    /// Bakes now on the calling thread (every core helps) and stores the result in <see cref="Data"/> (in memory: save it
    /// with <see cref="LightProbeData.Save"/>).
    /// </summary>
    public ProbeBakeResult Bake(IProgress<float>? progress = null, CancellationToken cancellation = default) => _baking.Bake(progress, cancellation);

    /// <summary>
    /// Starts a bake in the background: the nodes are read now, on the main thread (cheap: transforms, placements, the
    /// terrain's cells), and the bake scene is built and baked on a task; the node takes the data when it is done (its
    /// next process) and raises <see cref="Baked"/>. A running bake is cancelled first.
    /// </summary>
    public void BakeInBackground()
    {
        _baking.BakeInBackground();
        SetProcess(true);
    }

    /// <summary>Cancels a running background bake.</summary>
    public void CancelBake() => _baking.CancelBake();

    // The scene this volume belongs to: its ancestors up to the viewport that shows it (an editor tab's world, the game's
    // root viewport), and the entities of the same world.
    void IProbeBakeOwner.Read(ProbeBakeSceneBuilder scene)
    {
        if (Layout == ProbeLayout.TerrainFollowing && !Terrain.IsEmpty && GetNodeOrNull<Terrain3D>(Terrain) is { Data: not null } terrain)
            scene.AddTerrain(terrain); // the one to follow, before any other the walk finds
        Node root = this;
        while (root.Parent is { } parent and not SceneViewport)
            root = parent;
        scene.AddTree(root);
        if (Tree is { WorldOrNull: { } world } tree && ReferenceEquals(GetWorld3D(), tree.Root.World3D))
            scene.AddWorld(world, tree.Root.World3D.OriginCell);
    }

    bool IProbeBakeOwner.TryGetSun(out ProbeSun sun)
    {
        if (FindCycle() is not { } cycle)
        {
            sun = default;
            return false;
        }

        var radiance = cycle.Sun.Light is { } light ? light.LinearColor * light.Intensity : Vector3.Zero;
        sun = new ProbeSun(ProbeSunPath.Of(cycle), cycle.SunSteps, cycle.StepTimeOfDay, radiance);
        return true;
    }

    Vector3 IProbeBakeOwner.Centre => GlobalPosition;

    LightProbeBakeSettings IProbeBakeOwner.Settings => BakeSettings;

    SceneEnvironment? IProbeBakeOwner.Environment => GetWorld3D()?.ActiveEnvironment;

    void IProbeBakeOwner.OnBaked() => Baked?.Invoke();

    void IProbeBakeOwner.OnRebaked() => Rebaked?.Invoke();

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        _world = GetWorld3D();
        _world?.AddProbeVolume(this);
    }

    protected override void OnExitTree()
    {
        _baking.Stop();
        _cycle = null;
        _world?.RemoveProbeVolume(this);
        _world = null;
        ReleaseGpu();
        base.OnExitTree();
    }

    protected override void OnReady()
    {
        base.OnReady();
        SetProcess(BakeWhenStale || Relight);
    }

    protected override void OnProcess(in GameTime gameTime)
    {
        _baking.Update();
        if (!_baking.IsBusy)
            SetProcess(false);
    }

    /// <summary>What bakes for it, as for an entity.</summary>
    internal ProbeBaking Baking => _baking;

    /// <inheritdoc cref="ProbeBaking.PendingBake"/>
    internal Task<ProbeBakeResult>? PendingBake => _baking.PendingBake;

    /// <inheritdoc cref="ProbeBaking.Relighter"/>
    internal ProbeRelighter? Relighter => _baking.Relighter;

    /// <inheritdoc cref="ProbeBaking.Rebaker"/>
    internal ProbeRebaker? Rebaker => _baking.Rebaker;

    /// <inheritdoc cref="ProbeBaking.RebakeTerrain"/>
    internal ProbeBakeSceneBuilder.TerrainCache? RebakeTerrain => _baking.RebakeTerrain;

    /// <inheritdoc cref="ProbeBaking.RebakeCache"/>
    internal ProbeBakeSceneBuilder.SceneCache? RebakeCache => _baking.RebakeCache;

    /// <inheritdoc cref="ProbeBaking.TakeDirtySlices"/>
    internal bool TakeDirtySlices(out int z0, out int z1, out bool visibility) => _baking.TakeDirtySlices(out z0, out z1, out visibility);

    /// <summary>Called by the render server when it uploads the volume, so a shutdown with the node alive frees it.</summary>
    internal void TrackRenderResources(RenderServer server)
    {
        if (ReferenceEquals(_server, server))
            return;
        _server?.Untrack(this);
        _server = server;
        server.Track(this);
    }

    private void ReleaseGpu()
    {
        Gpu?.Dispose(); // deletion-queued: frames in flight keep it
        Gpu = null;
        _server?.Untrack(this);
        _server = null;
    }

    void IRenderResourceOwner.ReleaseRenderResourcesForShutdown()
    {
        Gpu?.Dispose();
        Gpu = null;
        _server = null;
    }

    /// <summary>The data the renderer binds: <see cref="Data"/> when it has coefficients.</summary>
    internal LightProbeData? RenderData => Data is { HasData: true } data ? data : null;
}
