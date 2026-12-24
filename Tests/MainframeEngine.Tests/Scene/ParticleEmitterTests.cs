using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Scene;

/// <summary>#370: entities with a <see cref="ParticleEmitter3D"/> have the particles a <see cref="GpuParticles3D"/> has, on any number of workers.</summary>
public sealed class ParticleEmitterTests : IDisposable
{
    private const float Step = 1f / 60f;
    private readonly SceneTree _tree = new();

    public void Dispose() => _tree.Shutdown();

    private static ParticleEffect3D Effect(int amount = 50, bool oneShot = false) => new()
    {
        SimulationTarget = ParticleSimulationTarget.Cpu,
        Amount = amount,
        Lifetime = 0.5f,
        OneShot = oneShot,
        Randomness = 0.5f,
        ProcessMaterial = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            Spread = 40f,
            InitialVelocityMin = 1f,
            InitialVelocityMax = 3f,
            ScaleCurve = new Curve { Offsets = [0f, 1f], Values = [0.5f, 2f] },
        },
    };

    private Entity Spawn(ParticleEffect3D effect, Vector3 at = default, uint seed = 7) =>
        _tree.World.Spawn(new LocalTransform(at), new ParticleEmitter3D(ResourceHandle.Of(effect)) { Seed = seed });

    private ParticleEmitter3D Read(Entity entity) => _tree.World.Read<ParticleEmitter3D>(entity);

    private void Run(int frames)
    {
        for (var i = 0; i < frames; i++)
            _tree.Tick(new GameTime { DeltaTime = Step });
    }

    [Fact]
    public void AParticleByHandLivesOneLifetimeAlsoWithoutEmitting()
    {
        var entity = Spawn(Effect());
        _tree.World.Get<ParticleEmitter3D>(entity).Emitting = false;
        Run(2);
        var states = new ParticleState[8];
        var place = new Transform3D(Basis.Identity, new Vector3(1, 2, 3));
        for (var round = 0; round < 2; round++) // before it ever ran, and after
        {
            _tree.EmitParticle(entity, place, Vector3.Zero, Colors.White, GpuParticles3D.EmitFlags.Position);
            Run(2);
            Assert.Equal(1, _tree.GetParticles(entity, states));
            Assert.True(Vector3.Distance(place.Origin, states[0].Position) < 0.3f, $"{states[0].Position}");
            Run(40);
            Assert.Equal(0, Read(entity).LiveCount);
        }

        _tree.World.Despawn(entity);
        _tree.EmitParticle(entity, place, Vector3.Zero, Colors.White, GpuParticles3D.EmitFlags.Position);
        Run(1);
    }

    [Theory]
    [InlineData(false, 30, true)]
    [InlineData(true, 0, false)]
    public void AnEntityHasTheParticlesOfTheNode(bool local, int fixedFps, bool interpolate)
    {
        var effect = Effect();
        (effect.LocalCoords, effect.FixedFps, effect.Interpolate, effect.Preprocess) = (local, fixedFps, interpolate, 0.3f);
        var node = new GpuParticles3D
        {
            SimulationTarget = ParticleSimulationTarget.Cpu,
            Amount = effect.Amount,
            Lifetime = effect.Lifetime,
            Randomness = effect.Randomness,
            ProcessMaterial = effect.ProcessMaterial,
            LocalCoords = local,
            FixedFps = fixedFps,
            Interpolate = interpolate,
            Preprocess = 0.3f,
            SpeedScale = 1.5f,
            AmountRatio = 0.8f,
            UseFixedSeed = true,
            Seed = 7,
            Position = new Vector3(3, 1, 0),
        };
        _tree.Root.AddChild(node);
        var entity = Spawn(ParticleEffect3D.From(node), node.Position);
        ref var emitter = ref _tree.World.Get<ParticleEmitter3D>(entity);
        (emitter.SpeedScale, emitter.AmountRatio) = (1.5f, 0.8f);
        var expected = new ParticleState[64];
        var actual = new ParticleState[64];
        for (var i = 0; i < 60; i++)
        {
            Run(1);
            var count = node.GetParticles(expected);
            Assert.Equal(count, _tree.GetParticles(entity, actual));
            Assert.Equal(count, Read(entity).LiveCount);
            Assert.Equal(expected[..count], actual[..count]);
        }

        Assert.True(Read(entity).LiveCount > 10);
    }

    [Fact]
    public void AnEffectThatFiresOnceFinishesAndFiresAgain()
    {
        var entity = Spawn(Effect(oneShot: true));
        int Finishes(int frames)
        {
            var finished = 0;
            for (var i = 0; i < frames; i++)
            {
                Run(1);
                finished += Read(entity).Finished ? 1 : 0;
            }

            return finished;
        }

        Assert.Equal(1, Finishes(90));
        Assert.False(Read(entity).Emitting);
        Assert.Equal(0, Read(entity).LiveCount);
        _tree.World.Get<ParticleEmitter3D>(entity).Emitting = true;
        Run(5);
        Assert.True(Read(entity).LiveCount > 0);
        _tree.World.Get<ParticleEmitter3D>(entity).Restart();
        Assert.Equal(1, Finishes(90));
    }

    [Fact]
    public void ClearingEmittingLetsTheLastOnesEndAndPausingHoldsThem()
    {
        var entity = Spawn(Effect());
        Run(40);
        _tree.Paused = true;
        var before = new ParticleState[64];
        var after = new ParticleState[64];
        var count = _tree.GetParticles(entity, before);
        Run(10);
        Assert.Equal(count, _tree.GetParticles(entity, after));
        Assert.Equal(before, after);
        _tree.Paused = false;
        _tree.World.Get<ParticleEmitter3D>(entity).Emitting = false;
        Run(5);
        Assert.InRange(Read(entity).LiveCount, 1, count);
        Run(40);
        Assert.Equal(0, Read(entity).LiveCount);
    }

    [Fact]
    public void ParticlesGoWithTheirEntityAndACopyHasItsOwn()
    {
        var entity = Spawn(Effect());
        Run(20);
        var copy = _tree.World.Spawn(new LocalTransform(new Vector3(100, 0, 0)), Read(entity));
        Run(1);
        Assert.True(Read(entity).LiveCount > Read(copy).LiveCount);
        _tree.World.Despawn(entity);
        Run(1);
        Assert.Equal(0, _tree.GetParticles(entity, new ParticleState[8]));
        Assert.True(Read(copy).LiveCount > 0);
        Assert.Throws<InvalidOperationException>(() => _tree.GetParticles(Spawn(new ParticleEffect3D()), new ParticleState[8]));
        Run(5); // on the GPU without one: nothing
    }

    [Fact]
    public void ManyAreTheSameOnAnyNumberOfWorkersAndAllocateNothing()
    {
        static List<ParticleState> Simulate(int workers)
        {
            using var scheduler = new JobScheduler(workers, "Particle test");
            var tree = new SceneTree();
            var effect = ResourceHandle.Of(Effect(200));
            var entities = new List<Entity>();
            for (var i = 0; i < 40; i++)
                entities.Add(tree.World.Spawn(new LocalTransform(new Vector3(i, 0, 0)), new ParticleEmitter3D(effect) { Seed = (uint)i + 1 }));
            tree.Tick(new GameTime { DeltaTime = Step });
            tree.ParticleEmitters!.Scheduler = scheduler;
            void Frames()
            {
                for (var i = 0; i < 60; i++)
                    tree.Tick(new GameTime { DeltaTime = Step });
            }

            Frames();
            Assert.Equal(0, AllocationGate.SmallestWindow(Frames, () => scheduler.WorkerAllocatedBytes));
            while (tree.ProcessFrames < 2000)
                tree.Tick(new GameTime { DeltaTime = Step });
            var all = new List<ParticleState>();
            var some = new ParticleState[200];
            foreach (var entity in entities)
                all.AddRange(some[..tree.GetParticles(entity, some)]);
            tree.Shutdown();
            return all;
        }

        var alone = Simulate(0);
        Assert.Equal(alone, Simulate(1));
        Assert.Equal(alone, Simulate(5));
    }
}
