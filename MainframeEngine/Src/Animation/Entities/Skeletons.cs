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
    private readonly Query _iks;
    private readonly EntitySlots<Limb> _limbs = new();
    private uint _step;
    private Posed[] _unsolved = new Posed[16];
    private int _unsolvedCount;

    private sealed class Posed
    {
        public readonly SkeletonPose Pose = new();
        public Rig? Rig;
        public int RigVersion;

        // This frame's IK, in the order of the entities.
        public Limb? FirstLimb;
        public Limb? LastLimb;
        public bool LimbsChanged;
        public int LimbsVersion; // of the pose, as the last IK left it
        public uint Step;
        public Transform3D ToSkeleton;
        public WorldCell Cell;
    }

    private sealed class Limb
    {
        public readonly BoneChain Chain = new();
        public SkeletonPose? Pose;
        public int BonesVersion;
        public (StringName Root, StringName Middle, StringName End) Bones;
        public bool Found;
        public IkRequest Request;
        public Limb? Next;
    }

    internal Skeletons(World world)
    {
        _world = world;
        _skeletons = world.Query<Skeleton>();
        _iks = world.Query<BoneIk>();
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
    internal SkeletonPose? Find(Entity entity) => FindPosed(entity)?.Pose;

    private Posed? FindPosed(Entity entity) =>
        _world.TryGet<Skeleton>(entity, out var skeleton) && _slots.IsOf(skeleton.Slot, entity) && _slots[skeleton.Slot] is { Rig: not null } posed ? posed : null;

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
        _world.Ragdolls?.Pose();
        var limbs = AskLimbs();
        Solve(jobs);
        if (limbs)
            AnswerLimbs();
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
                if (_slots[skeleton.Slot] is not { Rig: not null } posed || !NeedsSolving(posed))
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

    // Also notes whether the pose waits for IK, so that who writes it leaves the matrices.
    private bool NeedsSolving(Posed posed)
    {
        posed.Pose.HasIk = posed.Step == _step;
        return posed.Pose.IsUnsolved || (posed.Pose.HasIk && posed.LimbsChanged);
    }

    void IJobChunk.Execute(int chunk, int thread)
    {
        var end = Math.Min(_unsolvedCount, (chunk + 1) * PosesPerChunk);
        for (var i = chunk * PosesPerChunk; i < end; i++)
        {
            var posed = _unsolved[i];
            if (posed.Pose.HasIk)
            {
                for (var limb = posed.FirstLimb; limb is not null; limb = limb.Next)
                    limb.Chain.Solve(posed.Pose, limb.Request);
                posed.Pose.Changed();
                posed.LimbsVersion = posed.Pose.Version;
                posed.LimbsChanged = false;
            }

            posed.Pose.SolveGlobals();
        }
    }

    // What each IK reaches for now, given to its skeleton.
    private bool AskLimbs()
    {
        _step++;
        _limbs.Begin();
        var any = false;
        foreach (var chunk in _iks)
        {
            var entities = chunk.Entities;
            var iks = chunk.ReadColumn<BoneIk>();
            for (var i = 0; i < iks.Length; i++)
            {
                var (entity, slot) = (entities[i], iks[i].Slot);
                if (!_limbs.Meet(slot, entity))
                {
                    slot = _limbs.Give(entity, static () => new Limb());
                    _limbs[slot].Pose = null; // of the entity before
                    chunk.Column<BoneIk>()[i].Slot = slot;
                }

                any = true;
                Ask(_limbs[slot], entity, iks[i]);
            }
        }

        _limbs.TakeBack(static limb => limb.Pose = null);
        return any;
    }

    private void Ask(Limb limb, Entity entity, in BoneIk ik)
    {
        limb.Next = null;
        var holder = ik.Skeleton.IsNull ? entity : ik.Skeleton;
        if (FindPosed(holder) is not { } posed)
            return;
        var pose = posed.Pose;
        var bones = (ik.RootBone, ik.MiddleBone, ik.EndBone);
        var isNew = !ReferenceEquals(limb.Pose, pose) || limb.BonesVersion != pose.BonesVersion || limb.Bones != bones;
        if (isNew)
        {
            (limb.Pose, limb.BonesVersion, limb.Bones) = (pose, pose.BonesVersion, bones);
            limb.Found = limb.Chain.Find(pose, bones.RootBone.Value, bones.MiddleBone.Value, bones.EndBone.Value, out var problem);
            if (!limb.Found && !bones.EndBone.IsEmpty)
                Log.Warning($"[BoneIk] {problem}.");
        }

        if (!limb.Found || !EntityPlace.TryNext(_world, ik.Target.IsNull ? entity : ik.Target, out var goal, out var cell))
            return;
        if (posed.Step != _step)
        {
            if (!EntityPlace.TryNext(_world, holder, out var place, out posed.Cell))
                return;
            posed.Step = _step;
            posed.ToSkeleton = place.ToTransform3D().AffineInverse();
            posed.FirstLimb = posed.LastLimb = null;
            posed.LimbsChanged = posed.LimbsVersion != pose.Version;
        }

        var request = new IkRequest { Goal = posed.ToSkeleton * (goal.Translation + cell.RelativeTo(posed.Cell)), Weight = Math.Clamp(ik.Influence, 0f, 1f) };
        if (!ik.Pole.IsNull && EntityPlace.TryNext(_world, ik.Pole, out var pole, out cell))
            request.Pole = posed.ToSkeleton * (pole.Translation + cell.RelativeTo(posed.Cell));
        if (ik.TurnsEnd)
            request.Rotation = Quaternion.Normalize((posed.ToSkeleton * goal.ToTransform3D()).Basis.GetRotation());
        posed.LimbsChanged |= isNew || request != limb.Request;
        limb.Request = request;
        if (posed.LastLimb is null)
            posed.FirstLimb = limb;
        else
            posed.LastLimb.Next = limb;
        posed.LastLimb = limb;
    }

    private void AnswerLimbs()
    {
        foreach (var chunk in _iks)
        {
            var iks = chunk.ReadColumn<BoneIk>();
            for (var i = 0; i < iks.Length; i++)
            {
                var distance = _limbs[iks[i].Slot].Chain.Distance;
                if (iks[i].Distance != distance)
                    chunk.Column<BoneIk>()[i].Distance = distance;
            }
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
