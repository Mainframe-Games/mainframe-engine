using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// Simulates the particles of a tree's entities on the 2D canvas (ADR 0365), as <see cref="ParticleEmitters"/> does in 3D. What it has to draw is in a list for each emitter,
/// which <see cref="EntityCanvas"/> sorts with the sprites.
/// </summary>
internal sealed class ParticleEmitters2D : IJobChunk, IRenderResourceOwner, IDisposable
{
    private const int ParticlesForJobs = 2048; // fewer are done before a sleeping worker would have started

    private readonly ServerRegistry _servers;
    private readonly World _world;
    private readonly Query _query;
    private readonly EntitySlots<Running> _slots = new();
    private readonly List<Running> _onCpu = [];
    private readonly Action<Running> _release;
    private RenderServer? _server;

    public ParticleEmitters2D(ServerRegistry servers, World world)
    {
        (_servers, _world) = (servers, world);
        _query = world.Query<ParticleEmitter2D, LocalTransform2D>();
        _release = Release;
    }

    // An emitter while it runs.
    private sealed class Running
    {
        public readonly ParticleEmitterDriver Driver = new();
        public readonly CanvasDrawList List = new(); // in the space of the particles
        public ParticleGpuEmitter? Gpu;
        public ParticleEffect2D Effect = null!;
        public ParticleEmitterSettings Settings;
        public uint Seed;
        public float Seconds;
        public bool Finished;
    }

    /// <summary>The workers (tests set their own); null for the shared ones.</summary>
    internal JobScheduler? Scheduler { get; set; }

    /// <summary>What an emitter draws, null for nothing: in its own space with <see cref="ParticleEffect2D.LocalCoords"/>, else on the canvas.</summary>
    public CanvasDrawList? ListOf(int slot, Entity entity, out bool local)
    {
        local = false;
        if (!_slots.IsOf(slot, entity))
            return null;
        var running = _slots[slot];
        local = running.Settings.LocalCoords;
        return running.List;
    }

    public void Process(float delta)
    {
        if (_query.IsEmpty && _slots.InUse == 0)
            return;
        _onCpu.Clear();
        _slots.Begin();
        var particles = 0;
        foreach (var chunk in _query)
        {
            for (var i = 0; i < chunk.Count; i++)
            {
                if (Prepare(chunk, i, delta) is { } running)
                    particles += running.Settings.Amount;
            }
        }

        _slots.TakeBack(_release);
        if (particles >= ParticlesForJobs && _onCpu.Count > 1)
        {
            (Scheduler ?? Jobs.Shared).Schedule(_onCpu.Count, this, default, ParticleMarkers.Emitters).Complete();
        }
        else
        {
            foreach (var running in _onCpu)
                Advance(running);
        }

        Report();
    }

    void IJobChunk.Execute(int chunk, int thread) => Advance(_onCpu[chunk]);

    private static void Advance(Running running)
    {
        var effect = running.Effect;
        running.Finished = running.Driver.AdvanceCpu(running.Seconds, running.Settings, ClockOf(effect));
        if (effect is { Texture: { } texture, ProcessMaterial: { } material })
            ParticleQuads.Add(running.List, texture, running.Driver.Simulation, material, effect.Lifetime, Transform2D.Identity);
    }

    // Everything that is for the main thread. Returns an emitter that is still to be stepped on the CPU.
    private Running? Prepare(in ChunkView view, int row, float delta)
    {
        ref readonly var emitter = ref view.ReadColumn<ParticleEmitter2D>()[row];
        var entity = view.Entities[row];
        var has = _slots.Meet(emitter.Slot, entity);
        if (!has && !emitter.Emitting || emitter.Effect.Value is not { } effect)
            return null;
        var onGpu = effect.SimulationTarget == ParticleSimulationTarget.Gpu;
        var renderer = onGpu ? Renderer() : null;
        if (onGpu && renderer is null)
            return null; // as a node: nothing on the GPU without one
        var slot = has ? emitter.Slot : _slots.Give(entity, static () => new Running());
        var running = _slots[slot];
        var driver = running.Driver;
        var start = !has || emitter.Restarting || !ReferenceEquals(running.Effect, effect) || (emitter.Emitting && !driver.Emitting && effect.OneShot);
        if (start)
        {
            ref var written = ref view.Column<ParticleEmitter2D>()[row];
            (written.Slot, written.Restarting) = (slot, false);
            running.Seed = emitter.Seed != 0 ? emitter.Seed : (uint)GameRandom.Next();
        }

        running.Effect = effect;
        if (driver.SwitchPath(onGpu))
            ReleaseGpu(running);
        driver.Follow(start, emitter.Emitting, running.Gpu);

        var place = view.Has<GlobalTransform2D>() ? view.ReadColumn<GlobalTransform2D>()[row].Value : GlobalTransform2D.From(view.ReadColumn<LocalTransform2D>()[row]).Value;
        running.List.Clear();
        running.Finished = false;
        running.Seconds = delta * Math.Max(emitter.SpeedScale, 0f);
        running.Settings = new ParticleEmitterSettings
        {
            Amount = Math.Max(effect.Amount, 0),
            Lifetime = effect.Lifetime,
            AmountRatio = emitter.AmountRatio,
            OneShot = effect.OneShot,
            Explosiveness = effect.Explosiveness,
            LocalCoords = effect.LocalCoords,
            Seed = running.Seed,
            Emitter = ParticleQuads.MatrixOf(place),
            Material = effect.ProcessMaterial,
            Planar = true,
        };
        if (!onGpu)
        {
            _onCpu.Add(running);
            return running;
        }

        if (running.Settings.Amount == 0 || effect.Lifetime <= 0f)
            return null;
        running.Gpu = ParticleQuads.Prepare(renderer!.Simulator, running.Gpu, running.Settings.Amount, effect.LocalCoords, effect.ProcessMaterial);
        (running.Finished, var run) = driver.AdvanceGpu(running.Gpu, running.Seconds, running.Settings, ClockOf(effect));
        if (!run)
            return null;
        renderer.Simulator.Queue(running.Gpu);
        if (effect is { Texture: { } texture, ProcessMaterial: not null })
        {
            running.List.DrawTransform = effect.LocalCoords ? Transform2D.Identity : place;
            running.List.AddParticles(texture, running.Gpu, effect.VisibilityRect);
        }

        return null;
    }

    // What the frame came to, for the emitters it changed something of.
    private void Report()
    {
        foreach (var chunk in _query)
        {
            var emitters = chunk.ReadColumn<ParticleEmitter2D>();
            var entities = chunk.Entities;
            for (var i = 0; i < emitters.Length; i++)
            {
                ref readonly var emitter = ref emitters[i];
                var running = _slots.IsOf(emitter.Slot, entities[i]) ? _slots[emitter.Slot] : null;
                var emitting = running?.Driver.Emitting ?? emitter.Emitting;
                var live = running?.Driver.LiveCount(running.Gpu) ?? 0;
                var finished = running?.Finished ?? false;
                if (emitting == emitter.Emitting && live == emitter.LiveCount && finished == emitter.Finished)
                    continue;
                ref var written = ref chunk.Column<ParticleEmitter2D>()[i];
                (written.Emitting, written.LiveCount, written.Finished) = (emitting, live, finished);
            }
        }
    }

    public int GetParticles(Entity entity, Span<ParticleState> destination)
    {
        var emitter = _world.Read<ParticleEmitter2D>(entity);
        if (emitter.Effect.Value is { SimulationTarget: ParticleSimulationTarget.Gpu })
        {
            throw new InvalidOperationException(
                $"GetParticles reads CPU-simulated particles: set the effect's {nameof(ParticleEffect2D.SimulationTarget)} to {nameof(ParticleSimulationTarget)}.{nameof(ParticleSimulationTarget.Cpu)}.");
        }

        if (!_slots.IsOf(emitter.Slot, entity))
            return 0;
        var running = _slots[emitter.Slot];
        return running.Driver.GetParticles(destination, running.Settings.LocalCoords ? running.Settings.Emitter : Matrix4x4.Identity, running.Effect.Lifetime);
    }

    /// <summary>How an entity's particles are simulated, for tests: null before its first frame.</summary>
    internal (ParticleEmitterDriver Driver, ParticleGpuEmitter? Gpu)? StateOf(Entity entity) =>
        _world.TryGet<ParticleEmitter2D>(entity, out var emitter) && _slots.IsOf(emitter.Slot, entity) ? (_slots[emitter.Slot].Driver, _slots[emitter.Slot].Gpu) : null;

    // Steps of at most 1/30 s with no interpolation, as the node's.
    private static ParticleClock ClockOf(ParticleEffect2D effect) => new(FixedFps: 0, Interpolate: false, effect.Preprocess, effect.OneShot);

    private ParticleRenderer? Renderer()
    {
        if (_server is null && _servers.Render is { } server)
        {
            _server = server;
            server.Track(this);
        }

        return _server?.Particles;
    }

    private void ReleaseGpu(Running running)
    {
        if (running.Gpu is not null)
            _server?.Particles?.Simulator.Release(running.Gpu);
        running.Gpu = null;
    }

    private void Release(Running running)
    {
        ReleaseGpu(running);
        running.List.Clear();
        running.Effect = null!;
        running.Settings = default;
        running.Driver.Detach();
    }

    void IRenderResourceOwner.ReleaseRenderResourcesForShutdown()
    {
        _slots.Clear(_release);
        _server = null;
    }

    public void Dispose()
    {
        _slots.Clear(_release);
        _server?.Untrack(this);
        _server = null;
    }
}
