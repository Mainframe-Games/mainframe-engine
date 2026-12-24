using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.Ecs;

/// <summary>Particles of entities on the 2D canvas (ADR 0365, docs/2d/sprites-of-entities.md#particles): those of the node, sorted with sprites.</summary>
public sealed class ParticleEmitter2DTests : IDisposable
{
    private const float Step = 1f / 60f;
    private readonly SceneTree _tree = new(new ServerRegistry());
    private readonly CanvasServer _server;
    private readonly Texture2D _dot = Texture2D.FromPixels(4, 4, new byte[64]);

    public ParticleEmitter2DTests()
    {
        _server = new CanvasServer(_tree, () => new Vector2(400, 300));
        _tree.Root.SetSize(new Vector2(400, 300));
    }

    public void Dispose()
    {
        _server.Dispose();
        _tree.Shutdown();
    }

    private void Run(int frames)
    {
        var time = new GameTime { DeltaTime = Step };
        for (var i = 0; i < frames; i++)
        {
            _tree.Tick(time);
            _server.Process(time);
        }
    }

    private ParticleEffect2D Effect(int amount = 50) => new()
    {
        SimulationTarget = ParticleSimulationTarget.Cpu,
        Texture = _dot,
        Amount = amount,
        Lifetime = 0.5f,
        ProcessMaterial = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(20, 10, 0),
            Spread = 40f,
            InitialVelocityMin = 10f,
            InitialVelocityMax = 60f,
            AngleMax = 90f,
            ScaleCurve = new Curve { Offsets = [0f, 1f], Values = [0.5f, 2f] },
        },
    };

    private Entity Spawn(ParticleEffect2D effect, Vector2 at) =>
        _tree.World.Spawn(new LocalTransform2D(at), new ParticleEmitter2D(ResourceHandle.Of(effect)) { Seed = ParticleEffect2D.SeedOf(effect.Amount) });

    // A hundred that live for a second and go down, 100 pixels a second.
    private ParticleEffect2D Rain() => new()
    {
        SimulationTarget = ParticleSimulationTarget.Cpu,
        Texture = _dot,
        Amount = 100,
        ProcessMaterial = new ParticleProcessMaterial { Direction = Vector3.UnitY, Spread = 0f, InitialVelocityMin = 100f, InitialVelocityMax = 100f, Gravity = Vector3.Zero },
    };

    private ParticleState[] Live(Entity entity)
    {
        var all = new ParticleState[256];
        return all[.._tree.GetParticles(entity, all)];
    }

    [Fact]
    public void TheyStartEvenlyOverTheirLifeAndNoneStartWhenItStops()
    {
        var rain = Spawn(Rain(), new Vector2(200, 100));
        Run(30);
        var live = Live(rain);
        Assert.InRange(live.Length, 45, 55);
        Assert.All(live, one => Assert.Equal((200f, 100f), (one.Position.X, one.Velocity.Y)));
        Assert.InRange(live.Max(one => one.Position.Y), 145f, 151f);
        Run(60);
        Assert.Equal(100, Live(rain).Length);
        _tree.World.Get<ParticleEmitter2D>(rain).Emitting = false;
        Run(66);
        Assert.Empty(Live(rain));
    }

    [Fact]
    public void LivesDampingAndGravityAreOfTheMaterial()
    {
        var effect = Rain();
        (effect.OneShot, effect.Explosiveness) = (true, 1f);
        effect.ProcessMaterial!.LifetimeRandomness = 0.8f; // from 0.2 to 1 second
        effect.ProcessMaterial.DampingMin = effect.ProcessMaterial.DampingMax = 1000f; // they stand after 0.1 seconds
        var burst = Spawn(effect, new Vector2(200, 100));
        Run(6);
        Assert.Equal(100, Live(burst).Length);
        Run(30);
        var live = Live(burst);
        Assert.InRange(live.Length, 20, 80);
        Assert.All(live, one => Assert.Equal(0f, one.Velocity.Length(), 0.01f));

        effect = Rain();
        effect.Explosiveness = 1f;
        effect.ProcessMaterial!.InitialVelocityMin = effect.ProcessMaterial.InitialVelocityMax = 0f;
        effect.ProcessMaterial.Gravity = ParticleProcessMaterial.DefaultGravity2D; // in pixels, down
        var falling = Spawn(effect, new Vector2(200, 100));
        Run(30);
        Assert.All(Live(falling), one => Assert.InRange(one.Velocity.Y, 40f, 55f));
    }

    [Theory]
    [InlineData(ParticleProcessMaterial.EmissionShapeEnum.Sphere)]
    [InlineData(ParticleProcessMaterial.EmissionShapeEnum.SphereSurface)]
    public void ABallIsADiscAndNothingLeavesTheCanvas(ParticleProcessMaterial.EmissionShapeEnum shape)
    {
        var effect = Rain();
        effect.Explosiveness = 1f;
        var material = effect.ProcessMaterial!;
        (material.EmissionShape, material.EmissionSphereRadius) = (shape, 40f);
        (material.Direction, material.Spread) = (-Vector3.UnitY, 30f);
        material.TurbulenceEnabled = true; // its flow is in 3D
        material.TurbulenceInfluenceMin = material.TurbulenceInfluenceMax = 0.2f;
        var entity = Spawn(effect, new Vector2(300, 200));
        _tree.Tick(new GameTime { DeltaTime = 1e-4f }); // where they start
        var live = Live(entity);
        Assert.Equal(100, live.Length);
        foreach (var one in live)
        {
            Assert.Equal((0f, 0f), (one.Position.Z, one.Velocity.Z));
            var from = Vector2.Distance(new Vector2(one.Position.X, one.Position.Y), new Vector2(300, 200));
            Assert.InRange(from, shape == ParticleProcessMaterial.EmissionShapeEnum.SphereSurface ? 39.9f : 0f, 40.1f);
            Assert.InRange(float.RadiansToDegrees(MathF.Atan2(one.Velocity.Y, one.Velocity.X)), -120.1f, -59.9f); // up the screen
        }

        Run(30);
        Assert.All(Live(entity), one => Assert.Equal(0f, one.Position.Z));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnAngleTurnsThemInThePlaneOrNarrowsThem(bool disableZ)
    {
        var effect = new ParticleEffect2D
        {
            SimulationTarget = ParticleSimulationTarget.Cpu,
            Texture = Texture2D.FromPixels(2, 10, new byte[80]),
            Amount = 1,
            Lifetime = 10f,
            ProcessMaterial = new ParticleProcessMaterial { Gravity = Vector3.Zero, AngleMin = 60, AngleMax = 60, Color = new Vector4(1f, 0.5f, 0f, 1f), ParticleFlagDisableZ = disableZ },
        };
        Spawn(effect, new Vector2(100, 100));
        Run(1);
        var quad = _server.Frame.Vertices.ToArray();
        Assert.Equal(4, quad.Length);
        Assert.Equal(new Vector4(1f, ColorSpace.SrgbToLinear(0.5f), 0f, 1f), quad[0].Color); // as in Godot
        var size = new Vector2(quad.Max(v => v.Position.X) - quad.Min(v => v.Position.X), quad.Max(v => v.Position.Y) - quad.Min(v => v.Position.Y));
        if (disableZ)
            Assert.True(quad.MaxBy(v => v.Position.Y).Position.X > quad.MinBy(v => v.Position.Y).Position.X); // the lower end is to the right
        else
            Assert.True(Vector2.Distance(new Vector2(1, 10), size) < 1e-3f, $"{size}"); // 2 * cos 60 degrees
    }

    [Fact]
    public void ParticlesAreSortedByWhereTheirEntityStands()
    {
        var fire = Spawn(Effect(), new Vector2(200, 100));
        _tree.World.Add(fire, new DrawOrder { Sort = DepthSort.ByY });
        var hero = Texture2D.FromPixels(8, 8, new byte[256]);
        var walker = _tree.World.Spawn(new LocalTransform2D(new Vector2(200, 90)), new Sprite(ResourceHandle.Of(hero)), new DrawOrder { Sort = DepthSort.ByY });
        Run(20);
        Assert.Same(hero, _server.Frame.Batches[0].Texture);
        _tree.World.Get<LocalTransform2D>(walker).Translation.Y = 110;
        Run(1);
        Assert.Same(hero, _server.Frame.Batches[1].Texture);
        _tree.World.Get<ParticleEmitter2D>(fire).Visible = false;
        Run(1);
        Assert.Single(_server.Frame.Batches);
        Assert.True(_tree.World.Read<ParticleEmitter2D>(fire).LiveCount > 0);
        _tree.World.Get<LocalTransform2D>(fire).Translation.X = 5000; // those that are there stay, the new ones are out of sight
        _tree.World.Get<ParticleEmitter2D>(fire).Visible = true;
        Run(1);
        Assert.Equal(2, _server.Frame.Batches.Count);
        Run(40);
        Assert.Single(_server.Frame.Batches);
    }

    [Fact]
    public void AnEffectFiresOnceBurnsOutAndEndsWithItsEntity()
    {
        var effect = Effect();
        effect.OneShot = true;
        var entity = Spawn(effect, new Vector2(100, 100));
        var finished = 0;
        for (var i = 0; i < 90; i++)
        {
            Run(1);
            finished += _tree.World.Read<ParticleEmitter2D>(entity).Finished ? 1 : 0;
        }

        Assert.Equal((1, false, 0, 0), (finished, _tree.World.Read<ParticleEmitter2D>(entity).Emitting, _tree.World.Read<ParticleEmitter2D>(entity).LiveCount, _server.Frame.VertexCount));
        _tree.World.Get<ParticleEmitter2D>(entity).Restart();
        Run(10);
        Assert.True(_server.Frame.VertexCount > 0);
        _tree.World.Despawn(entity);
        Run(1);
        Assert.Equal(0, _server.Frame.VertexCount);
        Assert.Equal(0, _tree.GetParticles(entity, new ParticleState[8]));
        Assert.Throws<InvalidOperationException>(() => _tree.GetParticles(Spawn(new ParticleEffect2D(), default), new ParticleState[8]));
        Run(2); // on the GPU without one: nothing
    }

    [Fact]
    public void ManyAreTheSameOnAnyNumberOfWorkersAndAllocateNothing()
    {
        CanvasVertex[] Simulate(int workers)
        {
            using var scheduler = new JobScheduler(workers, "Particle test");
            var tree = new SceneTree(new ServerRegistry());
            using var server = new CanvasServer(tree, () => new Vector2(400, 300));
            tree.Root.SetSize(new Vector2(400, 300));
            var effect = ResourceHandle.Of(Effect(200));
            for (var i = 0; i < 30; i++)
                tree.World.Spawn(new LocalTransform2D(new Vector2(i * 10, 100)), new ParticleEmitter2D(effect) { Seed = (uint)i + 1 });
            var time = new GameTime { DeltaTime = Step };
            tree.Tick(time);
            tree.ParticleEmitters2D!.Scheduler = scheduler;
            void Frames()
            {
                for (var i = 0; i < 60; i++)
                {
                    tree.Tick(time);
                    server.Process(time);
                }
            }

            Frames();
            Assert.Equal(0, AllocationGate.SmallestWindow(Frames, () => scheduler.WorkerAllocatedBytes));
            while (tree.ProcessFrames < 1500)
                tree.Tick(time);
            server.Process(time);
            Assert.Single(server.Frame.Batches); // of one texture
            var vertices = server.Frame.Vertices.ToArray();
            tree.Shutdown();
            return vertices;
        }

        var alone = Simulate(0);
        Assert.True(alone.Length > 10_000);
        Assert.Equal(alone, Simulate(4));
    }

    [Fact]
    public void ASceneHoldsTheEffect()
    {
        using var world = new World();
        var effect = Effect(33);
        (effect.LocalCoords, effect.VisibilityRect) = (true, new Rect2(1, 2, 3, 4));
        var ids = new Dictionary<string, Entity> { ["Fire"] = world.Spawn(new LocalTransform2D(), new ParticleEmitter2D(ResourceHandle.Of(effect)) { AmountRatio = 0.5f, Color = Colors.Red }) };
        effect.Texture = null; // made in code
        using var other = new World();
        var read = other.Read<ParticleEmitter2D>(EntityScene.Parse(EntityScene.FromWorld(world, ids).ToJson()).Spawn(other)["Fire"]);
        Assert.Equal((0.5f, Colors.Red, true), (read.AmountRatio, read.Color, read.Emitting));
        Assert.Equal((33, true, new Rect2(1, 2, 3, 4), 60f), (read.Effect.Value!.Amount, read.Effect.Value.LocalCoords, read.Effect.Value.VisibilityRect, read.Effect.Value.ProcessMaterial!.InitialVelocityMax));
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyLocalParticlesGoAlongWithTheirEntity(bool local)
    {
        var effect = Rain();
        (effect.LocalCoords, effect.Preprocess, effect.ProcessMaterial!.InitialVelocityMin, effect.ProcessMaterial.InitialVelocityMax) = (local, 0.9f, 0f, 0f);
        var entity = Spawn(effect, new Vector2(100, 100));
        Run(1);
        Assert.InRange(Live(entity).Length, 80, 100); // as if it had run for that long
        _tree.World.Set(entity, new LocalTransform2D(new Vector2(150, 100), 0f, new Vector2(2f)));
        Run(3);
        var moved = Live(entity).Count(particle => Vector3.Distance(particle.Position, new Vector3(150, 100, 0)) < 1e-3f);
        Assert.InRange(moved, local ? Live(entity).Length : 1, local ? Live(entity).Length : 10);
        // The quads are as large as the entity, wherever the particles are.
        var quad = _server.Frame.Vertices;
        Assert.Equal(local ? 8f : 4f, Vector2.Distance(quad[0].Position, quad[1].Position), 2);
    }

    [Fact]
    public void WithoutARendererTheGpuShowsNoneAndTheyCannotBeRead()
    {
        var effect = Rain();
        effect.SimulationTarget = ParticleSimulationTarget.Gpu; // the default
        var entity = Spawn(effect, new Vector2(100, 100));
        Run(30);
        Assert.Equal((0, 0), (_tree.World.Read<ParticleEmitter2D>(entity).LiveCount, _server.Frame.VertexCount));
        Assert.Throws<InvalidOperationException>(() => _tree.GetParticles(entity, new ParticleState[4]));
    }
}
