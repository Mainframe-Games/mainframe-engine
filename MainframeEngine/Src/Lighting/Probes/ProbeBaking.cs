using System.Diagnostics;
using System.Numerics;

namespace MainframeEngine;

/// <summary>Where the sun of a day and night cycle is, for probes whose bounce follows it.</summary>
/// <param name="Path">Its way over the day.</param>
/// <param name="Steps">How often it has moved.</param>
/// <param name="Hour">The time of day of the last step.</param>
/// <param name="Radiance">Its linear colour times its energy.</param>
internal readonly record struct ProbeSun(ProbeSunPath Path, long Steps, float Hour, Vector3 Radiance);

/// <summary>What light probes are baked for: the entity with a <see cref="Ecs.LightProbeBake"/>.</summary>
internal interface IProbeBakeOwner
{
    /// <summary>For the log.</summary>
    string Name { get; }

    /// <summary>The middle of the box.</summary>
    Vector3 Centre { get; }

    /// <summary>The box, in metres.</summary>
    Vector3 Size { get; }

    LightProbeBakeSettings Settings { get; }

    /// <summary>Whether it bakes by itself when <see cref="Data"/> is missing or not of the scene as it is.</summary>
    bool BakeWhenStale { get; }

    LightProbeData? Data { get; set; }

    /// <summary>What the light of the sky comes from; null for a black one.</summary>
    SceneEnvironment? Environment { get; }

    /// <summary>Adds the scene, first the ground that the probes should follow.</summary>
    void Read(ProbeBakeSceneBuilder scene);

    /// <summary>The sun that the bounce follows; false without one.</summary>
    bool TryGetSun(out ProbeSun sun);

    /// <summary>A bake in the background is in <see cref="Data"/>.</summary>
    void OnBaked();

    /// <summary>Everything that was invalidated is baked again.</summary>
    void OnRebaked();
}

/// <summary>
/// Bakes the light probes of a volume, bakes parts of them again when something near them changed, and lights them again as the sun moves (ADRs 0170, 0300, 0310).
/// On the main thread, <see cref="Update"/> once a frame; the work itself is on others.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "The source of a cancellation has no timer and no wait handle, so there is nothing to dispose of.")]
internal sealed class ProbeBaking(IProbeBakeOwner owner)
{
    private Task<ProbeBakeResult>? _pending;
    private CancellationTokenSource? _cancel;
    private bool _checked;
    private bool _warnedNoGround;
    private bool _warnedNoCycle;
    private ProbeRelighter? _relighter;
    private long _sunSteps = -1;
    private int _dirtyZ0 = int.MaxValue, _dirtyZ1 = int.MinValue;
    private bool _dirtyVisibility;
    private ProbeRebaker? _rebaker;
    private readonly List<Aabb> _invalidated = [];
    private Task<ProbeBakeScene>? _rebakeScene;
    private ProbeBakeSettings? _rebakeSettings;
    private bool _wasRebaking;
    private ProbeBakeSceneBuilder.SceneCache? _rebakeCache;

    /// <summary>A bake in the background is running.</summary>
    public bool IsBaking => _pending is { IsCompleted: false };

    /// <summary>An <see cref="Invalidate"/>d region has probes not yet re-baked.</summary>
    public bool IsRebaking => _invalidated.Count > 0 || _rebakeScene is not null || _rebaker is { IsIdle: false } || _rebaker is { MarkedCount: > 0 };

    /// <summary>Whether <see cref="Update"/> has something to do in the next frame.</summary>
    public bool IsBusy => _pending is not null || (owner.BakeWhenStale && !_checked) || owner.Settings.Relight || IsRebaking;

    /// <summary>Progress of the running bake, 0 … 1.</summary>
    public float Progress { get; private set; }

    /// <summary>Why the last background bake failed (null when it did not).</summary>
    public string? LastError { get; private set; }

    /// <summary>The last bake (null before one).</summary>
    public ProbeBakeResult? LastBake { get; private set; }

    /// <summary>Other data was given to the owner: it has yet to be compared with the scene.</summary>
    public void DataChanged() => _checked = false;

    /// <summary>
    /// Geometry changed inside <paramref name="region"/> (world space; a building placed, removed or moved: call for its old
    /// and new bounds): re-bake the probes near it (#311, ADR 0310). The volume takes the probes inside the region grown
    /// by its height (where it can shade the sky down to 45°) plus one probe spacing (the blur and the trilinear filter)
    /// on every side, captures the scene in its next update, builds the bake's scene on a task and traces those probes on
    /// the job workers, <see cref="LightProbeBakeSettings.RebakeProbesPerFrame"/> at a time: sky visibility first (published as soon as it is
    /// done), then the bounce passes. Regions that arrive meanwhile wait for the next capture. A volume with no
    /// <see cref="IProbeBakeOwner.Data"/> ignores it (its first bake sees the geometry); one with a bake in the background re-bakes after
    /// it lands. With <see cref="LightProbeBakeSettings.Relight"/> the region's relight rays are re-recorded and the relight takes over. The
    /// <see cref="LightProbeData.BakeHash"/> is kept: a re-bake is not a full bake, so the data stays stale.
    /// </summary>
    public void Invalidate(Aabb region) => _invalidated.Add(region);

    /// <summary>The probes that a change inside <paramref name="region"/> bakes again are those inside this box.</summary>
    public static Aabb RebakeRegion(Aabb region, ProbeGrid grid)
    {
        var spacing = MathF.Max(grid.Spacing.X, grid.Spacing.Z);
        if (grid.Layout == ProbeLayout.Box)
            spacing = MathF.Max(spacing, grid.Spacing.Y);
        var reach = new Vector3(MathF.Max(region.Max.Y - region.Min.Y, spacing) + spacing);
        return new Aabb(region.Min - reach, region.Max + reach);
    }

    /// <summary>The probe grid the owner's settings describe (ground heights come from the bake).</summary>
    public ProbeGrid ResolveGrid()
    {
        var settings = owner.Settings;
        var spacing = Vector3.Max(settings.ProbeSpacing, new Vector3(0.1f));
        var size = Vector3.Max(owner.Size, Vector3.Zero);
        var min = owner.Centre - size * 0.5f;
        var countX = Math.Max(1, (int)MathF.Floor(size.X / spacing.X) + 1);
        var countZ = Math.Max(1, (int)MathF.Floor(size.Z / spacing.Z) + 1);
        if (settings.Layout == ProbeLayout.TerrainFollowing)
        {
            var layers = settings.LayerHeights.Length == 0 ? [0.5f] : settings.LayerHeights.Take(ProbeGrid.MaxLayers).ToArray();
            return new ProbeGrid(ProbeLayout.TerrainFollowing, new Vector3(min.X, owner.Centre.Y, min.Z), spacing, countX, layers.Length, countZ, layers);
        }

        var countY = Math.Max(1, (int)MathF.Floor(size.Y / spacing.Y) + 1);
        return new ProbeGrid(ProbeLayout.Box, min, spacing, countX, countY, countZ, []);
    }

    /// <summary>The settings of a bake.</summary>
    public ProbeBakeSettings ResolveSettings()
    {
        var settings = owner.Settings;
        return new ProbeBakeSettings
        {
            RaysPerProbe = Math.Max(16, settings.RaysPerProbe),
            Bounces = Math.Max(0, settings.Bounces),
            SunPath = settings.Relight ? RelightPath() : null,
            RelightRays = settings.RelightRays,
            MaxThreads = Math.Max(0, settings.MaxThreads),
        };
    }

    // The sun's path when relighting (null: static; without a sun it warns once).
    private ProbeSunPath? RelightPath()
    {
        if (owner.TryGetSun(out var sun))
            return sun.Path;
        if (!_warnedNoCycle)
        {
            _warnedNoCycle = true;
            Log.Warning($"[Probes] '{owner.Name}': Relight is on but the scene has no DayCycle; the volume bakes and stays static.");
        }

        return null;
    }

    /// <summary>
    /// The scene of a bake and the hash a current bake would have. Reads the scene:
    /// call on the main thread.
    /// </summary>
    public (ProbeBakeScene Scene, ProbeGrid Grid, string Hash) PrepareBake()
    {
        var grid = ResolveGrid();
        var settings = ResolveSettings();
        var scene = BuildScene(CaptureInputs(grid, out var ground), owner.Name, settings.SunPath is not null);
        return (scene, grid, ProbeBaker.Hash(scene.ContentHash, grid, settings, ground));
    }

    // Main thread: what a bake reads from the scene (cheap); BuildScene does the heavy part on any thread. The ground
    // height function is sampled here, so the game's code never runs on a worker.
    private ProbeBakeInputs CaptureInputs(ProbeGrid grid, out float[]? ground)
    {
        var inputs = ProbeBakeSceneBuilder.Capture(owner.Read);
        ground = SampleGround(grid);
        if (grid.Layout == ProbeLayout.TerrainFollowing && ground is null && !inputs.HasTerrain && !_warnedNoGround)
        {
            _warnedNoGround = true;
            Log.Warning($"[Probes] '{owner.Name}': terrain-following with no ground: no GroundHeight function and no terrain, so " +
                        "every column stands on the volume's height. Set GroundHeight (any heightfield) or add a terrain.");
        }

        return inputs;
    }

    // The ground under each column from GroundHeight (terrain-following with a function; else null: the bake finds it).
    private float[]? SampleGround(ProbeGrid grid)
    {
        if (grid.Layout != ProbeLayout.TerrainFollowing || owner.Settings.GroundHeight is not { } height)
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
    /// without building the bake's proxies, so checking a committed bake is cheap. Reads the scene: call on the main thread.
    /// </summary>
    public string CurrentBakeHash()
    {
        var grid = ResolveGrid();
        var settings = ResolveSettings();
        var scene = new ProbeBakeSceneBuilder(fingerprintOnly: true);
        owner.Read(scene);
        return ProbeBaker.Hash(scene.Fingerprint(settings.SunPath is not null), grid, settings, SampleGround(grid));
    }

    /// <summary>
    /// True when the owner's data has coefficients baked from the scene as it is now (and, relighting, the relight data
    /// the bake keeps in memory).
    /// </summary>
    public bool IsBakeCurrent() => owner.Data is { HasData: true } data && string.Equals(data.BakeHash, CurrentBakeHash(), StringComparison.Ordinal) &&
                                   (data.Relight is not null || ResolveSettings().SunPath is null);

    /// <summary>
    /// Bakes now on the calling thread (every core helps) and stores the result in the owner's data (in memory: save it
    /// with <see cref="LightProbeData.Save"/>).
    /// </summary>
    public ProbeBakeResult Bake(IProgress<float>? progress = null, CancellationToken cancellation = default)
    {
        CancelBake();
        var grid = ResolveGrid();
        var settings = ResolveSettings();
        var scene = BuildScene(CaptureInputs(grid, out var ground), owner.Name, settings.SunPath is not null);
        var result = ProbeBaker.Bake(scene, grid, settings, ground, progress, cancellation);
        Apply(result);
        return result;
    }

    /// <summary>
    /// Starts a bake in the background: the scene is read now, on the main thread (cheap: transforms, placements, the
    /// terrain's cells), and the bake scene is built and baked on a task; the owner has the data in the
    /// <see cref="Update"/> after it is done. A running bake is cancelled first.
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
        var progress = new Reporter(this);
        var name = owner.Name;
        Progress = 0f;
        _pending = Task.Run(() =>
        {
            var scene = BuildScene(inputs, name, settings.SunPath is not null);
            cancel.Token.ThrowIfCancellationRequested();
            return ProbeBaker.Bake(scene, grid, settings, ground, progress, cancel.Token);
        }, cancel.Token);
    }

    private void Apply(ProbeBakeResult result)
    {
        LastBake = result;
        owner.Data = result.Data;
        _checked = true;
        Log.Info($"[Probes] '{owner.Name}': baked {result.Probes} probes ({result.InvalidProbes} inside geometry, fixed up), " +
                 $"{result.Rays / 1e6:0.#}M rays in {result.Elapsed.TotalSeconds:0.00} s (passes: {string.Join(", ", result.PassSeconds.Select(p => p.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)))} s).");
    }

    /// <summary>Once a frame, once the scene is there.</summary>
    public void Update()
    {
        // Everything has generated its content by now: check the bake once.
        if (owner.BakeWhenStale && !_checked && _pending is null)
        {
            _checked = true;
            var watch = Stopwatch.StartNew();
            if (IsBakeCurrent())
            {
                Log.Info($"[Probes] '{owner.Name}': the bake is current (checked in {watch.Elapsed.TotalMilliseconds:0} ms).");
            }
            else
            {
                Log.Warning($"[Probes] '{owner.Name}': the bake is {(owner.Data is { HasData: true } ? "stale" : "missing")}; baking in the background " +
                            (owner.Data is { HasData: true } ? "(the old bake renders until it is done)" : "(the world renders without probes until it is done)") +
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
                owner.OnBaked();
            }
            else if (pending.Exception is { } e)
            {
                LastError = (e.InnerException ?? e).ToString();
                Log.Error($"[Probes] '{owner.Name}': the bake failed: {e.InnerException?.Message ?? e.Message}");
            }
        }

        UpdateRebake();
        if (owner.Settings.Relight)
            UpdateRelight();
        else if (_relighter is not null)
            StopRelight();
    }

    /// <summary>The background bake in flight, until the owner has its result (tests).</summary>
    public Task<ProbeBakeResult>? PendingBake => _pending;

    /// <summary>The relighter while relighting (tests).</summary>
    public ProbeRelighter? Relighter => _relighter;

    /// <summary>The re-baker once a region was invalidated (tests).</summary>
    public ProbeRebaker? Rebaker => _rebaker;

    /// <summary>The terrain copies the re-bakes share (tests).</summary>
    public ProbeBakeSceneBuilder.TerrainCache? RebakeTerrain => _rebakeCache?.Terrain;

    /// <summary>What the re-bakes keep between captures (tests).</summary>
    public ProbeBakeSceneBuilder.SceneCache? RebakeCache => _rebakeCache;

    // #311 (ADR 0310): start a scene for the invalidated regions when the re-baker is free, begin its work set once the
    // scene is built, run this frame's batch and collect what it published.
    private void UpdateRebake()
    {
        if (_rebaker is not null && !ReferenceEquals(_rebaker.Probes, owner.Data))
            StopRebake(); // a new bake replaced the data
        if (_rebakeScene is { IsCompleted: true } built)
        {
            _rebakeScene = null;
            if (built.IsCompletedSuccessfully && _rebaker is not null)
                _rebaker.Begin(built.Result, _rebakeSettings!);
            else if (built.Exception is { } e)
                Log.Error($"[Probes] '{owner.Name}': the re-bake's scene failed: {e.InnerException?.Message ?? e.Message}");
        }

        if (_invalidated.Count > 0 && _pending is null && _rebakeScene is null)
        {
            if (owner.Data is not { HasData: true } data)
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
                    var inputs = ProbeBakeSceneBuilder.Capture(owner.Read, cache: _rebakeCache ??= new());
                    var settings = _rebakeSettings = ResolveSettings();
                    var name = owner.Name;
                    _rebakeScene = Task.Run(() => BuildScene(inputs, name, settings.SunPath is not null));
                }
            }
        }

        if (_rebaker is not null)
        {
            _rebaker.ProbesPerFrame = owner.Settings.RebakeProbesPerFrame;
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
            owner.OnRebaked();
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
        if (owner.Data is not { Relight: { } relight } data)
        {
            StopRelight();
            return;
        }

        if (_relighter is null || !ReferenceEquals(_relighter.Data, relight))
        {
            StopRelight();
            _relighter = new ProbeRelighter(relight, data);
            _sunSteps = -1;
        }

        _relighter.ProbesPerFrame = owner.Settings.RelightProbesPerFrame;
        if (owner.TryGetSun(out var sun) && sun.Steps != _sunSteps)
        {
            _sunSteps = sun.Steps;
            var environment = owner.Environment;
            _relighter.Step(sun.Hour, sun.Path.SunDirection(sun.Hour), sun.Radiance, environment, environment?.AmbientEnergy ?? 1f);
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
    }

    /// <summary>
    /// The render server: the z slices the relight and the re-bake published since the last upload, and whether their sky
    /// visibility changed too (the re-bake) or only the bounce (false: none).
    /// </summary>
    public bool TakeDirtySlices(out int z0, out int z1, out bool visibility)
    {
        z0 = _dirtyZ0;
        z1 = _dirtyZ1;
        visibility = _dirtyVisibility;
        _dirtyZ0 = int.MaxValue;
        _dirtyZ1 = int.MinValue;
        _dirtyVisibility = false;
        return z1 > z0;
    }

    /// <summary>Lets go of everything that runs: the owner has left the scene.</summary>
    public void Stop()
    {
        CancelBake();
        StopRelight();
        StopRebake();
    }

    private sealed class Reporter(ProbeBaking baking) : IProgress<float>
    {
        public void Report(float value) => baking.Progress = value;
    }
}
