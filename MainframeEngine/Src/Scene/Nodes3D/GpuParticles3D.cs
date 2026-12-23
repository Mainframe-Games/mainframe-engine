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

    private readonly ParticleEmitterDriver _driver = new(); // the clock and the target (ADR 0303), shared with GpuParticles2D
    private ParticleDrawState? _draw;
    private uint _seed;
    private bool _seeded;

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
            if (IsActive && _driver.HasStarted && _driver.Emitting)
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
        get => _driver.Emitting;
        set
        {
            if (value == _driver.Emitting)
                return;
            if (value && OneShot)
            {
                Restart();
                return;
            }

            _driver.Emitting = value;
            if (value && LiveCount == 0)
                _driver.PreprocessPending = true;
        }
    }

    /// <summary>
    /// Particles alive now; on the GPU, the count read back <see cref="IVulkanContext.MaxFramesInFlight"/> frames late (0
    /// until the first readback after a restart).
    /// </summary>
    public int LiveCount => _driver.LiveCount(_draw?.Gpu);

    /// <summary>Whether this emitter simulates on the GPU now (tests, diagnostics).</summary>
    internal bool SimulatesOnGpu => _driver.OnGpu;

    /// <summary>The GPU simulation's state while <see cref="SimulatesOnGpu"/> (render-test scenes).</summary>
    internal ParticleGpuEmitter? GpuState => _driver.OnGpu ? _draw?.Gpu : null;

    /// <summary>The simulation (render server, tests).</summary>
    internal ParticleSimulation3D Simulation => _driver.Simulation;

    /// <summary>How far between the last two steps particles are drawn (0..1; 1 without interpolation).</summary>
    internal float InterpolationFraction => _driver.Interpolation;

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
        return _driver.GetParticles(destination, LocalCoords ? ModelMatrix : Matrix4x4.Identity, Lifetime);
    }

    /// <summary>
    /// Kills every particle and starts emitting from the start (Godot's <c>restart</c>); no allocation once sized. Without a
    /// render server (headless) it only marks the emitter as emitting: the restart waits until it can be drawn.
    /// </summary>
    [AnimationMethod]
    public void Restart()
    {
        _seeded = false;
        _driver.Restart(IsActive, IsActive && !_driver.OnGpu ? Settings() : default);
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
            _driver.Simulation.EmitManual(Settings(), transform, velocity, new Vector4(color.R, color.G, color.B, color.A), flags);
            return;
        }

        if (ProcessMaterial is null)
            return;
        _driver.QueueEmit(new GpuEmitRequest
        {
            PositionScale = new Vector4(transform.Origin, transform.Basis.X.Length()),
            Velocity = new Vector4(velocity, 0f),
            Color = new Vector4(color.R, color.G, color.B, color.A),
            Flags = (uint)flags,
        });
    }

    // Whether the next OnProcess runs this emitter on the GPU path.
    private bool WillSimulateOnGpu => _driver.OnGpu || (_draw is not null && RenderServer?.Particles is not null &&
        SimulationTarget == ParticleSimulationTarget.Gpu && !SimulateWithoutRenderer);

    protected override void OnProcess(in GameTime gameTime)
    {
        base.OnProcess(gameTime);
        if (!IsActive)
            return;
        var renderer = _draw is not null ? RenderServer?.Particles : null;
        renderer?.Prepare(_draw!, DrawPass1, MaterialOverride); // uploads join this frame (before it records)
        var gpu = renderer is not null && SimulationTarget == ParticleSimulationTarget.Gpu && !SimulateWithoutRenderer;
        if (_driver.SwitchPath(gpu) && _draw is not null)
            RenderServer?.Particles?.ReleaseGpu(_draw);
        var seconds = gameTime.DeltaTime * Math.Max(SpeedScale, 0f);
        if (_driver.OnGpu)
        {
            AdvanceGpu(seconds, renderer!);
            return;
        }

        if (_draw is not null)
            ParticleRenderer.EnsureCpuScratch(_draw, Amount);
        Advance(seconds);
    }

    private ParticleClock Clock => new(FixedFps, Interpolate, Preprocess, OneShot);

    // The GPU path's frame: the driver's runs of steps, then this emitter's draw order, world and culling box.
    private void AdvanceGpu(float seconds, ParticleRenderer renderer)
    {
        var amount = Math.Max(Amount, 0);
        if (amount == 0 || Lifetime <= 0f)
            return;
        var gpu = renderer.PrepareGpu(_draw!, amount);
        gpu.DrawOrder = DrawOrder;
        var (finished, run) = _driver.AdvanceGpu(gpu, seconds, Settings(), Clock);
        if (finished)
            Finished?.Invoke();
        if (!run)
            return;
        gpu.World = VisualWorld;
        gpu.Bounds = VisibilityAabb.IsEmpty ? Aabb.Empty : VisibilityAabb.Transform(ModelMatrix);
        renderer.Simulator.Queue(gpu);
    }

    /// <summary>Advances the simulation by <paramref name="seconds"/> (already scaled by <see cref="SpeedScale"/>).</summary>
    internal void Advance(float seconds)
    {
        if (_driver.AdvanceCpu(seconds, Settings(), Clock))
            Finished?.Invoke();
    }

    private ParticleEmitterSettings Settings()
    {
        if (!_seeded)
        {
            _seed = UseFixedSeed ? Seed : (uint)GameRandom.Next();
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
        _driver.Detach(); // back in a tree, the emitter starts over on whichever path it takes
        base.ReleaseRenderResources();
    }

    public override void Draw(in ICamera camera, in LightEnvironment lightEnvironment)
    {
        if (_draw is null || (!_driver.OnGpu && _driver.Simulation.LiveCount == 0) || RenderServer?.Particles is not { } renderer)
            return;
        var source = new ParticleDrawSource
        {
            Simulation = _driver.Simulation,
            Model = ModelMatrix,
            VisibilityAabb = VisibilityAabb,
            LocalCoords = LocalCoords,
            DrawOrder = DrawOrder,
            ProcessMaterial = ProcessMaterial,
            Lifetime = Lifetime,
            Interpolation = _driver.Interpolation,
        };
        renderer.Draw(_draw, source, camera);
    }
}
