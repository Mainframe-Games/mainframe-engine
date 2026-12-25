using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// Simulates and draws the particles of a tree's entities (#370). Each <see cref="ParticleEmitter3D"/> that has started has a
/// <see cref="ParticleEmitterDriver"/> here. Emitters on the CPU do not touch each other
/// and are stepped on the job workers; those on the GPU are queued for the frame.
/// </summary>
internal sealed class ParticleEmitters : IJobChunk, IRenderResourceOwner, IDisposable
{
    private const int ParticlesForJobs = 2048; // fewer are done before a sleeping worker would have started

    private readonly ServerRegistry _servers;
    private readonly World3D _shownIn;
    private readonly World _world;
    private readonly Query _query;
    private readonly EntitySlots<Running> _slots = new();
    private readonly List<Running> _drawn = []; // this frame's, in the order of the rows
    private readonly List<ByHand> _byHand = [];
    private readonly List<Running> _onCpu = [];
    private readonly Action<Running> _release;
    private RenderServer? _server;
    private World3D? _world3D;

    public ParticleEmitters(ServerRegistry servers, World3D world3D, World world)
    {
        (_servers, _shownIn, _world) = (servers, world3D, world);
        _query = world.Query<ParticleEmitter3D, LocalTransform>();
        _release = Release;
    }

    // An emitter while it runs.
    private sealed class Running
    {
        public readonly ParticleEmitterDriver Driver = new();
        public ParticleDrawState? Draw;
        public ParticleEffect3D Effect = null!;
        public ParticleEmitterSettings Settings;
        public uint Seed;
        public float Seconds;
        public bool Finished;
        public ParticleDrawSource Source; // of this frame: its drawing must not see what the next one changes
    }

    /// <summary>The workers (tests set their own); null for the shared ones.</summary>
    internal JobScheduler? Scheduler { get; set; }

    /// <summary>Emitters that run now, for tests.</summary>
    internal int InUse => _slots.InUse;

    public void Process(float delta)
    {
        _drawn.Clear();
        _onCpu.Clear();
        _slots.Begin();
        var particles = 0;
        foreach (var chunk in _query)
        {
            var emitters = chunk.ReadColumn<ParticleEmitter3D>();
            for (var i = 0; i < emitters.Length; i++)
            {
                if (Prepare(chunk, i, delta) is { } running)
                    particles += running.Settings.Amount;
            }
        }

        _slots.TakeBack(_release);
        var world3D = _slots.InUse > 0 ? _shownIn : null;
        if (!ReferenceEquals(world3D, _world3D))
        {
            if (_world3D is not null)
                _world3D.EntityParticles = null;
            _world3D = world3D;
            if (world3D is not null)
                world3D.EntityParticles = this;
        }

        if (_drawn.Count == 0)
        {
            _byHand.Clear();
            return;
        }

        if (particles >= ParticlesForJobs && _onCpu.Count > 1)
        {
            (Scheduler ?? Jobs.Shared).Schedule(_onCpu.Count, this, default, ParticleMarkers.Emitters).Complete();
        }
        else
        {
            for (var i = 0; i < _onCpu.Count; i++)
                Advance(_onCpu[i]);
        }

        Report();
        if (_byHand.Count > 0)
            EmitWaiting();
        foreach (var running in _drawn)
            running.Source = SourceOf(running);
    }

    private static ParticleDrawSource SourceOf(Running running)
    {
        var effect = running.Effect;
        return new ParticleDrawSource
        {
            Simulation = running.Driver.Simulation,
            Model = running.Settings.Emitter,
            VisibilityAabb = effect.VisibilityAabb,
            LocalCoords = effect.LocalCoords,
            DrawOrder = effect.DrawOrder,
            AlignY = effect.ProcessMaterial is { ParticleFlagAlignY: true },
            DisableZ = effect.ProcessMaterial is { ParticleFlagDisableZ: true },
            Lifetime = effect.Lifetime,
            Interpolation = running.Driver.Interpolation,
        };
    }

    void IJobChunk.Execute(int chunk, int thread) => Advance(_onCpu[chunk]);

    private static void Advance(Running running) =>
        running.Finished = running.Driver.AdvanceCpu(running.Seconds, running.Settings, ClockOf(running.Effect));

    // Everything that is for the main thread. Returns an emitter that is still to be stepped on the CPU.
    private Running? Prepare(in ChunkView view, int row, float delta)
    {
        ref readonly var emitter = ref view.ReadColumn<ParticleEmitter3D>()[row];
        var entity = view.Entities[row];
        var has = _slots.Meet(emitter.Slot, entity);
        if (!has && !emitter.Emitting && !emitter.ByHand || emitter.Effect.Value is not { } effect)
            return null;
        var onGpu = effect.SimulationTarget == ParticleSimulationTarget.Gpu;
        var renderer = Renderer();
        if (onGpu && renderer is null)
            return null; // nothing on the GPU without one
        var slot = has ? emitter.Slot : _slots.Give(entity, static () => new Running());
        var running = _slots[slot];
        var driver = running.Driver;
        var start = !has || emitter.Restarting || !ReferenceEquals(running.Effect, effect) || (emitter.Emitting && !driver.Emitting && effect.OneShot);
        if (start || emitter.Slot != slot || emitter.Restarting)
        {
            ref var written = ref view.Column<ParticleEmitter3D>()[row];
            written.Slot = slot;
            (written.Restarting, written.ByHand) = (false, false);
        }

        running.Effect = effect;
        if (renderer is not null)
        {
            running.Draw ??= new ParticleDrawState();
            renderer.Prepare(running.Draw, effect.DrawPass1, effect.MaterialOverride);
        }

        if (driver.SwitchPath(onGpu) && running.Draw is not null)
            renderer?.ReleaseGpu(running.Draw);
        if (start)
            running.Seed = emitter.Seed != 0 ? emitter.Seed : (uint)GameRandom.Next();
        driver.Follow(start, emitter.Emitting, running.Draw?.Gpu);

        running.Finished = false;
        running.Seconds = delta * Math.Max(emitter.SpeedScale, 0f);
        running.Settings = new ParticleEmitterSettings
        {
            Amount = Math.Max(effect.Amount, 0),
            Lifetime = effect.Lifetime,
            AmountRatio = emitter.AmountRatio,
            OneShot = effect.OneShot,
            Explosiveness = effect.Explosiveness,
            Randomness = effect.Randomness,
            LocalCoords = effect.LocalCoords,
            Seed = running.Seed,
            Emitter = EntityPlace.Model(view, row, _shownIn.OriginCell),
            Material = effect.ProcessMaterial,
        };
        _drawn.Add(running);
        if (onGpu)
        {
            AdvanceGpu(running, renderer!);
            return null;
        }

        if (running.Draw is not null)
            ParticleRenderer.EnsureCpuScratch(running.Draw, running.Settings.Amount);
        _onCpu.Add(running);
        return running;
    }

    private void AdvanceGpu(Running running, ParticleRenderer renderer)
    {
        var effect = running.Effect;
        if (running.Settings.Amount == 0 || effect.Lifetime <= 0f)
            return;
        var gpu = renderer.PrepareGpu(running.Draw!, running.Settings.Amount);
        gpu.DrawOrder = effect.DrawOrder;
        (running.Finished, var run) = running.Driver.AdvanceGpu(gpu, running.Seconds, running.Settings, ClockOf(effect));
        if (!run)
            return;
        gpu.World = _shownIn;
        gpu.Bounds = effect.VisibilityAabb.IsEmpty ? Aabb.Empty : effect.VisibilityAabb.Transform(running.Settings.Emitter);
        renderer.Simulator.Queue(gpu);
    }

    // What the frame came to, for the emitters it changed something of.
    private void Report()
    {
        foreach (var chunk in _query)
        {
            var emitters = chunk.ReadColumn<ParticleEmitter3D>();
            var entities = chunk.Entities;
            for (var i = 0; i < emitters.Length; i++)
            {
                ref readonly var emitter = ref emitters[i];
                var running = _slots.Meet(emitter.Slot, entities[i]) ? _slots[emitter.Slot] : null;
                var emitting = running?.Driver.Emitting ?? emitter.Emitting;
                var live = running?.Driver.LiveCount(running.Draw?.Gpu) ?? 0;
                var finished = running?.Finished ?? false;
                if (emitting == emitter.Emitting && live == emitter.LiveCount && finished == emitter.Finished)
                    continue;
                ref var written = ref chunk.Column<ParticleEmitter3D>()[i];
                (written.Emitting, written.LiveCount, written.Finished) = (emitting, live, finished);
            }
        }
    }

    /// <summary>Draws the emitters whose draw pass blends, or the others, into the current scene pass.</summary>
    public void Draw(ICamera camera, bool blended)
    {
        if (_server?.Particles is not { } renderer)
            return;
        foreach (var running in _drawn)
        {
            if (running.Draw is { } draw && draw.Blended == blended)
                renderer.Draw(draw, running.Source, camera);
        }
    }

    public int GetParticles(Entity entity, Span<ParticleState> destination)
    {
        if (!_world.IsAlive(entity) || !_world.Has<ParticleEmitter3D>(entity))
            return 0;
        var emitter = _world.Read<ParticleEmitter3D>(entity);
        if (emitter.Effect.Value is { SimulationTarget: ParticleSimulationTarget.Gpu })
        {
            throw new InvalidOperationException(
                $"GetParticles reads CPU-simulated particles: set the effect's {nameof(ParticleEffect3D.SimulationTarget)} to {nameof(ParticleSimulationTarget)}.{nameof(ParticleSimulationTarget.Cpu)}.");
        }

        if (!_slots.Meet(emitter.Slot, entity))
            return 0;
        var running = _slots[emitter.Slot];
        return running.Driver.GetParticles(destination, running.Effect.LocalCoords ? running.Settings.Emitter : Matrix4x4.Identity, running.Effect.Lifetime);
    }

    public void EmitParticle(Entity entity, in Transform3D transform, Vector3 velocity, Color color, ParticleEmitFlags flags)
    {
        if (!_world.IsAlive(entity) || !_world.Has<ParticleEmitter3D>(entity))
            return;
        RenderLane.Join(); // it changes the particles that are drawn
        var request = new ByHand(entity, transform, velocity, new Vector4(color.R, color.G, color.B, color.A), flags);
        if (RunningOf(entity) is { Driver.RestartPending: false } running)
        {
            Emit(running, request);
            return;
        }

        // It is still to start, also when it does not emit: the particle comes with its next frame.
        _world.Get<ParticleEmitter3D>(entity).ByHand = true;
        _byHand.Add(request);
    }

    private readonly record struct ByHand(Entity Entity, Transform3D Transform, Vector3 Velocity, Vector4 Color, ParticleEmitFlags Flags);

    private void EmitWaiting()
    {
        foreach (var request in _byHand)
        {
            if (RunningOf(request.Entity) is { } running)
                Emit(running, request);
        }

        _byHand.Clear();
    }

    private static void Emit(Running running, in ByHand request)
    {
        if (running.Settings.Material is null)
            return;
        if (!running.Driver.OnGpu)
        {
            running.Driver.Simulation.EmitManual(running.Settings, request.Transform, request.Velocity, request.Color, request.Flags);
            return;
        }

        running.Driver.QueueEmit(new GpuEmitRequest
        {
            PositionScale = new Vector4(request.Transform.Origin, request.Transform.Basis.X.Length()),
            Velocity = new Vector4(request.Velocity, 0f),
            Color = request.Color,
            Flags = (uint)request.Flags,
        });
    }

    /// <summary>How an entity's particles are simulated, for tests: null before its first frame.</summary>
    internal (ParticleEmitterDriver Driver, ParticleGpuEmitter? Gpu)? StateOf(Entity entity) => RunningOf(entity) is { } running ? (running.Driver, running.Draw?.Gpu) : null;

    private Running? RunningOf(Entity entity) =>
        _world.IsAlive(entity) && _world.TryGet<ParticleEmitter3D>(entity, out var emitter) && _slots.IsOf(emitter.Slot, entity) ? _slots[emitter.Slot] : null;

    private static ParticleClock ClockOf(ParticleEffect3D effect) => new(effect.FixedFps, effect.Interpolate, effect.Preprocess, effect.OneShot);

    private ParticleRenderer? Renderer()
    {
        if (_server is null && _servers.Render is { } server)
        {
            _server = server;
            server.Track(this);
        }

        return _server?.Particles;
    }

    private void Release(Running running)
    {
        if (running.Draw is not null)
            _server?.Particles?.Release(running.Draw);
        running.Draw = null;
        running.Effect = null!;
        running.Settings = default;
        running.Driver.Detach();
    }

    void IRenderResourceOwner.ReleaseRenderResourcesForShutdown()
    {
        _drawn.Clear();
        _slots.Clear(_release);
        _server = null;
    }

    public void Dispose()
    {
        _drawn.Clear();
        _slots.Clear(_release);
        _server?.Untrack(this);
        _server = null;
        if (_world3D is not null)
            _world3D.EntityParticles = null;
        _world3D = null;
    }
}

/// <summary>What the profiler shows of the entities' particles.</summary>
internal static class ParticleMarkers
{
    public static readonly ProfilerMarker Emitters = new("Particle emitters job", ProfilerCategory.Engine, ProfilerMarkerKind.Cpu, "", 0);
}
