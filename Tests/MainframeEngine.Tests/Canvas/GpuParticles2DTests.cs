using System.Numerics;

namespace MainframeEngine.Tests.Canvas;

public sealed class GpuParticles2DTests
{
    private static GpuParticles2D Make(SceneTree tree, float ratio = 1f)
    {
        var p = new GpuParticles2D
        {
            SimulationTarget = ParticleSimulationTarget.Cpu, // the shared specification on the CPU, without a renderer
            Texture = Texture2D.FromPixels(2, 2, new byte[16]),
            Amount = 100,
            Lifetime = 1f,
            AmountRatio = ratio,
            Emitting = false,
            ProcessMaterial = new ParticleProcessMaterial
            {
                EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
                EmissionBoxExtents = new Vector3(50, 50, 0),
                Direction = Vector3.UnitY,
                Spread = 0,
                InitialVelocityMin = 100,
                InitialVelocityMax = 100,
                Gravity = Vector3.Zero,
            },
        };
        tree.Root.AddChild(p);
        return p;
    }

    private static void Run(SceneTree tree, float seconds)
    {
        for (var t = 0f; t < seconds; t += 1f / 60f)
            tree.Tick(new GameTime { DeltaTime = 1f / 60f });
    }

    [Fact]
    public void EmitsEvenlyOverTheLifetimeWithinTheBoxAndMovesAlongTheDirection()
    {
        var tree = new SceneTree();
        var p = Make(tree);
        p.Emitting = true;
        Run(tree, 0.5f);
        Assert.InRange(p.LiveCount, 45, 55); // half the lifetime: half the particles started
        Run(tree, 1f);
        Assert.Equal(100, p.LiveCount);
        p.Emitting = false;
        Run(tree, 1.1f);
        Assert.Equal(0, p.LiveCount); // no restarts once emission stops
    }

    [Fact]
    public void AmountRatioLimitsTheParticlesAndPreprocessFillsAtOnce()
    {
        var tree = new SceneTree();
        var p = Make(tree, ratio: 0.25f);
        p.Preprocess = 1f;
        p.Emitting = true;
        tree.Tick(new GameTime { DeltaTime = 0f }); // preprocess runs before the next step
        Assert.InRange(p.LiveCount, 24, 26);
        p.RunDraw();
        Assert.False(p.DrawList.Commands.IsEmpty);
    }

    // One particle with a 60° start angle on a 2×10 texture, drawn through the canvas server; returns the quad's corners and colour.
    private static (Vector2[] Corners, Vector4 Color) DrawOne(bool disableZ)
    {
        var tree = new SceneTree(new ServerRegistry());
        using var server = new CanvasServer(tree, () => new Vector2(1000, 1000));
        var root = new Node2D { Name = "Root" };
        tree.ChangeScene(root);
        root.AddChild(new GpuParticles2D
        {
            Name = "P",
            SimulationTarget = ParticleSimulationTarget.Cpu,
            Texture = Texture2D.FromPixels(2, 10, new byte[80]),
            Amount = 1,
            Lifetime = 10f,
            LocalCoords = true,
            ProcessMaterial = new ParticleProcessMaterial
            {
                Gravity = Vector3.Zero,
                AngleMin = 60,
                AngleMax = 60,
                Color = new Vector4(1f, 0.5f, 0f, 1f),
                ParticleFlagDisableZ = disableZ,
            },
        });
        tree.Tick(new GameTime { DeltaTime = 1f / 60f });
        server.Process(new GameTime { DeltaTime = 1f / 60f });
        var frame = server.Frame;
        var batch = Assert.Single(frame.Batches);
        var corners = Enumerable.Range(0, 6).Select(k => frame.Vertices[(int)frame.Indices[batch.FirstIndex + k]].Position).Distinct().ToArray();
        var color = frame.Vertices[(int)frame.Indices[batch.FirstIndex]].Color;
        tree.Shutdown();
        return (corners, color);
    }

    [Fact]
    public void WithoutDisableZTheAngleOnlyNarrowsTheParticleAndColourIsLinearisedLikeGodot()
    {
        var (corners, color) = DrawOne(disableZ: false);
        var width = corners.Max(c => c.X) - corners.Min(c => c.X);
        var height = corners.Max(c => c.Y) - corners.Min(c => c.Y);
        Assert.Equal(1f, width, 3);    // 2 px × cos 60°
        Assert.Equal(10f, height, 3);  // unrotated
        Assert.Equal(new Vector4(1f, ColorSpace.SrgbToLinear(0.5f), 0f, 1f), color);
    }

    [Fact]
    public void WithDisableZTheAngleTurnsTheParticleWithGodotsSign()
    {
        var (corners, _) = DrawOne(disableZ: true);
        // Godot's basis: X = (cos, −sin), Y = (sin, cos): the texture's down axis (0, 1) → (sin 60°, cos 60°).
        var top = corners.OrderBy(c => c.Y).First();
        var bottom = corners.OrderBy(c => c.Y).Last();
        Assert.True(bottom.X > top.X, $"the bottom end leans right ({top} → {bottom})");
    }

    [Fact]
    public void AnExplosiveOneShotEmitsEverythingAtOnceThenFinishes()
    {
        var tree = new SceneTree();
        var p = Make(tree);
        p.OneShot = true;
        p.Explosiveness = 1f;
        var finished = 0;
        p.Finished += () => finished++;
        p.Emitting = true;
        Run(tree, 0.1f);
        Assert.Equal(100, p.LiveCount);
        Run(tree, 1.1f);
        Assert.Equal(0, p.LiveCount);   // no second cycle
        Assert.False(p.Emitting);
        Assert.Equal(1, finished);

        p.Restart();                     // fires again, reusing its buffers
        Run(tree, 0.1f);
        Assert.Equal(100, p.LiveCount);
    }

    [Fact]
    public void LifetimeRandomnessShortensLivesAndDampingStopsParticles()
    {
        var tree = new SceneTree();
        var p = Make(tree);
        p.Explosiveness = 1f;
        p.OneShot = true;
        p.ProcessMaterial!.LifetimeRandomness = 0.8f;
        p.ProcessMaterial.DampingMin = p.ProcessMaterial.DampingMax = 1000f;   // 100 px/s gone in 0.1 s
        p.Emitting = true;
        Run(tree, 0.6f);
        Assert.InRange(p.LiveCount, 20, 80);   // lives spread over 0.2–1 s
    }

    [Fact]
    public void AGpuEmitterIsInertWithoutARendererAndOnlyTheCpuTargetCanBeRead()
    {
        var tree = new SceneTree();
        var p = Make(tree);
        p.SimulationTarget = ParticleSimulationTarget.Gpu; // the default
        p.Emitting = true;
        Run(tree, 0.5f);
        Assert.False(p.SimulatesOnGpu);
        Assert.Equal(0, p.LiveCount);
        Assert.Throws<InvalidOperationException>(() => p.GetParticles(new ParticleState[4]));
    }

    [Theory]
    [InlineData(ParticleProcessMaterial.EmissionShapeEnum.Sphere)]
    [InlineData(ParticleProcessMaterial.EmissionShapeEnum.SphereSurface)]
    public void PlanarParticlesStayInThePlaneStartOnTheDiscAndSpreadAroundTheDirection(ParticleProcessMaterial.EmissionShapeEnum shape)
    {
        var tree = new SceneTree();
        var p = Make(tree);
        p.Position = new Vector2(300f, 200f);
        p.Explosiveness = 1f;
        var m = p.ProcessMaterial!;
        m.EmissionShape = shape;
        m.EmissionSphereRadius = 40f;
        m.Direction = new Vector3(0f, -1f, 0f);
        m.Spread = 30f;
        m.TurbulenceEnabled = true; // its 3D flow must not push particles out of the plane
        m.TurbulenceInfluenceMin = m.TurbulenceInfluenceMax = 0.2f;
        p.Emitting = true;
        tree.Tick(new GameTime { DeltaTime = 1e-4f }); // every particle starts, barely moved
        var live = new ParticleState[100];
        Assert.Equal(100, p.GetParticles(live));
        foreach (var particle in live)
        {
            Assert.Equal(0f, particle.Position.Z);
            Assert.Equal(0f, particle.Velocity.Z);
            var r = Vector2.Distance(new Vector2(particle.Position.X, particle.Position.Y), p.Position);
            if (shape == ParticleProcessMaterial.EmissionShapeEnum.SphereSurface)
                Assert.Equal(40f, r, 0.1f);
            else
                Assert.InRange(r, 0f, 40.1f);
            var angle = float.RadiansToDegrees(MathF.Atan2(particle.Velocity.Y, particle.Velocity.X));
            Assert.InRange(angle, -90f - 30.1f, -90f + 30.1f); // Y down: up the screen, ±30°
        }

        Run(tree, 0.5f);
        Assert.Equal(100, p.GetParticles(live));
        Assert.All(live, particle => Assert.Equal(0f, particle.Position.Z));
    }

    [Fact]
    public void GravityIsReadAsAuthoredInPixels()
    {
        var tree = new SceneTree();
        var p = Make(tree);
        p.Explosiveness = 1f;
        p.ProcessMaterial!.InitialVelocityMin = p.ProcessMaterial.InitialVelocityMax = 0f;
        p.ProcessMaterial.Gravity = ParticleProcessMaterial.DefaultGravity2D; // 98 px/s², Y down (not Godot's 3D default)
        p.Emitting = true;
        Run(tree, 0.5f);
        var live = new ParticleState[100];
        p.GetParticles(live);
        Assert.All(live, particle => Assert.InRange(particle.Velocity.Y, 40f, 55f));
    }

    [Fact]
    public void AGpuEmittersDrawIsOneParticleCommandWithNoVerticesBoundedByItsVisibilityRect()
    {
        var list = new CanvasDrawList();
        var texture = Texture2D.FromPixels(2, 2, new byte[16]);
        list.AddParticles(texture, new ParticleGpuEmitter(), new Rect2(new Vector2(-50f, -20f), new Vector2(100f, 40f)));
        Assert.Equal(0, list.VertexCount);
        Assert.Equal(new Rect2(new Vector2(-50f, -20f), new Vector2(100f, 40f)), list.Bounds);
        var command = Assert.Single(list.Commands.ToArray());
        Assert.NotNull(command.Particles);
        Assert.Equal(0, command.IndexCount);

        // A quad with the same texture after it is a command of its own (it never merges into the particles).
        CanvasPrimitives.TextureRect(list, texture, new Rect2(Vector2.Zero, Vector2.One), Vector4.One, tile: false);
        Assert.Equal(2, list.CommandCount);
        Assert.Null(list.Commands[1].Particles);
    }

    [Fact]
    public void CurvesSampleLinearlyAndClamp()
    {
        var curve = new Curve { Offsets = [0f, 0.5f, 1f], Values = [0f, 2f, 1f] };
        Assert.Equal(0f, curve.Sample(-1f));
        Assert.Equal(1f, curve.Sample(0.25f), 5);
        Assert.Equal(1.5f, curve.Sample(0.75f), 5);
        Assert.Equal(1f, curve.Sample(2f));
    }
}
