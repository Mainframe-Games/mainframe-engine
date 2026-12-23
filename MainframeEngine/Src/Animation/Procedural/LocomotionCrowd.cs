using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// The <see cref="ProceduralLocomotion3D"/> walkers of one tree that update together (G1g.2d,
/// <see cref="ProceduralLocomotion3D.UseJobs"/>, docs/animation/animation.md#crowds-g1g2d). The first of them to process
/// each frame updates them all: on the main thread the body's motion and the style; then the feet and their ground probes as
/// one job (ADR 0345); their signals on the main thread; then the pose maths of every walker as one job, a few walkers a chunk, which also writes the
/// skeletons (#367, ADR 0333); then, on the main thread again, the writes to rigs made of nodes. So a walker's pose is the
/// same with or without the job. Also caches the camera the levels of detail are measured from, once a frame.
/// </summary>
internal sealed class LocomotionCrowd : IJobChunk
{
    // A walker's pose maths takes a few microseconds: a chunk of 8 is worth a claim (docs/engine/jobs.md).
    private const int WalkersPerChunk = 8;
    private static readonly ProfilerMarker FeetMarker = new("Locomotion: feet");
    private static readonly ProfilerMarker PosesMarker = new("Locomotion: poses");

    private readonly SceneTree _tree;
    private readonly List<ProceduralLocomotion3D?> _members = [];
    private int _holes;
    private ProceduralLocomotion3D[] _batch = new ProceduralLocomotion3D[16];
    private bool[] _onWorker = new bool[16]; // the job writes the walker's rig too
    private int _count;
    private ulong _frame = ulong.MaxValue;
    private bool _running;
    private readonly FeetJob _feet;

    private ulong _cameraFrame = ulong.MaxValue;
    private SceneViewport? _viewport;
    private bool _hasCamera;
    private Vector3 _camera;
    private Frustum _frustum;

    private LocomotionCrowd(SceneTree tree)
    {
        _tree = tree;
        _feet = new FeetJob(this);
    }

    /// <summary>The scheduler the pose job runs on (tests use their own); null: the shared <see cref="Jobs"/> workers.</summary>
    internal JobScheduler? Scheduler { get; set; }

    public static LocomotionCrowd Of(SceneTree tree) => tree.LocomotionCrowd ??= new LocomotionCrowd(tree);

    public void Add(ProceduralLocomotion3D walker)
    {
        walker.CrowdSlot = _members.Count;
        _members.Add(walker);
    }

    public void Remove(ProceduralLocomotion3D walker)
    {
        var slot = walker.CrowdSlot;
        if (slot < 0 || slot >= _members.Count || !ReferenceEquals(_members[slot], walker))
            return;
        _members[slot] = null;
        walker.CrowdSlot = -1;
        _holes++;
    }

    /// <summary>Updates every walker of the crowd that processes this frame, once a frame (the first caller does it).</summary>
    public void Process(float delta)
    {
        if (_running || _frame == _tree.ProcessFrames)
            return;
        _frame = _tree.ProcessFrames;
        Compact();
        _running = true;
        _tree.SkeletonPoses?.Run(); // clips' poses the walkers start from
        try
        {
            var paused = _tree.Paused;
            // Walkers added during the loop (a signal's handler) update too; removed ones leave a hole.
            for (var i = 0; i < _members.Count; i++)
            {
                if (_members[i] is not { } walker || !walker.InCrowd || !ReferenceEquals(walker.Tree, _tree) ||
                    walker.IsQueuedForDeletion || !walker.WantsProcess || !walker.CanProcess(paused) || !walker.Prepare(delta))
                    continue;
                if (_count == _batch.Length)
                {
                    Array.Resize(ref _batch, _count * 2);
                    Array.Resize(ref _onWorker, _count * 2);
                }

                _batch[_count++] = walker;
            }

            StepFeet();
            if (_count == 0)
                return;
            for (var i = 0; i < _count; i++)
                _onWorker[i] = _batch[i].ClaimSkeleton(_frame);
            Run(this, PosesMarker);
            for (var i = 0; i < _count; i++)
            {
                if (!_onWorker[i])
                    _batch[i].Show(_batch[i].Rig!, _batch[i].FrameDelta);
            }
        }
        finally
        {
            Array.Clear(_batch, 0, _count);
            _count = 0;
            _running = false;
        }
    }

    // The feet of every walker in the batch, which keeps those with a pose to build.
    private void StepFeet()
    {
        if (_count == 0)
            return;
        var together = true;
        for (var i = 0; i < _count; i++)
        {
            _batch[i].ReadForFeet();
            together &= _batch[i].FeetOnWorker;
        }

        if (together)
        {
            Run(_feet, FeetMarker);
        }
        else
        {
            for (var i = 0; i < _count; i++)
                _batch[i].StepFeet();
        }

        var kept = 0;
        for (var i = 0; i < _count; i++)
        {
            if (_batch[i].FinishFeet())
                _batch[kept++] = _batch[i];
        }

        Array.Clear(_batch, kept, _count - kept);
        _count = kept;
    }

    private void Run(IJobChunk job, ProfilerMarker marker)
    {
        // One chunk is cheaper here than waking a worker for it.
        var chunks = (_count + WalkersPerChunk - 1) / WalkersPerChunk;
        if (chunks == 1)
            job.Execute(0, 0);
        else
            (Scheduler ?? Jobs.Shared).Schedule(chunks, job, default, marker).Complete();
    }

    private sealed class FeetJob(LocomotionCrowd crowd) : IJobChunk
    {
        public void Execute(int chunk, int thread)
        {
            var end = Math.Min(crowd._count, (chunk + 1) * WalkersPerChunk);
            for (var i = chunk * WalkersPerChunk; i < end; i++)
                crowd._batch[i].StepFeet();
        }
    }

    void IJobChunk.Execute(int chunk, int thread)
    {
        var end = Math.Min(_count, (chunk + 1) * WalkersPerChunk);
        for (var i = chunk * WalkersPerChunk; i < end; i++)
        {
            var walker = _batch[i];
            walker.BuildPose(walker.FrameDelta);
            if (_onWorker[i])
                walker.ShowOnWorker(walker.FrameDelta);
        }
    }

    /// <summary>The viewport's active camera's position and view frustum this frame; false when it has none.</summary>
    public bool CameraOf(SceneViewport viewport, out Vector3 position, out Frustum frustum)
    {
        if (_cameraFrame != _tree.ProcessFrames || !ReferenceEquals(viewport, _viewport))
        {
            _cameraFrame = _tree.ProcessFrames;
            _viewport = viewport;
            var camera = viewport.ActiveCamera3D;
            _hasCamera = camera is not null;
            if (camera is not null)
            {
                _camera = camera.GlobalPosition;
                _frustum = camera.GetFrustum();
            }
        }

        position = _camera;
        frustum = _frustum;
        return _hasCamera;
    }

    // Closes the holes removals left, outside an update.
    private void Compact()
    {
        if (_holes == 0)
            return;
        var kept = 0;
        for (var i = 0; i < _members.Count; i++)
        {
            if (_members[i] is not { } walker)
                continue;
            walker.CrowdSlot = kept;
            _members[kept++] = walker;
        }

        _members.RemoveRange(kept, _members.Count - kept);
        _holes = 0;
    }
}
