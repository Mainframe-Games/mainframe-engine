using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// The poses of a world's <see cref="Skeleton"/>s (docs/animation/entities.md). A system takes it as <c>Res&lt;Skeletons&gt;</c>; it is in every world of
/// a scene tree. At the end of <see cref="Schedule.PostUpdate"/> the bones' places are worked out on the job workers, and
/// <see cref="BoneAttachment"/>s go to theirs.
/// </summary>
public sealed class Skeletons : IJobChunk
{
    private const int PosesPerChunk = 8;

    private static readonly ProfilerMarker s_marker = new("Skeletons");

    private readonly World _world;
    private readonly Query _skeletons;
    private readonly Query _attachments;
    private readonly EntitySlots<Posed> _slots = new();
    private Posed[] _unsolved = new Posed[16];
    private int _unsolvedCount;

    private sealed class Posed
    {
        public readonly SkeletonPose Pose = new();
        public Rig? Rig;
        public int RigVersion;
        public int SolvedVersion;
    }

    internal Skeletons(World world)
    {
        _world = world;
        _skeletons = world.Query<Skeleton>();
        _attachments = world.Query<BoneAttachment, LocalTransform, Parent>();
    }

    /// <summary>Entities with a pose.</summary>
    internal int Count => _slots.InUse;

    /// <summary>
    /// How the bones of an entity stand, to read and to write. A system finds that of an entity spawned by the commands of another one after the next
    /// schedule began. Several chunks may ask at once; each pose may be written by one of them.
    /// </summary>
    /// <param name="entity">The entity with the <see cref="Skeleton"/>.</param>
    /// <returns>Null when it has none, or no <see cref="Skeleton.Rig"/>.</returns>
    public SkeletonPose? PoseOf(Entity entity)
    {
        if (Find(entity) is { } known)
            return known;
        if (_world.IsIterating || !_world.TryGet<Skeleton>(entity, out _))
            return null;
        Prepare();
        return Find(entity);
    }

    /// <summary>The entity's pose if <see cref="Prepare"/> has met it.</summary>
    internal SkeletonPose? Find(Entity entity) =>
        _world.TryGet<Skeleton>(entity, out var skeleton) && _slots.IsOf(skeleton.Slot, entity) && _slots[skeleton.Slot] is { Rig: not null } posed ? posed.Pose : null;

    /// <summary>Gives new skeletons a pose, those with another rig its bones, and takes back the poses of those that are gone.</summary>
    internal void Prepare()
    {
        _slots.Begin();
        foreach (var chunk in _skeletons)
        {
            var entities = chunk.Entities;
            var skeletons = chunk.ReadColumn<Skeleton>();
            for (var i = 0; i < skeletons.Length; i++)
            {
                var slot = skeletons[i].Slot;
                if (!_slots.Meet(slot, entities[i]))
                {
                    slot = _slots.Give(entities[i], static () => new Posed());
                    _slots[slot].Rig = null; // of the entity before
                    chunk.Column<Skeleton>()[i].Slot = slot;
                }

                var posed = _slots[slot];
                var rig = skeletons[i].Rig.Value;
                if (ReferenceEquals(rig, posed.Rig) && (rig is null || rig.Version == posed.RigVersion))
                    continue;
                posed.Rig = rig;
                if (rig is null)
                    continue;
                rig.Apply(posed.Pose);
                posed.RigVersion = rig.Version;
            }
        }

        _slots.TakeBack();
    }

    /// <summary>Works out where the bones are, and puts the attachments there.</summary>
    internal void Finish(JobScheduler? jobs)
    {
        Prepare();
        if (_slots.InUse == 0)
            return;
        using var scope = s_marker.Auto();
        Solve(jobs);
        PlaceAttachments();
    }

    /// <summary>Works out where the bones are of the poses that changed, so that several threads may read them.</summary>
    internal void Solve(JobScheduler? jobs)
    {
        _unsolvedCount = 0;
        foreach (var chunk in _skeletons)
        {
            foreach (ref readonly var skeleton in chunk.ReadColumn<Skeleton>())
            {
                if (_slots[skeleton.Slot] is not { Rig: not null } posed || posed.SolvedVersion == posed.Pose.Version)
                    continue;
                if (_unsolvedCount == _unsolved.Length)
                    Array.Resize(ref _unsolved, _unsolvedCount * 2);
                _unsolved[_unsolvedCount++] = posed;
            }
        }

        var chunks = (_unsolvedCount + PosesPerChunk - 1) / PosesPerChunk;
        if (chunks > 1)
            (jobs ?? Jobs.Shared).Schedule(chunks, this, default, s_marker).Complete();
        else if (chunks == 1)
            ((IJobChunk)this).Execute(0, 0);
        Array.Clear(_unsolved, 0, _unsolvedCount);
    }

    void IJobChunk.Execute(int chunk, int thread)
    {
        var end = Math.Min(_unsolvedCount, (chunk + 1) * PosesPerChunk);
        for (var i = chunk * PosesPerChunk; i < end; i++)
        {
            _ = _unsolved[i].Pose.Globals;
            _unsolved[i].SolvedVersion = _unsolved[i].Pose.Version;
        }
    }

    private void PlaceAttachments()
    {
        foreach (var chunk in _attachments)
        {
            var parents = chunk.ReadColumn<Parent>();
            var attachments = chunk.ReadColumn<BoneAttachment>();
            var places = chunk.ReadColumn<LocalTransform>();
            for (var i = 0; i < parents.Length; i++)
            {
                if (!_world.TryGet<Skeleton>(parents[i].Value, out var skeleton) || _slots[skeleton.Slot] is not { Rig: not null } posed)
                    continue;
                var pose = posed.Pose;
                if (attachments[i].Slot != skeleton.Slot || attachments[i].BonesVersion != pose.BonesVersion || attachments[i].Found != attachments[i].Bone)
                    Look(ref chunk.Column<BoneAttachment>()[i], skeleton.Slot, pose);
                if (attachments[i].Index < 0)
                    continue;
                pose.GlobalOf(attachments[i].Index).Decompose(out var position, out var rotation, out var scale);
                if (places[i].Translation != position || places[i].Rotation != rotation || places[i].Scale != scale)
                    chunk.Column<LocalTransform>()[i] = new LocalTransform(position, rotation, scale);
            }
        }
    }

    private static void Look(ref BoneAttachment attachment, int slot, SkeletonPose pose)
    {
        (attachment.Slot, attachment.BonesVersion, attachment.Found) = (slot, pose.BonesVersion, attachment.Bone);
        attachment.Index = pose.FindBone(attachment.Bone.Value);
        if (attachment.Index < 0 && !attachment.Bone.IsEmpty)
            Log.Warning($"[BoneAttachment] the skeleton has no bone '{attachment.Bone}'.");
    }
}
