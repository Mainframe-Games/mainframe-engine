namespace MainframeEngine;

/// <summary>
/// Animates one skeleton for one <see cref="AnimationPlayer"/> (#366, docs/animation/animation.md#animationplayer). The player
/// says on the main thread which clips are at which time (<see cref="Request"/>); sampling, mixing and writing the bones
/// (<see cref="Run"/>) happens later on any thread, touching nothing but this object, the skeleton's pose and the clips.
/// </summary>
internal sealed class SkeletonPoser(Skeleton3D skeleton)
{
    private readonly PoseMixer _mixer = new(skeleton.UnfinishedPose);

    public Skeleton3D Skeleton => skeleton;

    /// <summary>A pose was requested and not run yet.</summary>
    public bool IsPending { get; private set; }

    /// <inheritdoc cref="PoseMixer.SlotFor"/>
    public int SlotFor(int bone, byte kind) => _mixer.SlotFor(bone, kind);

    /// <summary>
    /// Asks for the pose of <paramref name="to"/>, or, when <paramref name="blends"/>, of the mix from <paramref name="from"/> (or the
    /// captured pose) to it. It is there when somebody reads the skeleton, at the latest at the end of the frame's process.
    /// </summary>
    public void Request(in PoseMixer.Layer from, in PoseMixer.Layer to, bool blends, bool fromSnapshot, float weight, in PoseMixer.RootBone root)
    {
        if (to.Tracks is null && !blends)
            return;
        // The pose before is only skipped when this one writes the same bones.
        if (IsPending && !_mixer.WritesSame(from, to, blends, fromSnapshot))
            skeleton.FinishPose();
        _mixer.Set(from, to, blends, fromSnapshot, weight, root);
        if (!IsPending || skeleton.IkWaits)
            skeleton.FinishPose(); // another player's, or an IK that solves the pose before
        IsPending = true;
        skeleton.PoseRequested(this);
    }

    /// <inheritdoc cref="PoseMixer.CaptureBases"/>
    public void CaptureBases()
    {
        skeleton.FinishPose();
        _mixer.CaptureBases(rests: true);
    }

    /// <inheritdoc cref="PoseMixer.CaptureSnapshot"/>
    public void CaptureSnapshot()
    {
        skeleton.FinishPose();
        _mixer.CaptureSnapshot();
    }

    /// <summary>Works out the requested pose, without the bones' matrices. On any thread, while no other uses the skeleton.</summary>
    public void Run()
    {
        IsPending = false;
        _mixer.Run();
    }
}

/// <summary>
/// The skeletons of one tree with work that waits: a pose an <see cref="AnimationPlayer"/> asked for, and the chains
/// <see cref="TwoBoneIk3D"/>s solve on it (#368). The first reader of any of them has all of them done, on all cores; so has the
/// end of the frame's process. A pose is therefore the same as if it had been set at once.
/// </summary>
internal sealed class SkeletonPoseQueue : IJobChunk
{
    // A pose of 50 bones takes a few microseconds: a chunk of 8 is worth a claim (docs/engine/jobs.md).
    private const int PosesPerChunk = 8;
    private static readonly ProfilerMarker PosesMarker = new("Animation: poses");

    private Skeleton3D[] _pending = new Skeleton3D[16];
    private int _count;

    /// <summary>The scheduler the poses are worked out on (tests use their own); null: the shared <see cref="Jobs"/> workers.</summary>
    internal JobScheduler? Scheduler { get; set; }

    public static SkeletonPoseQueue Of(SceneTree tree) => tree.SkeletonPoses ??= new SkeletonPoseQueue();

    public void Add(Skeleton3D skeleton)
    {
        if (_count == _pending.Length)
            Array.Resize(ref _pending, _count * 2);
        _pending[_count++] = skeleton;
    }

    /// <summary>Works out every requested pose.</summary>
    public void Run()
    {
        if (_count == 0)
            return;
        var chunks = (_count + PosesPerChunk - 1) / PosesPerChunk;
        if (chunks == 1)
            ((IJobChunk)this).Execute(0, 0); // cheaper here than waking a worker for it
        else
            (Scheduler ?? Jobs.Shared).Schedule(chunks, this, default, PosesMarker).Complete();
        Array.Clear(_pending, 0, _count);
        _count = 0;
    }

    void IJobChunk.Execute(int chunk, int thread)
    {
        var end = Math.Min(_count, (chunk + 1) * PosesPerChunk);
        for (var i = chunk * PosesPerChunk; i < end; i++)
            _pending[i].RunWaiting();
    }
}
