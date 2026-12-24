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

    private Entity SpawnBlock(Vector3 position, Vector3 size, float degrees = 0f) =>
        World.Spawn(new LocalTransform(position, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, float.DegreesToRadians(degrees)), Vector3.One), new Body3D(BodyMode.Static),
            new Collider3D(new BoxShape3D { Size = size }));

    private Entity SpawnGround() => SpawnBlock(new Vector3(0, -0.5f, 0), new Vector3(60, 1, 60));

    private ref readonly Character3D Of(Entity entity) => ref World.Read<Character3D>(entity);

    [Fact]
    public void ItLandsAndStaysOnTheFloor()
    {
        var floor = SpawnGround();
        var entity = Spawn(new Vector3(0, 3, 0), default);
        _h.RunSeconds(1.5f);

        Assert.True(Of(entity) is { OnFloor: true, OnWall: false });
        Assert.Equal(floor, Of(entity).Floor);
        Assert.True(Vector3.Distance(Vector3.UnitY, Of(entity).FloorNormal) < 1e-5f);
        Assert.InRange(PositionOf(entity).Y, 0.905f, 0.93f); // half its height and the margin
        Assert.InRange(World.Read<BodyVelocity3D>(entity).Linear.Y, -0.2f, 0f);
    }

    [Fact]
    public void AWallStopsItAndItSlidesAlong()
    {
        SpawnGround();
        SpawnBlock(new Vector3(3, 1, 0), new Vector3(1, 2, 10)); // from x = 2.5
        var entity = Spawn(new Vector3(0, 0.91f, 0), new Vector3(4, 0, 1));
        _h.RunSeconds(1.5f);

        Assert.True(Of(entity) is { OnFloor: true, OnWall: true });
        Assert.Equal(-1, Of(entity).WallNormal.X, 3);
        Assert.InRange(PositionOf(entity).X, 2.5f - 0.3f - 0.03f, 2.5f - 0.3f - 0.005f);
        Assert.True(PositionOf(entity).Z > 1.2f);
        Assert.Equal(0, World.Read<BodyVelocity3D>(entity).Linear.X, 3);
    }

    [Fact]
    public void ItWalksUpASlopeAndStandsOnIt()
    {
        SpawnGround();
        SpawnBlock(new Vector3(6.58f, 2.067f, 0), new Vector3(10, 1, 6), degrees: 30); // rises from (2, 0)
        var entity = Spawn(new Vector3(0, 0.91f, 0), new Vector3(3, 0, 0));
        _h.RunSeconds(2);
        Assert.True(Of(entity).OnFloor);
        Assert.True(PositionOf(entity).Y > 2f);
        Assert.Equal(30, float.RadiansToDegrees(MathF.Acos(Of(entity).FloorNormal.Y)), 0.5);

        World.Get<Walk>(entity).Velocity = default;
        _h.RunSeconds(0.25f);
        var standing = PositionOf(entity);
        _h.RunSeconds(1);
        Assert.True(Of(entity).OnFloor);
        Assert.True(Vector3.Distance(standing, PositionOf(entity)) < 0.02f);
    }

    [Fact]
    public void ASteepSlopeIsAWallThatItSlidesDown()
    {
        SpawnGround();
        SpawnBlock(new Vector3(2, 1, 0), new Vector3(1, 6, 6), degrees: 30); // its side is at 60 degrees
        var entity = Spawn(new Vector3(0.5f, 3, 0), default);
        var slid = false;
        for (var i = 0; i < 120; i++)
        {
            _h.Run(1);
            slid |= Of(entity) is { OnWall: true, OnFloor: false };
        }

        Assert.True(slid);
        Assert.True(Of(entity).OnFloor);
        Assert.InRange(PositionOf(entity).Y, 0.905f, 0.93f);
    }

    [Fact]
    public void ACeilingStopsAJump()
    {
        SpawnGround();
        SpawnBlock(new Vector3(0, 2.5f, 0), new Vector3(10, 1, 10)); // from y = 2
        var entity = Spawn(new Vector3(0, 0.92f, 0), default);
        _h.Run(10);
        World.Get<BodyVelocity3D>(entity).Linear.Y = 6f;
        _h.Run(1);
        Assert.False(Of(entity).OnFloor); // from the first step on
        var highest = 0f;
        var ceiling = false;
        for (var i = 0; i < 40; i++)
        {
            _h.Run(1);
            highest = MathF.Max(highest, PositionOf(entity).Y);
            if (!Of(entity).OnCeiling)
                continue;
            ceiling = true;
            Assert.InRange(World.Read<BodyVelocity3D>(entity).Linear.Y, -0.2f, 1e-3f);
        }

        Assert.True(ceiling);
        Assert.InRange(highest, 2f - 0.9f - 0.03f, 2f - 0.9f - 0.005f);
    }

    [Fact]
    public void ItSnapsToAFloorThatIsALittleLower()
    {
        SpawnBlock(new Vector3(-5, -0.5f, 0), new Vector3(12, 1, 6));
        SpawnBlock(new Vector3(7, -0.55f, 0), new Vector3(12, 1, 6)); // 5 cm down from x = 1 on
        var snaps = Spawn(new Vector3(0, 0.91f, -1.5f), new Vector3(4, 0, 0));
        var free = Spawn(new Vector3(0, 0.91f, 1.5f), new Vector3(4, 0, 0));
        World.Get<Character3D>(free).FloorSnapLength = 0f;
        _h.RunSeconds(0.25f);

        var (snapsLeft, freeLeft) = (false, false);
        for (var i = 0; i < 30; i++)
        {
            _h.Run(1);
            snapsLeft |= !Of(snaps).OnFloor;
            freeLeft |= !Of(free).OnFloor;
        }

        Assert.True(PositionOf(snaps).X > 2);
        Assert.False(snapsLeft);
        Assert.True(freeLeft);
        Assert.InRange(PositionOf(snaps).Y, 0.855f, 0.88f);
    }

    [Fact]
    public void ItClimbsStairsAndGoesDownThem()
    {
        SpawnGround();
        const int count = 6;
        const float rise = 0.17f, tread = 0.28f;
        for (var i = 1; i <= count; i++) // from x = 1, a landing of 2 m, and down
        {
            var up = 1f + (i - 1) * tread;
            var length = 1f + count * tread + 2f + (count - i + 1) * tread - up;
            SpawnBlock(new Vector3(up + length / 2f, i * rise / 2f, 0), new Vector3(length, i * rise, 3));
        }

        var entity = Spawn(new Vector3(0, 0.91f, 0), new Vector3(1.4f, 0, 0), maxStepHeight: 0.35f);
        var (highest, drop, last, off) = (0f, 0f, PositionOf(entity).Y, 0);
        for (var i = 0; i < 600 && PositionOf(entity).X < 8.5f; i++)
        {
            _h.Run(1);
            var y = PositionOf(entity).Y;
            (highest, drop, last) = (MathF.Max(highest, y), MathF.Max(drop, last - y), y);
            off += Of(entity).OnFloor ? 0 : 1;
        }

        Assert.True(PositionOf(entity).X > 8.5f, $"stuck at {PositionOf(entity)}");
        Assert.InRange(highest, 0.9f + count * rise - 0.02f, 0.9f + count * rise + 0.03f);
        Assert.InRange(last, 0.89f, 0.93f);
        Assert.True(drop <= 0.18f, $"fell {drop} m in a step");
        Assert.True(off <= 2, $"{off} steps in the air");
    }

    [Fact]
    public void AStepThatIsTooHighIsAWall()
    {
        SpawnGround();
        SpawnBlock(new Vector3(3, 0.15f, 0), new Vector3(2, 0.3f, 3));
        SpawnBlock(new Vector3(3, 0.25f, 4), new Vector3(2, 0.5f, 3));
        SpawnBlock(new Vector3(3, 0.15f, -4), new Vector3(2, 0.3f, 3));
        SpawnBlock(new Vector3(4, 0, 10), new Vector3(8, 0.2f, 6), degrees: 60);
        var walk = new Vector3(1.4f, 0, 0);
        var kerb = Spawn(new Vector3(0, 0.91f, 0), walk, maxStepHeight: 0.35f);
        var block = Spawn(new Vector3(0, 0.91f, 4), walk, maxStepHeight: 0.35f);
        var without = Spawn(new Vector3(0, 0.91f, -4), walk);
        var slope = Spawn(new Vector3(0, 0.91f, 9), walk, maxStepHeight: 0.35f); // stepping does not climb what is too steep
        var plain = Spawn(new Vector3(0, 0.91f, 11), walk);
        _h.RunSeconds(2);

        Assert.InRange(PositionOf(kerb).Y, 1.19f, 1.23f);
        Assert.True(PositionOf(kerb).X > 2.5f);
        Assert.True(PositionOf(block) is { X: < 2f, Y: < 0.95f });
        Assert.True(PositionOf(without).X < 2f);
        Assert.Equal(PositionOf(plain).Y, PositionOf(slope).Y, 0.02f);
    }

    [Fact]
    public void ItIsPushedOutOfWhatItIsIn()
    {
        SpawnGround();
        var entity = Spawn(new Vector3(0, 0.5f, 0), default); // 0.4 m in the floor
        _h.Run(2);
        Assert.InRange(PositionOf(entity).Y, 0.9f, 0.95f);
        Assert.True(Of(entity).OnFloor);
    }

    [Fact]
    public void WithASmallMarginItKeepsItsHeight()
    {
        SpawnBlock(new Vector3(45, -5, -5.5f), new Vector3(125, 10, 130));
        var entity = Spawn(new Vector3(0, 0.9f, 0), new Vector3(0, 0, -5)); // it starts right on the ground
        World.Get<Character3D>(entity).SafeMargin = 0.001f;
        _h.RunSeconds(1);
        var settled = PositionOf(entity);
        Assert.InRange(settled.Z, -5.2f, -4.8f);
        Assert.InRange(settled.Y, 0.9f, 0.902f);
        _h.RunSeconds(2);
        Assert.Equal(settled.Y, PositionOf(entity).Y, 0.0002f);
        Assert.True(Of(entity).OnFloor);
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
