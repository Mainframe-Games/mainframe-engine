using System.Diagnostics;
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
public sealed class LightProbeVolume : Node3D, ILightProbes, IRenderResourceOwner
{
    private RenderServer? _server;
    private World3D? _world;
    private Task<ProbeBakeResult>? _pending;
    private CancellationTokenSource? _cancel;
    private bool _checked;
    private bool _warnedNoGround;
    private bool _warnedNoCycle;
    private ProbeRelighter? _relighter;
    private MainframeEngine.DayNightCycle? _cycle;
    private long _cycleSteps = -1;
    private int _dirtyZ0 = int.MaxValue, _dirtyZ1 = int.MinValue;
    private bool _dirtyVisibility;
    private ProbeRebaker? _rebaker;
    private readonly List<Aabb> _invalidated = [];
    private Task<ProbeBakeScene>? _rebakeScene;
    private ProbeBakeSettings? _rebakeSettings;
    private bool _wasRebaking;
    private ProbeBakeSceneBuilder.SceneCache? _rebakeCache;

    /// <summary>The box the probes fill, centred on the node (metres).</summary>
    [Export]
    public Vector3 Size { get; set; } = new(32f, 16f, 32f);

    [Export]
    public ProbeLayout Layout { get; set; } = ProbeLayout.Box;

    /// <summary>Metres between probes (terrain-following: Y unused).</summary>
    [Export]
    public Vector3 ProbeSpacing { get; set; } = new(2f, 2f, 2f);

    /// <summary>Terrain-following: the layers' heights above the ground (metres, increasing, at most eight).</summary>
    [Export]
    public float[] LayerHeights { get; set; } = [0.3f, 1.2f, 2.5f, 4.5f, 7.5f, 12f, 18f, 27f];

    /// <summary>Terrain-following: the terrain to follow (empty: the first <see cref="Terrain3D"/> in the scene).</summary>
    [Export]
    public NodePath Terrain { get; set; } = "";

    /// <summary>
    /// Terrain-following: the ground height at world (x, z), for a ground that is not a <see cref="Terrain3D"/> (a generated
    /// mesh, a heightmap). Wins over <see cref="Terrain"/>. Code only (a delegate is not serialised); sampled on the main
    /// thread once per column when a bake starts and when the bake hash is checked, never on a worker. Null: the terrain,
    /// else flat layers at the node's height (with a warning).
    /// </summary>
    public Func<float, float, float>? GroundHeight { get; set; }

    /// <summary>Rays per probe for the sky visibility.</summary>
    [Export(Range = "16,4096,1")]
    public int RaysPerProbe { get; set; } = 256;

    /// <summary>Bounce passes (0: sky occlusion only).</summary>
    [Export(Range = "0,8,1")]
    public int Bounces { get; set; } = 3;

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
            _checked = false;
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
    public bool Relight { get; set; }

    /// <summary>Relight: rays per probe kept for the relight (memory ≈ 16 bytes per hit; about 60 % of rays hit outdoors).</summary>
    [Export(Range = "8,64,1")]
    public int RelightRays { get; set; } = 32;

    /// <summary>Relight: probes re-integrated per frame (whole z slices; a sweep of the grid takes CountZ / slices frames).</summary>
    [Export(Range = "64,65536,1")]
    public int RelightProbesPerFrame { get; set; } = 1024;

    /// <summary>Relight: the cycle whose sun the bounce follows (empty: the first <see cref="MainframeEngine.DayNightCycle"/> in the scene).</summary>
    [Export]
    public NodePath DayNightCycle { get; set; } = "";

    /// <summary>Bake in the background when ready if <see cref="Data"/> is missing or stale (levels generated at load).</summary>
    [Export]
    public bool BakeWhenStale { get; set; }

    /// <summary>
    /// <see cref="Invalidate"/>: probes traced per batch on the job workers, a batch at most every frame (the next waits
    /// for the last, so a slow batch stretches over frames instead of stalling one).
    /// </summary>
    [Export(Range = "1,65536,1")]
    public int RebakeProbesPerFrame { get; set; } = 64;

    /// <summary>A bake in the background is running.</summary>
    public bool IsBaking => _pending is { IsCompleted: false };

    /// <summary>An <see cref="Invalidate"/>d region has probes not yet re-baked.</summary>
    public bool IsRebaking => _invalidated.Count > 0 || _rebakeScene is not null || _rebaker is { IsIdle: false } || _rebaker is { MarkedCount: > 0 };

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
        _invalidated.Add(region);
        SetProcess(true);
    }

    /// <summary>The probes <see cref="Invalidate"/>(<paramref name="region"/>) re-bakes are those inside this box.</summary>
    public static Aabb RebakeRegion(Aabb region, ProbeGrid grid)
    {
        var spacing = MathF.Max(grid.Spacing.X, grid.Spacing.Z);
        if (grid.Layout == ProbeLayout.Box)
            spacing = MathF.Max(spacing, grid.Spacing.Y);
        var reach = new Vector3(MathF.Max(region.Max.Y - region.Min.Y, spacing) + spacing);
        return new Aabb(region.Min - reach, region.Max + reach);
    }

    /// <summary>Progress of the running bake, 0 … 1.</summary>
    public float BakeProgress { get; private set; }

    /// <summary>Why the last background bake failed (null when it did not).</summary>
    public string? LastBakeError { get; private set; }

    /// <summary>The last bake this node made (null before one).</summary>
    public ProbeBakeResult? LastBake { get; private set; }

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
    public ProbeGrid ResolveGrid()
    {
        var spacing = Vector3.Max(ProbeSpacing, new Vector3(0.1f));
        var size = Vector3.Max(Size, Vector3.Zero);
        var min = GlobalPosition - size * 0.5f;
        var countX = Math.Max(1, (int)MathF.Floor(size.X / spacing.X) + 1);
        var countZ = Math.Max(1, (int)MathF.Floor(size.Z / spacing.Z) + 1);
        if (Layout == ProbeLayout.TerrainFollowing)
        {
            var layers = LayerHeights.Length == 0 ? [0.5f] : LayerHeights.Take(ProbeGrid.MaxLayers).ToArray();
            return new ProbeGrid(ProbeLayout.TerrainFollowing, new Vector3(min.X, GlobalPosition.Y, min.Z), spacing, countX, layers.Length, countZ, layers);
        }

        var countY = Math.Max(1, (int)MathF.Floor(size.Y / spacing.Y) + 1);
        return new ProbeGrid(ProbeLayout.Box, min, spacing, countX, countY, countZ, []);
    }

    /// <summary>The bake's settings from the exports.</summary>
    public ProbeBakeSettings ResolveSettings() => new()
    {
        RaysPerProbe = Math.Max(16, RaysPerProbe),
        Bounces = Math.Max(0, Bounces),
        SunPath = RelightPath(),
        RelightRays = RelightRays,
    };

    // The cycle's sun path when relighting (null: static; Relight without a cycle warns once).
    private ProbeSunPath? RelightPath()
    {
        if (!Relight)
            return null;
        if (FindCycle() is { } cycle)
            return ProbeSunPath.Of(cycle);
        if (!_warnedNoCycle)
        {
            _warnedNoCycle = true;
            Log.Warning($"[Probes] '{Name}': Relight is on but the scene has no DayNightCycle; the volume bakes and stays static.");
        }

        return null;
    }

    /// <summary>The cycle the relight follows: <see cref="DayNightCycle"/>, else the first in the scene (null: none).</summary>
    internal MainframeEngine.DayNightCycle? FindCycle() => MainframeEngine.DayNightCycle.Find(this, DayNightCycle);

    /// <summary>
    /// The bake scene of this volume's tree (its root's descendants) and the hash a current bake would have. Reads nodes:
    /// call on the main thread.
    /// </summary>
    internal (ProbeBakeScene Scene, ProbeGrid Grid, string Hash) PrepareBake()
    {
        var grid = ResolveGrid();
        var settings = ResolveSettings();
        var scene = BuildScene(CaptureInputs(grid, out var ground), Name, settings.SunPath is not null);
        return (scene, grid, ProbeBaker.Hash(scene.ContentHash, grid, settings, ground));
    }

    // Main thread: what a bake reads from the nodes (cheap); BuildScene does the heavy part on any thread. The ground
    // height function is sampled here, so the game's code never runs on a worker.
    private ProbeBakeInputs CaptureInputs(ProbeGrid grid, out float[]? ground)
    {
        var inputs = ProbeBakeSceneBuilder.Capture(SceneRoot(), FollowedTerrain());
        ground = SampleGround(grid);
        if (grid.Layout == ProbeLayout.TerrainFollowing && ground is null && !inputs.HasTerrain && !_warnedNoGround)
        {
            _warnedNoGround = true;
            Log.Warning($"[Probes] '{Name}': terrain-following with no ground: no GroundHeight function and no Terrain3D, so " +
                        "every column stands on the node's height. Set GroundHeight (any heightfield) or add a Terrain3D.");
        }

        return inputs;
    }

    // The ground under each column from GroundHeight (terrain-following with a function; else null: the bake finds it).
    private float[]? SampleGround(ProbeGrid grid)
    {
        if (grid.Layout != ProbeLayout.TerrainFollowing || GroundHeight is not { } height)
            return null;
        var ground = new float[grid.ColumnCount];
        for (var z = 0; z < grid.CountZ; z++)
            for (var x = 0; x < grid.CountX; x++)
                ground[grid.Column(x, z)] = height(grid.Origin.X + x * grid.Spacing.X, grid.Origin.Z + z * grid.Spacing.Z);
        return ground;
    }

    private static ProbeBakeScene BuildScene(ProbeBakeInputs inputs, string name, bool relightable)
    {
        var scene = inputs.Build(excludeLighting: relightable);
        Log.Info($"[Probes] '{name}': bake scene: {scene.Describe()}.");
        return scene;
    }

    /// <summary>
    /// The hash a bake of the scene as it is now would store (<see cref="LightProbeData.BakeHash"/>): its inputs hashed
    /// without building the bake's proxies, so checking a committed bake is cheap. Reads nodes: call on the main thread.
    /// </summary>
    public string CurrentBakeHash()
    {
        var grid = ResolveGrid();
        var settings = ResolveSettings();
        return ProbeBaker.Hash(Collect(fingerprintOnly: true).Fingerprint(settings.SunPath is not null), grid, settings, SampleGround(grid));
    }

    /// <summary>
    /// True when <see cref="Data"/> has coefficients baked from the scene as it is now (and, relighting, the relight data
    /// the bake keeps in memory).
    /// </summary>
    public bool IsBakeCurrent() => Data is { HasData: true } data && string.Equals(data.BakeHash, CurrentBakeHash(), StringComparison.Ordinal) &&
                                   (data.Relight is not null || ResolveSettings().SunPath is null);

    // The scene this volume belongs to (its ancestors up to the viewport that shows it: an editor tab's world, the game's
    // root viewport), collected for a bake or only hashed.
    private ProbeBakeSceneBuilder Collect(bool fingerprintOnly)
    {
        var builder = new ProbeBakeSceneBuilder(fingerprintOnly);
        if (FollowedTerrain() is { } terrain)
            builder.AddTerrain(terrain); // the one to follow, before any other the walk finds
        builder.AddTree(SceneRoot());
        return builder;
    }

    private Node SceneRoot()
    {
        Node sceneRoot = this;
        while (sceneRoot.Parent is { } parent and not SceneViewport)
            sceneRoot = parent;
        return sceneRoot;
    }

    private Terrain3D? FollowedTerrain() =>
        Layout == ProbeLayout.TerrainFollowing && !Terrain.IsEmpty && GetNodeOrNull<Terrain3D>(Terrain) is { Data: not null } terrain ? terrain : null;

    /// <summary>
    /// Bakes now on the calling thread (every core helps) and stores the result in <see cref="Data"/> (in memory: save it
    /// with <see cref="LightProbeData.Save"/>).
    /// </summary>
    public ProbeBakeResult Bake(IProgress<float>? progress = null, CancellationToken cancellation = default)
    {
        CancelBake();
        var grid = ResolveGrid();
        var settings = ResolveSettings();
        var scene = BuildScene(CaptureInputs(grid, out var ground), Name, settings.SunPath is not null);
        var result = ProbeBaker.Bake(scene, grid, settings, ground, progress, cancellation);
        Apply(result);
        return result;
    }

    /// <summary>
    /// Starts a bake in the background: the nodes are read now, on the main thread (cheap: transforms, placements, the
    /// terrain's cells), and the bake scene is built and baked on a task; the node takes the data when it is done (its
    /// next process) and raises <see cref="Baked"/>. A running bake is cancelled first.
    /// </summary>
    public void BakeInBackground()
    {
        CancelBake();
        StartBake(ResolveGrid());
    }

    /// <summary>Cancels a running background bake.</summary>
    public void CancelBake()
    {
        _cancel?.Cancel();
        _cancel = null;
        _pending = null;
    }

    private void StartBake(ProbeGrid grid)
    {
        var inputs = CaptureInputs(grid, out var ground);
        var settings = ResolveSettings();
        var cancel = _cancel = new CancellationTokenSource();
        var progress = new Progress(this);
        var name = Name;
        BakeProgress = 0f;
        _pending = Task.Run(() =>
        {
            var scene = BuildScene(inputs, name, settings.SunPath is not null);
            cancel.Token.ThrowIfCancellationRequested();
            return ProbeBaker.Bake(scene, grid, settings, ground, progress, cancel.Token);
        }, cancel.Token);
        SetProcess(true);
    }

    private void Apply(ProbeBakeResult result)
    {
        LastBake = result;
        Data = result.Data;
        _checked = true;
        Log.Info($"[Probes] '{Name}': baked {result.Probes} probes ({result.InvalidProbes} inside geometry, fixed up), " +
                 $"{result.Rays / 1e6:0.#}M rays in {result.Elapsed.TotalSeconds:0.00} s (passes: {string.Join(", ", result.PassSeconds.Select(p => p.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)))} s).");
    }

    protected override void OnEnterTree()
    {
        base.OnEnterTree();
        _world = GetWorld3D();
        _world?.AddProbeVolume(this);
    }

    protected override void OnExitTree()
    {
        CancelBake();
        StopRelight();
        StopRebake();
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
        // After every sibling generated its content (their ready ran first or in this frame): check the bake once.
        if (BakeWhenStale && !_checked && _pending is null)
        {
            _checked = true;
            var watch = Stopwatch.StartNew();
            if (IsBakeCurrent())
            {
                Log.Info($"[Probes] '{Name}': the bake is current (checked in {watch.Elapsed.TotalMilliseconds:0} ms).");
            }
            else
            {
                Log.Warning($"[Probes] '{Name}': the bake is {(Data is { HasData: true } ? "stale" : "missing")}; baking in the background " +
                            (Data is { HasData: true } ? "(the old bake renders until it is done)" : "(the world renders without probes until it is done)") +
                            ". Bake and save it in the editor to commit it.");
                StartBake(ResolveGrid());
            }
        }

        if (_pending is { IsCompleted: true } pending)
        {
            _pending = null;
            _cancel = null;
            if (pending.IsCompletedSuccessfully)
            {
                Apply(pending.Result);
                Baked?.Invoke();
            }
            else if (pending.Exception is { } e)
            {
                LastBakeError = (e.InnerException ?? e).ToString();
                Log.Error($"[Probes] '{Name}': the bake failed: {e.InnerException?.Message ?? e.Message}");
            }
        }

        UpdateRebake();
        if (Relight)
            UpdateRelight();
        else if (_relighter is not null)
            StopRelight();
        if (_pending is null && (!BakeWhenStale || _checked) && !Relight && !IsRebaking)
            SetProcess(false);
    }

    /// <summary>The background bake in flight, until the node takes its result (tests).</summary>
    internal Task<ProbeBakeResult>? PendingBake => _pending;

    /// <summary>The relighter while relighting (tests).</summary>
    internal ProbeRelighter? Relighter => _relighter;

    /// <summary>The re-baker once a region was invalidated (tests).</summary>
    internal ProbeRebaker? Rebaker => _rebaker;

    /// <summary>The terrain copies the re-bakes share (tests).</summary>
    internal ProbeBakeSceneBuilder.TerrainCache? RebakeTerrain => _rebakeCache?.Terrain;

    /// <summary>What the re-bakes keep between captures (tests).</summary>
    internal ProbeBakeSceneBuilder.SceneCache? RebakeCache => _rebakeCache;

    // #311 (ADR 0310): start a scene for the invalidated regions when the re-baker is free, begin its work set once the
    // scene is built, run this frame's batch and collect what it published.
    private void UpdateRebake()
    {
        if (_rebaker is not null && !ReferenceEquals(_rebaker.Probes, Data))
            StopRebake(); // a new bake replaced the data
        if (_rebakeScene is { IsCompleted: true } built)
        {
            _rebakeScene = null;
            if (built.IsCompletedSuccessfully && _rebaker is not null)
                _rebaker.Begin(built.Result, _rebakeSettings!);
            else if (built.Exception is { } e)
                Log.Error($"[Probes] '{Name}': the re-bake's scene failed: {e.InnerException?.Message ?? e.Message}");
        }

        if (_invalidated.Count > 0 && _pending is null && _rebakeScene is null)
        {
            if (Data is not { HasData: true } data)
            {
                _invalidated.Clear(); // nothing baked to update: the first bake sees the geometry
            }
            else if (_rebaker is null || _rebaker.IsIdle)
            {
                _rebaker ??= new ProbeRebaker(data);
                foreach (var region in _invalidated)
                    _rebaker.Mark(RebakeRegion(region, data.Grid));
                _invalidated.Clear();
                if (_rebaker.MarkedCount > 0)
                {
                    // Only what changed since the last re-bake is read (#485); the ground is the bake's, so it is not sampled.
                    var inputs = ProbeBakeSceneBuilder.Capture(SceneRoot(), FollowedTerrain(), cache: _rebakeCache ??= new());
                    var settings = _rebakeSettings = ResolveSettings();
                    var name = Name;
                    _rebakeScene = Task.Run(() => BuildScene(inputs, name, settings.SunPath is not null));
                }
            }
        }

        if (_rebaker is not null)
        {
            _rebaker.ProbesPerFrame = RebakeProbesPerFrame;
            _rebaker.Frame();
            if (_rebaker.TakeDirty(out var z0, out var z1, out var visibility))
            {
                _dirtyZ0 = Math.Min(_dirtyZ0, z0);
                _dirtyZ1 = Math.Max(_dirtyZ1, z1);
                _dirtyVisibility |= visibility;
            }
        }

        var rebaking = IsRebaking;
        if (_wasRebaking && !rebaking)
            Rebaked?.Invoke();
        _wasRebaking = rebaking;
    }

    private void StopRebake()
    {
        _rebaker?.Complete();
        _rebaker = null;
        _rebakeScene = null; // a scene still building is dropped when it lands
        _rebakeCache = null; // and keeps the cache it was given: the next re-bake starts another
    }

    // Relight (#261, ADR 0300): follow the cycle's sun steps, run this frame's slices, collect what was published.
    private void UpdateRelight()
    {
        if (Data is not { Relight: { } relight } data)
        {
            StopRelight();
            return;
        }

        if (_relighter is null || !ReferenceEquals(_relighter.Data, relight))
        {
            StopRelight();
            _relighter = new ProbeRelighter(relight, data);
            _cycle = FindCycle();
            _cycleSteps = -1;
        }

        _relighter.ProbesPerFrame = RelightProbesPerFrame;
        if (_cycle is { } cycle && cycle.SunSteps != _cycleSteps)
        {
            _cycleSteps = cycle.SunSteps;
            var hour = cycle.StepTimeOfDay;
            var direction = SolarPosition.SunDirection(hour, cycle.Latitude, cycle.DayOfYear, cycle.NorthDegrees);
            var radiance = cycle.Sun.Light is { } light ? light.LinearColor * light.Intensity : Vector3.Zero;
            var environment = GetWorld3D()?.Environment;
            _relighter.Step(hour, direction, radiance, environment, environment?.AmbientEnergy ?? 1f);
        }

        _relighter.Frame();
        if (_relighter.TakeDirty(out var z0, out var z1))
        {
            _dirtyZ0 = Math.Min(_dirtyZ0, z0);
            _dirtyZ1 = Math.Max(_dirtyZ1, z1);
        }
    }

    private void StopRelight()
    {
        _relighter?.Complete();
        _relighter = null;
        _cycle = null;
    }

    /// <summary>
    /// The render server: the z slices the relight and the re-bake published since the last upload, and whether their sky
    /// visibility changed too (the re-bake) or only the bounce (false: none).
    /// </summary>
    internal bool TakeDirtySlices(out int z0, out int z1, out bool visibility)
    {
        z0 = _dirtyZ0;
        z1 = _dirtyZ1;
        visibility = _dirtyVisibility;
        _dirtyZ0 = int.MaxValue;
        _dirtyZ1 = int.MinValue;
        _dirtyVisibility = false;
        return z1 > z0;
    }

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

    private sealed class Progress(LightProbeVolume volume) : IProgress<float>
    {
        public void Report(float value) => volume.BakeProgress = value;
    }
}
