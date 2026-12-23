namespace MainframeEngine;

/// <summary>
/// One Jolt simulation: bodies, steps and queries in bulk (ADR 0341). Steps run on the caller and on the engine's job workers, with the same
/// result for any number of them and on every platform; nothing allocates managed memory once the bodies are there.
/// Not thread-safe: the main thread uses it, or a job that nothing else runs beside.
/// </summary>
/// <remarks>The first piece of the 3D backend of 2.0 (docs/proposals/jolt-physics.md, J0). <see cref="PhysicsSpace3D"/> still runs on Jitter2.</remarks>
internal sealed unsafe partial class JoltWorld : IDisposable
{
    private const int RaysPerChunk = 128;

    private static readonly ProfilerMarker StepMarker = new("Jolt step", ProfilerCategory.Physics);
    private static readonly ProfilerMarker RaysMarker = new("Jolt rays", ProfilerCategory.Physics);

    private readonly JobScheduler _jobs;
    private readonly StepJob _step;
    private readonly RayJob _rays;
    private nint _world;

    public JoltWorld(in JoltWorldDesc desc, JobScheduler? jobs = null)
    {
        MfJolt.Require();
        fixed (JoltWorldDesc* d = &desc)
            _world = MfJolt.WorldCreate(d);
        if (_world == 0)
            throw new ArgumentException($"Jolt refused the world: {MfJolt.LastError}", nameof(desc));
        _jobs = jobs ?? Jobs.Shared;
        _step = new StepJob(_world);
        _rays = new RayJob(_world);
    }

    public int BodyCount => (int)MfJolt.BodyCount(World);

    /// <summary>Bodies that are awake.</summary>
    public int ActiveCount => (int)MfJolt.ActiveCount(World);

    /// <summary>A hash of everything that the next step depends on: equal for equal simulations.</summary>
    public ulong StateHash => MfJolt.StateHash(World);

    private nint World
    {
        get
        {
            ObjectDisposedException.ThrowIf(_world == 0, this);
            return _world;
        }
    }

    /// <summary>Adds the bodies as one batch, all or none, and writes their ids.</summary>
    /// <exception cref="ArgumentException">A body has no shape, or a number in it is not one.</exception>
    /// <exception cref="InvalidOperationException">There is no room for them (<see cref="JoltWorldDesc.MaxBodies"/>).</exception>
    public void Add(ReadOnlySpan<JoltBodyDesc> bodies, Span<uint> ids)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(ids.Length, bodies.Length);
        fixed (JoltBodyDesc* b = bodies)
        fixed (uint* i = ids)
        {
            switch (MfJolt.BodiesAdd(World, b, (uint)bodies.Length, i))
            {
                case 0:
                    return;
                case 2:
                    throw new InvalidOperationException($"Jolt: {MfJolt.LastError}");
                default:
                    throw new ArgumentException($"Jolt: {MfJolt.LastError}", nameof(bodies));
            }
        }
    }

    /// <summary>Removes the bodies; ids that are not in the world are ignored.</summary>
    public void Remove(ReadOnlySpan<uint> ids)
    {
        fixed (uint* i = ids)
            MfJolt.BodiesRemove(World, i, (uint)ids.Length);
    }

    /// <summary>Rebuilds the search tree, after adding many bodies in small batches.</summary>
    public void Optimize() => MfJolt.Optimize(World);

    /// <summary>Has the kinematic bodies of <paramref name="targets"/> arrive at their poses after <paramref name="delta"/> seconds.</summary>
    public void MoveKinematic(ReadOnlySpan<JoltPose> targets, float delta)
    {
        fixed (JoltPose* t = targets)
            MfJolt.MoveKinematic(World, t, (uint)targets.Length, delta);
    }

    /// <summary>One fixed step, on this thread and at most <paramref name="maxWorkers"/> of the job workers.</summary>
    public JoltStepProblems Step(float delta, int substeps = 1, int maxWorkers = int.MaxValue)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(substeps, 1);
        var world = World;
        var workers = Math.Clamp(maxWorkers, 0, _jobs.WorkerCount);
        MfJolt.StepBegin(world, (uint)workers);
        if (workers == 0)
            return MfJolt.Step(world, delta, (uint)substeps);

        // Each worker that is free takes one chunk and stays in the library until the step ends. The step waits for none of them; chunks
        // that no worker took run here afterwards and return at once.
        var helpers = _jobs.Schedule(workers, _step, default, StepMarker);
        var problems = MfJolt.Step(world, delta, (uint)substeps);
        _jobs.Complete(helpers, rethrow: true);
        return problems;
    }

    /// <summary>Writes the poses of the bodies that are awake; <paramref name="poses"/> needs <see cref="ActiveCount"/> elements for all of them.</summary>
    public int ReadActive(Span<JoltPose> poses)
    {
        fixed (JoltPose* p = poses)
            return (int)MfJolt.ReadActive(World, p, (uint)poses.Length);
    }

    /// <summary>Writes the pose of each body in <paramref name="ids"/>.</summary>
    public void ReadPoses(ReadOnlySpan<uint> ids, Span<JoltPose> poses)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(poses.Length, ids.Length);
        fixed (uint* i = ids)
        fixed (JoltPose* p = poses)
            MfJolt.ReadPoses(World, i, p, (uint)ids.Length);
    }

    /// <summary>The nearest hit of each ray; many rays are split over the job workers.</summary>
    public void CastRays(ReadOnlySpan<JoltRay> rays, Span<JoltRayHit> hits)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(hits.Length, rays.Length);
        var world = World;
        fixed (JoltRay* r = rays)
        fixed (JoltRayHit* h = hits)
        {
            if (rays.Length <= RaysPerChunk || _jobs.WorkerCount == 0)
            {
                MfJolt.CastRays(world, r, h, (uint)rays.Length);
                return;
            }

            _rays.Rays = r;
            _rays.Hits = h;
            _rays.Count = rays.Length;
            _jobs.Complete(_jobs.Schedule((rays.Length + RaysPerChunk - 1) / RaysPerChunk, _rays, default, RaysMarker), rethrow: true);
        }
    }

    public void Dispose()
    {
        if (_world != 0)
            MfJolt.WorldDestroy(_world);
        _world = 0;
    }

    private sealed class StepJob(nint world) : IJobChunk
    {
        public void Execute(int chunk, int thread) => MfJolt.Work(world);
    }

    private sealed class RayJob(nint world) : IJobChunk
    {
        public JoltRay* Rays;
        public JoltRayHit* Hits;
        public int Count;

        public void Execute(int chunk, int thread)
        {
            var start = chunk * RaysPerChunk;
            MfJolt.CastRays(world, Rays + start, Hits + start, (uint)Math.Min(RaysPerChunk, Count - start));
        }
    }
}
