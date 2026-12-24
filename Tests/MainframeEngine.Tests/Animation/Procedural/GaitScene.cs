using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Animation.Humanoid;
using MainframeEngine.Tests.Physics;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Animation.Procedural;

/// <summary>What a test asks of the <see cref="Walker"/> of a <see cref="GaitScene"/>, and what that answers.</summary>
internal sealed class WalkerLegs
{
    private readonly WalkerSettings _settings = new() { LegEnd = NodeRobot.LegEnd };
    private Walker _asked = new(); // before it is spawned
    private World? _world;
    private Entity _entity;

    private ref Walker Walker
    {
        get
        {
            if (_world is { } world)
                return ref world.Get<Walker>(_entity);
            return ref _asked;
        }
    }

    public WalkerCore Core => _world!.Walkers.CoreOf(_entity)!;

    public bool Enabled { set => Walker.Enabled = value; }

    /// <summary>Whether it moves its body, or walks along with one that something else moves.</summary>
    public bool Steers { get => Walker.Steers; set => Walker.Steers = value; }

    public LocomotionParts Parts { set => Walker.Parts = value; }

    public string Style { set => Walker.Style = value; }

    public Foot HurtLeg { get => Walker.HurtLeg; set => Walker.HurtLeg = value; }

    public GaitStyle[] Styles { set => _settings.Styles = value; }

    public MotionDatabase Database { set => _settings.Database = value; }

    public string MatchingStyle { set => _settings.MatchingStyle = value; }

    public bool MatchLegs { set => _settings.MatchLegs = value; }

    public float MatchLegsStrength { set => _settings.MatchLegsStrength = value; }

    public GaitStyle? CurrentStyle => Core.CurrentStyle;

    public GaitParameters Parameters => Core.Parameters;

    public float Phase => Walker.Phase;

    public float CurrentSpeed => Walker.CurrentSpeed;

    public bool IsMoving => Walker.IsMoving;

    public bool IsStaggering => Walker.IsStaggering;

    public bool IsDown => Walker.IsDown;

    public LocomotionDetail Detail => Walker.Detail;

    public (float Pitch, float Roll) Lean => Core.Lean;

    public Vector2 Sway => Core.Sway;

    public bool IsMatching => Core.IsMatching;

    public int MatchSwitches => Core.MatchSwitches;

    public int MatchedFrame => Core.MatchedFrame;

    public string? MatchedClip => Core.MatchedClip;

    public void Spawned(World world, Entity entity, Entity skeleton)
    {
        world.Add(entity, _asked with { Skeleton = skeleton, Settings = ResourceHandle.Of(_settings) });
        (_world, _entity) = (world, entity);
    }

    public void SetDirection(Vector3 direction) => (Walker.Direction, Walker.GoesToTarget) = (direction, false);

    public void SetSpeed(float speed) => Walker.Speed = speed;

    public void MoveTo(Vector3 point, float stopDistance)
    {
        Walker.StopDistance = stopDistance;
        Walker.GoTo(point);
    }

    public void Stop() => Walker.Stop();

    public void TurnTo(Vector3 direction) => Walker.Facing = direction;

    public void LookAt(Vector3? point) => (Walker.LooksAt, Walker.LookWeight) = (point ?? default, point is null ? 0f : 1f);

    public void ApplyImpulse(Vector3 impulse, Vector3 position) => Assert.True(_world!.Walkers.ApplyImpulse(_entity, impulse, position));

    public void Injure(Foot foot, float amount) => Assert.True(_world!.Walkers.Injure(_entity, foot, amount));

    public float GetInjury(Foot foot) => _world!.Walkers.InjuryOf(_entity, foot);

    public bool IsFootPlanted(Foot foot) => _world!.Walkers.TryGetFoot(_entity, foot, out _, out var planted) && planted;

    public Vector3 PlantedPosition(Foot foot) => _world!.Walkers.TryGetFoot(_entity, foot, out var position, out _) ? position : default;

    public Vector3 FootTarget(Foot foot) => Core.FootTarget(foot);
}

/// <summary>A humanoid on a body with a <see cref="Walker"/>, in headless physics, with what each frame did.</summary>
internal sealed class GaitScene : IDisposable
{
    public const float Dt = PhysicsHarness3D.Step;

    public GaitScene(bool robot = false, Action<PhysicsHarness3D>? ground = null, Action<WalkerLegs>? setup = null,
        Func<Skeleton3D>? skeleton = null, float yawDegrees = 0f, bool ragdoll = false)
    {
        Harness = new PhysicsHarness3D();
        Harness.Tree.Schedules.Add(new Gravity.FallSystem());
        if (ground is null)
            Harness.AddFloor(size: 200f);
        else
            ground(Harness);

        Body = World.Spawn(new LocalTransform(Vector3.Zero, Quaternion.CreateFromAxisAngle(Vector3.UnitY, float.DegreesToRadians(yawDegrees)), Vector3.One), default(GlobalTransform),
            new Body3D(BodyMode.Kinematic) { Layer = CollisionLayers.Layer(ragdoll ? 3 : 1), Mask = CollisionLayers.Layer(1) },
            new Collider3D(new CapsuleShape3D { Radius = 0.3f, Height = 1.8f }, new Vector3(0f, 0.9f, 0f)), default(BodyVelocity3D));
        World.Add(Body, new Character3D());
        var bones = Entity.Null;
        if (robot)
        {
            Robot = NodeRobot.Spawn(World, Body, Body);
        }
        else
        {
            var model = skeleton?.Invoke() ?? SyntheticHumanoid.Build(RigFamily.Mixamo);
            bones = World.Spawn(new LocalTransform(model.Position, model.Rotation, model.Scale), default(GlobalTransform), new Parent(Body),
                new MainframeEngine.Ecs.Skeleton(ResourceHandle.Of(MainframeEngine.Rig.From(model))));
            model.Free();
            if (ragdoll)
                AddRagdoll(bones);
        }

        setup?.Invoke(Legs);
        Legs.Spawned(World, Body, bones);
        _steps = World.ReadEvents<FootPlanted>();
        Harness.Run(30); // settle on the ground
        _steps.Read();
    }

    // Drives on, the chest held (or the drives sag), its bodies on a layer the capsule does not touch.
    private void AddRagdoll(Entity skeleton)
    {
        World.Add(skeleton, new Ragdoll { DriveStrength = 1f, HoldStrength = 1f });
        foreach (var bone in Ragdoll.Build(World, skeleton))
        {
            ref var body = ref World.Get<Body3D>(bone);
            (body.Layer, body.Mask) = (CollisionLayers.Layer(2), CollisionLayers.Layer(1));
            if (World.Read<RagdollBone>(bone).Bone.Value.EndsWith("Spine2", StringComparison.Ordinal))
                World.Get<RagdollBone>(bone).HoldStrength = 0.5f;
        }
    }

    public PhysicsHarness3D Harness { get; }
    public World World => Harness.Tree.World;
    public Entity Body { get; }
    public WalkerLegs Legs { get; } = new();

    /// <summary>The joints of a robot by their paths.</summary>
    public IReadOnlyDictionary<string, Entity> Robot { get; } = new Dictionary<string, Entity>();

    public HumanoidRig Rig => World.Walkers.RigOf(Body)!;

    /// <summary>Where the body is drawn.</summary>
    public Vector3 Position => World.Read<GlobalTransform>(Body).Translation;

    public Vector3 Velocity => World.Read<BodyVelocity3D>(Body).Linear;

    /// <summary>How the body moves when the legs do not (<see cref="WalkerLegs.Steers"/>).</summary>
    public Vector3? Walk { get; set; }

    public float Time { get; private set; }
    public List<(float Time, Foot Foot, Vector3 Position, Vector3 Normal)> Plants { get; } = [];

    /// <summary>
    /// The worst distance a planted foot slid while it stayed planted: over its stance, each frame's least move of its ankle,
    /// heel and toes, summed (a foot rolls on its heel and then its ball, so one of them stays put each frame; a rig of nodes
    /// has no heel or toes). Horizontal: a roll lifts them.
    /// </summary>
    public float WorstSlide { get; private set; }

    /// <summary>The worst distance between a planted foot's solved end and where the node aimed it.</summary>
    public float WorstReachMiss { get; private set; }

    /// <summary>Frames on which neither foot was planted.</summary>
    public int FramesInTheAir { get; private set; }

    private readonly EventCursor<FootPlanted> _steps;
    private readonly Vector3?[] _plantedAt = new Vector3?[2];
    private readonly Vector3?[] _lastToes = new Vector3?[2];
    private readonly Vector3?[] _lastHeel = new Vector3?[2];
    private readonly Vector3?[] _lastEnd = new Vector3?[2];
    private readonly float[] _slid = new float[2];

    /// <summary>The heel: under the ankle along the foot's up, by the rest ankle height (world).</summary>
    public Vector3 Heel(Foot foot)
    {
        var bone = foot == Foot.Left ? HumanoidBone.LeftFoot : HumanoidBone.RightFoot;
        var up = Vector3.Normalize(Rig.SpaceTransform.Basis * Rig.CurrentDirection(bone, Vector3.UnitY));
        return End(foot) - up * Rig.RestCanonicalPosition(bone).Y;
    }

    /// <summary>Where the toes joint is now (world), or null on a rig without toes.</summary>
    public Vector3? Toes(Foot foot) =>
        Rig.GetRigBone(foot == Foot.Left ? HumanoidBone.LeftToes : HumanoidBone.RightToes) is var toes and >= 0
            ? Rig.SpaceTransform.TransformPoint(Rig.GetJointGlobalPose(toes).Origin)
            : null;

    /// <summary>Where the leg's end (ankle, or a rig of nodes' leg end) is now (world).</summary>
    public Vector3 End(Foot foot) =>
        Rig.SpaceTransform.TransformPoint(Rig.GetJointGlobalPose(Rig.GetRigBone(foot == Foot.Left ? HumanoidBone.LeftFoot : HumanoidBone.RightFoot)).Origin);

    /// <summary>Runs <paramref name="seconds"/>, calling <paramref name="each"/> after every frame.</summary>
    public void Run(float seconds, Action? each = null)
    {
        var frames = (int)MathF.Round(seconds / Dt);
        for (var i = 0; i < frames; i++)
        {
            if (Walk is { } walk)
                World.Get<BodyVelocity3D>(Body).Linear = walk with { Y = Velocity.Y };
            Harness.Run(1);
            foreach (var step in _steps.Read())
                Plants.Add((Time, step.Foot, step.Position, step.Normal));
            Time += Dt;
            var any = false;
            for (var s = 0; s < 2; s++)
            {
                var foot = (Foot)s;
                if (!Legs.IsFootPlanted(foot))
                {
                    _plantedAt[s] = null;
                    _lastEnd[s] = _lastHeel[s] = _lastToes[s] = null;
                    _slid[s] = 0f;
                    continue;
                }

                any = true;
                var end = End(foot);
                _plantedAt[s] ??= end;
                var toes = Toes(foot);
                var heel = toes is null ? end : Heel(foot);
                if (_lastEnd[s] is { } lastEnd)
                {
                    var step = Flat(end - lastEnd);
                    if (toes is { } t && _lastToes[s] is { } lastToes)
                        step = MathF.Min(step, MathF.Min(Flat(t - lastToes), Flat(heel - _lastHeel[s]!.Value)));
                    _slid[s] += step;
                }

                (_lastEnd[s], _lastHeel[s], _lastToes[s]) = (end, heel, toes);
                var slide = _slid[s];
                WorstSlide = MathF.Max(WorstSlide, slide);
                WorstReachMiss = MathF.Max(WorstReachMiss, Vector3.Distance(end, Legs.FootTarget(foot)));
            }

            if (!any)
                FramesInTheAir++;
            each?.Invoke();
        }
    }

    private static float Flat(Vector3 v) => MathF.Sqrt(v.X * v.X + v.Z * v.Z);

    public void ResetMeasures()
    {
        WorstSlide = 0f;
        WorstReachMiss = 0f;
        FramesInTheAir = 0;
        Plants.Clear();
    }

    public float FacingYaw()
    {
        var forward = Rig.SpaceTransform.Basis * Vector3.Transform(Vector3.UnitZ, Rig.CharacterRotation);
        return MathF.Atan2(forward.X, forward.Z) * (180f / MathF.PI);
    }

    public void Dispose() => Harness.Dispose();
}
