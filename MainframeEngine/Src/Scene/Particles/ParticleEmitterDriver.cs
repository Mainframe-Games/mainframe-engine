using System.Numerics;

namespace MainframeEngine;

/// <summary>The time settings a <see cref="ParticleEmitterDriver"/> steps with (copied from the node's exports).</summary>
internal readonly record struct ParticleClock(int FixedFps, bool Interpolate, float Preprocess, bool OneShot);

/// <summary>
/// The part of a particle emitter both <see cref="Ecs.ParticleEmitter3D"/> and <see cref="GpuParticles2D"/> share (ADR 0303): its
/// clock, the fixed-step accumulator, <c>Preprocess</c>, <c>Restart</c> and the one-shot end, on whichever target it
/// simulates. On the CPU it steps the <see cref="Simulation"/>; on the GPU it turns the same clock into runs of steps for
/// the <see cref="ParticleSimulator"/>, and the live count and the one-shot end come from its readback. The node keeps
/// its exports, its seed and its drawing. Allocation-free once sized.
/// </summary>
internal sealed class ParticleEmitterDriver
{
    private double _accumulator;
    private (int Amount, float Lifetime, float Explosiveness, float Randomness, uint Seed) _gpuSchedule;
    private GpuEmitRequest[]? _emits; // EmitParticle requests waiting for the next GPU frame
    private int _emitCount;

    /// <summary>The CPU target's simulation (also the GPU path's emitting flag and curve tables).</summary>
    public ParticleSimulation3D Simulation { get; } = new();

    /// <summary>Whether the emitter simulates on the GPU now.</summary>
    public bool OnGpu { get; private set; }

    /// <summary>How far between the last two steps particles are drawn (0..1; 1 without interpolation).</summary>
    public float Interpolation { get; private set; } = 1f;

    /// <summary><c>Preprocess</c> runs before the next step.</summary>
    public bool PreprocessPending { get; set; } = true;

    /// <summary>A restart waits for the next frame (inert, or on the GPU: the next simulate pass clears every slot).</summary>
    public bool RestartPending { get; private set; }

    /// <summary>The GPU path's clock (seconds simulated since the restart).</summary>
    public double GpuClock { get; private set; }

    /// <summary>Whether restarting slots emit (Godot's <c>emitting</c>).</summary>
    public bool Emitting
    {
        get => Simulation.Emitting;
        set => Simulation.Emitting = value;
    }

    /// <summary>Whether the emitter has simulated since its last restart.</summary>
    public bool HasStarted => OnGpu ? GpuClock > 0 : Simulation.Time > 0;

    /// <summary>Particles alive now; on the GPU, the count read back from <paramref name="gpu"/> (0 until one comes back).</summary>
    public int LiveCount(ParticleGpuEmitter? gpu) => OnGpu ? GpuLiveCount(gpu) : Simulation.LiveCount;

    private static int GpuLiveCount(ParticleGpuEmitter? gpu) => gpu is { HasReadback: true } g && g.LiveEpoch == g.Epoch ? g.LiveCount : 0;

    /// <summary>
    /// Kills every particle and starts from the start: on the CPU now when <paramref name="active"/> (with
    /// <paramref name="settings"/>), otherwise at the next frame (nothing is sized or uploaded now).
    /// </summary>
    public void Restart(bool active, in ParticleEmitterSettings settings)
    {
        _accumulator = 0;
        Interpolation = 1f;
        PreprocessPending = true;
        _emitCount = 0; // as on the CPU, a restart ends particles emitted by hand before it
        if (OnGpu || !active)
        {
            Simulation.Emitting = true;
            RestartPending = true;
            return;
        }

        RestartPending = false;
        Simulation.Restart(settings);
    }

    /// <summary>
    /// Moves the emitter to the GPU or the CPU path when <paramref name="gpu"/> differs: it starts over there. Returns true
    /// when it left the GPU (the caller frees its GPU state).
    /// </summary>
    public bool SwitchPath(bool gpu)
    {
        if (gpu == OnGpu)
            return false;
        OnGpu = gpu;
        _accumulator = 0;
        Interpolation = 1f;
        PreprocessPending = true;
        RestartPending = true;
        GpuClock = 0;
        _emitCount = 0;
        return !gpu;
    }

    /// <summary>For an entity, whose component says whether it is to emit: starts over, or emits or stops from the next step.</summary>
    /// <param name="start">From the start.</param>
    /// <param name="emitting">What the component says.</param>
    /// <param name="gpu">Its state on the GPU, if any.</param>
    public void Follow(bool start, bool emitting, ParticleGpuEmitter? gpu)
    {
        if (start)
        {
            Restart(active: false, default);
            Emitting = emitting;
        }
        else if (Emitting != emitting)
        {
            Emitting = emitting;
            if (emitting && LiveCount(gpu) == 0)
                PreprocessPending = true;
        }
    }

    /// <summary>The node left the tree: back in one, it starts over on whichever path it takes.</summary>
    public void Detach() => OnGpu = false;

    /// <summary>Queues one <c>EmitParticle</c> request for the next GPU frame (grows, allocating, only past its capacity).</summary>
    public void QueueEmit(in GpuEmitRequest request)
    {
        _emits ??= new GpuEmitRequest[8];
        if (_emitCount == _emits.Length)
            Array.Resize(ref _emits, _emits.Length * 2);
        _emits[_emitCount++] = request;
    }

    /// <summary>
    /// The CPU path's frame: advances <paramref name="seconds"/> (already speed-scaled). Returns true when a one-shot
    /// emitter's last particle has just ended (the node raises <c>Finished</c>).
    /// </summary>
    public bool AdvanceCpu(float seconds, in ParticleEmitterSettings settings, in ParticleClock clock)
    {
        if (RestartPending)
        {
            RestartPending = false;
            var emitting = Emitting; // an entity's emitter can start only to have particles emitted by hand
            Simulation.Restart(settings);
            Emitting = emitting;
        }

        var finished = false;
        if (PreprocessPending)
        {
            PreprocessPending = false;
            if (clock.Preprocess > 0f && Simulation.Emitting)
                finished |= RunSteps(clock.Preprocess, preprocess: true, settings, clock);
        }

        if (!Simulation.Emitting && Simulation.LiveCount == 0)
            return finished; // idle: nothing to move (the clock waits too)
        return finished | RunSteps(seconds, preprocess: false, settings, clock);
    }

    private bool RunSteps(float seconds, bool preprocess, in ParticleEmitterSettings settings, in ParticleClock clock)
    {
        if (seconds <= 0f)
            return false;
        var finished = false;
        if (clock.FixedFps > 0)
        {
            var step = 1.0 / clock.FixedFps;
            _accumulator += seconds;
            if (!preprocess && _accumulator > 0.25)
                _accumulator = 0.25; // a long frame catches up a quarter second at most
            while (_accumulator >= step)
            {
                _accumulator -= step;
                finished |= Simulation.Step(settings, (float)step);
            }

            Interpolation = clock.Interpolate && !preprocess ? (float)(_accumulator / step) : 1f;
            if (preprocess)
                _accumulator = 0;
            return finished;
        }

        // Steps of at most 1/30 s keep preprocessing and long frames stable.
        while (seconds > 0f)
        {
            var dt = Math.Min(seconds, 1f / 30f);
            seconds -= dt;
            finished |= Simulation.Step(settings, dt);
        }

        Interpolation = 1f;
        return finished;
    }

    /// <summary>
    /// The GPU path's frame: the same clock, accumulator and preprocess rules as <see cref="AdvanceCpu"/>, turned into runs
    /// of steps on <paramref name="gpu"/>, whose per-run fields it fills. <c>Finished</c> is true when a readback shows a
    /// one-shot over; <c>Run</c> false when the emitter is idle (nothing to queue or draw).
    /// </summary>
    public (bool Finished, bool Run) AdvanceGpu(ParticleGpuEmitter gpu, float seconds, in ParticleEmitterSettings settings,
        in ParticleClock clock)
    {
        if (settings.Amount <= 0 || settings.Lifetime <= 0f)
            return (false, false);
        if (RestartPending)
        {
            RestartPending = false;
            GpuClock = 0;
            gpu.Epoch++;
            gpu.PendingFlags |= GpuParticlePush.Clear | GpuParticlePush.Reconfigure;
        }

        var schedule = (settings.Amount, settings.Lifetime, settings.Explosiveness, settings.Randomness, settings.Seed);
        if (schedule != _gpuSchedule)
        {
            _gpuSchedule = schedule;
            gpu.PendingFlags |= GpuParticlePush.Reconfigure; // ParticleSimulation3D.Configure: from the current clock
        }

        // A one-shot is over once a readback taken after every slot's first start shows nothing alive.
        var finished = false;
        if (clock.OneShot && Simulation.Emitting && gpu.HasReadback && gpu.LiveEpoch == gpu.Epoch && gpu.LiveCount == 0 &&
            gpu.LiveClock >= LastFirstStart(settings))
        {
            Simulation.Emitting = false;
            finished = true;
        }

        if (PreprocessPending)
        {
            PreprocessPending = false;
            if (clock.Preprocess > 0f && Simulation.Emitting)
                RunGpuSteps(gpu, clock.Preprocess, preprocess: true, clock);
        }

        for (var i = 0; i < _emitCount; i++)
            gpu.AddEmit(_emits![i]);
        _emitCount = 0;

        // Idle once a readback after every hand-emitted particle shows nothing alive.
        var idle = !Simulation.Emitting && GpuLiveCount(gpu) == 0 && gpu.HasReadback && gpu.LiveEpoch == gpu.Epoch && gpu.PendingFlags == 0 &&
            gpu.EmitCount == 0 && gpu.LiveFrame >= gpu.EmitFrame;
        if (idle)
            return (finished, false); // nothing to move or draw (the clock waits too)
        RunGpuSteps(gpu, seconds, preprocess: false, clock);

        var m = settings.Emitter;
        ref var frame = ref gpu.Frame;
        frame.Row0 = new Vector4(m.M11, m.M21, m.M31, m.M41);
        frame.Row1 = new Vector4(m.M12, m.M22, m.M32, m.M42);
        frame.Row2 = new Vector4(m.M13, m.M23, m.M33, m.M43);
        var material = settings.Material;
        var gravity = material is not null ? ParticleSimulation3D.GravityOf(material, settings) : Vector3.Zero;
        frame.GravityDt = new Vector4(gravity, 0f);
        frame.Flags = (Simulation.Emitting ? GpuParticlePush.Emitting : 0) | (clock.OneShot ? GpuParticlePush.OneShot : 0) |
            (material is not null ? GpuParticlePush.Material : 0) | (settings.LocalCoords ? GpuParticlePush.Local : 0) |
            (settings.Planar ? GpuParticlePush.Planar : 0);
        frame.Active = (uint)Math.Ceiling(settings.Amount * Math.Clamp(settings.AmountRatio, 0f, 1f));
        frame.Seed = settings.Seed;
        frame.Lifetime = settings.Lifetime;
        frame.Randomness = Math.Clamp(settings.Randomness, 0f, 1f);
        frame.OneMinusExplosiveness = (float)(1.0 - Math.Clamp(settings.Explosiveness, 0f, 1f));
        frame.Interpolation = Math.Clamp(Interpolation, 0f, 1f);
        Simulation.Tables.Refresh(material);
        gpu.Tables = Simulation.Tables;
        gpu.Constants = GpuParticleConstants.From(material, Simulation.Tables);
        gpu.Clock = GpuClock;
        return (finished, true);
    }

    // Every slot's first start is at most this (ParticleSimulation3D.Phase with the largest jitter).
    private static double LastFirstStart(in ParticleEmitterSettings s) =>
        s.Lifetime * (s.Amount - 1 + (double)Math.Clamp(s.Randomness, 0f, 1f)) / s.Amount * (1.0 - Math.Clamp(s.Explosiveness, 0f, 1f));

    private void RunGpuSteps(ParticleGpuEmitter gpu, float seconds, bool preprocess, in ParticleClock clock)
    {
        if (seconds <= 0f)
            return;
        if (clock.FixedFps > 0)
        {
            var step = 1.0 / clock.FixedFps;
            _accumulator += seconds;
            if (!preprocess && _accumulator > 0.25)
                _accumulator = 0.25;
            var steps = 0;
            while (_accumulator >= step)
            {
                _accumulator -= step;
                steps++;
            }

            AddGpuRun(gpu, steps, (float)step);
            Interpolation = clock.Interpolate && !preprocess ? (float)(_accumulator / step) : 1f;
            if (preprocess)
                _accumulator = 0;
            return;
        }

        // Steps of at most 1/30 s, as RunSteps: whole ones, then the remainder.
        var whole = 0;
        var remainder = 0f;
        while (seconds > 0f)
        {
            var dt = Math.Min(seconds, 1f / 30f);
            seconds -= dt;
            if (dt == 1f / 30f)
                whole++;
            else
                remainder = dt;
        }

        AddGpuRun(gpu, whole, 1f / 30f);
        AddGpuRun(gpu, remainder > 0f ? 1 : 0, remainder);
        Interpolation = 1f;
    }

    // Queues a run starting at the clock and advances the clock as ParticleSimulation3D.Step does (a float step at a time).
    private void AddGpuRun(ParticleGpuEmitter gpu, int steps, float dt)
    {
        if (steps <= 0 || dt <= 0f)
            return;
        gpu.AddRun(steps, dt, GpuClock);
        for (var i = 0; i < steps; i++)
            GpuClock += dt;
    }

    /// <summary>
    /// The CPU target's live particles, in slot order, into <paramref name="destination"/>: world-space position and
    /// velocity (through <paramref name="toWorld"/>), age, life (<paramref name="lifetime"/> when the particle has none of
    /// its own) and colour as of the last step. Returns how many it wrote. Allocates nothing.
    /// </summary>
    public int GetParticles(Span<ParticleState> destination, in Matrix4x4 toWorld, float lifetime)
    {
        var tables = Simulation.Tables;
        var count = 0;
        foreach (ref readonly var p in Simulation.Particles)
        {
            if (!p.Alive)
                continue;
            if (count == destination.Length)
                break;
            var life = p.Life > 0f ? p.Life : lifetime;
            var color = p.Color;
            if (tables.ColorRamp is not null)
                color *= tables.SampleColorRamp(Math.Clamp(p.Age / life, 0f, 1f));
            destination[count++] = new ParticleState(Vector3.Transform(p.Position, toWorld),
                Vector3.TransformNormal(p.Velocity, toWorld), p.Age, life, color);
        }

        return count;
    }
}
