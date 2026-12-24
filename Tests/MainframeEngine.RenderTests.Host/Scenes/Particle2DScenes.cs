using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

/// <summary>What a <see cref="Particle2DScene"/> checks (ADR 0303, GPU particles phase 4).</summary>
public enum Particle2DCheck
{
    /// <summary>A GPU 2D emitter's slots match a CPU one's with the same settings, step for step.</summary>
    Match,

    /// <summary>GPU 2D emitters draw with one indirect draw each, unsorted in slot order, and build no quads on the CPU.</summary>
    Draw,

    /// <summary>The golden: mixed and additive emitters, world and local coordinates, under a canvas modulate and a light.</summary>
    Golden,
}

/// <summary>
/// <see cref="ParticleEmitter2D"/>s on the GPU kernels (ADR 0303 phase 4): the planar specification, the canvas's indirect
/// particle draw, and a golden. The checks report through <see cref="RenderTestGame.Fail"/>; the CPU target is the
/// reference the GPU must match.
/// </summary>
public sealed class Particle2DScene(HostOptions host, Particle2DCheck check) : RenderTestGame(host)
{
    private const ulong MatchFrame = 90, DrawFrame = 30;

    private GpuParticles2D _gpu = null!, _cpu = null!, _additive = null!;
    private Particle3D[]? _gpuSlots, _cpuSlots;
    private ulong _frame;
    private bool _checked;

    private RenderServer Render => Servers.Render!;

    protected override void LoadScene()
    {
        var canvas = Servers.Get<CanvasServer>()!;
        canvas.ClearColor = new Vector4(0.08f, 0.08f, 0.1f, 1f);
        Root.ContentScaleMode = ContentScaleMode.CanvasItems;
        Root.ContentScaleAspect = ContentScaleAspect.Expand;
        Root.ContentScaleSize = new Vector2(480, 270);
        var root = new Node2D { Name = $"{nameof(Particle2DScene)}{check}" };
        var disc = ParticleFx.SoftDisc();
        switch (check)
        {
            case Particle2DCheck.Match:
                _gpu = Reference(ParticleSimulationTarget.Gpu, disc);
                _cpu = Reference(ParticleSimulationTarget.Cpu, disc);
                root.AddChild(_gpu);
                root.AddChild(_cpu);
                break;
            case Particle2DCheck.Draw:
                _gpu = Fountain(disc, new Vector2(160f, 230f));
                _additive = Sparks(disc, new Vector2(320f, 135f));
                root.AddChild(_gpu);
                root.AddChild(_additive);
                break;
            case Particle2DCheck.Golden:
                // A dark floor and a pale wall, so the light and the canvas modulate show (the floor runs past 270: Expand at 4:3).
                root.AddChild(new Polygon2D { Name = "Wall", Polygon = [new(0f, 0f), new(0f, 200f), new(480f, 200f), new(480f, 0f)], Color = new Vector4(0.35f, 0.4f, 0.5f, 1f) });
                root.AddChild(new Polygon2D { Name = "Floor", Polygon = [new(0f, 200f), new(0f, 400f), new(480f, 400f), new(480f, 200f)], Color = new Vector4(0.2f, 0.18f, 0.15f, 1f) });
                root.AddChild(new CanvasModulate { Name = "Dusk", Color = new Vector4(0.55f, 0.55f, 0.7f, 1f) });
                root.AddChild(new PointLight2D { Name = "Light", Texture = CanvasScene.Radial(), TextureScale = 6f, Position = new Vector2(150f, 150f), Energy = 1.5f, Color = new Vector4(1f, 0.8f, 0.5f, 1f) });
                root.AddChild(Fountain(disc, new Vector2(150f, 240f)));
                var spinner = new Node2D { Name = "Spinner", Position = new Vector2(340f, 120f), RotationDegrees = 30f, Modulate = new Vector4(0.6f, 1f, 1f, 1f) };
                var sparks = Sparks(disc, Vector2.Zero);
                sparks.LocalCoords = true;
                spinner.AddChild(sparks);
                root.AddChild(spinner);
                break;
        }

        Show(root);
    }

    // Every part of the specification the 2D emitter uses, with starts off the step boundaries (see ParticleGpuScene).
    private static GpuParticles2D Reference(ParticleSimulationTarget target, Texture2D texture) => new()
    {
        Name = target.ToString(),
        SimulationTarget = target,
        Texture = texture,
        Amount = 97,
        Lifetime = 1.3f,
        Explosiveness = 0.2f,
        Position = new Vector2(240f, 160f),
        Rotation = 0.3f,
        Scale = new Vector2(1.5f, 1.5f),
        ProcessMaterial = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
            EmissionSphereRadius = 20f,
            Direction = new Vector3(0.3f, -1f, 0f),
            Spread = 35f,
            InitialVelocityMin = 40f,
            InitialVelocityMax = 90f,
            Gravity = new Vector3(0f, 60f, 0f),
            LinearAccelMin = -10f,
            LinearAccelMax = 15f,
            DampingMin = 2f,
            DampingMax = 10f,
            AngleMin = -40f,
            AngleMax = 40f,
            AngularVelocityMin = -90f,
            AngularVelocityMax = 120f,
            ScaleMin = 0.1f,
            ScaleMax = 0.3f,
            ScaleCurve = new Curve { Offsets = [0f, 0.4f, 1f], Values = [0.2f, 1f, 0f] },
            Color = new Vector4(1.2f, 0.9f, 0.6f, 1f),
            ColorInitialRamp = new Gradient { Offsets = [0f, 1f], Colors = [new Vector4(1f, 0.2f, 0.1f, 1f), new Vector4(0.2f, 0.4f, 1f, 1f)] },
            ColorRamp = new Gradient { Offsets = [0f, 1f], Colors = [Vector4.One, new Vector4(1f, 1f, 1f, 0f)] },
            HueVariationMin = -0.1f,
            HueVariationMax = 0.15f,
            LifetimeRandomness = 0.4f,
            TurbulenceEnabled = true,
            TurbulenceNoiseScale = 40f,
            TurbulenceNoiseSpeed = new Vector3(5f, 10f, 0f),
            TurbulenceInfluenceMin = 0.05f,
            TurbulenceInfluenceMax = 0.12f,
        },
    };

    // A mixed (alpha-blended) fountain in world coordinates: drawn in slot order, unsorted.
    private static GpuParticles2D Fountain(Texture2D texture, Vector2 at) => new()
    {
        Name = "Fountain",
        Texture = texture,
        Amount = 300,
        Lifetime = 2f,
        Preprocess = 2f,
        Position = at,
        VisibilityRect = new Rect2(new Vector2(-200f, -260f), new Vector2(400f, 300f)),
        ProcessMaterial = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(12f, 2f, 0f),
            Direction = new Vector3(0f, -1f, 0f),
            Spread = 18f,
            InitialVelocityMin = 120f,
            InitialVelocityMax = 170f,
            Gravity = new Vector3(0f, 130f, 0f),
            ScaleMin = 0.25f,
            ScaleMax = 0.45f,
            Color = new Vector4(0.5f, 0.75f, 1f, 0.8f),
            ColorRamp = new Gradient { Offsets = [0f, 0.7f, 1f], Colors = [Vector4.One, Vector4.One, new Vector4(1f, 1f, 1f, 0f)] },
        },
    };

    // Additive sparks turning in the plane (DisableZ).
    private static GpuParticles2D Sparks(Texture2D texture, Vector2 at) => new()
    {
        Name = "Sparks",
        Texture = texture,
        Amount = 200,
        Lifetime = 1f,
        Preprocess = 1f,
        Position = at,
        Material = new CanvasItemMaterial { BlendMode = CanvasBlendMode.Add },
        ProcessMaterial = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.SphereSurface,
            EmissionSphereRadius = 30f,
            Direction = new Vector3(1f, 0f, 0f),
            Spread = 180f,
            InitialVelocityMin = 30f,
            InitialVelocityMax = 60f,
            Gravity = Vector3.Zero,
            AngleMin = 0f,
            AngleMax = 360f,
            ScaleMin = 0.1f,
            ScaleMax = 0.2f,
            Color = new Vector4(1f, 0.6f, 0.2f, 1f),
            ParticleFlagDisableZ = true,
        },
    };

    // How the particles of an emitter are simulated.
    private (ParticleEmitterDriver Driver, ParticleGpuEmitter? Gpu) Run(GpuParticles2D node) => Tree.ParticleEmitters2D!.StateOf(Shown[node]) ?? throw new InvalidOperationException($"'{node.Name}' has not run.");

    private int LiveCount(GpuParticles2D node) => Shown.Get<ParticleEmitter2D>(node).LiveCount;

    protected override void UpdateScene(in GameTime gameTime)
    {
        _frame = gameTime.FrameCount;
        switch (check)
        {
            case Particle2DCheck.Match:
                UpdateMatch();
                break;
            case Particle2DCheck.Draw:
                UpdateDraw();
                break;
            default:
                _checked = true;
                break;
        }
    }

    private void UpdateMatch()
    {
        // As ParticleGpuScene: the capture holds the slots this frame's simulate pass writes; the CPU emitter holds that
        // step after this frame's tick, which the next update sees.
        if (_frame == MatchFrame)
        {
            if (Run(_gpu).Gpu is not { } state)
            {
                Fail($"the GPU 2D emitter does not simulate on the GPU (frame {_frame})");
                _checked = true;
                return;
            }

            ParticleSimulator.Capture(state, slots => _gpuSlots = slots);
        }
        else if (_frame == MatchFrame + 1)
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

        int alive = 0, mismatched = 0, offPlane = 0;
        string? first = null;
        for (var i = 0; i < gpu.Length; i++)
        {
            ref readonly var g = ref gpu[i];
            ref readonly var c = ref cpu[i];
            if (g.Alive && (g.Position.Z != 0f || g.Velocity.Z != 0f))
                offPlane++;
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

        Console.WriteLine($"Particle 2D match: {alive} of {cpu.Length} slots alive, {mismatched} differ");
        if (alive < cpu.Length / 4)
            Fail($"only {alive} of {cpu.Length} CPU slots are alive: the comparison sees too little");
        if (offPlane > 0)
            Fail($"{offPlane} GPU particles left the XY plane");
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
        // This update runs before this frame's render: the renderer's numbers are the last frame's.
        if (_frame != DrawFrame + 1)
            return;
        _checked = true;
        var particles = Render.Particles!;
        var canvas = Servers.Get<CanvasServer>()!.Renderer!;
        if (!Run(_gpu).Driver.OnGpu || !Run(_additive).Driver.OnGpu)
            Fail($"2D emitters should simulate on the GPU by default (fountain {Run(_gpu).Driver.OnGpu}, sparks {Run(_additive).Driver.OnGpu})");
        if (particles.InstancesThisFrame != 0)
            Fail($"{particles.InstancesThisFrame} CPU instances with only GPU emitters (expected 0)");
        var list = Tree.ParticleEmitters2D!.ListOf(Shown.Get<ParticleEmitter2D>(_gpu).Slot, Shown[_gpu], out _)!;
        if (list.VertexCount != 0 || list.CommandCount != 1 || list.Commands[0].Particles is null)
            Fail($"the fountain's draw list has {list.VertexCount} vertices and {list.CommandCount} commands (expected one particle command, no vertices)");
        if (canvas.ParticleDrawCalls != 2)
            Fail($"{canvas.ParticleDrawCalls} indirect particle draws on the canvas, expected 2 (one per emitter)");
        if (particles.Simulator.LastSimulated != 2)
            Fail($"{particles.Simulator.LastSimulated} emitters simulated, expected 2");
        if (particles.Simulator.LastSorted != 0)
            Fail($"{particles.Simulator.LastSorted} emitters sorted, expected 0 (2D emitters draw unsorted, in slot order)");
        if (LiveCount(_gpu) < 250 || LiveCount(_additive) < 150)
            Fail($"{LiveCount(_gpu)} fountain and {LiveCount(_additive)} spark particles alive, expected about 300 and 200");
    }

    protected override void DisposeScene()
    {
        if (!_checked)
            Fail($"the {check} self-check did not run");
    }
}
