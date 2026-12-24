using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// The <see cref="Ragdoll"/>s of a world (ADR 0371). Around a fixed step: <see cref="Follow"/> has the bodies that are not simulated go to their bones,
/// <see cref="Join"/> joins those that are and says where they are drawn to, <see cref="Measure"/> says how far off they ended. In a frame,
/// <see cref="Pose"/> has the simulated bones go to their bodies.
/// </summary>
internal sealed class EntityRagdolls3D
{
    private static readonly ProfilerMarker StepMarker = new("Ragdolls", ProfilerCategory.Physics);
    private static readonly ProfilerMarker PoseMarker = new("Ragdoll poses");

    private readonly World _world;
    private readonly PhysicsSpace3D _space;
    private readonly JoltBackend3D _backend;
    private readonly Query _figureQuery;
    private readonly Query _partQuery;
    private readonly EntitySlots<Figure> _figures = new();
    private readonly EntitySlots<Part> _parts = new();
    private readonly List<Figure> _present = [];
    private readonly List<Entity> _orphans = [];
    private readonly Action<Figure> _releaseFigure;
    private readonly Action<Part> _releasePart;
    private readonly List<(Part Part, Vector3 Impulse, Vector3? Position)> _blows = []; // for the next step, when the bodies are free
    private bool _regroup;

    private sealed class Figure
    {
        public readonly RagdollPose Blend = new();
        public readonly List<Part> Parts = []; // those with a bone, parents first
        public Part?[] ByBone = [];
        public Entity Entity;
        public Ragdoll Settings;
        public SkeletonPose? Pose;
        public int BonesVersion;
        public uint Group;
        public Transform3D Place; // where the physics has it, in its cell
        public Vector3 Scale;
        public WorldCell Cell;
        public bool Moves; // some part is simulated
    }

    internal sealed class Part
    {
        internal object? Owner; // its Figure
        internal Entity Entity;
        internal RagdollBone Set;
        internal int Bone;
        internal Part? Above;
        internal bool Simulated;
        internal bool Held; // no longer simulated, which the next step makes true
        internal bool Placed; // its body stands at the bone already
        internal Transform3D Offset, Inverse;
        internal int Body; // its slot, from 1, once it has a body
        internal nint Joint, Drive, Hold;
        internal bool Driving;
        internal bool Joined; // looked at with the bodies as they are
        internal Quaternion Turn; // where its clip has it: relative to the part above
        internal Vector3 Target;  // and in the space
    }

    public EntityRagdolls3D(World world, PhysicsSpace3D space)
    {
        _world = world;
        _space = space;
        _backend = space.Backend;
        _figureQuery = world.Query<Ragdoll, Skeleton, LocalTransform>();
        _partQuery = world.QueryBuilder().With<RagdollBone>().With<Body3D>().With<Collider3D>().With<LocalTransform>().Without<Parent>().Build();
        _releaseFigure = figure =>
        {
            foreach (var part in figure.Parts)
            {
                Unjoin(part);
                Forget(part);
            }

            figure.Parts.Clear();
            figure.Pose = null;
            _regroup = true;
        };
        _releasePart = part =>
        {
            Unjoin(part);
            Forget(part);
            if (_world.IsAlive(part.Entity) && _world.Has<Body3D>(part.Entity))
                _world.Get<Body3D>(part.Entity).Group = 0; // a body like others again
            _regroup = true;
        };
        world.Ragdolls = this;
    }

    // ------------------------------------------------------------------------------------------------------------
    // Before the step
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>Meets the ragdolls as they are now, and writes the components of their bodies before these are given to the simulation.</summary>
    public void Follow()
    {
        if (_parts.InUse == 0 && _figures.InUse == 0 && _partQuery.IsEmpty)
            return;
        using var scope = StepMarker.Auto();
        _world.Skeletons.Prepare();
        MeetFigures();
        MeetParts();
        if (_regroup)
            Regroup();
        _regroup = false;
        PlaceParts();
    }

    private void MeetFigures()
    {
        _figures.Begin();
        _present.Clear();
        foreach (var chunk in _figureQuery)
        {
            var entities = chunk.Entities;
            var ragdolls = chunk.ReadColumn<Ragdoll>();
            for (var i = 0; i < ragdolls.Length; i++)
            {
                var slot = ragdolls[i].Slot;
                if (!_figures.Meet(slot, entities[i]))
                {
                    slot = _figures.Give(entities[i], static () => new Figure { Group = (uint)PhysicsSpace3D.NewExclusionGroup() });
                    chunk.Column<Ragdoll>()[i].Slot = slot;
                    _regroup = true;
                }

                var figure = _figures[slot];
                _present.Add(figure);
                figure.Entity = entities[i];
                figure.Settings = ragdolls[i];
                var pose = _world.Skeletons.Find(entities[i]);
                if (!ReferenceEquals(pose, figure.Pose) || (pose is not null && pose.BonesVersion != figure.BonesVersion))
                {
                    figure.Pose = pose;
                    figure.BonesVersion = pose?.BonesVersion ?? 0;
                    figure.Blend.Reset(pose?.BoneCount ?? 0);
                    _regroup = true;
                }

                EntityPlace.TryNext(_world, entities[i], out var place, out figure.Cell, drawn: false);
                figure.Place = place.ToTransform3D();
                figure.Place.Decompose(out _, out _, out figure.Scale);
            }
        }

        _figures.TakeBack(_releaseFigure);
    }

    private void MeetParts()
    {
        _parts.Begin();
        foreach (var chunk in _partQuery)
        {
            var entities = chunk.Entities;
            var bones = chunk.ReadColumn<RagdollBone>();
            for (var i = 0; i < bones.Length; i++)
            {
                ref readonly var set = ref bones[i];
                var slot = set.Slot;
                if (!_parts.Meet(slot, entities[i]))
                {
                    slot = _parts.Give(entities[i], static () => new Part());
                    chunk.Column<RagdollBone>()[i].Slot = slot;
                    var added = _parts[slot];
                    added.Entity = entities[i];
                    added.Set = default;
                }

                var part = _parts[slot];
                if (set.Skeleton != part.Set.Skeleton || set.Bone != part.Set.Bone)
                    _regroup = true;
                if (set.Offset != part.Set.Offset || set.Rotation != part.Set.Rotation)
                {
                    part.Offset = Transform3D.FromTrs(set.Offset, set.Rotation, Vector3.One);
                    part.Inverse = part.Offset.AffineInverse();
                    UnjoinAround(part);
                }

                if (set.Joint != part.Set.Joint || set.JointOffset != part.Set.JointOffset || set.JointRotation != part.Set.JointRotation || set.Swing != part.Set.Swing ||
                    set.Twist != part.Set.Twist || set.Lower != part.Set.Lower || set.Upper != part.Set.Upper)
                    Unjoin(part);
                part.Set = set;
            }
        }

        _parts.TakeBack(_releasePart);
    }

    // Which part is on which bone of which figure.
    private void Regroup()
    {
        foreach (var figure in _present)
        {
            figure.Parts.Clear();
            var bones = figure.Pose?.BoneCount ?? 0;
            if (figure.ByBone.Length != bones)
                figure.ByBone = new Part?[bones];
            Array.Clear(figure.ByBone);
        }

        foreach (var chunk in _partQuery)
        {
            foreach (ref readonly var set in chunk.ReadColumn<RagdollBone>())
            {
                var part = _parts[set.Slot];
                var figure = _world.TryGet<Ragdoll>(set.Skeleton, out var ragdoll) && _figures.IsOf(ragdoll.Slot, set.Skeleton) ? _figures[ragdoll.Slot] : null;
                var bone = figure?.Pose?.FindBone(set.Bone.Value) ?? -1;
                if (figure is null || bone < 0 || figure.ByBone[bone] is not null)
                {
                    if (part.Owner is not null)
                    {
                        UnjoinAround(part);
                        Forget(part);
                    }

                    if (!set.Skeleton.IsNull && !_world.IsAlive(set.Skeleton))
                        _orphans.Add(part.Entity);
                    else if (figure?.Pose is not null)
                        Log.Warning($"[Physics] {part.Entity}: the skeleton has no bone '{set.Bone}', or another body is on it.");
                    continue;
                }

                if (part.Owner != figure || part.Bone != bone)
                {
                    UnjoinAround(part);
                    Forget(part);
                }

                (part.Owner, part.Bone) = (figure, bone);
                figure.ByBone[bone] = part;
            }
        }

        foreach (var figure in _present)
        {
            foreach (var part in figure.ByBone)
            {
                if (part is null)
                    continue;
                Part? above = null;
                for (var bone = figure.Pose!.ParentOf(part.Bone); bone >= 0 && above is null; bone = figure.Pose.ParentOf(bone))
                    above = figure.ByBone[bone];
                if (part.Above != above)
                    Unjoin(part);
                part.Above = above;
                figure.Parts.Add(part);
            }
        }

        foreach (var entity in _orphans) // what they were the body of is gone
            _world.Despawn(entity);
        _orphans.Clear();
    }

    private void PlaceParts()
    {
        foreach (var figure in _present)
            figure.Moves = false;
        foreach (var chunk in _partQuery)
        {
            var bones = chunk.ReadColumn<RagdollBone>();
            var bodies = chunk.ReadColumn<Body3D>();
            var places = chunk.ReadColumn<LocalTransform>();
            var cells = chunk.Has<WorldCell>() ? chunk.ReadColumn<WorldCell>() : default;
            for (var i = 0; i < bones.Length; i++)
            {
                var part = _parts[bones[i].Slot];
                if (part.Owner is not Figure { Pose: { } pose } figure)
                    continue;
                var simulated = figure.Settings.Simulated || part.Set.Simulated;
                figure.Moves |= simulated;
                var mode = simulated ? BodyMode.Dynamic : BodyMode.Kinematic;
                if (bodies[i].Mode != mode || bodies[i].Group != figure.Group)
                {
                    ref var body = ref chunk.Column<Body3D>()[i];
                    body.Mode = mode;
                    body.Group = figure.Group;
                }

                if (part.Simulated != simulated)
                {
                    part.Simulated = simulated;
                    part.Held = false;
                    figure.Blend.Forget(part.Bone); // what stands there now is where the clips are taken over from
                    if (chunk.Has<BodyVelocity3D>())
                    {
                        // It goes on as the clips moved it, or stops.
                        var (linear, angular) = (Vector3.Zero, Vector3.Zero);
                        if (simulated && _backend.IsBodyOf(bodies[i].Slot - 1, part.Entity))
                            _backend.Read(bodies[i].Slot - 1, out _, out _, out linear, out angular);
                        ref var velocity = ref chunk.Column<BodyVelocity3D>()[i];
                        (velocity.Linear, velocity.Angular) = (linear, angular);
                    }

                    if (!simulated)
                        (chunk.Column<RagdollBone>()[i].DriveError, chunk.Column<RagdollBone>()[i].HoldError) = (0f, 0f);
                }

                if (simulated && part.Placed)
                    continue;
                part.Placed = true;
                (figure.Place * pose.GlobalOf(part.Bone) * part.Offset).Decompose(out var position, out var rotation, out var scale);
                position += figure.Cell.RelativeTo(cells.IsEmpty ? default : cells[i]);
                if (Vector3.DistanceSquared(scale, places[i].Scale) < 1e-8f)
                    scale = places[i].Scale; // or every rounding would be another shape
                if (position != places[i].Translation || rotation != places[i].Rotation || scale != places[i].Scale)
                    chunk.Column<LocalTransform>()[i] = new LocalTransform(position, rotation, scale);
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // With the bodies, before and after the step
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>Joins the simulated parts to those above them, and draws them towards their clips.</summary>
    public void Join()
    {
        foreach (var figure in _present)
        {
            if (!figure.Moves || figure.Pose is not { } pose)
                continue;
            foreach (var part in figure.Parts)
                FindBody(part);
            foreach (var part in figure.Parts)
            {
                if (part is { Joined: false, Body: > 0 } && (part.Simulated || part.Above is { Simulated: true }))
                    Join(figure, pose, part);
            }

            var animated = figure.Blend.Animated(pose);
            foreach (var part in figure.Parts)
            {
                if (part is { Simulated: true, Body: > 0 })
                    Draw(figure, animated, part);
            }
        }

        foreach (var (part, impulse, position) in _blows)
        {
            if (part is { Simulated: true, Body: > 0 })
                _backend.AddImpulse(part.Body - 1, impulse, position + _space.FromWorld);
        }

        _blows.Clear();
    }

    private void FindBody(Part part)
    {
        var slot = _world.TryGet<Body3D>(part.Entity, out var body) ? body.Slot - 1 : -1;
        if (slot < 0 || !_backend.IsBodyOf(slot, part.Entity) || _backend.BodyOf(slot) == MfJolt.NoBody)
            slot = -1;
        part.Body = slot + 1;
        if (slot >= 0)
            _space.Entities!.SetPart(slot, part);
    }

    private void Join(Figure figure, SkeletonPose pose, Part part)
    {
        if (part.Above is not { } above || part.Set.Joint == PhysicalBoneJointType.None)
        {
            part.Joined = true;
            return;
        }

        if (above.Body == 0)
            return;
        part.Joined = true;
        // Both at the rest of the skeleton, so that the limits do not depend on when it fell.
        AtRest(above, out var placeAbove, out var turnAbove, out _);
        AtRest(part, out var place, out var turn, out var scale);
        var anchor = place + Vector3.Transform(part.Set.JointOffset * scale, turn);
        var axes = turn * part.Set.JointRotation;
        var back = Quaternion.Conjugate(turnAbove);
        var joint = new JoltJointDesc
        {
            Body1 = _backend.BodyOf(above.Body - 1),
            Body2 = _backend.BodyOf(part.Body - 1),
            Frame1 = new JoltPlace(Vector3.Transform(anchor - placeAbove, back), Quaternion.Normalize(back * axes)),
            Frame2 = new JoltPlace(part.Set.JointOffset * scale, Quaternion.Normalize(part.Set.JointRotation)),
        };
        switch (part.Set.Joint)
        {
            case PhysicalBoneJointType.Pin:
                joint.Linear.Lock();
                break;
            case PhysicalBoneJointType.ConeTwist:
                joint.MakeCone(part.Set.Swing, part.Set.Twist);
                break;
            case PhysicalBoneJointType.Hinge:
                joint.MakeHinge();
                joint.Angular[0].Limit(part.Set.Lower, part.Set.Upper);
                break;
            default:
                joint.MakeSlider();
                joint.Linear[0].Limit(part.Set.Lower, part.Set.Upper);
                break;
        }

        try
        {
            part.Joint = _backend.AddJoint(joint);
        }
        catch (ArgumentException e)
        {
            Log.Error($"[Physics] {part.Entity} is not joined to the bone above '{part.Set.Bone}': {e.Message}");
        }

        void AtRest(Part of, out Vector3 position, out Quaternion rotation, out Vector3 scale)
        {
            (Transform3D.FromTrs(Vector3.Zero, Quaternion.Identity, figure.Scale) * pose.GlobalRestOf(of.Bone) * of.Offset).Decompose(out position, out rotation, out scale);
            rotation = Quaternion.Normalize(rotation);
        }
    }

    // A strength of 0 turns a pull off; where it would go is still known, for the errors.
    private void Draw(Figure figure, ReadOnlySpan<Transform3D> animated, Part part)
    {
        InSpace(part, animated, out part.Target, out var turn);
        ref readonly var settings = ref figure.Settings;
        var drive = Math.Clamp(settings.DriveStrength, 0f, 1f) * Math.Clamp(part.Set.DriveStrength, 0f, 1f);
        var hold = Math.Clamp(settings.HoldStrength, 0f, 1f) * Math.Clamp(part.Set.HoldStrength, 0f, 1f);
        var body = _backend.BodyOf(part.Body - 1);
        if (part.Above is { Body: > 0 } above)
        {
            InSpace(above, animated, out _, out var turnAbove);
            part.Turn = Quaternion.Normalize(Quaternion.Conjugate(turnAbove) * turn);
            if (drive > 0f || part.Drive != 0)
            {
                if (part.Drive == 0)
                    part.Drive = _backend.AddPull(_backend.BodyOf(above.Body - 1), body);
                JoltBackend3D.SetPull(part.Drive, new JointPull3D
                {
                    TargetRotation = part.Turn,
                    AngularFrequency = settings.DriveFrequency * drive,
                    AngularDampingRatio = settings.DriveDamping,
                    MaxTorque = settings.DriveMaxTorque * drive,
                });
            }
        }
        else
        {
            part.Turn = Quaternion.Identity;
            drive = 0f;
        }

        if (hold > 0f || part.Hold != 0)
        {
            if (part.Hold == 0)
                part.Hold = _backend.AddPull(MfJolt.NoBody, body);
            JoltBackend3D.SetPull(part.Hold, new JointPull3D
            {
                TargetRotation = turn,
                TargetPosition = part.Target,
                AngularFrequency = settings.HoldFrequency * hold,
                AngularDampingRatio = settings.HoldDamping,
                MaxTorque = settings.HoldMaxTorque * hold,
                LinearFrequency = settings.HoldFrequency * hold,
                LinearDampingRatio = settings.HoldDamping,
                MaxForce = settings.HoldMaxForce * hold,
            });
        }

        // What follows a clip does not fall asleep in a still one, and what is let go falls even if it had been still for long.
        var driving = drive > 0f || hold > 0f;
        if (driving || part.Driving)
            _backend.Wake(part.Body - 1);
        part.Driving = driving;

        void InSpace(Part of, ReadOnlySpan<Transform3D> animated, out Vector3 position, out Quaternion rotation)
        {
            (figure.Place * animated[of.Bone] * of.Offset).Decompose(out position, out rotation, out _);
            position += figure.Cell.RelativeTo(_space.Origin);
            rotation = Quaternion.Normalize(rotation);
        }
    }

    /// <summary>Says in the components how far the simulated bones are from their clips.</summary>
    public void Measure()
    {
        foreach (var figure in _present)
        {
            if (!figure.Moves)
                continue;
            foreach (var part in figure.Parts)
            {
                if (!part.Simulated || part.Body == 0)
                    continue;
                _backend.Read(part.Body - 1, out var position, out var rotation, out _, out _);
                var off = 0f;
                if (part.Above is { Body: > 0 } above)
                {
                    _backend.Read(above.Body - 1, out _, out var turnAbove, out _, out _);
                    off = JointMath.AngleBetween(rotation, turnAbove * part.Turn);
                }

                var away = Vector3.Distance(position, part.Target);
                ref readonly var bone = ref _world.Read<RagdollBone>(part.Entity);
                if (bone.DriveError == off && bone.HoldError == away)
                    continue; // asleep
                ref var written = ref _world.Get<RagdollBone>(part.Entity);
                (written.DriveError, written.HoldError) = (off, away);
            }
        }
    }

    /// <summary>The body of a part is about to go: what holds on to it goes first.</summary>
    public void OnBodyRemoved(Part part, int slot)
    {
        if (part.Body != slot + 1)
            return; // it is another entity's by now
        UnjoinAround(part);
        part.Body = 0;
    }

    private void UnjoinAround(Part part)
    {
        Unjoin(part);
        if (part.Owner is not Figure figure)
            return;
        foreach (var other in figure.Parts)
        {
            if (other.Above == part)
                Unjoin(other);
        }
    }

    private void Unjoin(Part part)
    {
        Remove(ref part.Joint);
        Remove(ref part.Drive);
        Remove(ref part.Hold);
        part.Joined = false;

        void Remove(ref nint joint)
        {
            if (joint != 0)
                _backend.RemoveJoint(joint);
            joint = 0;
        }
    }

    private static void Forget(Part part)
    {
        (part.Owner, part.Above) = (null, null);
        part.Simulated = part.Held = part.Placed = part.Driving = false;
    }

    // ------------------------------------------------------------------------------------------------------------
    // In a frame
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>Writes the poses of the skeletons whose bones are simulated, from their bodies between the last two steps.</summary>
    public void Pose()
    {
        using var scope = PoseMarker.Auto();
        foreach (var figure in _present)
            Pose(figure);
    }

    private void Pose(Figure figure)
    {
        if (!figure.Moves || figure.Pose is not { } pose || pose.BonesVersion != figure.BonesVersion || !ReferenceEquals(_world.Skeletons.Find(figure.Entity), pose) ||
            !EntityPlace.TryNext(_world, figure.Entity, out var place, out var cell))
            return;
        var toSkeleton = place.ToTransform3D().AffineInverse();
        var any = false;
        foreach (var part in figure.Parts)
        {
            if (!part.Simulated || part.Held || part.Body == 0 || !EntityPlace.TryNext(_world, part.Entity, out var at, out var bodyCell))
                continue;
            any = true;
            var body = at.ToTransform3D();
            body.Origin += bodyCell.RelativeTo(cell);
            figure.Blend.Place(part.Bone, toSkeleton * body * part.Inverse);
        }

        if (!any)
            return;
        figure.Blend.Write(pose, Math.Clamp(figure.Settings.Influence, 0f, 1f));
        pose.Changed();
    }

    // ------------------------------------------------------------------------------------------------------------
    // For a walker
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>The bodies of a skeleton for its <see cref="Walker"/>: <paramref name="known"/> while they are the same, null without any, or before the first step.</summary>
    public WalkerRagdoll? For(Entity skeleton, HumanoidRig rig, WalkerRagdoll? known)
    {
        if (!_world.TryGet<Ragdoll>(skeleton, out var ragdoll) || !_figures.IsOf(ragdoll.Slot, skeleton) || _figures[ragdoll.Slot] is not { Pose: { } pose, Parts.Count: > 0 } figure)
            return null;
        return known is Fall fall && fall.IsOf(figure) ? known : new Fall(this, figure, WalkerCore.UpperBodyOf(rig, pose));
    }

    // What the walker decides is written into the components, and counts from the next step on.
    private sealed class Fall(EntityRagdolls3D owner, Figure figure, bool[] upper) : WalkerRagdoll
    {
        private readonly Entity _entity = figure.Entity;
        private readonly SkeletonPose? _pose = figure.Pose;

        private bool IsThere => IsOf(figure) && owner._world.Has<Ragdoll>(_entity);

        public bool IsOf(Figure other) => ReferenceEquals(other, figure) && figure.Entity == _entity && ReferenceEquals(figure.Pose, _pose) && _pose is not null;

        public override int Count => IsThere ? figure.Parts.Count : 0;

        public override bool HasUpperBody
        {
            get
            {
                for (var body = Count - 1; body >= 0; body--)
                {
                    if (upper[figure.Parts[body].Bone])
                        return true;
                }

                return false;
            }
        }

        public override float DriveStrength
        {
            get => IsThere ? owner._world.Read<Ragdoll>(_entity).DriveStrength : 0f;
            set
            {
                if (IsThere && owner._world.Read<Ragdoll>(_entity).DriveStrength != value)
                    owner._world.Get<Ragdoll>(_entity).DriveStrength = value;
            }
        }

        public override float HoldStrength
        {
            get => IsThere ? owner._world.Read<Ragdoll>(_entity).HoldStrength : 0f;
            set
            {
                if (IsThere && owner._world.Read<Ragdoll>(_entity).HoldStrength != value)
                    owner._world.Get<Ragdoll>(_entity).HoldStrength = value;
            }
        }

        public override void Simulate(bool upperBodyOnly)
        {
            if (!IsThere)
                return;
            if (!upperBodyOnly)
                owner._world.Get<Ragdoll>(_entity).Simulated = true;
            foreach (var part in figure.Parts)
            {
                if (upperBodyOnly && !upper[part.Bone])
                    continue;
                part.Held = false;
                if (upperBodyOnly && owner._world.Has<RagdollBone>(part.Entity))
                    owner._world.Get<RagdollBone>(part.Entity).Simulated = true;
            }
        }

        public override void Stop()
        {
            if (!IsThere)
                return;
            owner._world.Get<Ragdoll>(_entity).Simulated = false;
            foreach (var part in figure.Parts)
            {
                part.Held = true;
                if (owner._world.TryGet<RagdollBone>(part.Entity, out var bone) && bone.Simulated)
                    owner._world.Get<RagdollBone>(part.Entity).Simulated = false;
            }
        }

        public override bool IsSimulated(int body) => owner._world.Read<Ragdoll>(_entity).Simulated ||
                                                      (owner._world.TryGet<RagdollBone>(figure.Parts[body].Entity, out var bone) && bone.Simulated);

        public override float MassOf(int body) => owner._world.TryGet<Body3D>(figure.Parts[body].Entity, out var set) ? set.Mass : 0f;

        public override Transform3D PlaceOf(int body) =>
            EntityPlace.TryPlace(owner._world, figure.Parts[body].Entity, owner._space.World3D.OriginCell, out var place) ? place : Transform3D.Identity;

        public override Vector3 VelocityOf(int body)
        {
            if (figure.Parts[body].Body is not (> 0 and var slot))
                return Vector3.Zero;
            owner._backend.Read(slot - 1, out _, out _, out var linear, out _);
            return linear;
        }

        public override void AddVelocity(int body, Vector3 change) => owner._blows.Add((figure.Parts[body], change * MassOf(body), null));

        public override void ApplyImpulse(int body, Vector3 impulse, Vector3 position) => owner._blows.Add((figure.Parts[body], impulse, position));

        public override void Show() => owner.Pose(figure);
    }
}
