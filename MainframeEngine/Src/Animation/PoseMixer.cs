using System.Numerics;

namespace MainframeEngine;

/// <summary>An animation track that writes to a channel of an <see cref="AnimationPlayer"/> or a <see cref="PoseMixer"/>.</summary>
internal struct BoundTrack
{
    public AnimationTrack Track;
    public int Slot; // into the player's node or value channels, or the mixer's bone channels
    public int Cursor;
    public byte Kind;
}

/// <summary>
/// Samples one clip, or two with a weight between them, into a <see cref="SkeletonPose"/>. For nodes (<see cref="SkeletonPoser"/>) and for entities
/// (<see cref="Ecs.Animators"/>).
/// </summary>
internal sealed class PoseMixer(SkeletonPose pose)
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

    /// <summary>The channel of one bone's position, rotation or scale.</summary>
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

    /// <summary>Whether another <see cref="Set"/> would write the bones that the last one writes.</summary>
    public bool WritesSame(in Layer from, in Layer to, bool blends, bool fromSnapshot) =>
        _from.Tracks == from.Tracks && _to.Tracks == to.Tracks && _blends == blends && _fromSnapshot == fromSnapshot;

    /// <summary>What <see cref="Run"/> works out: <paramref name="to"/>, or, when <paramref name="blends"/>, the mix from <paramref name="from"/> (or the captured pose) to it.</summary>
    public void Set(in Layer from, in Layer to, bool blends, bool fromSnapshot, float weight, in RootBone root)
    {
        _from = from;
        _to = to;
        _blends = blends;
        _fromSnapshot = fromSnapshot;
        _weight = weight;
        _root = root;
    }

    /// <summary>What bones blend toward that only the outgoing clip animates: their rests, or where they are now.</summary>
    public void CaptureBases(bool rests)
    {
        for (var i = 0; i < _count; i++)
        {
            ref var slot = ref _slots[i];
            if (slot.Bone >= pose.BoneCount)
                continue;
            var (position, rotation, scale) = (pose.GetPosition(slot.Bone), pose.GetRotation(slot.Bone), pose.GetScale(slot.Bone));
            if (rests)
                pose.RestOf(slot.Bone).Decompose(out position, out rotation, out scale);
            slot.BaseV = slot.Kind == KindScale ? scale : position;
            slot.BaseQ = rotation;
        }
    }

    /// <summary>The pose as it is now: the outgoing side of a crossfade that starts during one.</summary>
    public void CaptureSnapshot()
    {
        for (var i = 0; i < _count; i++)
        {
            ref var slot = ref _slots[i];
            slot.HasSnapshot = slot.Bone < pose.BoneCount;
            if (!slot.HasSnapshot)
                continue;
            slot.SnapshotV = slot.Kind == KindScale ? pose.GetScale(slot.Bone) : pose.GetPosition(slot.Bone);
            slot.SnapshotQ = pose.GetRotation(slot.Bone);
        }
    }

    /// <summary>Works out the pose, without the bones' matrices, and leaves it to the caller to say that it changed. On any thread, while no other uses the pose.</summary>
    public void Run()
    {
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

        var bones = pose;
        foreach (ref var slot in slots)
        {
            var hasTo = (slot.Flags & HasTo) != 0;
            var hasFrom = (slot.Flags & HasFrom) != 0;
            if (!hasTo && !(hasFrom && _blends) || slot.Bone >= bones.Positions.Length)
                continue;
            if (slot.Kind == KindRotation)
            {
                var q = hasTo ? hasFrom ? Quaternion.Slerp(slot.FromQ, slot.ToQ, _weight) : slot.ToQ : Quaternion.Slerp(slot.FromQ, slot.BaseQ, _weight);
                bones.Rotations[slot.Bone] = slot.Bone == _root.Bone ? RootMotionTracks.WithoutYaw(q, _root.RestYaw) : q;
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
