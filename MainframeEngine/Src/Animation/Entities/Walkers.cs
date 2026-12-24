using System.Numerics;
using System.Runtime.CompilerServices;

namespace MainframeEngine.Ecs;

/// <summary>
/// The <see cref="Walker"/>s of a world (docs/animation/entities.md#walking). A system takes it as <c>ResMut&lt;Walkers&gt;</c> to shove or hurt one, and as
/// <c>Res&lt;Walkers&gt;</c> to ask where its feet are; it is in every world of a scene tree. A walker has steered or walked once before it answers.
/// </summary>
public sealed class Walkers : IJobChunk
{
    private const int DrivesPerChunk = 8; // a few rays each

    private static readonly ProfilerMarker s_marker = new("Walkers");
    private static readonly WalkerSettings s_defaults = new();

    private readonly World _world;
    private readonly Query _walkers;
    private readonly Query _joints;
    private readonly Dictionary<Entity, List<(Entity Entity, HumanoidBone Bone)>> _jointsOf = [];
    private int _jointCount;
    private int _jointsVersion;
    private uint _lastJoints;
    private readonly EntitySlots<Walking> _slots = new();
    private readonly WalkerBatch _batch = new();
    private readonly ConditionalWeakTable<Rig, StrongBox<(int Version, HumanoidMap Map)>> _maps = [];
    private SceneTree? _tree;
    private Walking[] _driven = new Walking[16];
    private int _drivenCount;
    private readonly List<Walking> _reacting = []; // they move bodies: not for a worker
    private float _delta;
    private ulong _step;
    private WorldCell _origin;
    private PhysicsDirectSpaceState3D? _space;
    private bool _hasCamera;
    private Vector3 _eye;
    private Frustum _frustum;

    internal Walkers(World world)
    {
        _world = world;
        _walkers = world.Query<Walker, LocalTransform>();
        _joints = world.Query<WalkerJoint, LocalTransform>();
        world.AdvanceChangeTick();
    }

    /// <summary>Entities that walk, for tests.</summary>
    internal int Count => _slots.InUse;

    /// <summary>For tests: works on these workers in place of <see cref="Jobs.Shared"/>.</summary>
    internal JobScheduler? Scheduler { get; set; }

    /// <summary>
    /// A hit or a shove. What of it is horizontal pushes the character, whose feet step after it until they have caught it; above the hips it bends the upper body,
    /// and on a leg it hurts that. With a <see cref="Ragdoll"/> on its skeleton, a big one knocks it down.
    /// </summary>
    /// <param name="entity">The entity with the <see cref="Walker"/>, or with a <see cref="RagdollBone"/> of its skeleton: whatever a ray hit.</param>
    /// <param name="impulse">In N·s.</param>
    /// <param name="position">Where it hits, in the coordinates of the nodes.</param>
    /// <returns>False when it does not walk, or not yet.</returns>
    public bool ApplyImpulse(Entity entity, Vector3 impulse, Vector3 position)
    {
        if ((Find(entity) ?? OfBone(entity)) is not { } walking)
            return false;
        walking.Place(_world, OriginOf(_tree!), drawn: false);
        walking.Core!.ApplyImpulse(impulse, position);
        return true;
    }

    /// <summary>The injury from which a leg makes an entity limp (<see cref="Injure"/>).</summary>
    public const float LimpInjury = WalkerCore.LimpInjury;

    /// <summary>Hurts a leg, or heals it. From <see cref="LimpInjury"/> on the entity limps.</summary>
    /// <param name="entity">The entity with the <see cref="Walker"/>.</param>
    /// <param name="foot">Which leg.</param>
    /// <param name="amount">Added to what it has, which stays from 0 to 1. Negative heals.</param>
    /// <returns>False when it does not walk, or not yet.</returns>
    public bool Injure(Entity entity, Foot foot, float amount)
    {
        if (Find(entity) is not { } walking)
            return false;
        walking.Core!.Injure(foot, amount);
        return true;
    }

    /// <summary>How hurt a leg is, from 0 to 1.</summary>
    /// <param name="entity">The entity with the <see cref="Walker"/>.</param>
    /// <param name="foot">Which leg.</param>
    public float InjuryOf(Entity entity, Foot foot) => Find(entity)?.Core!.GetInjury(foot) ?? 0f;

    /// <summary>Where a foot is, in the coordinates of the nodes: on the ground, or in its swing.</summary>
    /// <param name="entity">The entity with the <see cref="Walker"/>.</param>
    /// <param name="foot">Which.</param>
    /// <param name="position">Where.</param>
    /// <param name="planted">It is on the ground.</param>
    /// <returns>False when it does not walk, or not yet.</returns>
    public bool TryGetFoot(Entity entity, Foot foot, out Vector3 position, out bool planted)
    {
        (position, planted) = (default, false);
        if (Find(entity) is not { } walking)
            return false;
        (position, planted) = (walking.Core!.PlantedPosition(foot), walking.Core.IsFootPlanted(foot));
        return true;
    }

    /// <summary>The skeleton of a walker as a humanoid, to read its pose or to hang something on a joint; null when it does not walk, or not yet.</summary>
    /// <param name="entity">The entity with the <see cref="Walker"/>.</param>
    public HumanoidRig? RigOf(Entity entity) => Find(entity)?.Core!.Rig;

    /// <summary>The frame of its <see cref="WalkerSettings.Database"/> that a walker plays, or -1 while it walks without.</summary>
    /// <param name="entity">The entity with the <see cref="Walker"/>.</param>
    public int MatchedFrameOf(Entity entity) => Find(entity) is { Core: { IsMatching: true } core } ? core.MatchedFrame : -1;

    internal WalkerCore? CoreOf(Entity entity) => Find(entity)?.Core;

    private Walking? Find(Entity entity) =>
        _world.TryGet<Walker>(entity, out var walker) && _slots.IsOf(walker.Slot, entity) && _slots[walker.Slot] is { Core.Rig: not null } walking ? walking : null;

    // Who a body of a ragdoll belongs to. Rare, so it looks through all.
    private Walking? OfBone(Entity entity)
    {
        if (!_world.TryGet<RagdollBone>(entity, out var bone))
            return null;
        foreach (var chunk in _walkers)
        {
            var walkers = chunk.ReadColumn<Walker>();
            for (var i = 0; i < walkers.Length; i++)
            {
                if (walkers[i].Skeleton == bone.Skeleton || (walkers[i].Skeleton.IsNull && chunk.Entities[i] == bone.Skeleton))
                    return Find(chunk.Entities[i]);
            }
        }

        return null;
    }

    private static WorldCell OriginOf(SceneTree tree) => tree.Root.World3D.OriginCell;

    // ── The fixed step ─────────────────────────────────────────────────────

    /// <summary>Steers the characters, before the physics moves them.</summary>
    internal void Drive(SceneTree tree, float delta, JobScheduler? jobs = null)
    {
        if (!Meet(tree))
            return;
        using var scope = s_marker.Auto();
        _delta = delta;
        _drivenCount = 0;
        _space = tree.Root.World3D.DirectSpaceState;
        foreach (var chunk in _walkers)
        {
            if (!chunk.Has<Character3D>() || !chunk.Has<BodyVelocity3D>() || !chunk.Has<Body3D>() || chunk.Has<Parent>())
                continue;
            var walkers = chunk.ReadColumn<Walker>();
            var velocities = chunk.ReadColumn<BodyVelocity3D>();
            for (var i = 0; i < walkers.Length; i++)
            {
                var walking = _slots[walkers[i].Slot];
                walking.CanDrive = false;
                if (walking.Core is not { Rig: not null } || !walkers[i].Enabled || !walkers[i].Steers || !walking.Place(_world, _origin, drawn: false))
                    continue;
                Set(walking, walkers[i], hasCharacter: true, drives: true);
                walking.CanDrive = true;
                walking.Velocity = velocities[i].Linear;
                walking.Turned = 0f;
                walking.IsPlaced = false;
                if (walking.Core.NeedsMainThread)
                {
                    _reacting.Add(walking);
                    continue;
                }

                if (_drivenCount == _driven.Length)
                    Array.Resize(ref _driven, _drivenCount * 2);
                _driven[_drivenCount++] = walking;
            }
        }

        if (_drivenCount + _reacting.Count == 0)
            return;
        tree.Root.World3D.PhysicsSpace?.FlushForQuery();
        foreach (var walking in _reacting)
            walking.Core!.Drive(delta);
        _reacting.Clear();
        var chunks = (_drivenCount + DrivesPerChunk - 1) / DrivesPerChunk;
        if (chunks > 1)
            (jobs ?? Scheduler ?? Jobs.Shared).Schedule(chunks, this, default, s_marker).Complete();
        else if (chunks == 1)
            ((IJobChunk)this).Execute(0, 0);
        Array.Clear(_driven, 0, _drivenCount);

        foreach (var chunk in _walkers)
        {
            if (!chunk.Has<Character3D>() || !chunk.Has<BodyVelocity3D>() || !chunk.Has<Body3D>() || chunk.Has<Parent>())
                continue;
            var walkers = chunk.ReadColumn<Walker>();
            for (var i = 0; i < walkers.Length; i++)
            {
                var walking = _slots[walkers[i].Slot];
                if (!walking.CanDrive)
                    continue;
                chunk.Column<BodyVelocity3D>()[i].Linear = walking.Velocity;
                if (chunk.ReadColumn<Character3D>()[i].MaxStepHeight != walking.StepHeight)
                    chunk.Column<Character3D>()[i].MaxStepHeight = walking.StepHeight;
                if (walking.IsPlaced)
                    chunk.Column<LocalTransform>()[i].Translation = walking.PlacedAt;
                if (walking.Turned != 0f)
                {
                    ref var place = ref chunk.Column<LocalTransform>()[i];
                    place.Rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(Vector3.UnitY, walking.Turned) * place.Rotation);
                }

                if (walking.HasArrived)
                    chunk.Column<Walker>()[i].GoesToTarget = false;
            }
        }

        Tell();
    }

    void IJobChunk.Execute(int chunk, int thread)
    {
        var end = Math.Min(_drivenCount, (chunk + 1) * DrivesPerChunk);
        for (var i = chunk * DrivesPerChunk; i < end; i++)
            _driven[i].Core!.Drive(_delta);
    }

    // ── The frame ──────────────────────────────────────────────────────────

    /// <summary>Steps the feet and writes the poses, after the clips and before the transforms are worked out.</summary>
    internal void Process(SceneTree tree, float delta, JobScheduler? jobs = null)
    {
        if (!Meet(tree))
            return;
        using var scope = s_marker.Auto();
        _step++;
        _space = tree.Root.World3D.DirectSpaceState;
        var camera = tree.Root.ViewCamera;
        _hasCamera = camera is not null;
        if (camera is not null)
            (_eye, _frustum) = (camera.Eye, camera.ViewFrustum());
        try
        {
            foreach (var chunk in _walkers)
            {
                var hasCharacter = chunk.Has<Character3D>() && chunk.Has<BodyVelocity3D>() && chunk.Has<Body3D>() && !chunk.Has<Parent>();
                foreach (ref readonly var walker in chunk.ReadColumn<Walker>())
                {
                    var walking = _slots[walker.Slot];
                    if (walking.Core is not { Rig: not null } core || !walking.Place(_world, _origin, drawn: true) || walking.Parts?.Read(_world) == false)
                        continue;
                    Set(walking, walker, hasCharacter);
                    if (core.Prepare(delta))
                        _batch.Add(core);
                }
            }

            tree.Root.World3D.PhysicsSpace?.FlushForQuery();
            _batch.Run(_step, jobs ?? Scheduler);
        }
        finally
        {
            _batch.Clear();
        }

        foreach (var chunk in _walkers)
        {
            foreach (ref readonly var walker in chunk.ReadColumn<Walker>())
            {
                if (_slots[walker.Slot] is { Core.Rig: not null, Parts: { } parts })
                    parts.Write(_world);
            }
        }

        foreach (var chunk in _walkers)
        {
            var walkers = chunk.Column<Walker>();
            for (var i = 0; i < walkers.Length; i++)
            {
                ref var walker = ref walkers[i];
                var walking = _slots[walker.Slot];
                if (walking.Core is not { } core)
                    continue;
                (walker.IsDown, walker.IsGettingUp, walker.IsReacting) = (core.IsDown, core.IsGettingUp, core.IsReacting);
                (walker.CurrentSpeed, walker.Phase, walker.IsMoving, walker.IsStaggering, walker.Detail) =
                    (core.CurrentSpeed, core.Phase, core.IsMoving, core.IsStaggering, core.Detail);
                Answer(walking, ref walker);
            }
        }

        Tell();
    }

    // A walker for each entity, whose skeleton may be another than before. False when nobody walks.
    private bool Meet(SceneTree tree)
    {
        if (_slots.InUse == 0 && _walkers.IsEmpty)
            return false;
        (_tree, _origin) = (tree, OriginOf(tree));
        FindJoints();
        _world.Skeletons.Prepare(); // new ones get no pose while a query is gone through
        _slots.Begin();
        foreach (var chunk in _walkers)
        {
            var entities = chunk.Entities;
            var walkers = chunk.ReadColumn<Walker>();
            for (var i = 0; i < walkers.Length; i++)
            {
                var slot = walkers[i].Slot;
                if (!_slots.Meet(slot, entities[i]))
                {
                    slot = _slots.Give(entities[i], () => new Walking(this));
                    _slots[slot].Forget(); // the entity before
                    chunk.Column<Walker>()[i].Slot = slot;
                }

                var walking = _slots[slot];
                Bind(walking, entities[i], walkers[i]);
                if (walking is { Core.Rig: { } rig, Parts: null })
                {
                    var ragdoll = walkers[i].UsesRagdoll ? _world.Ragdolls?.For(walking.Skeleton, rig, walking.Ragdoll) : null;
                    if (!ReferenceEquals(ragdoll, walking.Ragdoll))
                        walking.Core.SetRagdoll(walking.Ragdoll = ragdoll);
                }
            }
        }

        _slots.TakeBack(static walking => walking.Forget());
        return _slots.InUse > 0;
    }

    private void FindJoints()
    {
        var count = 0;
        var changed = false;
        foreach (var chunk in _joints)
        {
            count += chunk.Count;
            changed |= chunk.HasChanged<WalkerJoint>(_lastJoints);
        }

        _lastJoints = _world.ChangeTick;
        _world.AdvanceChangeTick();
        if (!changed && count == _jointCount)
            return;
        _jointCount = count;
        _jointsVersion++;
        _jointsOf.Clear();
        foreach (var chunk in _joints)
        {
            var joints = chunk.ReadColumn<WalkerJoint>();
            for (var i = 0; i < joints.Length; i++)
            {
                if (!_jointsOf.TryGetValue(joints[i].Walker, out var list))
                    _jointsOf.Add(joints[i].Walker, list = []);
                list.Add((chunk.Entities[i], joints[i].Bone));
            }
        }
    }

    private void Bind(Walking walking, Entity entity, in Walker walker)
    {
        var skeleton = walker.Skeleton.IsNull ? entity : walker.Skeleton;
        var pose = _world.Skeletons.Find(skeleton);
        if (pose is null && _jointsOf.TryGetValue(entity, out var joints))
        {
            if (walking.JointsVersion == _jointsVersion || walking.Parts?.IsOf(joints) == true)
            {
                walking.JointsVersion = _jointsVersion;
                return;
            }

            Begin(walking, entity, skeleton);
            walking.JointsVersion = _jointsVersion;
            walking.Parts = EntityJoints.Of(_world, skeleton, joints, (walker.Settings.Value ?? s_defaults).LegEnd, out var problem);
            if (walking.Parts is not { } parts)
                Log.Warning($"[Walker] {entity} does not walk: {problem}.");
            else if (walking.Place(_world, _origin, drawn: false))
                Start(walking, walker, parts.Pose, parts.Map, parts.Count);
            return;
        }

        if (ReferenceEquals(pose, walking.Joints?.Pose) && (pose is null || pose.BonesVersion == walking.BonesVersion))
            return;
        Begin(walking, entity, skeleton);
        if (pose is null || !walking.Place(_world, _origin, drawn: false))
            return;
        var map = walker.Settings.Value?.Map ?? MapOf(_world.Read<Skeleton>(skeleton).Rig.Value!, pose);
        walking.BonesVersion = pose.BonesVersion;
        if (WalkerCore.Missing(map, feet: true) is not { } missing)
        {
            Start(walking, walker, pose, map);
            return;
        }

        walking.Joints = new PoseJoints(pose, 1f); // so that it is told once
        Log.Warning($"[Walker] {entity} does not walk: its skeleton has no {missing}.");
    }

    private static void Begin(Walking walking, Entity entity, Entity skeleton)
    {
        walking.Forget();
        (walking.Entity, walking.Skeleton) = (entity, skeleton);
    }

    private static void Start(Walking walking, in Walker walker, SkeletonPose pose, HumanoidMap map, int joints = -1)
    {
        var scale = walking.Space.Basis.X.Length();
        walking.Joints = new PoseJoints(pose, scale > 1e-6f && float.IsFinite(scale) ? scale : 1f, joints);
        walking.Joints.Place(walking.Space);
        walking.Core = new WalkerCore(walking);
        Set(walking, walker, hasCharacter: false);
        walking.Core.Start(new HumanoidRig(walking.Joints, map));
    }

    // Finding out which bone is which takes a while, and a crowd has the same skeleton.
    private HumanoidMap MapOf(Rig rig, SkeletonPose pose)
    {
        if (_maps.TryGetValue(rig, out var known) && known.Value.Version == rig.Version)
            return known.Value.Map;
        var map = HumanoidMap.Detect(pose, null, out _);
        _maps.AddOrUpdate(rig, new StrongBox<(int, HumanoidMap)>((rig.Version, map)));
        return map;
    }

    // What the component and the settings ask for.
    private static void Set(Walking walking, in Walker walker, bool hasCharacter, bool drives = false)
    {
        var core = walking.Core!;
        var settings = walker.Settings.Value ?? s_defaults;
        walking.Character = hasCharacter;
        core.Styles = settings.Styles;
        core.AutoGait = settings.AutoGait;
        core.BlendTime = settings.BlendTime;
        core.FullDetailDistance = settings.FullDetailDistance;
        core.ReducedDetailDistance = settings.ReducedDetailDistance;
        core.FarDetailDistance = settings.FarDetailDistance;
        if (!ReferenceEquals(core.Database, settings.Database))
            core.Database = settings.Database;
        core.MatchingStyle = settings.MatchingStyle;
        core.SearchInterval = settings.SearchInterval;
        core.SwitchMargin = settings.SwitchMargin;
        core.MatchLegs = settings.MatchLegs;
        core.MatchLegsStrength = settings.MatchLegsStrength;

        core.Enabled = walker.Enabled;
        core.DriveBody = walker.Steers;
        core.Weight = Math.Clamp(walker.Weight, 0f, 1f);
        if (core.WriteMask != walker.Parts)
            core.WriteMask = walker.Parts;
        core.Mass = MathF.Max(walker.Mass, 1f);
        core.ReactionTime = walker.ReactionTime;
        core.LookAtWeight = 1f;
        core.LookAt(walker.LookWeight > 0f ? walker.LooksAt : null);
        if (walker.LookWeight > 0f)
            core.LookAtWeight = MathF.Min(walker.LookWeight, 1f);

        // An injury changes these two as well: only what a system wrote counts.
        if (walking.HurtLeg != walker.HurtLeg)
            core.HurtLeg = walking.HurtLeg = walker.HurtLeg;
        if (walking.Style != walker.Style)
        {
            walking.Style = walker.Style;
            core.Request(walker.Style.Value);
        }

        core.SetSpeed(walker.Speed);
        if (walker.GoesToTarget)
        {
            core.MoveTo(walker.Target, walker.StopDistance);
            return;
        }

        core.SetDirection(walker.Direction);
        if (drives && walker.Direction == Vector3.Zero)
            core.Face(walker.Facing); // from where the body faces, not from where it is drawn on the way there
    }

    private static void Answer(Walking walking, ref Walker walker)
    {
        var core = walking.Core!;
        if (core.HurtLeg != walker.HurtLeg)
            walker.HurtLeg = walking.HurtLeg = core.HurtLeg;
        if (core.Style != walker.Style.Value)
            walker.Style = walking.Style = core.Style;
    }

    // In the order of the entities, whatever thread it happened on.
    private void Tell()
    {
        foreach (var chunk in _walkers)
        {
            foreach (ref readonly var walker in chunk.ReadColumn<Walker>())
                _slots[walker.Slot].Tell(_world);
        }
    }

    /// <summary>One entity's walker and what it finds in the world.</summary>
    private sealed class Walking(Walkers walkers) : WalkerHost
    {
        private Vector3 _position;
        private Vector3 _cell; // where its cell is from the origin
        private bool _fell;
        private bool _gotUp;
        private readonly bool[] _planted = new bool[2];
        private readonly Vector3[] _plantedAt = new Vector3[2];
        private readonly Vector3[] _plantedOn = new Vector3[2];
        private string? _gait;
        private bool _stopped;
        private bool _blocked;

        public WalkerCore? Core;
        public PoseJoints? Joints;
        public EntityJoints? Parts; // of a robot
        public WalkerRagdoll? Ragdoll;
        public int JointsVersion;
        public int BonesVersion;
        public Entity Entity;
        public Entity Skeleton;
        public StringName Style;
        public Foot HurtLeg = Foot.Right;
        public Transform3D Space;
        public bool Character;

        // A fixed step.
        public bool CanDrive;
        public float Turned;
        public bool IsPlaced;
        public Vector3 PlacedAt; // in its cell
        public float StepHeight;
        public bool HasArrived;

        public void Forget()
        {
            (Core, Joints, BonesVersion, Parts, JointsVersion, Ragdoll) = (null, null, 0, null, 0, null);
            _fell = _gotUp = false;
            (Entity, Skeleton, Style, HurtLeg) = (default, default, default, Foot.Right);
            (_gait, _stopped, _blocked, HasArrived) = (null, false, false, false);
            (_planted[0], _planted[1]) = (false, false);
        }

        /// <summary>Finds where the entity and its skeleton are; false without a place.</summary>
        public bool Place(World world, WorldCell origin, bool drawn)
        {
            if (!EntityPlace.TryNext(world, Entity, out var body, out var cell, drawn))
                return false;
            _cell = cell.RelativeTo(origin);
            _position = body.Translation + _cell;
            if (Skeleton != Entity && !EntityPlace.TryNext(world, Skeleton, out body, out cell, drawn))
                return false;
            Space = body.ToTransform3D();
            Space.Origin += cell.RelativeTo(origin);
            Joints?.Place(Space);
            return true;
        }

        public void Tell(World world)
        {
            if (_gait is { } gait)
                world.SendEvent(new GaitChanged(Entity, gait));
            for (var s = 0; s < 2; s++)
            {
                if (_planted[s])
                    world.SendEvent(new FootPlanted(Entity, (Foot)s, _plantedAt[s], _plantedOn[s]));
                _planted[s] = false;
            }

            if (_stopped)
                world.SendEvent(new WalkerStopped(Entity));
            if (HasArrived)
                world.SendEvent(new WalkerArrived(Entity));
            if (_blocked)
                world.SendEvent(new WalkerBlocked(Entity));
            if (_fell)
                world.SendEvent(new WalkerFell(Entity));
            if (_gotUp)
                world.SendEvent(new WalkerGotUp(Entity, Core!.GotUpFromFaceDown));
            _fell = _gotUp = false;
            (_gait, _stopped, _blocked, HasArrived) = (null, false, false, false);
        }

        public override string Label => $"Walker of {Entity}";

        public override ulong Frame => walkers._step;

        public override Vector3 Position => _position;

        public override bool HasCharacter => Character;

        public override Vector3 Velocity { get; set; }

        public override float MaxStepHeight
        {
            set => StepHeight = value;
        }

        public override void Turn(float yaw) => Turned += yaw;

        public override void Place(Vector3 position, float yaw)
        {
            (IsPlaced, PlacedAt) = (true, position - _cell);
            Turned += yaw;
        }

        public override bool RayCast(Vector3 from, Vector3 to, out RayHit3D hit)
        {
            hit = default;
            var mask = walkers._world.TryGet<Body3D>(Entity, out var body) ? body.Mask : CollisionLayers.All;
            return walkers._space is { } space && space.RayCast(from, to, Entity, out hit, mask);
        }

        public override bool Camera(out Vector3 eye, out Frustum frustum)
        {
            (eye, frustum) = (walkers._eye, walkers._frustum);
            return walkers._hasCamera;
        }

        public override void FootPlanted(Foot foot, Vector3 position, Vector3 normal) =>
            (_planted[(int)foot], _plantedAt[(int)foot], _plantedOn[(int)foot]) = (true, position, normal);

        public override void GaitChanged(string style) => _gait = style;

        public override void Stopped() => _stopped = true;

        public override void Arrived() => HasArrived = true;

        public override void Blocked() => _blocked = true;

        public override void Fallen() => _fell = true;

        public override void GotUp() => _gotUp = true;
    }
}
