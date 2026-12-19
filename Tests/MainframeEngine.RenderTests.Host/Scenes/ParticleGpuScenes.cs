using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary>What a <see cref="ParticleGpuScene"/> checks (ADR 0303, GPU particles phase 2).</summary>
public enum ParticleGpuCheck
{
    /// <summary>A GPU emitter's slots match a CPU emitter's with the same settings and seed, step for step.</summary>
    Match,

    /// <summary><see cref="Match"/> after 20 s of <see cref="GpuParticles3D.Preprocess"/> (split into dispatches).</summary>
    Preprocess,

    /// <summary>GPU emitters draw indirectly with no CPU instances; one outside every view still simulates.</summary>
    Draw,

    /// <summary>Changing <see cref="GpuParticles3D.Amount"/> resizes the GPU buffers and fills them.</summary>
    Resize,

    /// <summary>A one-shot finishes from the read-back count, and <see cref="GpuParticles3D.Restart"/> clears on the GPU.</summary>
    OneShot,
}

/// <summary>
/// The GPU simulation of <see cref="GpuParticles3D"/> (ADR 0303): compute kernels step the slots and append the instances
/// the indirect draws read. Each scene checks itself through <see cref="RenderTestGame.Fail"/>; the CPU target of phase 1 is
/// the reference the GPU must match.
/// </summary>
public sealed class ParticleGpuScene(HostOptions host, ParticleGpuCheck check) : RenderTestGame(host)
{
    private const ulong MatchFrame = 90, PreprocessMatchFrame = 3;

    private GpuParticles3D _gpu = null!, _cpu = null!, _hidden = null!;
    private Particle3D[]? _gpuSlots, _cpuSlots;
    private ulong _frame, _captureFrame;
    private bool _checked, _finished;
    private int _beforeRestart = -1;

    private RenderServer Render => Servers.Render!;

    protected override void LoadScene()
    {
        var scene = new Node3D { Name = $"{nameof(ParticleGpuScene)}{check}" };
        var camera = new Camera3D { Name = "Camera", Position = new Vector3(0f, 1.5f, 6f) };
        camera.LookAt(new Vector3(0f, 1f, 0f));
        scene.AddChild(camera);
        var sprite = ParticleFx.SoftDisc();
        switch (check)
        {
            case ParticleGpuCheck.Match or ParticleGpuCheck.Preprocess:
                _gpu = Reference(ParticleSimulationTarget.Gpu);
                _cpu = Reference(ParticleSimulationTarget.Cpu);
                scene.AddChild(_gpu);
                scene.AddChild(_cpu);
                _captureFrame = check == ParticleGpuCheck.Preprocess ? PreprocessMatchFrame : MatchFrame;
                break;
            case ParticleGpuCheck.Draw:
                _gpu = ParticleFx.Flames(sprite);
                _gpu.Position = new Vector3(0f, 0.5f, 0f);
                scene.AddChild(_gpu);
                _hidden = ParticleFx.Embers();
                _hidden.Name = "Behind";
                _hidden.Position = new Vector3(0f, 1f, 40f); // behind the camera
                scene.AddChild(_hidden);
                break;
            case ParticleGpuCheck.Resize:
                _gpu = Steady(1000, lifetime: 0.5f);
                scene.AddChild(_gpu);
                break;
            case ParticleGpuCheck.OneShot:
                _gpu = Steady(500, lifetime: 0.4f);
                _gpu.OneShot = true;
                _gpu.Explosiveness = 1f;
                _gpu.Finished += () => _finished = true;
                _hidden = Steady(1000, lifetime: 2f);
                _hidden.Name = "Restarted";
                scene.AddChild(_gpu);
                scene.AddChild(_hidden);
                break;
        }

        Renderer.SetClearColor(0.02f, 0.02f, 0.03f);
        Tree.ChangeScene(scene);
    }

    // An emitter using every part of the specification the kernel ports, with settings that keep the slots' starts off
    // the step boundaries (the GPU clock is a 32-bit float, the CPU's a double).
    private GpuParticles3D Reference(ParticleSimulationTarget target) => new()
    {
        Name = target.ToString(),
        SimulationTarget = target,
        Amount = 97,
        Lifetime = 1.3f,
        Randomness = 0.35f,
        Explosiveness = 0.2f,
        FixedFps = 60,
        Preprocess = check == ParticleGpuCheck.Preprocess ? 20f : 0f,
        UseFixedSeed = true,
        Seed = 1234,
        Position = new Vector3(0f, 0.5f, 0f),
        RotationDegrees = new Vector3(0f, 30f, 10f),
        DrawPass1 = new QuadMesh { Size = new Vector2(0.1f, 0.1f) },
        MaterialOverride = new StandardMaterial3D
        {
            ShadingMode = ShadingMode.Unshaded,
            BlendMode = StandardMaterial3D.BlendModeEnum.Add,
            VertexColorUseAsAlbedo = true,
            BillboardMode = BillboardMode.Particles,
        },
        ProcessMaterial = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Ring,
            EmissionRingAxis = new Vector3(0.2f, 1f, 0f),
            EmissionRingRadius = 0.6f,
            EmissionRingInnerRadius = 0.2f,
            EmissionRingHeight = 0.1f,
            Direction = new Vector3(0.3f, 1f, 0f),
            Spread = 35f,
            InitialVelocityMin = 0.8f,
            InitialVelocityMax = 1.7f,
            Gravity = new Vector3(0f, -1.2f, 0f),
            LinearAccelMin = -0.4f,
            LinearAccelMax = 0.6f,
            DampingMin = 0.1f,
            DampingMax = 0.5f,
            AngleMin = -40f,
            AngleMax = 40f,
            AngularVelocityMin = -90f,
            AngularVelocityMax = 120f,
            ScaleMin = 0.5f,
            ScaleMax = 1.2f,
            ScaleCurve = new Curve { Offsets = [0f, 0.4f, 1f], Values = [0.2f, 1f, 0f] },
            Color = new Vector4(1.2f, 0.9f, 0.6f, 1f),
            ColorInitialRamp = new Gradient { Offsets = [0f, 1f], Colors = [new Vector4(1f, 0.2f, 0.1f, 1f), new Vector4(0.2f, 0.4f, 1f, 1f)] },
            ColorRamp = new Gradient { Offsets = [0f, 1f], Colors = [Vector4.One, new Vector4(1f, 1f, 1f, 0f)] },
            HueVariationMin = -0.1f,
            HueVariationMax = 0.15f,
            LifetimeRandomness = 0.4f,
            TurbulenceEnabled = true,
            TurbulenceNoiseScale = 0.8f,
            TurbulenceNoiseSpeed = new Vector3(0.1f, 0.2f, 0f),
            TurbulenceInfluenceMin = 0.05f,
            TurbulenceInfluenceMax = 0.12f,
        },
    };

    // A plain additive emitter whose slots all live their whole lifetime: once every slot has started, all are alive.
    private static GpuParticles3D Steady(int amount, float lifetime) => new()
    {
        Name = "Steady",
        Amount = amount,
        Lifetime = lifetime,
        UseFixedSeed = true,
        Seed = 7,
        Position = new Vector3(0f, 1f, 0f),
        DrawPass1 = new QuadMesh { Size = new Vector2(0.05f, 0.05f) },
        MaterialOverride = new StandardMaterial3D
        {
            ShadingMode = ShadingMode.Unshaded,
            BlendMode = StandardMaterial3D.BlendModeEnum.Add,
            VertexColorUseAsAlbedo = true,
            BillboardMode = BillboardMode.Particles,
        },
        ProcessMaterial = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 0.5f,
            Direction = Vector3.UnitY,
            Spread = 60f,
            InitialVelocityMin = 0.5f,
            InitialVelocityMax = 1f,
            Color = new Vector4(0.4f, 0.8f, 1f, 1f),
        },
    };

    protected override void UpdateScene(in GameTime gameTime)
    {
        _frame = gameTime.FrameCount;
        switch (check)
        {
            case ParticleGpuCheck.Match or ParticleGpuCheck.Preprocess:
                UpdateMatch();
                break;
            case ParticleGpuCheck.Draw:
                UpdateDraw();
                break;
            case ParticleGpuCheck.Resize:
                UpdateResize();
                break;
            case ParticleGpuCheck.OneShot:
                UpdateOneShot();
                break;
        }
    }

    private void UpdateMatch()
    {
        // The capture copies the slots the frame's simulate pass wrote; the CPU emitter holds the same step after that
        // frame's tick, which is the next update.
        if (_frame == _captureFrame)
        {
            if (_gpu.GpuState is not { } state)
            {
                Fail($"the GPU emitter does not simulate on the GPU (frame {_frame})");
                _checked = true;
                return;
            }

            ParticleSimulator.Capture(state, slots => _gpuSlots = slots);
        }
        else if (_frame == _captureFrame + 1)
            _cpuSlots = _cpu.Simulation.Particles.ToArray();
        else if (_gpuSlots is not null && _cpuSlots is not null && !_checked)
        {
            _checked = true;
            Compare(_gpuSlots, _cpuSlots);
        }
    }

    private void Compare(Particle3D[] gpu, Particle3D[] cpu)
    {
        if (gpu.Length != cpu.Length)
        {
            Fail($"{gpu.Length} GPU slots, {cpu.Length} CPU slots");
            return;
        }

        int alive = 0, mismatched = 0;
        string? first = null;
        for (var i = 0; i < gpu.Length; i++)
        {
            ref readonly var g = ref gpu[i];
            ref readonly var c = ref cpu[i];
            var problem = g.Alive != c.Alive ? $"alive {g.Alive} vs {c.Alive}"
                : !c.Alive ? null
                : Differs("age", g.Age, c.Age) ?? Differs("life", g.Life, c.Life) ?? Differs("position", g.Position, c.Position)
                  ?? Differs("velocity", g.Velocity, c.Velocity) ?? Differs("angle", g.Angle, c.Angle)
                  ?? Differs("scale", g.Scale, c.Scale) ?? Differs("colour", g.Color, c.Color, 2e-3f);
            if (c.Alive)
                alive++;
            if (problem is null)
                continue;
            mismatched++;
            first ??= $"slot {i}: {problem}";
        }

        Console.WriteLine($"Particle match ({check}): {alive} of {cpu.Length} slots alive, {mismatched} differ");
        if (alive < cpu.Length / 4)
            Fail($"only {alive} of {cpu.Length} CPU slots are alive: the comparison sees too little");
        if (mismatched > 0)
            Fail($"{mismatched} of {cpu.Length} GPU slots differ from the CPU reference; first: {first}");
    }

    private static bool Near(float a, float b, float tolerance) => MathF.Abs(a - b) <= tolerance * MathF.Max(1f, MathF.Abs(b));

    private static string? Differs(string what, float g, float c, float tolerance = 1e-3f) =>
        Near(g, c, tolerance) ? null : $"{what} {g} vs {c}";

    private static string? Differs(string what, Vector3 g, Vector3 c, float tolerance = 1e-3f) =>
        Near(g.X, c.X, tolerance) && Near(g.Y, c.Y, tolerance) && Near(g.Z, c.Z, tolerance) ? null : $"{what} {g} vs {c}";

    private static string? Differs(string what, Vector4 g, Vector4 c, float tolerance) =>
        Near(g.X, c.X, tolerance) && Near(g.Y, c.Y, tolerance) && Near(g.Z, c.Z, tolerance) && Near(g.W, c.W, tolerance)
            ? null
            : $"{what} {g} vs {c}";

    private void UpdateDraw()
    {
        if (_frame != 30)
            return;
        _checked = true;
        var particles = Render.Particles!;
        if (!_gpu.SimulatesOnGpu || !_hidden.SimulatesOnGpu)
            Fail($"additive emitters should simulate on the GPU (flames {_gpu.SimulatesOnGpu}, embers {_hidden.SimulatesOnGpu})");
        // Last frame's numbers: this update runs before this frame's render.
        if (particles.InstancesThisFrame != 0)
            Fail($"{particles.InstancesThisFrame} CPU instances with only GPU emitters (expected 0)");
        if (particles.Simulator.LastSimulated != 2)
            Fail($"{particles.Simulator.LastSimulated} emitters simulated, expected 2");
        if (particles.Simulator.LastWritten != 1)
            Fail($"{particles.Simulator.LastWritten} emitters wrote instances, expected 1 (the embers are behind the camera)");
        if (_hidden.LiveCount == 0)
            Fail("the culled embers stopped simulating (0 alive)");
        if (_gpu.LiveCount == 0)
            Fail("no flames alive");
    }

    protected override void OnRenderMainPass(in GameTime gameTime)
    {
        // The draw count is per frame: read it after this frame's scene pass.
        if (check == ParticleGpuCheck.Draw && _frame == 30 && Render.Particles!.IndirectDrawsThisFrame != 1)
            Fail($"{Render.Particles!.IndirectDrawsThisFrame} indirect draws, expected 1 (the flames' quad)");
    }

    private void UpdateResize()
    {
        switch (_frame)
        {
            case 40:
                if (_gpu.LiveCount < 950)
                    Fail($"{_gpu.LiveCount} alive before the resize, expected about 1000");
                _gpu.Amount = 4000;
                break;
            case 80:
                _checked = true;
                if (_gpu.GpuState is not { Amount: 4000 })
                    Fail($"the GPU buffers hold {_gpu.GpuState?.Amount} slots after the resize, expected 4000");
                if (_gpu.LiveCount < 3800)
                    Fail($"{_gpu.LiveCount} alive after the resize, expected about 4000");
                break;
        }
    }

    private void UpdateOneShot()
    {
        switch (_frame)
        {
            case 60:
                if (!_finished)
                    Fail($"the one-shot did not finish within 1 s of a 0.4 s lifetime ({_gpu.LiveCount} alive, emitting {_gpu.Emitting})");
                if (_hidden.LiveCount < 400)
                    Fail($"{_hidden.LiveCount} alive in the steady emitter at 1 s, expected about 500");
                _beforeRestart = _hidden.LiveCount;
                _hidden.Restart();
                _gpu.Restart();
                _finished = false;
                break;
            case 66:
                // Restarted 6 frames ago; the count read back is at most 3 frames old: about 3 frames' worth of starts.
                if (_hidden.LiveCount >= _beforeRestart / 2)
                    Fail($"{_hidden.LiveCount} alive after the restart (before: {_beforeRestart}): the GPU did not clear the slots");
                if (_gpu.LiveCount == 0)
                    Fail("the restarted one-shot has no particles");
                break;
            case 110:
                _checked = true;
                if (!_finished)
                    Fail("the restarted one-shot did not finish again");
                break;
        }
    }

    protected override void DisposeScene()
    {
        if (!_checked)
            Fail($"the {check} self-check did not run");
    }
}
