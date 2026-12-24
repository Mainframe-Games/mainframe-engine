using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Animation.Humanoid;
using MainframeEngine.Tests.Physics;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Animation.Procedural;

/// <summary>Walking entities (docs/animation/entities.md#walking): characters that are steered, 0 B.</summary>
public sealed class WalkerTests : IDisposable
{
    private readonly PhysicsHarness3D _harness = new();
    private readonly Rig _rig = RigOf(SyntheticHumanoid.Build(RigFamily.Mixamo));
    private readonly CapsuleShape3D _capsule = new() { Radius = 0.3f, Height = 1.8f };

    private World World => _harness.Tree.World;

    private Walkers Walkers => World.Walkers;

    public void Dispose() => _harness.Dispose();

    private static Rig RigOf(Skeleton3D skeleton)
    {
        var rig = Rig.From(skeleton);
        skeleton.Free();
        return rig;
    }

    /// <summary>An entity with a capsule and its skeleton as a child.</summary>
    private Entity Character(Vector3 at, Walker? walker = null)
    {
        if (_harness.Tree.Schedules.Count(Schedule.FixedUpdate) == 0)
            _harness.Tree.Schedules.Add(new Gravity.FallSystem());
        var body = World.Spawn(new LocalTransform(at), default(GlobalTransform), new Body3D(BodyMode.Kinematic), new Collider3D(_capsule, new Vector3(0f, 0.9f, 0f)), default(BodyVelocity3D));
        World.Add(body, new Character3D());
        World.Add(body, (walker ?? new Walker()) with { Skeleton = SkeletonUnder(body) });
        return body;
    }

    private Entity SkeletonUnder(Entity body) =>
        World.Spawn(LocalTransform.Identity, default(GlobalTransform), new Parent(body), new MainframeEngine.Ecs.Skeleton(ResourceHandle.Of(_rig)));

    private Vector3 At(Entity entity) => World.Read<LocalTransform>(entity).Translation;

    private float YawOf(Entity entity)
    {
        var forward = Vector3.Transform(Vector3.UnitZ, World.Read<LocalTransform>(entity).Rotation);
        return MathF.Atan2(forward.X, forward.Z) * (180f / MathF.PI);
    }

    [Fact]
    public void AMissingJointIsToldAndNothingWalks()
    {
        var entity = World.Spawn(LocalTransform.Identity, default(GlobalTransform), new Walker());
        World.Spawn(LocalTransform.Identity, default(GlobalTransform), new Parent(entity), new WalkerJoint(entity, HumanoidBone.Hips));
        _harness.Run(3);
        Assert.Null(Walkers.RigOf(entity));
    }

    [Fact]
    public void ACharacterWalksToItsTargetAndStops()
    {
        _harness.AddFloor(size: 200f);
        var entity = Character(Vector3.Zero);
        _harness.Run(30);
        World.Get<Walker>(entity).GoTo(new Vector3(3f, 0f, 4f));
        var arrived = World.ReadEvents<WalkerArrived>();
        var stopped = World.ReadEvents<WalkerStopped>();
        var steps = World.ReadEvents<FootPlanted>();
        var (arrivals, stops, plants) = (0, 0, 0);
        var moved = false;
        for (var frame = 0; frame < 600; frame++)
        {
            _harness.Run(1);
            (arrivals, stops, plants) = (arrivals + arrived.Read().Length, stops + stopped.Read().Length, plants + steps.Read().Length);
            moved |= World.Read<Walker>(entity).IsMoving;
        }

        Assert.True(moved);
        Assert.Equal((1, 1), (arrivals, stops));
        Assert.True(plants > 5, $"{plants} steps");
        Assert.InRange(Vector3.Distance(At(entity), new Vector3(3f, 0f, 4f)), 0f, 0.4f);
        Assert.False(World.Read<Walker>(entity).GoesToTarget);
        Assert.Equal(MathF.Atan2(3f, 4f) * (180f / MathF.PI), YawOf(entity), 5f);
        for (var foot = Foot.Left; foot <= Foot.Right; foot++)
        {
            Assert.True(Walkers.TryGetFoot(entity, foot, out var position, out var planted) && planted);
            Assert.Equal(0f, position.Y, 2);
        }
    }

    [Fact]
    public void ItTurnsWhereItStands()
    {
        _harness.AddFloor();
        var entity = Character(Vector3.Zero);
        _harness.Run(30);
        World.Get<Walker>(entity).Facing = Vector3.UnitX;
        _harness.Run(180);
        Assert.Equal(90f, YawOf(entity), 3f);
        Assert.InRange(At(entity).Length(), 0f, 0.05f);
        Assert.True(Walkers.TryGetFoot(entity, Foot.Left, out var left, out _));
        Assert.True(Walkers.TryGetFoot(entity, Foot.Right, out var right, out _));
        Assert.True(left.Z < right.Z - 0.05f, $"the feet stand at {left} and {right}"); // its left is −Z now
    }

    [Fact]
    public void AShoveMakesItStepAndAHurtLegMakesItLimp()
    {
        _harness.AddFloor();
        var entity = Character(Vector3.Zero);
        Assert.False(Walkers.ApplyImpulse(entity, Vector3.UnitX, Vector3.UnitY)); // it has not walked yet
        _harness.Run(30);
        Assert.True(Walkers.ApplyImpulse(entity, new Vector3(110f, 0f, 0f), new Vector3(0f, 1.4f, 0f)));
        var staggered = false;
        for (var frame = 0; frame < 120; frame++)
        {
            _harness.Run(1);
            staggered |= World.Read<Walker>(entity).IsStaggering;
        }

        Assert.True(staggered);
        Assert.InRange(At(entity).X, 0.2f, 2f);

        var gaits = World.ReadEvents<GaitChanged>();
        Assert.True(Walkers.Injure(entity, Foot.Left, 0.6f));
        _harness.Run(2);
        ref readonly var walker = ref World.Read<Walker>(entity);
        Assert.Equal(("limp", Foot.Left), (walker.Style.Value, walker.HurtLeg));
        Assert.Equal(new GaitChanged(entity, "limp"), Assert.Single(gaits.Read().ToArray()));
        Assert.True(Walkers.InjuryOf(entity, Foot.Left) >= 0.6f);
        World.Get<Walker>(entity).Style = "walk"; // what a system wants counts again
        _harness.Run(2);
        Assert.Equal("walk", World.Read<Walker>(entity).Style.Value);
    }

    [Fact]
    public void AStepTooHighStopsIt()
    {
        _harness.AddFloor();
        _harness.AddStaticBox(new Vector3(0f, 0.35f, 4f), new Vector3(10f, 0.7f, 2f));
        var entity = Character(Vector3.Zero, new Walker { Direction = Vector3.UnitZ });
        var blocked = World.ReadEvents<WalkerBlocked>();
        _harness.Run(420);
        Assert.Equal(1, blocked.Read().Length);
        Assert.InRange(At(entity).Z, 2f, 2.9f);
    }

    [Fact]
    public void ManyOnWorkersWalkAsOneAlone()
    {
        using var scheduler = new JobScheduler(3, "Test job worker");
        _harness.AddFloor(size: 200f);
        var alone = Character(new Vector3(0f, 0f, -30f), new Walker { Direction = Vector3.UnitZ, Speed = 1.4f });
        var crowd = new Entity[40];
        for (var i = 0; i < crowd.Length; i++)
            crowd[i] = Character(new Vector3((i - 20) * 2f, 0f, 0f), new Walker { Direction = Vector3.UnitZ, Speed = 1.4f });
        _harness.Run(240);
        foreach (var entity in crowd)
        {
            Assert.Equal(At(alone).Z + 30f, At(entity).Z, 2);
            Assert.Equal(World.Read<Walker>(alone).Phase, World.Read<Walker>(entity).Phase, 2);
        }
    }

    [Fact]
    public void AnotherSkeletonStartsItAnew()
    {
        _harness.AddFloor();
        var entity = Character(Vector3.Zero, new Walker { Direction = Vector3.UnitZ });
        _harness.Run(60);
        var first = Walkers.RigOf(entity);
        World.Despawn(World.Read<Walker>(entity).Skeleton);
        _harness.Run(2);
        Assert.Null(Walkers.RigOf(entity));
        World.Get<Walker>(entity).Skeleton = SkeletonUnder(entity);
        _harness.Run(30);
        Assert.NotNull(Walkers.RigOf(entity));
        Assert.NotSame(first, Walkers.RigOf(entity));
        World.Despawn(entity);
        _harness.Run(1);
        Assert.Equal(0, Walkers.Count);
    }

    [Fact]
    public void AWalkingCrowdAllocatesNothing()
    {
        _harness.AddFloor(size: 200f);
        var crowd = new Entity[60];
        for (var i = 0; i < crowd.Length; i++)
            crowd[i] = Character(new Vector3((i % 10) * 3f, 0f, (i / 10) * 3f));
        var frame = 0;
        void Window()
        {
            for (var f = 0; f < 240; f++, frame++)
            {
                if (frame % 60 == 0)
                {
                    var angle = frame / 60 % 4 * MathF.PI / 2f;
                    foreach (var entity in crowd)
                    {
                        ref var walker = ref World.Get<Walker>(entity);
                        walker.Direction = frame / 60 % 8 == 7 ? Vector3.Zero : new Vector3(MathF.Sin(angle), 0f, MathF.Cos(angle));
                        walker.Speed = frame / 60 % 8 < 4 ? 1.3f : 3.5f;
                    }
                }

                _harness.Run(1);
            }
        }

        Window();
        Window();
        var allocated = AllocationGate.SmallestWindow(Window);
        Assert.True(allocated == 0, $"{allocated} B over 240 frames of 60 walkers");
    }
}

internal static partial class Gravity
{
    [System(Schedule.FixedUpdate)]
    private static void Fall(ref BodyVelocity3D velocity, in Character3D character, Res<ScheduleTime> time) => velocity.Linear.Y -= 9.81f * time.Value.Delta;
}
