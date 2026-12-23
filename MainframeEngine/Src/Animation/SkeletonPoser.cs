using System.Numerics;

namespace MainframeEngine;

/// <summary>An animation track that writes to a channel of an <see cref="AnimationPlayer"/>.</summary>
internal struct BoundTrack
{
    public AnimationTrack Track;
    public int Slot; // into the player's node or value channels, or the poser's bone channels
    public int Cursor;
    public byte Kind;
}

/// <summary>
/// Animates one skeleton for one <see cref="AnimationPlayer"/> (#366, docs/animation/animation.md#animationplayer). The player
/// says on the main thread which clips are at which time (<see cref="Request"/>); sampling, mixing and writing the bones
/// (<see cref="Run"/>) happens later on any thread, touching nothing but this object, the skeleton's pose and the clips.
/// </summary>
internal sealed class SkeletonPoser(Skeleton3D skeleton)
{
    public const byte HasFrom = 1, HasTo = 2;
    public const byte KindPosition = 0, KindRotation = 1, KindScale = 2;

    /// <summary>Takes the root bone's movement out of the pose (ADR 0210).</summary>
    internal struct RootBone
    {
        public int Bone; // -1: none
        public Vector3 RestPosition;
        public float RestYaw;
        public bool Vertical;
    }

    /// <summary>One clip's part in a pose.</summary>
    internal struct Layer
    {
        public BoundTrack[]? Tracks;
        public double Time;
        public float Length;
        public bool Loops;
    }

    // One bone's position, rotation or scale, shared by every animation that animates it.
    private struct Slot
    {
        public int Bone;
        public byte Kind;
        public byte Flags;
        public bool HasSnapshot;
        public Vector3 FromV, ToV, BaseV, SnapshotV;
        public Quaternion FromQ, ToQ, BaseQ, SnapshotQ;
    }

    private Slot[] _slots = [];
    private int _count;
    private Layer _from, _to;
    private bool _blends, _fromSnapshot;
    private float _weight;
    private RootBone _root;

    public Skeleton3D Skeleton => skeleton;

    /// <summary>A pose was requested and not run yet.</summary>
    public bool IsPending { get; private set; }

    public int SlotFor(int bone, byte kind)
    {
        for (var i = 0; i < _count; i++)
            if (_slots[i].Bone == bone && _slots[i].Kind == kind)
                return i;
        if (_count == _slots.Length)
            Array.Resize(ref _slots, Math.Max(16, _slots.Length * 2));
        _slots[_count] = new Slot { Bone = bone, Kind = kind, BaseQ = Quaternion.Identity, BaseV = kind == KindScale ? Vector3.One : Vector3.Zero };
        return _count++;
    }

    /// <summary>
    /// Asks for the pose of <paramref name="to"/>, or, when <paramref name="blends"/>, of the mix from <paramref name="from"/> (or the
    /// captured pose) to it. It is there when somebody reads the skeleton, at the latest at the end of the frame's process.
    /// </summary>
    public void Request(in Layer from, in Layer to, bool blends, bool fromSnapshot, float weight, in RootBone root)
    {
        if (to.Tracks is null && !blends)
            return;
        // The pose before is only skipped when this one writes the same bones.
        if (IsPending && (_from.Tracks != from.Tracks || _to.Tracks != to.Tracks || _blends != blends || _fromSnapshot != fromSnapshot))
            skeleton.FinishPose();
        _from = from;
        _to = to;
        _blends = blends;
        _fromSnapshot = fromSnapshot;
        _weight = weight;
        _root = root;
        if (!IsPending || skeleton.IkWaits)
            skeleton.FinishPose(); // another player's, or an IK that solves the pose before
        IsPending = true;
        skeleton.PoseRequested(this);
    }

    /// <summary>The rests, which bones blend toward that only the outgoing animation animates.</summary>
    public void CaptureBases()
    {
        skeleton.FinishPose();
        for (var i = 0; i < _count; i++)
        {
            ref var slot = ref _slots[i];
            if (slot.Bone >= skeleton.GetBoneCount())
                continue;
            skeleton.GetBoneRest(slot.Bone).Decompose(out var position, out var rotation, out var scale);
            slot.BaseV = slot.Kind == KindScale ? scale : position;
            slot.BaseQ = rotation;
        }
    }

    /// <summary>The pose as it is now: the outgoing side of a crossfade that starts during one.</summary>
    public void CaptureSnapshot()
    {
        skeleton.FinishPose();
        for (var i = 0; i < _count; i++)
        {
            ref var slot = ref _slots[i];
            slot.HasSnapshot = slot.Bone < skeleton.GetBoneCount();
            if (!slot.HasSnapshot)
                continue;
            slot.SnapshotV = slot.Kind switch
            {
                KindPosition => skeleton.GetBonePosePosition(slot.Bone),
                KindScale => skeleton.GetBonePoseScale(slot.Bone),
                _ => default,
            };
            slot.SnapshotQ = skeleton.GetBonePoseRotation(slot.Bone);
        }
    }

    /// <summary>Works out the requested pose, without the bones' matrices. On any thread, while no other uses the skeleton.</summary>
    public void Run()
    {
        IsPending = false;
        var slots = _slots.AsSpan(0, _count);
        foreach (ref var slot in slots)
        {
            slot.Flags = 0;
            if (!_fromSnapshot || !slot.HasSnapshot)
                continue;
            slot.FromV = slot.SnapshotV;
            slot.FromQ = slot.SnapshotQ;
            slot.Flags = HasFrom;
        }

        if (_from.Tracks is not null)
            Sample(slots, _from, to: false);
        if (_to.Tracks is not null)
            Sample(slots, _to, to: true);

        var bones = skeleton.UnfinishedPose;
        foreach (ref var slot in slots)
        {
            var hasTo = (slot.Flags & HasTo) != 0;
            var hasFrom = (slot.Flags & HasFrom) != 0;
            if (!hasTo && !(hasFrom && _blends) || slot.Bone >= bones.Positions.Length)
                continue;
            if (slot.Kind == KindRotation)
            {
                var q = hasTo ? hasFrom ? Quaternion.Slerp(slot.FromQ, slot.ToQ, _weight) : slot.ToQ : Quaternion.Slerp(slot.FromQ, slot.BaseQ, _weight);
                bones.Rotations[slot.Bone] = slot.Bone == _root.Bone ? AnimationPlayer.WithoutRootYaw(q, _root.RestYaw) : q;
                continue;
            }

            var v = hasTo ? hasFrom ? Vector3.Lerp(slot.FromV, slot.ToV, _weight) : slot.ToV : Vector3.Lerp(slot.FromV, slot.BaseV, _weight);
            if (slot.Kind == KindScale)
                bones.Scales[slot.Bone] = v;
            else // the root bone's movement is not in the pose: it stays at its rest
                bones.Positions[slot.Bone] = slot.Bone == _root.Bone ? new Vector3(_root.RestPosition.X, _root.Vertical ? _root.RestPosition.Y : v.Y, _root.RestPosition.Z) : v;
        }
    }

    private static void Sample(Span<Slot> slots, in Layer layer, bool to)
    {
        var flag = to ? HasTo : HasFrom;
        foreach (ref var track in layer.Tracks.AsSpan())
        {
            if (!track.Track.Enabled)
                continue;
            ref var slot = ref slots[track.Slot];
            if (track.Track is Rotation3DTrack rotation)
            {
                var q = rotation.Sample(layer.Time, ref track.Cursor, layer.Length, layer.Loops);
                if (to)
                    slot.ToQ = q;
                else
                    slot.FromQ = q;
            }
            else
            {
                var v = track.Track is Position3DTrack position
                    ? position.Sample(layer.Time, ref track.Cursor, layer.Length, layer.Loops)
                    : ((Scale3DTrack)track.Track).Sample(layer.Time, ref track.Cursor, layer.Length, layer.Loops);
                if (to)
                    slot.ToV = v;
                else
                    slot.FromV = v;
            }

            slot.Flags |= flag;
        }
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
