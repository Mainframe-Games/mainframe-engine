using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;
using DrawOrderEnum = MainframeEngine.GpuParticles3D.DrawOrderEnum;
using EmitFlags = MainframeEngine.GpuParticles3D.EmitFlags;

/// <summary>What a <see cref="ParticleGpuScene"/> checks (ADR 0303, GPU particles phases 2 and 3).</summary>
public enum ParticleGpuCheck
{
    /// <summary>A GPU emitter's slots match a CPU emitter's with the same settings and seed, step for step.</summary>
    Match,

    /// <summary><see cref="Match"/> after 20 s of <see cref="ParticleEffect3D.Preprocess"/> (split into dispatches).</summary>
    Preprocess,

    /// <summary>GPU emitters draw indirectly with no CPU instances; one outside every view still simulates.</summary>
    Draw,

    /// <summary>Changing <see cref="ParticleEffect3D.Amount"/> resizes the GPU buffers and fills them.</summary>
    Resize,

    /// <summary>A one-shot finishes from the read-back count, and <see cref="ParticleEmitter3D.Restart"/> clears on the GPU.</summary>
    OneShot,

    /// <summary>
    /// Mixed emitters draw in each <see cref="ParticleEffect3D.DrawOrder"/> after the GPU sort (one of them over several
    /// blocks), every live particle drawn; an additive one records no sort.
    /// </summary>
    Sort,

    /// <summary><see cref="SceneTree.EmitParticle"/> takes free slots on the GPU, and is dropped when none is free.</summary>
    Emit,

    /// <summary>1,000,000 additive particles in one emitter: the GPU zone times are logged (the 1 ms budget).</summary>
    Million,
}

/// <summary>
/// The GPU simulation of <see cref="ParticleEmitter3D"/>s (ADR 0303): compute kernels step the slots and append the instances
/// the indirect draws read. Each scene checks itself through <see cref="RenderTestGame.Fail"/>; the CPU target of phase 1 is
/// the reference the GPU must match.
/// </summary>
public sealed class ParticleGpuScene(HostOptions host, ParticleGpuCheck check) : RenderTestGame(host)
{
    private const ulong MatchFrame = 90, PreprocessMatchFrame = 3;

    private GpuParticles3D _gpu = null!, _cpu = null!, _hidden = null!;
    private readonly List<GpuParticles3D> _sorted = [];
    private readonly Dictionary<GpuParticles3D, ParticleInstance[]> _sortedInstances = [];
    private readonly Dictionary<GpuParticles3D, int> _sortedLive = [];
    private Camera3D _camera = null!;
    private double _simulateMs, _instancesMs;
    private int _timedFrames;
    private Particle3D[]? _gpuSlots, _cpuSlots;
    private ulong _frame, _captureFrame;
    private bool _checked, _finished;
    private int _beforeRestart = -1;

    private RenderServer Render => Servers.Render!;

    protected override void LoadScene()
    {
        var scene = new Node3D { Name = $"{nameof(ParticleGpuScene)}{check}" };
        var camera = _camera = new Camera3D { Name = "Camera", Position = new Vector3(0f, 1.5f, 6f) };
        camera.LookAt(new Vector3(0f, 1f, 0f));
        scene.AddChild(camera);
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
                _gpu = Steady(48, lifetime: 0.9f);
                _gpu.Position = new Vector3(0f, 0.5f, 0f);
                scene.AddChild(_gpu);
                _hidden = Steady(24, lifetime: 1.6f);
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
                _hidden = Steady(1000, lifetime: 2f);
                _hidden.Name = "Restarted";
                scene.AddChild(_gpu);
                scene.AddChild(_hidden);
                break;
            case ParticleGpuCheck.Sort:
                // ViewDepth over 3,000 slots (4,096 keys: four blocks); the life orders read the age back from the scale.
                _sorted.Add(Sorted(DrawOrderEnum.ViewDepth, 3000, new Vector3(0f, 1f, 0f)));
                _sorted.Add(Sorted(DrawOrderEnum.Lifetime, 200, new Vector3(-1.5f, 1f, 0f)));
                _sorted.Add(Sorted(DrawOrderEnum.ReverseLifetime, 200, new Vector3(1.5f, 1f, 0f)));
                _sorted.Add(Sorted(DrawOrderEnum.Index, 200, new Vector3(0f, 2f, 0f)));
                foreach (var e in _sorted)
                    scene.AddChild(e);
                _gpu = Steady(500, lifetime: 1f); // additive, DrawOrder ViewDepth: no sort
                scene.AddChild(_gpu);
                break;
            case ParticleGpuCheck.Emit:
                _gpu = Steady(8, lifetime: 0.3f);
                _gpu.Name = "Manual";
                _gpu.ProcessMaterial!.Gravity = Vector3.Zero;
                _hidden = Steady(4, lifetime: 5f);
                _hidden.Name = "Full";
                _hidden.Explosiveness = 1f;
                scene.AddChild(_gpu);
                scene.AddChild(_hidden);
                break;
            case ParticleGpuCheck.Million:
                _gpu = Steady(1_000_000, lifetime: 1f);
                _gpu.Name = "Million";
                _gpu.DrawPass1 = new QuadMesh { Size = new Vector2(0.01f, 0.01f) };
                _gpu.ProcessMaterial!.EmissionSphereRadius = 2f;
                scene.AddChild(_gpu);
                break;
        }

        Renderer.SetClearColor(0.02f, 0.02f, 0.03f);
        Show(scene);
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

    // A mixed emitter in `order`: constant life and scale, so the scale curve (1 → 0) gives each instance's age.
    private static GpuParticles3D Sorted(DrawOrderEnum order, int amount, Vector3 at) => new()
    {
        Name = order.ToString(),
        Amount = amount,
        Lifetime = 1.5f,
        DrawOrder = order,
        UseFixedSeed = true,
        Seed = (uint)order + 11,
        Position = at,
        DrawPass1 = new QuadMesh { Size = new Vector2(0.08f, 0.08f) },
        MaterialOverride = new StandardMaterial3D
        {
            ShadingMode = ShadingMode.Unshaded,
            Transparency = AlphaMode.Blend,
            VertexColorUseAsAlbedo = true,
            BillboardMode = BillboardMode.Particles,
        },
        ProcessMaterial = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 0.6f,
            Direction = Vector3.UnitZ,
            Spread = 180f,
            InitialVelocityMin = 0.2f,
            InitialVelocityMax = 1.5f,
            Gravity = Vector3.Zero,
            ScaleCurve = new Curve { Offsets = [0f, 1f], Values = [1f, 0f] },
            Color = new Vector4(0.9f, 0.5f, 0.3f, 0.8f),
        },
    };

    // How the particles of an emitter are simulated.
    private (ParticleEmitterDriver Driver, ParticleGpuEmitter? Gpu) Run(GpuParticles3D node) => Tree.ParticleEmitters!.StateOf(Shown[node]) ?? throw new InvalidOperationException($"'{node.Name}' has not run.");

    private int LiveCount(GpuParticles3D node) => Shown.Get<ParticleEmitter3D>(node).LiveCount;

    protected override void UpdateScene(in GameTime gameTime)
    {
        _frame = gameTime.FrameCount;
        _finished |= check == ParticleGpuCheck.OneShot && Shown.Get<ParticleEmitter3D>(_gpu).Finished; // true for one frame
        switch (check)
        {
            case ParticleGpuCheck.Sort:
                UpdateSort();
                return;
            case ParticleGpuCheck.Emit:
                UpdateEmit();
                return;
            case ParticleGpuCheck.Million:
                UpdateMillion();
                return;
        }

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
            if (Run(_gpu).Gpu is not { } state)
            {
                Fail($"the GPU emitter does not simulate on the GPU (frame {_frame})");
                _checked = true;
                return;
            }

            ParticleSimulator.Capture(state, slots => _gpuSlots = slots);
        }
        else if (_frame == _captureFrame + 1)
            _cpuSlots = Run(_cpu).Driver.Simulation.Particles.ToArray();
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
        if (!Run(_gpu).Driver.OnGpu || !Run(_hidden).Driver.OnGpu)
            Fail($"additive emitters should simulate on the GPU (shown {Run(_gpu).Driver.OnGpu}, hidden {Run(_hidden).Driver.OnGpu})");
        // Last frame's numbers: this update runs before this frame's render.
        if (particles.InstancesThisFrame != 0)
            Fail($"{particles.InstancesThisFrame} CPU instances with only GPU emitters (expected 0)");
        if (particles.Simulator.LastSimulated != 2)
            Fail($"{particles.Simulator.LastSimulated} emitters simulated, expected 2");
        if (particles.Simulator.LastWritten != 1)
            Fail($"{particles.Simulator.LastWritten} emitters wrote instances, expected 1 (the other is behind the camera)");
        if (LiveCount(_hidden) == 0)
            Fail("the culled emitter stopped simulating (0 alive)");
        if (LiveCount(_gpu) == 0)
            Fail("nothing alive");
    }

    protected override void OnRenderMainPass(in GameTime gameTime)
    {
        // The draw count is per frame: read it after this frame's scene pass.
        if (check == ParticleGpuCheck.Draw && _frame == 30 && Render.Particles!.IndirectDrawsThisFrame != 1)
            Fail($"{Render.Particles!.IndirectDrawsThisFrame} indirect draws, expected 1 (one quad)");
    }

    private void UpdateResize()
    {
        switch (_frame)
        {
            case 40:
                if (LiveCount(_gpu) < 950)
                    Fail($"{LiveCount(_gpu)} alive before the resize, expected about 1000");
                Shown.Get<ParticleEmitter3D>(_gpu).Effect.Value!.Amount = 4000;
                break;
            case 80:
                _checked = true;
                if (Run(_gpu).Gpu is not { Amount: 4000 })
                    Fail($"the GPU buffers hold {Run(_gpu).Gpu?.Amount} slots after the resize, expected 4000");
                if (LiveCount(_gpu) < 3800)
                    Fail($"{LiveCount(_gpu)} alive after the resize, expected about 4000");
                break;
        }
    }

    private void UpdateOneShot()
    {
        switch (_frame)
        {
            case 60:
                if (!_finished)
                    Fail($"the one-shot did not finish within 1 s of a 0.4 s lifetime ({LiveCount(_gpu)} alive, emitting {Shown.Get<ParticleEmitter3D>(_gpu).Emitting})");
                if (LiveCount(_hidden) < 400)
                    Fail($"{LiveCount(_hidden)} alive in the steady emitter at 1 s, expected about 500");
                _beforeRestart = LiveCount(_hidden);
                Shown.Get<ParticleEmitter3D>(_hidden).Restart();
                Shown.Get<ParticleEmitter3D>(_gpu).Restart();
                _finished = false;
                break;
            case 66:
                // Restarted 6 frames ago; the count read back is at most 3 frames old: about 3 frames' worth of starts.
                if (LiveCount(_hidden) >= _beforeRestart / 2)
                    Fail($"{LiveCount(_hidden)} alive after the restart (before: {_beforeRestart}): the GPU did not clear the slots");
                if (LiveCount(_gpu) == 0)
                    Fail("the restarted one-shot has no particles");
                break;
            case 110:
                _checked = true;
                if (!_finished)
                    Fail("the restarted one-shot did not finish again");
                break;
        }
    }

    private void UpdateSort()
    {
        if (_frame == 30)
        {
            // Last frame's dispatch: 4 mixed emitters sorted (6 passes for 4,096 keys, 1 for each 1,024), not the additive one.
            var simulator = Render.Particles!.Simulator;
            if (simulator.LastSorted != 4 || simulator.LastSortDispatches != 9)
                Fail($"{simulator.LastSorted} emitters sorted in {simulator.LastSortDispatches} passes, expected 4 in 9 (the additive one skips the sort)");
            foreach (var e in _sorted)
            {
                if (Run(e).Gpu is not { } state)
                {
                    Fail($"the mixed {e.Name} emitter does not simulate on the GPU");
                    continue;
                }

                ParticleSimulator.CaptureInstances(state, instances =>
                {
                    _sortedInstances[e] = instances;
                    _sortedLive[e] = state.LiveCount; // the same readback
                });
            }
        }
        else if (_frame > 30 && !_checked && _sortedInstances.Count == _sorted.Count)
        {
            _checked = true;
            foreach (var e in _sorted)
                CheckOrder(e, _sortedInstances[e], _sortedLive[e]);
        }
    }

    private void CheckOrder(GpuParticles3D e, ParticleInstance[] instances, int live)
    {
        // At 0.5 s of a 1.5 s lifetime about a third of the slots have started.
        if (instances.Length != live || live < e.Amount / 4)
        {
            Fail($"{e.Name}: {instances.Length} instances drawn, {live} alive (expected equal, at least {e.Amount / 4})");
            return;
        }

        var forward = -Vector3.Normalize(_camera.GlobalTransform.Basis.Z);
        var position = _camera.GlobalPosition;
        var drops = 0;
        for (var i = 1; i < instances.Length; i++)
        {
            ref readonly var a = ref instances[i - 1];
            ref readonly var b = ref instances[i];
            var (ka, kb) = e.DrawOrder switch
            {
                // Farthest first: the depth along the camera's forward falls.
                DrawOrderEnum.ViewDepth => (-Depth(a), -Depth(b)),
                // The scale is 1 − age / life: the oldest (least life left, smallest) first, or the youngest. In slot
                // order the slots started one after another: the scale grows from slot to slot but for one wrap.
                DrawOrderEnum.Lifetime or DrawOrderEnum.Index => (a.PositionScale.W, b.PositionScale.W),
                _ => (-a.PositionScale.W, -b.PositionScale.W),
            };
            if (kb < ka - 1e-4f)
                drops++;
        }

        var allowed = e.DrawOrder == DrawOrderEnum.Index ? 1 : 0;
        Console.WriteLine($"Particle sort ({e.Name}): {instances.Length} drawn, {drops} out of order");
        if (drops > allowed)
            Fail($"{e.Name}: {drops} of {instances.Length} instances out of {e.DrawOrder} order");

        float Depth(in ParticleInstance p) => Vector3.Dot(new Vector3(p.PositionScale.X, p.PositionScale.Y, p.PositionScale.Z) - position, forward);
    }

    private ParticleInstance[]? _manual, _full;

    private void UpdateEmit()
    {
        switch (_frame)
        {
            case 2:
                Shown.Get<ParticleEmitter3D>(_gpu).Emitting = false; // its 0.3 s particles die: every slot is free by frame 20
                break;
            case 20:
                if (LiveCount(_gpu) != 0 || LiveCount(_hidden) != 4)
                    Fail($"before emitting: {LiveCount(_gpu)} alive in the stopped emitter (expected 0), {LiveCount(_hidden)} in the full one (expected 4)");
                for (var i = 0; i < 3; i++)
                    Tree.EmitParticle(Shown[_gpu], new Transform3D(Basis.Identity, new Vector3(i + 1f, 1f, 0f)), new Vector3(0f, 0f, 0.25f * (i + 1)),
                        Colors.White, EmitFlags.Position | EmitFlags.Velocity);
                Tree.EmitParticle(Shown[_hidden], new Transform3D(Basis.Identity, new Vector3(0f, 5f, 0f)), Vector3.Zero, Colors.White,
                    EmitFlags.Position);
                break;
            case 21:
                // The requests went to the GPU in frame 20's process and were emitted by its dispatch: capture the next one.
                ParticleSimulator.CaptureInstances(Run(_gpu).Gpu!, instances => _manual = instances);
                ParticleSimulator.CaptureInstances(Run(_hidden).Gpu!, instances => _full = instances);
                break;
            default:
                if (_frame > 21 && !_checked && _manual is not null && _full is not null)
                {
                    _checked = true;
                    CheckEmit(_manual, _full);
                }

                break;
        }
    }

    private void CheckEmit(ParticleInstance[] manual, ParticleInstance[] full)
    {
        // Unsorted emitters draw in slot order up to the last live slot: dead slots in between are zero-scale instances.
        manual = manual.Where(p => p.PositionScale.W > 0f).ToArray();
        full = full.Where(p => p.PositionScale.W > 0f).ToArray();
        if (manual.Length != 3)
            Fail($"{manual.Length} hand-emitted particles drawn, expected 3");
        for (var i = 0; i < 3; i++)
        {
            var velocity = new Vector3(0f, 0f, 0.25f * (i + 1));
            var match = manual.Any(p => MathF.Abs(p.PositionScale.X - (i + 1f)) < 1e-3f && MathF.Abs(p.PositionScale.Y - 1f) < 1e-3f &&
                p.PositionScale.Z is >= 0f and < 0.1f && Vector3.Distance(new Vector3(p.VelocityAngle.X, p.VelocityAngle.Y, p.VelocityAngle.Z), velocity) < 1e-4f);
            if (!match)
                Fail($"no particle at x = {i + 1} with velocity {velocity}: {string.Join("; ", manual.Select(p => $"{p.PositionScale} {p.VelocityAngle}"))}");
        }

        if (full.Length != 4 || full.Any(p => p.PositionScale.Y > 4f))
            Fail($"the full emitter drew {full.Length} particles (expected its 4), or the dropped request's");
        Console.WriteLine($"Particle emit: {manual.Length} hand-emitted drawn; the full emitter {full.Length}");
    }

    private void UpdateMillion()
    {
        // Timed and checked from 1 s (every slot started) to the end of the run, whose length the host sets (a CPU device
        // measures fewer --alloc frames); reported from DisposeScene, so nothing here allocates inside the window.
        if (_frame <= 60)
            return;
        var profiler = Vulkan.GpuProfiler;
        _simulateMs += profiler.LastMilliseconds(EngineMarkers.GpuParticlesSimulate);
        _instancesMs += profiler.LastMilliseconds(EngineMarkers.GpuParticlesInstances);
        _timedFrames++;
        _checked = true;
    }

    protected override void DisposeScene()
    {
        if (check == ParticleGpuCheck.Million && _timedFrames > 0)
        {
            if (LiveCount(_gpu) < 900_000)
                Fail($"{LiveCount(_gpu)} of 1,000,000 alive");
            var simulate = _simulateMs / _timedFrames;
            var instances = _instancesMs / _timedFrames;
            Console.WriteLine($"Particle million: {LiveCount(_gpu)} alive; GPU simulate {simulate:0.000} ms + instances {instances:0.000} ms = " +
                $"{simulate + instances:0.000} ms per frame over {_timedFrames} frames (budget 1 ms on the M5)");
        }

        if (!_checked)
            Fail($"the {check} self-check did not run");
    }
}
