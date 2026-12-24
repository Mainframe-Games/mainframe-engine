using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Scene;

/// <summary>#370: the particles of entities with a <see cref="ParticleEmitter3D"/>, the same on any number of workers.</summary>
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

    [Fact]
    public void AnEmitterFillsItsSlotsEvenlyOverALifetime()
    {
        var effect = Effect(100);
        (effect.Lifetime, effect.FixedFps, effect.Randomness) = (1f, 0, 0f);
        var entity = Spawn(effect);
        Run(30);
        Assert.InRange(Read(entity).LiveCount, 45, 55);
        Run(60);
        Assert.Equal(100, Read(entity).LiveCount);
        var few = Spawn(effect);
        _tree.World.Get<ParticleEmitter3D>(few).AmountRatio = 0.5f;
        Run(90);
        Assert.InRange(Read(few).LiveCount, 45, 55);

        effect.Preprocess = 1.5f; // as if it had run before
        var old = Spawn(effect);
        Run(1);
        Assert.Equal(100, Read(old).LiveCount);

        effect.Explosiveness = 1f;
        var burst = Spawn(effect);
        effect.Preprocess = 0f;
        Run(3);
        Assert.Equal(100, Read(burst).LiveCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ParticlesAreGivenInTheWorldWithTheirAgeAndColour(bool local)
    {
        var effect = new ParticleEffect3D
        {
            SimulationTarget = ParticleSimulationTarget.Cpu,
            Amount = 10,
            FixedFps = 0,
            Explosiveness = 1f,
            LocalCoords = local,
            ProcessMaterial = new ParticleProcessMaterial
            {
                Direction = Vector3.UnitY,
                Spread = 0f,
                InitialVelocityMin = 2f,
                InitialVelocityMax = 2f,
                Gravity = Vector3.Zero,
                ColorRamp = new Gradient { Offsets = [0f, 1f], Colors = [Vector4.One, new Vector4(1f, 1f, 1f, 0f)] },
            },
        };
        var entity = Spawn(effect, new Vector3(5f, 0f, 0f));
        Run(10);
        _tree.World.Get<LocalTransform>(entity).Translation.X = 7f; // only local ones move along
        Run(20);

        var states = new ParticleState[16];
        Assert.Equal(10, _tree.GetParticles(entity, states));
        foreach (var state in states.AsSpan(0, 10))
        {
            Assert.Equal(local ? 7f : 5f, state.Position.X, 4);
            Assert.InRange(state.Age, 0.4f, 0.51f);
            Assert.Equal(2f * state.Age, state.Position.Y, 3);
            Assert.Equal(new Vector3(0f, 2f, 0f), state.Velocity);
            Assert.Equal(1f, state.Life);
            Assert.Equal(1f - state.Age, state.Color.W, 2); // the ramp's alpha at age / life
        }

        Assert.Equal(4, _tree.GetParticles(entity, states.AsSpan(0, 4))); // no more than there is room for
        Assert.Equal(0, AllocationGate.SmallestWindow(() => _tree.GetParticles(entity, states)));
    }

    [Fact]
    public void AFixedRateStepsAtItsOwnPace()
    {
        var effect = Effect(1);
        (effect.Lifetime, effect.Randomness, effect.FixedFps) = (10f, 0f, 30);
        var entity = Spawn(effect);
        Run(1); // half a step: nothing yet
        Assert.Equal(0, Read(entity).LiveCount);
        Run(1);
        Assert.Equal(1, Read(entity).LiveCount);

        var (before, after) = (new ParticleState[1], new ParticleState[1]);
        _tree.World.Get<ParticleEmitter3D>(entity).SpeedScale = 0f; // time stands still
        Run(2);
        _tree.GetParticles(entity, before);
        Run(30);
        _tree.GetParticles(entity, after);
        Assert.Equal(before, after);
    }

    [Fact]
    public void AnEffectRoundTripsThroughAScene()
    {
        var effect = new ParticleEffect3D
        {
            Amount = 64,
            Lifetime = 1.5f,
            OneShot = true,
            Explosiveness = 0.3f,
            Randomness = 0.4f,
            FixedFps = 60,
            Interpolate = false,
            LocalCoords = true,
            SimulationTarget = ParticleSimulationTarget.Cpu,
            DrawOrder = GpuParticles3D.DrawOrderEnum.Lifetime,
            VisibilityAabb = new Aabb(new Vector3(-1f, 0f, -2f), new Vector3(1f, 5f, 2f)),
            DrawPass1 = new QuadMesh { Size = new Vector2(0.5f, 2f) },
            MaterialOverride = new StandardMaterial3D { BlendMode = StandardMaterial3D.BlendModeEnum.Add, VertexColorUseAsAlbedo = true, BillboardMode = BillboardMode.Particles },
            ProcessMaterial = new ParticleProcessMaterial
            {
                EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Ring,
                EmissionRingRadius = 3f,
                EmissionRingInnerRadius = 1f,
                EmissionRingHeight = 0.25f,
                Flatness = 0.5f,
                HueVariationMax = 0.2f,
                TurbulenceEnabled = true,
                TurbulenceNoiseSpeed = new Vector3(0f, 1f, 0f),
                TurbulenceInfluenceMax = 0.4f,
                ParticleFlagAlignY = true,
                ColorInitialRamp = new Gradient { Offsets = [0f, 1f], Colors = [Vector4.One, new Vector4(1f, 0f, 0f, 1f)] },
            },
        };
        using var source = new World();
        source.Spawn(LocalTransform.Identity, new ParticleEmitter3D(ResourceHandle.Of(effect)) { Seed = 42, SpeedScale = 2f, Emitting = false });
        using var world = new World();
        var emitter = world.Read<ParticleEmitter3D>(Assert.Single(EntityScene.Parse(EntityScene.FromWorld(source).ToJson()).Spawn(world).All.ToArray()));

        Assert.Equal((42u, 2f, false), (emitter.Seed, emitter.SpeedScale, emitter.Emitting));
        var copy = emitter.Effect.Value!;
        Assert.Equal((64, 1.5f, true, 0.3f, 0.4f, 60), (copy.Amount, copy.Lifetime, copy.OneShot, copy.Explosiveness, copy.Randomness, copy.FixedFps));
        Assert.Equal((false, true, ParticleSimulationTarget.Cpu, GpuParticles3D.DrawOrderEnum.Lifetime), (copy.Interpolate, copy.LocalCoords, copy.SimulationTarget, copy.DrawOrder));
        Assert.Equal(effect.VisibilityAabb, copy.VisibilityAabb);
        Assert.Equal(new Vector2(0.5f, 2f), Assert.IsType<QuadMesh>(copy.DrawPass1).Size);
        var material = Assert.IsType<StandardMaterial3D>(copy.MaterialOverride);
        Assert.Equal((StandardMaterial3D.BlendModeEnum.Add, true, BillboardMode.Particles), (material.BlendMode, material.VertexColorUseAsAlbedo, material.BillboardMode));
        var process = copy.ProcessMaterial!;
        Assert.Equal((ParticleProcessMaterial.EmissionShapeEnum.Ring, 3f, 1f, 0.25f), (process.EmissionShape, process.EmissionRingRadius, process.EmissionRingInnerRadius, process.EmissionRingHeight));
        Assert.Equal((0.5f, 0.2f, true, true), (process.Flatness, process.HueVariationMax, process.TurbulenceEnabled, process.ParticleFlagAlignY));
        Assert.Equal((new Vector3(0f, 1f, 0f), 0.4f), (process.TurbulenceNoiseSpeed, process.TurbulenceInfluenceMax));
        Assert.Equal(new Vector4(1f, 0f, 0f, 1f), process.ColorInitialRamp!.Colors[1]);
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
