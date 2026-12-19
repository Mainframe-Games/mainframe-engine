using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// A 3D particle emitter (Godot's <c>GPUParticles3D</c> with a <see cref="ParticleProcessMaterial"/>; ADRs 0206, 0303),
/// simulated in compute kernels (or on the CPU, <see cref="SimulationTarget"/>) and drawn in one instanced draw per
/// <see cref="DrawPass1"/> surface:
/// <see cref="Amount"/> particles, each restarting every <see cref="Lifetime"/> seconds at an even phase squeezed by
/// <see cref="Explosiveness"/> and jittered by <see cref="Randomness"/>, stepped at <see cref="FixedFps"/> (interpolated
/// between steps) and sped up by <see cref="SpeedScale"/>. The draw pass is a mesh (a <see cref="QuadMesh"/> when null)
/// with a <see cref="StandardMaterial3D"/>: lit or unshaded, opaque, cutout, mixed or additive
/// (<see cref="StandardMaterial3D.BlendMode"/>), the particle colour as albedo with
/// <see cref="StandardMaterial3D.VertexColorUseAsAlbedo"/>, emission for HDR glow, and its
/// <see cref="StandardMaterial3D.BillboardMode"/> (enabled, fixed-Y, or particles: by angle or along the velocity).
/// Blended passes draw after the blended meshes, sorted back to front with <see cref="DrawOrderEnum.ViewDepth"/>; they
/// are fogged and feed the glow like other geometry. Particles cast no shadows and are not in the depth prepass (TAA
/// treats them as reactive). Culled by <see cref="VisibilityAabb"/>.
/// </summary>
/// <remarks>
/// <see cref="SimulationTarget"/> chooses where it simulates (ADR 0303). A <see cref="ParticleSimulationTarget.Gpu"/>
/// emitter simulates in compute kernels and draws indirectly (<see cref="ParticleSimulator"/>): nothing per particle runs
/// on the CPU, and <see cref="LiveCount"/> and <see cref="Finished"/> come from a readback
/// <see cref="IVulkanContext.MaxFramesInFlight"/> frames late. A mixed (alpha-blended) draw pass is sorted on the GPU for
/// the first camera that renders the emitter's world (the main one); <see cref="EmitParticle"/> takes a free slot in the
/// next simulation pass, or is dropped. A <c>Gpu</c> emitter is inert without a render server (a <see cref="HeadlessHost"/> dedicated
/// server): nothing is simulated or allocated. A <see cref="ParticleSimulationTarget.Cpu"/> emitter simulates there too,
/// and <see cref="GetParticles"/> reads it. A [Tool] node: the editor's viewport previews it. Random streams differ from
/// Godot's GPU ones.
/// </remarks>
[Tool]
[EditorIcon("sparkles", Family = EditorIconFamily.Space3D)]
public class GpuParticles3D : VisualInstance3D
{
    /// <summary>The order particles are drawn in (Godot's <c>DrawOrder</c>).</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix",
        Justification = "Godot's C# name (GpuParticles3D.DrawOrderEnum), kept for ported games.")]
    public enum DrawOrderEnum
    {
        /// <summary>By slot.</summary>
        Index,

        /// <summary>The oldest first, the youngest on top.</summary>
        Lifetime,

        /// <summary>The youngest first, the oldest on top.</summary>
        ReverseLifetime,

        /// <summary>Back to front from the camera (blended passes; opaque and additive ones need no order).</summary>
        ViewDepth,
    }

    /// <summary>Which parts of <see cref="EmitParticle"/>'s arguments replace the process material's (Godot's <c>EmitFlags</c>).</summary>
    [Flags]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix",
        Justification = "Godot's C# name (GpuParticles3D.EmitFlags), kept for ported games.")]
    public enum EmitFlags
    {
        None = 0,
        Position = 1,
        RotationScale = 2,
        Velocity = 4,
        Color = 8,
        Custom = 16,
    }

    private readonly ParticleSimulation3D _simulation = new();
    private ParticleDrawState? _draw;
    private double _accumulator;
    private float _interpolation = 1f;
    private bool _preprocessPending = true;
    private bool _restartPending;
    private uint _seed;
    private bool _seeded;

    // The GPU path (ADR 0303): whether this emitter simulates on the GPU now, its clock and the schedule inputs its slots
    // were last configured with.
    private bool _onGpu;
    private double _gpuClock;
    private (int Amount, float Lifetime, float Explosiveness, float Randomness, uint Seed) _gpuSchedule;
    private GpuEmitRequest[]? _emits; // EmitParticle requests waiting for the next GPU frame
    private int _emitCount;

    public GpuParticles3D()
    {
        CastShadows = false;
    }

    [Export] public ParticleProcessMaterial? ProcessMaterial { get; set; }

    /// <summary>
    /// Where the particles simulate (ADR 0303): <see cref="ParticleSimulationTarget.Gpu"/> (the default), or
    /// <see cref="ParticleSimulationTarget.Cpu"/> for an emitter gameplay reads with <see cref="GetParticles"/>. Changing
    /// it on a running, emitting emitter restarts it.
    /// </summary>
    [Export]
    public ParticleSimulationTarget SimulationTarget
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            if (IsActive && (_onGpu ? _gpuClock > 0 : _simulation.Time > 0) && _simulation.Emitting)
                Restart();
        }
    }

    /// <summary>The mesh drawn for every particle (Godot's <c>draw_pass_1</c>); null: a 1×1 <see cref="QuadMesh"/>.</summary>
    [ExportGroup("Draw passes")]
    [Export] public Mesh? DrawPass1 { get; set; }

    /// <summary>Replaces every draw-pass surface's material (Godot's <c>material_override</c>); a <see cref="StandardMaterial3D"/>.</summary>
    [Export] public Material? MaterialOverride { get; set; }

    [Export] public DrawOrderEnum DrawOrder { get; set; } = DrawOrderEnum.ViewDepth;

    [ExportGroup("Emission")]
    [Export(Range = "1,1000000,1")] public int Amount { get; set; } = 8;

    /// <summary>Fraction (0..1) of <see cref="Amount"/> that emits.</summary>
    [Export(Range = "0,1,0.01")] public float AmountRatio { get; set; } = 1f;

    [ExportGroup("Time")]
    [Export(Range = "0.01,600,0.01")] public float Lifetime { get; set; } = 1f;

    /// <summary>Emit each particle once, then stop (Godot's <c>one_shot</c>); <see cref="Restart"/> or setting <see cref="Emitting"/> fires again.</summary>
    [Export] public bool OneShot { get; set; }

    /// <summary>Seconds simulated at once when emission starts (Godot's <c>preprocess</c>).</summary>
    [Export(Range = "0,600,0.01")] public float Preprocess { get; set; }

    /// <summary>Multiplies the simulation's speed (Godot's <c>speed_scale</c>; 0 pauses it).</summary>
    [Export(Range = "0,64,0.01")] public float SpeedScale { get; set; } = 1f;

    /// <summary>0 spreads emission over the lifetime, 1 emits every particle at once (Godot's <c>explosiveness</c>).</summary>
    [Export(Range = "0,1,0.01")] public float Explosiveness { get; set; }

    /// <summary>Jitters each emission by up to one slot (Godot's <c>randomness</c>).</summary>
    [Export(Range = "0,1,0.01")] public float Randomness { get; set; }

    /// <summary>Simulation steps per second (Godot's <c>fixed_fps</c>, default 30); 0: one step per frame (at most 1/30 s each).</summary>
    [Export(Range = "0,1000,1")] public int FixedFps { get; set; } = 30;

    /// <summary>Draws particles between their last two <see cref="FixedFps"/> steps (Godot's <c>interpolate</c>).</summary>
    [Export] public bool Interpolate { get; set; } = true;

    /// <summary>The same random streams every run (Godot's <c>use_fixed_seed</c>); otherwise a new seed per <see cref="Restart"/>.</summary>
    [Export] public bool UseFixedSeed { get; set; }

    /// <summary>The seed with <see cref="UseFixedSeed"/> (Godot's <c>seed</c>).</summary>
    [Export] public uint Seed { get; set; }

    /// <summary>Particles move with the emitter (Godot's <c>local_coords</c>); off, they stay where they were emitted in the world.</summary>
    [ExportGroup("Drawing")]
    [Export] public bool LocalCoords { get; set; }

    /// <summary>
    /// The box (emitter space) that holds every particle, for culling (Godot's <c>visibility_aabb</c>, default ±4); empty:
    /// never culled.
    /// </summary>
    [Export] public Aabb VisibilityAabb { get; set; } = new(new Vector3(-4f), new Vector3(4f));

    /// <summary>Raised when a <see cref="OneShot"/> emitter's last particle has ended (Godot's <c>finished</c>).</summary>
    [Signal] public event Action? Finished;

    /// <summary>Whether particles are being emitted (Godot's <c>emitting</c>); setting it on a one-shot fires it again.</summary>
    [Export]
    public bool Emitting
    {
        get => _simulation.Emitting;
        set
        {
            if (value == _simulation.Emitting)
                return;
            if (value && OneShot)
            {
                Restart();
                return;
            }

            _simulation.Emitting = value;
            if (value && LiveCount == 0)
                _preprocessPending = true;
        }
    }

    /// <summary>
    /// Particles alive now; on the GPU, the count read back <see cref="IVulkanContext.MaxFramesInFlight"/> frames late (0
    /// until the first readback after a restart).
    /// </summary>
    public int LiveCount => _onGpu ? GpuLiveCount : _simulation.LiveCount;

    private int GpuLiveCount => _draw?.Gpu is { HasReadback: true } gpu && gpu.LiveEpoch == gpu.Epoch ? gpu.LiveCount : 0;

    /// <summary>Whether this emitter simulates on the GPU now (tests, diagnostics).</summary>
    internal bool SimulatesOnGpu => _onGpu;

    /// <summary>The GPU simulation's state while <see cref="SimulatesOnGpu"/> (render-test scenes).</summary>
    internal ParticleGpuEmitter? GpuState => _onGpu ? _draw?.Gpu : null;

    /// <summary>The simulation (render server, tests).</summary>
    internal ParticleSimulation3D Simulation => _simulation;

    /// <summary>How far between the last two steps particles are drawn (0..1; 1 without interpolation).</summary>
    internal float InterpolationFraction => _interpolation;

    /// <summary>Simulates without a render server (unit tests); a headless tree leaves particles inert.</summary>
    internal bool SimulateWithoutRenderer { get; set; }

    private bool IsActive => SimulateWithoutRenderer || SimulationTarget == ParticleSimulationTarget.Cpu || Tree?.Servers.Render is not null;

    /// <summary>
    /// Copies the live particles, in slot order, into <paramref name="destination"/> (up to its length) and returns how
    /// many it wrote: world-space position and velocity, age, life and colour as of the last step. Only a
    /// <see cref="ParticleSimulationTarget.Cpu"/> emitter has its particles on the CPU. Allocates nothing.
    /// </summary>
    /// <exception cref="InvalidOperationException">The emitter simulates on the GPU.</exception>
    public int GetParticles(Span<ParticleState> destination)
    {
        if (SimulationTarget != ParticleSimulationTarget.Cpu)
            throw new InvalidOperationException(
                $"GetParticles reads CPU-simulated particles: set {nameof(SimulationTarget)} to {nameof(ParticleSimulationTarget)}.{nameof(ParticleSimulationTarget.Cpu)}.");
        var toWorld = LocalCoords ? ModelMatrix : Matrix4x4.Identity;
        var tables = _simulation.Tables;
        var count = 0;
        foreach (ref readonly var p in _simulation.Particles)
        {
            if (!p.Alive)
                continue;
            if (count == destination.Length)
                break;
            var life = p.Life > 0f ? p.Life : Lifetime;
            var color = p.Color;
            if (tables.ColorRamp is not null)
                color *= tables.SampleColorRamp(Math.Clamp(p.Age / life, 0f, 1f));
            destination[count++] = new ParticleState(Vector3.Transform(p.Position, toWorld),
                Vector3.TransformNormal(p.Velocity, toWorld), p.Age, life, color);
        }

        return count;
    }

    /// <summary>
    /// Kills every particle and starts emitting from the start (Godot's <c>restart</c>); no allocation once sized. Without a
    /// render server (headless) it only marks the emitter as emitting: the restart waits until it can be drawn.
    /// </summary>
    [AnimationMethod]
    public void Restart()
    {
        _seeded = false;
        _accumulator = 0;
        _interpolation = 1f;
        _preprocessPending = true;
        _emitCount = 0; // as on the CPU, a restart ends particles emitted by hand before it
        if (_onGpu)
        {
            _simulation.Emitting = true;
            _restartPending = true; // the next simulate pass clears every slot: nothing is uploaded
            return;
        }

        if (!IsActive)
        {
            _simulation.Emitting = true;
            _restartPending = true; // inert: nothing is sized or simulated until there is a renderer
            return;
        }

        _restartPending = false;
        _simulation.Restart(Settings());
    }

    /// <summary>
    /// Starts one particle now (Godot's <c>emit_particle</c>; the material must be set): random like the others, then
    /// <paramref name="flags"/> take its position from <paramref name="transform"/>'s origin (world space, or the emitter's
    /// with <see cref="LocalCoords"/>), its scale from the transform's X axis, its <paramref name="velocity"/> and its
    /// <paramref name="color"/> (sRGB, replacing the material's colour). It lives one <see cref="Lifetime"/> (shortened by
    /// lifetime randomness) in a free slot. On the CPU target a full emitter gives it the oldest particle's slot; on the
    /// GPU the request waits for the next simulation pass and is dropped when no slot is free then (Godot's behaviour).
    /// <paramref name="custom"/> is ignored.
    /// </summary>
    public void EmitParticle(Transform3D transform, Vector3 velocity, Color color, Color custom, EmitFlags flags)
    {
        _ = custom;
        if (!IsActive)
            return;
        if (!WillSimulateOnGpu)
        {
            _simulation.EmitManual(Settings(), transform, velocity, new Vector4(color.R, color.G, color.B, color.A), flags);
            return;
        }

        if (ProcessMaterial is null)
            return;
        _emits ??= new GpuEmitRequest[8];
        if (_emitCount == _emits.Length)
            Array.Resize(ref _emits, _emits.Length * 2);
        _emits[_emitCount++] = new GpuEmitRequest
        {
            PositionScale = new Vector4(transform.Origin, transform.Basis.X.Length()),
            Velocity = new Vector4(velocity, 0f),
            Color = new Vector4(color.R, color.G, color.B, color.A),
            Flags = (uint)flags,
        };
    }

    // Whether the next OnProcess runs this emitter on the GPU path.
    private bool WillSimulateOnGpu => _onGpu || (_draw is not null && RenderServer?.Particles is not null &&
        SimulationTarget == ParticleSimulationTarget.Gpu && !SimulateWithoutRenderer);

    protected override void OnProcess(in GameTime gameTime)
    {
        base.OnProcess(gameTime);
        if (!IsActive)
            return;
        var renderer = _draw is not null ? RenderServer?.Particles : null;
        renderer?.Prepare(_draw!, DrawPass1, MaterialOverride); // uploads join this frame (before it records)
        var gpu = renderer is not null && SimulationTarget == ParticleSimulationTarget.Gpu && !SimulateWithoutRenderer;
        if (gpu != _onGpu)
            SwitchPath(gpu);
        var seconds = gameTime.DeltaTime * Math.Max(SpeedScale, 0f);
        if (_onGpu)
        {
            AdvanceGpu(seconds, renderer!);
            return;
        }

        if (_draw is not null)
            ParticleRenderer.EnsureCpuScratch(_draw, Amount);
        Advance(seconds);
    }

    // Moves the emitter between the CPU and GPU simulations: it starts over on the new one.
    private void SwitchPath(bool gpu)
    {
        _onGpu = gpu;
        _accumulator = 0;
        _interpolation = 1f;
        _preprocessPending = true;
        _restartPending = true;
        _gpuClock = 0;
        _emitCount = 0;
        if (!gpu && _draw is not null)
            RenderServer?.Particles?.ReleaseGpu(_draw);
    }

    // The GPU path's frame: the same clock, accumulator and preprocess rules as Advance and RunSteps, turned into runs of
    // steps for the simulator instead of CPU steps; the one-shot end and the live count come from its readback.
    private void AdvanceGpu(float seconds, ParticleRenderer renderer)
    {
        var amount = Math.Max(Amount, 0);
        if (amount == 0 || Lifetime <= 0f)
            return;
        var gpu = renderer.PrepareGpu(_draw!, amount);
        gpu.DrawOrder = DrawOrder;
        var settings = Settings();
        if (_restartPending)
        {
            _restartPending = false;
            _gpuClock = 0;
            _simulation.Emitting = true;
            gpu.Epoch++;
            gpu.PendingFlags |= GpuParticlePush.Clear | GpuParticlePush.Reconfigure;
        }

        var schedule = (settings.Amount, settings.Lifetime, settings.Explosiveness, settings.Randomness, settings.Seed);
        if (schedule != _gpuSchedule)
        {
            _gpuSchedule = schedule;
            gpu.PendingFlags |= GpuParticlePush.Reconfigure; // ParticleSimulation3D.Configure: from the current clock
        }

        // A one-shot is over once a readback taken after every slot's first start shows nothing alive.
        if (OneShot && _simulation.Emitting && gpu.HasReadback && gpu.LiveEpoch == gpu.Epoch && gpu.LiveCount == 0 &&
            gpu.LiveClock >= LastFirstStart(settings))
        {
            _simulation.Emitting = false;
            Finished?.Invoke();
        }

        if (_preprocessPending)
        {
            _preprocessPending = false;
            if (Preprocess > 0f && _simulation.Emitting)
                RunGpuSteps(gpu, Preprocess, preprocess: true);
        }

        for (var i = 0; i < _emitCount; i++)
            gpu.AddEmit(_emits![i]);
        _emitCount = 0;

        // Idle once a readback after every hand-emitted particle shows nothing alive.
        var idle = !_simulation.Emitting && GpuLiveCount == 0 && gpu.HasReadback && gpu.LiveEpoch == gpu.Epoch && gpu.PendingFlags == 0 &&
            gpu.EmitCount == 0 && gpu.LiveFrame >= gpu.EmitFrame;
        if (idle)
            return; // nothing to move or draw (the clock waits too)
        RunGpuSteps(gpu, seconds, preprocess: false);

        var m = settings.Emitter;
        ref var frame = ref gpu.Frame;
        frame.Row0 = new Vector4(m.M11, m.M21, m.M31, m.M41);
        frame.Row1 = new Vector4(m.M12, m.M22, m.M32, m.M42);
        frame.Row2 = new Vector4(m.M13, m.M23, m.M33, m.M43);
        var gravity = ProcessMaterial is { } material ? ParticleSimulation3D.GravityOf(material, settings) : Vector3.Zero;
        frame.GravityDt = new Vector4(gravity, 0f);
        frame.Flags = (_simulation.Emitting ? GpuParticlePush.Emitting : 0) | (OneShot ? GpuParticlePush.OneShot : 0) |
            (ProcessMaterial is not null ? GpuParticlePush.Material : 0) | (LocalCoords ? GpuParticlePush.Local : 0);
        frame.Active = (uint)Math.Ceiling(settings.Amount * Math.Clamp(settings.AmountRatio, 0f, 1f));
        frame.Seed = settings.Seed;
        frame.Lifetime = settings.Lifetime;
        frame.Randomness = Math.Clamp(settings.Randomness, 0f, 1f);
        frame.OneMinusExplosiveness = (float)(1.0 - Math.Clamp(settings.Explosiveness, 0f, 1f));
        frame.Interpolation = Math.Clamp(_interpolation, 0f, 1f);
        _simulation.Tables.Refresh(ProcessMaterial);
        gpu.Tables = _simulation.Tables;
        gpu.Constants = GpuParticleConstants.From(ProcessMaterial, _simulation.Tables);
        gpu.Clock = _gpuClock;
        gpu.World = VisualWorld;
        gpu.Bounds = VisibilityAabb.IsEmpty ? Aabb.Empty : VisibilityAabb.Transform(ModelMatrix);
        renderer.Simulator.Queue(gpu);
    }

    // Every slot's first start is at most this (ParticleSimulation3D.Phase with the largest jitter).
    private static double LastFirstStart(in ParticleEmitterSettings s) =>
        s.Lifetime * (s.Amount - 1 + (double)Math.Clamp(s.Randomness, 0f, 1f)) / s.Amount * (1.0 - Math.Clamp(s.Explosiveness, 0f, 1f));

    private void RunGpuSteps(ParticleGpuEmitter gpu, float seconds, bool preprocess)
    {
        if (seconds <= 0f)
            return;
        if (FixedFps > 0)
        {
            var step = 1.0 / FixedFps;
            _accumulator += seconds;
            if (!preprocess && _accumulator > 0.25)
                _accumulator = 0.25;
            var steps = 0;
            while (_accumulator >= step)
            {
                _accumulator -= step;
                steps++;
            }

            AddGpuRun(gpu, steps, (float)step);
            _interpolation = Interpolate && !preprocess ? (float)(_accumulator / step) : 1f;
            if (preprocess)
                _accumulator = 0;
            return;
        }

        // Steps of at most 1/30 s, as RunSteps: whole ones, then the remainder.
        var whole = 0;
        var remainder = 0f;
        while (seconds > 0f)
        {
            var dt = Math.Min(seconds, 1f / 30f);
            seconds -= dt;
            if (dt == 1f / 30f)
                whole++;
            else
                remainder = dt;
        }

        AddGpuRun(gpu, whole, 1f / 30f);
        AddGpuRun(gpu, remainder > 0f ? 1 : 0, remainder);
        _interpolation = 1f;
    }

    // Queues a run starting at the clock and advances the clock as ParticleSimulation3D.Step does (a float step at a time).
    private void AddGpuRun(ParticleGpuEmitter gpu, int steps, float dt)
    {
        if (steps <= 0 || dt <= 0f)
            return;
        gpu.AddRun(steps, dt, _gpuClock);
        for (var i = 0; i < steps; i++)
            _gpuClock += dt;
    }

    /// <summary>Advances the simulation by <paramref name="seconds"/> (already scaled by <see cref="SpeedScale"/>).</summary>
    internal void Advance(float seconds)
    {
        if (_restartPending)
        {
            _restartPending = false;
            _simulation.Restart(Settings());
        }

        if (_preprocessPending)
        {
            _preprocessPending = false;
            if (Preprocess > 0f && _simulation.Emitting)
                RunSteps(Preprocess, preprocess: true);
        }

        if (!_simulation.Emitting && _simulation.LiveCount == 0)
            return; // idle: nothing to move (the clock waits too)
        RunSteps(seconds, preprocess: false);
    }

    private void RunSteps(float seconds, bool preprocess)
    {
        if (seconds <= 0f)
            return;
        var settings = Settings();
        if (FixedFps > 0)
        {
            var step = 1.0 / FixedFps;
            _accumulator += seconds;
            if (!preprocess && _accumulator > 0.25)
                _accumulator = 0.25; // a long frame catches up a quarter second at most
            while (_accumulator >= step)
            {
                _accumulator -= step;
                if (_simulation.Step(settings, (float)step))
                    Finished?.Invoke();
            }

            _interpolation = Interpolate && !preprocess ? (float)(_accumulator / step) : 1f;
            if (preprocess)
                _accumulator = 0;
            return;
        }

        // Steps of at most 1/30 s keep preprocessing and long frames stable.
        while (seconds > 0f)
        {
            var dt = Math.Min(seconds, 1f / 30f);
            seconds -= dt;
            if (_simulation.Step(settings, dt))
                Finished?.Invoke();
        }

        _interpolation = 1f;
    }

    private ParticleEmitterSettings Settings()
    {
        if (!_seeded)
        {
            _seed = UseFixedSeed ? Seed : (uint)Random.Shared.Next();
            _seeded = true;
        }

        return new ParticleEmitterSettings
        {
            Amount = Math.Max(Amount, 0),
            Lifetime = Lifetime,
            AmountRatio = AmountRatio,
            OneShot = OneShot,
            Explosiveness = Explosiveness,
            Randomness = Randomness,
            LocalCoords = LocalCoords,
            Seed = UseFixedSeed ? Seed : _seed,
            Emitter = ModelMatrix,
            Material = ProcessMaterial,
        };
    }

    // ── Rendering ──────────────────────────────────────────────────────────────

    internal override bool DrawsTransparent => _draw is { Blended: true };

    protected override void InitializeRenderResources(RenderServer server)
    {
        if (server.Particles is { } renderer)
        {
            _draw = new ParticleDrawState();
            renderer.Prepare(_draw, DrawPass1, MaterialOverride);
        }
    }

    protected override void ReleaseRenderResources()
    {
        if (_draw is not null)
            RenderServer?.Particles?.Release(_draw);
        _draw = null;
        _onGpu = false; // back in a tree, the emitter starts over on whichever path it takes
        base.ReleaseRenderResources();
    }

    public override void Draw(in ICamera camera, in LightEnvironment lightEnvironment)
    {
        if (_draw is null || (!_onGpu && _simulation.LiveCount == 0) || RenderServer?.Particles is not { } renderer)
            return;
        renderer.Draw(_draw, this, camera);
    }
}
