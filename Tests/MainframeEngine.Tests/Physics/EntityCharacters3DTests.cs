using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Physics;

/// <summary>#372: <see cref="Character3D"/>s move as <see cref="CharacterBody3D"/>s do.</summary>
public sealed class EntityCharacters3DTests : IDisposable
{
    private readonly PhysicsHarness3D _h = new();
    private readonly CapsuleShape3D _capsule = new() { Radius = 0.3f, Height = 1.8f };

    public EntityCharacters3DTests() => WalkSystems.AddSystems(_h.Tree.Schedules);

    public void Dispose() => _h.Dispose();

    private World World => _h.Tree.World;

    private Entity Spawn(Vector3 position, Vector3 walk, float maxStepHeight = 0f)
    {
        var entity = World.Spawn(new LocalTransform(position), default(GlobalTransform), new Body3D(BodyMode.Kinematic), new Collider3D(_capsule), default(BodyVelocity3D));
        World.Add(entity, new Character3D { MaxStepHeight = maxStepHeight });
        World.Add(entity, new Walk { Velocity = walk });
        return entity;
    }

    private WalkerCharacter3D AddNode(Vector3 position, Vector3 walk, float maxStepHeight = 0f)
    {
        var walker = new WalkerCharacter3D { Position = position, Walk = walk, MaxStepHeight = maxStepHeight };
        walker.AddChild(new CollisionShape3D { Shape = _capsule });
        return _h.Add(walker);
    }

    private Vector3 PositionOf(Entity entity) => World.Read<LocalTransform>(entity).Translation;

    private void Course(float z)
    {
        _h.AddStaticBox(new Vector3(3, 0.1f, z), new Vector3(1, 0.2f, 4), name: "Kerb");
        _h.AddStaticBox(new Vector3(6, 0, z), new Vector3(3, 1, 4), new Vector3(0, 0, 20), "Ramp");
        _h.AddStaticBox(new Vector3(11, 1, z), new Vector3(0.5f, 4, 6), new Vector3(0, 30, 0), "Wall");
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(0.3f)]
    public void ItWalksACourseAsANodeDoes(float maxStepHeight)
    {
        _h.AddFloor(size: 80);
        Course(0);
        Course(20);
        var walk = new Vector3(3, 0, 0.2f);
        var node = AddNode(new Vector3(0, 1.5f, 0), walk, maxStepHeight);
        var entity = Spawn(new Vector3(0, 1.5f, 20), walk, maxStepHeight);

        for (var i = 0; i < 300; i++)
        {
            _h.Run(1);
            var expected = node.GlobalPosition + new Vector3(0, 0, 20); // both as drawn
            Assert.True(Vector3.Distance(expected, World.Read<GlobalTransform>(entity).Translation) < 2e-3f, $"step {i}: {expected}, {PositionOf(entity)}");
            Assert.Equal(node.IsOnFloor(), World.Read<Character3D>(entity).OnFloor);
            Assert.Equal(node.IsOnWall(), World.Read<Character3D>(entity).OnWall);
        }

        Assert.True(PositionOf(entity).X > 2f);
    }

    [Fact]
    public void AnEntityCarriesIt()
    {
        var platform = World.Spawn(new LocalTransform(new Vector3(0, -0.5f, 0)), new Body3D(BodyMode.Kinematic), new Collider3D(new BoxShape3D { Size = new Vector3(6, 1, 6) }),
            new BodyVelocity3D(new Vector3(1, 0.5f, 0)));
        var rider = Spawn(new Vector3(1, 1, 0), default);
        _h.Run(30);
        var before = PositionOf(rider) - PositionOf(platform);

        _h.Run(60);

        Assert.True(World.Read<Character3D>(rider).OnFloor);
        Assert.Equal(platform, World.Read<Character3D>(rider).Floor);
        Assert.True(Vector3.Distance(before, PositionOf(rider) - PositionOf(platform)) < 0.01f);
        Assert.True(Vector3.Distance(new Vector3(1, 0.5f, 0), World.Read<Character3D>(rider).PlatformVelocity) < 0.01f);

        World.Get<BodyVelocity3D>(rider).Linear.Y = 5f; // jumps off, and keeps what the platform had
        _h.Run(1);
        Assert.False(World.Read<Character3D>(rider).OnFloor);
        Assert.InRange(World.Read<BodyVelocity3D>(rider).Linear.Y, 5f, 5.6f);
    }

    [Fact]
    public void ACharacterNodeRidesAnEntity()
    {
        var platform = World.Spawn(new LocalTransform(new Vector3(0, -0.5f, 0)), new Body3D(BodyMode.Kinematic), new Collider3D(new BoxShape3D { Size = new Vector3(6, 1, 6) }),
            new BodyVelocity3D(new Vector3(1, 0, 0)));
        var rider = AddNode(new Vector3(1, 1, 0), default);
        _h.Run(30);
        var before = rider.GlobalPosition.X - PositionOf(platform).X;
        _h.Run(60);
        Assert.Equal(before, rider.GlobalPosition.X - PositionOf(platform).X, 0.02f);
    }

    [Fact]
    public void ItMeetsBoxesAsANodeDoesAndIsStoppedByOthers()
    {
        _h.AddFloor();
        var box = World.Spawn(new LocalTransform(new Vector3(2, 0.5f, 0)), new Body3D(1f), new Collider3D(new BoxShape3D()), default(BodyVelocity3D), default(GlobalTransform));
        Spawn(new Vector3(0, 0.95f, 0), new Vector3(2, 0, 0));
        var one = Spawn(new Vector3(-3, 0.95f, 5), new Vector3(2, 0, 0));
        var other = Spawn(new Vector3(3, 0.95f, 5), new Vector3(-2, 0, 0));

        var crate = _h.AddBox(new Vector3(2, 0.5f, 12));
        AddNode(new Vector3(0, 0.95f, 12), new Vector3(2, 0, 0));

        _h.RunSeconds(2.5f);

        Assert.Equal(crate.GlobalPosition.X, World.Read<GlobalTransform>(box).Translation.X, 0.05f);
        Assert.InRange(PositionOf(other).X - PositionOf(one).X, 0.55f, 0.7f);
    }

    [Fact]
    public void ANewPlaceIsAJumpThere()
    {
        _h.AddFloor(size: 80);
        var entity = Spawn(new Vector3(0, 0.95f, 0), default);
        _h.Run(10);
        World.Get<LocalTransform>(entity).Translation = new Vector3(20, 0.95f, 0);
        _h.Run(2);
        Assert.Equal(20f, PositionOf(entity).X, 1e-3f);
        Assert.True(_h.Query.RayCast(new Vector3(20, 5, 0), new Vector3(20, 0, 0), out var hit));
        Assert.Equal(entity, hit.Entity);
        Assert.InRange(hit.Position.Y, 1.7f, 1.9f);
    }

    [Fact]
    public void ManyMoveOnTheWorkersWithoutAllocating()
    {
        _h.AddFloor(size: 200);
        for (var i = 0; i < 500; i++)
            Spawn(new Vector3(i % 25 * 2 - 25, 1, i / 25 * 2 - 20), new Vector3(i % 3 - 1, 0, i % 5 - 2));
        _h.Run(60);
        Assert.Equal(0, AllocationGate.SmallestWindow(() => _h.Run(10)));
        foreach (var chunk in World.Query<Character3D>())
            foreach (ref readonly var character in chunk.ReadColumn<Character3D>())
                Assert.True(character.OnFloor);
    }
}

internal struct Walk
{
    public Vector3 Velocity;
}

internal static partial class WalkSystems
{
    [System(Schedule.FixedUpdate)]
    private static void Steer(ref BodyVelocity3D velocity, in Walk walk, Res<ScheduleTime> time) =>
        velocity.Linear = new Vector3(walk.Velocity.X, velocity.Linear.Y - 9.81f * time.Value.Delta, walk.Velocity.Z);
}
