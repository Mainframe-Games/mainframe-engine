using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// A 2D particle emitter (Godot's <c>GPUParticles2D</c> with a <see cref="ParticleProcessMaterial"/>; ADRs 0187, 0303),
/// simulated in the same compute kernels as <see cref="GpuParticles3D"/> (or on the CPU, <see cref="SimulationTarget"/>),
/// in the XY plane in pixels with Y down: <see cref="Amount"/> particles, each restarting every <see cref="Lifetime"/>
/// seconds at an even phase squeezed by <see cref="Explosiveness"/> (1: all at once), only the first
/// <see cref="AmountRatio"/> of them emitting; <see cref="Preprocess"/> seconds are simulated when emission starts.
/// <see cref="OneShot"/> emits each particle once, then stops emitting and raises <see cref="Finished"/>. With
/// <see cref="LocalCoords"/> off particles stay where they were emitted in the world. Each particle is the
/// <see cref="Texture"/> centred on it, rotated, scaled and tinted (in slot order; additive materials in any order), under
/// the item's modulate, the canvas modulate and the 2D lights. Random streams differ from Godot's GPU ones.
/// </summary>
/// <remarks>
/// A <see cref="ParticleSimulationTarget.Gpu"/> emitter (the default) simulates in compute kernels and the canvas draws it
/// with one indirect instanced draw: nothing per particle runs on the CPU, and <see cref="LiveCount"/> and
/// <see cref="Finished"/> come from a readback <see cref="IVulkanContext.MaxFramesInFlight"/> frames late. It is inert
/// without a render server (a <see cref="HeadlessHost"/> dedicated server). It is drawn where its
/// <see cref="VisibilityRect"/> is on screen; a <see cref="ShaderMaterial"/>'s <c>vertex()</c> does not run on it. A
/// <see cref="ParticleSimulationTarget.Cpu"/> emitter simulates without a renderer too, draws CPU-built quads, and
/// <see cref="GetParticles"/> reads it.
/// </remarks>
[EditorIcon("star", Family = EditorIconFamily.Space2D)]
public class GpuParticles2D : Node2D
{
    private readonly ParticleEmitterDriver _driver = new(); // the clock and the target, shared with GpuParticles3D
    private ParticleGpuEmitter? _gpu;

    [Export] public Texture2D? Texture { get; set; }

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

    [Export] public int Amount { get; set; } = 8;

    [Export] public float Lifetime { get; set; } = 1f;

    /// <summary>Fraction (0..1) of <see cref="Amount"/> that emits.</summary>
    [Export(Range = "0,1,0.01")] public float AmountRatio { get; set; } = 1f;

    /// <summary>Seconds simulated at once when emission starts.</summary>
    [Export] public float Preprocess { get; set; }

    [Export] public bool LocalCoords { get; set; }

    /// <summary>Emit each particle once, then stop (Godot's <c>one_shot</c>); <see cref="Restart"/> or setting <see cref="Emitting"/> fires again.</summary>
    [Export] public bool OneShot { get; set; }

    /// <summary>0 spreads emission over the lifetime, 1 emits every particle at once (Godot's <c>explosiveness</c>).</summary>
    [Export(Range = "0,1,0.01")] public float Explosiveness { get; set; }

    /// <summary>Raised when a <see cref="OneShot"/> emitter's last particle has died (Godot's <c>finished</c>).</summary>
    [Signal] public event Action? Finished;

    /// <summary>Godot's culling rectangle, in the emitter's space: the item's bounds, so it is drawn while this is on screen.</summary>
    [Export] public Rect2 VisibilityRect { get; set; } = new(new Vector2(-100, -100), new Vector2(200, 200));

    /// <summary>
    /// Particles alive now; on the GPU, the count read back <see cref="IVulkanContext.MaxFramesInFlight"/> frames late (0
    /// until the first readback after a restart).
    /// </summary>
    public int LiveCount => _driver.LiveCount(_gpu);

    /// <summary>Whether this emitter simulates on the GPU now (tests, diagnostics).</summary>
    internal bool SimulatesOnGpu => _driver.OnGpu;

    /// <summary>The GPU simulation's state while <see cref="SimulatesOnGpu"/> (render-test scenes).</summary>
    internal ParticleGpuEmitter? GpuState => _driver.OnGpu ? _gpu : null;

    /// <summary>The CPU target's simulation (tests).</summary>
    internal ParticleSimulation3D Simulation => _driver.Simulation;

    private bool IsActive => SimulationTarget == ParticleSimulationTarget.Cpu || Tree?.Servers.Render is not null;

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
                Restart();   // a one-shot fires again from the start
                return;
            }

            _driver.Emitting = value;
            if (value && LiveCount == 0)
                _driver.PreprocessPending = true;
        }
    }

    /// <summary>
    /// Copies the live particles, in slot order, into <paramref name="destination"/> (up to its length) and returns how
    /// many it wrote: canvas-space position (z = 0) and velocity in pixels, age, life and colour as of the last step. Only a
    /// <see cref="ParticleSimulationTarget.Cpu"/> emitter has its particles on the CPU. Allocates nothing.
    /// </summary>
    /// <exception cref="InvalidOperationException">The emitter simulates on the GPU.</exception>
    public int GetParticles(Span<ParticleState> destination)
    {
        if (SimulationTarget != ParticleSimulationTarget.Cpu)
            throw new InvalidOperationException(
                $"GetParticles reads CPU-simulated particles: set {nameof(SimulationTarget)} to {nameof(ParticleSimulationTarget)}.{nameof(ParticleSimulationTarget.Cpu)}.");
        return _driver.GetParticles(destination, LocalCoords ? EmitterMatrix() : Matrix4x4.Identity, Lifetime);
    }

    /// <summary>Kills every particle and starts emitting from the start (Godot's <c>restart</c>); no allocation once sized.</summary>
    [AnimationMethod]
    public void Restart() => _driver.Restart(IsActive, IsActive && !_driver.OnGpu ? Settings() : default);

    protected override void OnProcess(in GameTime gameTime)
    {
        base.OnProcess(gameTime);
        if (!IsActive)
            return;
        var renderer = SimulationTarget == ParticleSimulationTarget.Gpu ? Tree?.Servers.Render?.Particles : null;
        if (_driver.SwitchPath(renderer is not null))
            ReleaseGpu();
        if (_driver.OnGpu)
            AdvanceGpu(gameTime.DeltaTime, renderer!);
        else if (_driver.AdvanceCpu(gameTime.DeltaTime, Settings(), Clock))
            Finished?.Invoke();
        QueueRedraw();
    }

    // Steps of at most 1/30 s with no interpolation, as the 2D emitter always stepped.
    private ParticleClock Clock => new(FixedFps: 0, Interpolate: false, Preprocess, OneShot);

    // VkDrawIndirectCommand: one quad per instance (the count is the GPU's). A static array: the span literal allocated.
    private static readonly uint[] QuadArgs = [6, 0, 0, 0, 0];

    private void AdvanceGpu(float seconds, ParticleRenderer renderer)
    {
        var amount = Math.Max(Amount, 0);
        if (amount == 0 || Lifetime <= 0f)
            return;
        // Additive particles need no order; any other blend draws in slot order (the GPU sort with Index keys).
        var additive = Material is CanvasItemMaterial { BlendMode: CanvasBlendMode.Add };
        var gpu = _gpu = renderer.Simulator.Ensure(_gpu, amount, surfaces: 1, sorted: !additive);
        ParticleSimulator.SetArgs(gpu, QuadArgs);
        gpu.Canvas = true;
        gpu.DrawOrder = GpuParticles3D.DrawOrderEnum.Index;
        gpu.CanvasFlags = (LocalCoords ? ParticleGpuEmitter.CanvasLocal : 0) |
            (ProcessMaterial is { ParticleFlagDisableZ: true } m ? ParticleGpuEmitter.CanvasDisableZ |
                (m.ParticleFlagAlignY ? ParticleGpuEmitter.CanvasAlignY : 0) : 0);
        var (finished, run) = _driver.AdvanceGpu(gpu, seconds, Settings(), Clock);
        if (finished)
            Finished?.Invoke();
        if (run)
            renderer.Simulator.Queue(gpu);
    }

    private ParticleEmitterSettings Settings() => new()
    {
        Amount = Math.Max(Amount, 0),
        Lifetime = Lifetime,
        AmountRatio = AmountRatio,
        OneShot = OneShot,
        Explosiveness = Explosiveness,
        LocalCoords = LocalCoords,
        Seed = (uint)(Math.Max(Amount, 0) * 7919 + 1), // fixed per amount, as the 2D emitter always was
        Emitter = EmitterMatrix(),
        Material = ProcessMaterial,
        Planar = true,
    };

    // The global transform as a row-vector 4×4 (ParticleEmitterSettings.Emitter).
    private Matrix4x4 EmitterMatrix()
    {
        var t = GlobalTransform;
        return new Matrix4x4(t.X.X, t.X.Y, 0f, 0f, t.Y.X, t.Y.Y, 0f, 0f, 0f, 0f, 1f, 0f, t.Origin.X, t.Origin.Y, 0f, 1f);
    }

    private void ReleaseGpu()
    {
        if (_gpu is not null)
            Tree?.Servers.Render?.Particles?.Simulator.Release(_gpu);
        _gpu = null;
    }

    protected override void OnExitTree()
    {
        ReleaseGpu();
        _driver.Detach(); // back in a tree, the emitter starts over on whichever path it takes
        base.OnExitTree();
    }

    protected override void OnDraw()
    {
        if (Texture is not { } texture || ProcessMaterial is not { } m)
            return;
        if (_driver.OnGpu)
        {
            if (_gpu is not null)
                DrawList.AddParticles(texture, _gpu, VisibilityRect); // one indirect draw (VulkanCanvasRenderer)
            return;
        }

        var simulation = _driver.Simulation;
        if (simulation.LiveCount == 0)
            return;
        var size = new Vector2(texture.Width, texture.Height);
        var toLocal = LocalCoords ? Transform2D.Identity : GlobalTransform.AffineInverse();
        var tables = simulation.Tables;
        foreach (ref readonly var p in simulation.Particles)
        {
            if (!p.Alive)
                continue;
            // Godot's process-material transform (particle_process_material.cpp): TRANSFORM[0] is the X basis.
            var velocity = new Vector2(p.Velocity.X, p.Velocity.Y);
            Vector2 x, y;
            if (m.ParticleFlagDisableZ && m.ParticleFlagAlignY && velocity.LengthSquared() > 0f)
            {
                y = Vector2.Normalize(velocity);
                x = new Vector2(y.Y, -y.X);
            }
            else if (m.ParticleFlagDisableZ)
            {
                var (sin, cos) = MathF.SinCos(p.Angle);
                (x, y) = (new Vector2(cos, -sin), new Vector2(sin, cos));
            }
            else
            {
                (x, y) = (new Vector2(MathF.Cos(p.Angle), 0f), Vector2.UnitY);   // about the Y axis, seen from the front
            }

            // The instance kernel's colour and scale: start colour × ramp at age / life, in linear light.
            var life = Math.Clamp(p.Age / (p.Life > 0f ? p.Life : Lifetime), 0f, 1f);
            var scale = p.Scale * tables.SampleScale(life);
            var tint = Linear(p.Color);
            if (tables.ColorRamp is not null)
                tint *= Linear(tables.SampleColorRamp(life));
            var transform = new Transform2D(x * scale, y * scale, new Vector2(p.Position.X, p.Position.Y));
            DrawSetTransformMatrix(toLocal * transform);
            DrawTexture(texture, -size / 2, tint);
        }

        DrawSetTransformMatrix(Transform2D.Identity);
    }

    private static Vector4 Linear(Vector4 c) =>
        new(ColorSpace.SrgbToLinear(c.X), ColorSpace.SrgbToLinear(c.Y), ColorSpace.SrgbToLinear(c.Z), c.W);
}
