namespace MainframeEngine;

/// <summary>
/// The walkers of one frame, after their <see cref="WalkerCore.Prepare"/>: the feet and their ground probes as one job (ADR 0345), their signals on the calling
/// thread, then the pose maths of every walker as one job which also writes the skeletons (#367, ADR 0333), and on the calling thread again the rigs made of
/// nodes. A walker's pose is the same as without jobs.
/// </summary>
internal sealed class WalkerBatch : IJobChunk
{
    // A walker's pose maths takes a few microseconds: a chunk of 8 is worth a claim (docs/engine/jobs.md).
    private const int WalkersPerChunk = 8;
    private static readonly ProfilerMarker FeetMarker = new("Locomotion: feet");
    private static readonly ProfilerMarker PosesMarker = new("Locomotion: poses");

    private readonly FeetJob _feet;
    private WalkerCore[] _walkers = new WalkerCore[16];
    private bool[] _onWorker = new bool[16]; // the job writes the walker's rig too
    private int _count;

    public WalkerBatch() => _feet = new FeetJob(this);

    public void Add(WalkerCore walker)
    {
        if (_count == _walkers.Length)
        {
            Array.Resize(ref _walkers, _count * 2);
            Array.Resize(ref _onWorker, _count * 2);
        }

        _walkers[_count++] = walker;
    }

    public void Clear()
    {
        Array.Clear(_walkers, 0, _count);
        _count = 0;
    }

    /// <param name="frame">Another number each time.</param>
    /// <param name="scheduler">The workers; null for the shared ones.</param>
    public void Run(ulong frame, JobScheduler? scheduler)
    {
        StepFeet(scheduler);
        if (_count == 0)
            return;
        for (var i = 0; i < _count; i++)
            _onWorker[i] = _walkers[i].ClaimSkeleton(frame);
        Run(this, PosesMarker, scheduler);
        for (var i = 0; i < _count; i++)
        {
            if (!_onWorker[i])
                _walkers[i].Show(_walkers[i].FrameDelta);
        }
    }

    // The feet of every walker, keeping those with a pose to build.
    private void StepFeet(JobScheduler? scheduler)
    {
        if (_count == 0)
            return;
        for (var i = 0; i < _count; i++)
            _walkers[i].ReadForFeet();
        Run(_feet, FeetMarker, scheduler);

        var kept = 0;
        for (var i = 0; i < _count; i++)
        {
            if (_walkers[i].FinishFeet())
                _walkers[kept++] = _walkers[i];
        }

        Array.Clear(_walkers, kept, _count - kept);
        _count = kept;
    }

    private void Run(IJobChunk job, ProfilerMarker marker, JobScheduler? scheduler)
    {
        // One chunk is cheaper here than waking a worker for it.
        var chunks = (_count + WalkersPerChunk - 1) / WalkersPerChunk;
        if (chunks == 1)
            job.Execute(0, 0);
        else
            (scheduler ?? Jobs.Shared).Schedule(chunks, job, default, marker).Complete();
    }

    private sealed class FeetJob(WalkerBatch batch) : IJobChunk
    {
        public void Execute(int chunk, int thread)
        {
            var end = Math.Min(batch._count, (chunk + 1) * WalkersPerChunk);
            for (var i = chunk * WalkersPerChunk; i < end; i++)
                batch._walkers[i].StepFeet();
        }
    }

    void IJobChunk.Execute(int chunk, int thread)
    {
        var end = Math.Min(_count, (chunk + 1) * WalkersPerChunk);
        for (var i = chunk * WalkersPerChunk; i < end; i++)
        {
            var walker = _walkers[i];
            walker.BuildPose(walker.FrameDelta);
            if (_onWorker[i])
                walker.ShowOnWorker(walker.FrameDelta);
        }
    }
}
