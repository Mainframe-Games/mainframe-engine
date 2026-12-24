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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEntityHasTheParticlesAndTheQuadsOfTheNode(bool local)
    {
        var effect = Effect();
        (effect.LocalCoords, effect.Preprocess, effect.Explosiveness) = (local, 0.3f, 0.2f);
        var node = new GpuParticles2D
        {
            SimulationTarget = ParticleSimulationTarget.Cpu,
            Texture = _dot,
            Amount = 50,
            Lifetime = 0.5f,
            ProcessMaterial = effect.ProcessMaterial,
            LocalCoords = local,
            Preprocess = 0.3f,
            Explosiveness = 0.2f,
            AmountRatio = 0.8f,
            Modulate = new Vector4(1f, 0.5f, 1f, 0.5f),
            Position = new Vector2(150, 100),
            Rotation = 0.4f,
            Scale = new Vector2(2f),
        };
        _tree.ChangeScene(node);
        var entity = _tree.World.Spawn(new LocalTransform2D(node.Position, 0.4f, node.Scale),
            new ParticleEmitter2D(ResourceHandle.Of(ParticleEffect2D.From(node))) { Seed = ParticleEffect2D.SeedOf(50), AmountRatio = 0.8f, Color = new Color(1f, 0.5f, 1f, 0.5f) });
        var expected = new ParticleState[64];
        var actual = new ParticleState[64];
        for (var i = 0; i < 60; i++)
        {
            node.Position += new Vector2(1, 0);
            _tree.World.Get<LocalTransform2D>(entity).Translation = node.Position;
            Run(1);
            var count = node.GetParticles(expected);
            Assert.Equal(count, _tree.GetParticles(entity, actual));
            Assert.Equal(count, _tree.World.Read<ParticleEmitter2D>(entity).LiveCount);
            for (var k = 0; k < count; k++)
                Assert.True(Vector3.Distance(expected[k].Position, actual[k].Position) < 1e-3f);
        }

        Assert.True(_tree.World.Read<ParticleEmitter2D>(entity).LiveCount > 10);
        var vertices = _server.Frame.Vertices.ToArray();
        var half = vertices.Length / 2;
        Assert.Equal(_tree.World.Read<ParticleEmitter2D>(entity).LiveCount * 4, half);
        for (var i = 0; i < half; i++)
        {
            Assert.True(Vector2.Distance(vertices[i].Position, vertices[half + i].Position) < 1e-2f, $"{i}: {vertices[i].Position} {vertices[half + i].Position}");
            Assert.True(Vector4.Distance(vertices[i].Color, vertices[half + i].Color) < 1e-4f);
        }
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
}
