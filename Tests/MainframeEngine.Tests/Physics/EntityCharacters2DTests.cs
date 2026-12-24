using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Physics;

/// <summary>#373: <see cref="Character2D"/>s move as <see cref="CharacterBody2D"/>s do. Pixels, Y down.</summary>
[Collection(nameof(SerialBox2D))]
public sealed class EntityCharacters2DTests : IDisposable
{
    private readonly PhysicsHarness2D _h = new();
    private readonly CapsuleShape2D _capsule = new() { Radius = 20f, Height = 80f };

    public EntityCharacters2DTests() => WalkSystems2D.AddSystems(_h.Tree.Schedules);

    public void Dispose() => _h.Dispose();

    private World World => _h.Tree.World;

    private Entity Spawn(Vector2 position, Vector2 walk, CharacterMotionMode2D mode = CharacterMotionMode2D.Grounded)
    {
        var entity = World.Spawn(new LocalTransform2D(position), default(GlobalTransform2D), new Body2D(BodyMode.Kinematic), new Collider2D(_capsule), default(BodyVelocity2D));
        World.Add(entity, new Character2D { MotionMode = mode });
        World.Add(entity, new Walk2D { Velocity = walk, Gravity = mode == CharacterMotionMode2D.Grounded ? 980f : 0f });
        return entity;
    }

    private EntityWalker2D AddNode(Vector2 position, Vector2 walk, CharacterMotionMode2D mode = CharacterMotionMode2D.Grounded)
    {
        var walker = new EntityWalker2D { Position = position, Walk = walk, MotionMode = mode };
        walker.AddChild(new CollisionShape2D { Shape = _capsule });
        return _h.Add(walker);
    }

    private Vector2 PositionOf(Entity entity) => World.Read<LocalTransform2D>(entity).Translation;

    private void Course(float x)
    {
        _h.AddStaticBox(new Vector2(x + 400, 0), new Vector2(300, 60), -20, "Ramp");
        _h.AddStaticBox(new Vector2(x + 700, -20), new Vector2(200, 40), name: "Kerb");
        _h.AddStaticBox(new Vector2(x + 1000, -100), new Vector2(30, 400), 15, "Wall");
    }

    [Theory]
    [InlineData(CharacterMotionMode2D.Grounded)]
    [InlineData(CharacterMotionMode2D.Floating)]
    public void ItWalksACourseAsANodeDoes(CharacterMotionMode2D mode)
    {
        _h.AddGround(width: 20000);
        Course(0);
        var walk = new Vector2(250, mode == CharacterMotionMode2D.Floating ? 40 : 0);
        var node = AddNode(new Vector2(0, -100), walk, mode);
        var entity = Spawn(new Vector2(0, -100), walk, mode);
        node.CollisionLayer = World.Get<Body2D>(entity).Layer = 2; // in the same place, and through each other

        for (var i = 0; i < 300; i++)
        {
            _h.Run(1);
            var drawn = World.Read<GlobalTransform2D>(entity).Value.Origin;
            Assert.True(Vector2.Distance(node.GlobalPosition, drawn) < 0.01f, $"step {i}: {node.GlobalPosition}, {drawn}");
            Assert.Equal(node.IsOnFloor(), World.Read<Character2D>(entity).OnFloor);
            Assert.Equal(node.IsOnWall(), World.Read<Character2D>(entity).OnWall);
        }

        Assert.True(PositionOf(entity).X > 300f);
    }

    private Entity SpawnBlock(Vector2 position, Shape2D shape) => World.Spawn(new LocalTransform2D(position), new Body2D(BodyMode.Static), new Collider2D(shape));

    private Entity SpawnBlock(Vector2 position, Vector2 size) => SpawnBlock(position, new RectangleShape2D { Size = size });

    private ref readonly Character2D Of(Entity entity) => ref World.Read<Character2D>(entity);

    [Fact]
    public void ItLandsAndAWallStopsIt()
    {
        SpawnBlock(new Vector2(0, 50), new Vector2(4000, 100));
        SpawnBlock(new Vector2(300, -100), new Vector2(50, 200)); // from x = 275
        var entity = Spawn(new Vector2(0, -200), default);
        _h.RunSeconds(1);
        Assert.True(Of(entity).OnFloor);
        Assert.InRange(PositionOf(entity).Y, -42.5f, -40.5f); // half its height and the margin

        World.Get<Walk2D>(entity).Velocity = new Vector2(300, 0);
        _h.RunSeconds(1.5f);
        Assert.True(Of(entity) is { OnFloor: true, OnWall: true });
        Assert.Equal(-1, Of(entity).WallNormal.X, 3);
        Assert.InRange(PositionOf(entity).X, 275 - 20 - 2.5f, 275 - 20 - 0.5f);
    }

    [Fact]
    public void AFloatingOneSlidesAlongAWallAndStopsHeadOn()
    {
        SpawnBlock(new Vector2(300, 0), new Vector2(50, 2000));
        var entity = Spawn(Vector2.Zero, new Vector2(300, 100), CharacterMotionMode2D.Floating); // 18 degrees off
        _h.RunSeconds(2);
        Assert.True(Of(entity) is { OnFloor: false, OnWall: true });
        Assert.Equal(new Vector2(300, 100), World.Read<BodyVelocity2D>(entity).Linear); // it stays as it was set
        var slid = PositionOf(entity).Y;
        Assert.True(slid > 150);

        World.Get<Walk2D>(entity).Velocity = new Vector2(300, 50); // below 15 degrees
        _h.RunSeconds(0.5f);
        Assert.InRange(PositionOf(entity).Y - slid, -5f, 5f);
    }

    [Fact]
    public void ItWalksUpASlopeAndStandsOnIt()
    {
        SpawnBlock(new Vector2(0, 50), new Vector2(4000, 100));
        SpawnBlock(new Vector2(200, 0), new ConvexPolygonShape2D { Points = [new(0, 0), new(600, 0), new(600, -600 * MathF.Tan(MathF.PI / 6))] });
        var entity = Spawn(new Vector2(0, -42), new Vector2(250, 0));
        _h.RunSeconds(2);
        Assert.True(Of(entity).OnFloor);
        Assert.True(PositionOf(entity).Y < -150);
        Assert.Equal(30, float.RadiansToDegrees(MathF.Acos(-Of(entity).FloorNormal.Y)), 0.5);

        World.Get<Walk2D>(entity).Velocity = default;
        _h.RunSeconds(0.25f);
        var standing = PositionOf(entity);
        _h.RunSeconds(1);
        Assert.True(Vector2.Distance(standing, PositionOf(entity)) < 2);
    }

    [Fact]
    public void ItIsPushedOutOfTheGroundAndACeilingStopsAJump()
    {
        SpawnBlock(new Vector2(0, 50), new Vector2(4000, 100));
        SpawnBlock(new Vector2(0, -200), new Vector2(400, 100)); // down to y = -150
        var entity = Spawn(new Vector2(0, -20), default); // 20 px in the ground
        _h.Run(2);
        Assert.InRange(PositionOf(entity).Y, -43f, -40f);
        Assert.True(Of(entity).OnFloor);

        World.Get<BodyVelocity2D>(entity).Linear.Y = -600;
        var (ceiling, highest) = (false, 0f);
        for (var i = 0; i < 60; i++)
        {
            _h.Run(1);
            highest = MathF.Min(highest, PositionOf(entity).Y);
            ceiling |= Of(entity).OnCeiling;
        }

        Assert.True(ceiling);
        Assert.InRange(highest, -150 + 40 + 0.5f, -150 + 40 + 2.5f);
    }

    [Fact]
    public void ItSnapsToAFloorThatIsALittleLower()
    {
        SpawnBlock(new Vector2(-500, 50), new Vector2(1000, 100));
        SpawnBlock(new Vector2(500, 55), new Vector2(1000, 100));
        var entity = Spawn(new Vector2(-100, -42), new Vector2(300, 0));
        World.Get<Character2D>(entity).FloorSnapLength = 8;
        _h.RunSeconds(0.3f);
        for (var i = 0; i < 40; i++)
        {
            _h.Run(1);
            Assert.True(Of(entity).OnFloor);
        }

        Assert.True(PositionOf(entity).X > 50);
        Assert.InRange(PositionOf(entity).Y, -38, -35);
    }

    [Fact]
    public void AnEntityCarriesIt()
    {
        var platform = World.Spawn(new LocalTransform2D(new Vector2(0, 25)), new Body2D(BodyMode.Kinematic), new Collider2D(new RectangleShape2D { Size = new Vector2(400, 50) }),
            new BodyVelocity2D(new Vector2(100, -50)));
        var rider = Spawn(new Vector2(50, -60), default);
        _h.Run(30);
        var before = PositionOf(rider) - PositionOf(platform);

        _h.Run(60);

        Assert.True(World.Read<Character2D>(rider).OnFloor);
        Assert.Equal(platform, World.Read<Character2D>(rider).Floor);
        Assert.True(Vector2.Distance(before, PositionOf(rider) - PositionOf(platform)) < 1f);
        Assert.True(Vector2.Distance(new Vector2(100, -50), World.Read<Character2D>(rider).PlatformVelocity) < 1f);

        World.Get<BodyVelocity2D>(rider).Linear.Y = -500f; // jumps off, and keeps what the platform had
        _h.Run(2);
        Assert.False(World.Read<Character2D>(rider).OnFloor);
        Assert.InRange(World.Read<BodyVelocity2D>(rider).Linear.Y, -560f, -500f);
    }

    [Fact]
    public void ACharacterNodeRidesAnEntityAndAnEntityANode()
    {
        var platform = World.Spawn(new LocalTransform2D(new Vector2(0, 25)), new Body2D(BodyMode.Kinematic), new Collider2D(new RectangleShape2D { Size = new Vector2(400, 50) }),
            new BodyVelocity2D(new Vector2(100, 0)));
        var node = AddNode(new Vector2(50, -60), default);
        var lift = new RigidBody2D { Position = new Vector2(2000, 25), Freeze = true, FreezeMode = FreezeMode.Kinematic, LinearVelocity = new Vector2(100, 0) };
        lift.AddChild(new CollisionShape2D { Shape = new RectangleShape2D { Size = new Vector2(400, 50) } });
        _h.Add(lift);
        var entity = Spawn(new Vector2(2050, -60), default);
        _h.Run(30);
        var first = node.GlobalPosition.X - PositionOf(platform).X;
        var second = PositionOf(entity).X - lift.GlobalPosition.X;

        _h.Run(60);

        Assert.True(PositionOf(platform).X > 100f);
        Assert.True(lift.GlobalPosition.X > 2100f);
        Assert.Equal(first, node.GlobalPosition.X - PositionOf(platform).X, 2f);
        Assert.Equal(second, PositionOf(entity).X - lift.GlobalPosition.X, 2f);
    }

    [Fact]
    public void ItIsStoppedByOthersAndANewPlaceIsAJump()
    {
        _h.AddGround();
        var one = Spawn(new Vector2(-200, -42), new Vector2(150, 0));
        var other = Spawn(new Vector2(200, -42), new Vector2(-150, 0));
        _h.RunSeconds(3);
        Assert.InRange(PositionOf(other).X - PositionOf(one).X, 38f, 48f);

        World.Get<LocalTransform2D>(one).Translation = new Vector2(1000, -42);
        World.Get<Walk2D>(one).Velocity = default;
        _h.Run(2);
        Assert.Equal(1000f, PositionOf(one).X, 0.1f);
        Assert.True(_h.Query.RayCast(new Vector2(1000, -500), new Vector2(1000, 0), out var hit));
        Assert.Equal(one, hit.Entity);
    }

    [Fact]
    public void ManyMoveOnTheWorkersWithoutAllocating()
    {
        _h.AddGround(width: 200000);
        for (var i = 0; i < 500; i++)
            Spawn(new Vector2(i * 200 - 50000, -60), new Vector2(i % 5 * 20 - 40, 0));
        _h.Run(60);
        foreach (var chunk in World.Query<Character2D>())
            foreach (ref readonly var character in chunk.ReadColumn<Character2D>())
                Assert.True(character.OnFloor);

        PhysicsSpace2D.MeasureLibraryAllocations = true;
        try
        {
            Assert.Equal(0, AllocationGate.SmallestWindow(() => _h.Run(10), excluded: () => _h.Space.LibraryAllocatedBytes));
        }
        finally
        {
            PhysicsSpace2D.MeasureLibraryAllocations = false;
        }
    }
}

public sealed class EntityWalker2D : CharacterBody2D
{
    public Vector2 Walk { get; set; }

    protected override void OnPhysicsProcess(float delta)
    {
        Velocity = MotionMode == CharacterMotionMode2D.Floating ? Walk : new Vector2(Walk.X, Velocity.Y + 980f * delta);
        MoveAndSlide();
    }
}

internal struct Walk2D
{
    public Vector2 Velocity;
    public float Gravity;
}

internal static partial class WalkSystems2D
{
    [System(Schedule.FixedUpdate)]
    private static void Steer(ref BodyVelocity2D velocity, in Walk2D walk, Res<ScheduleTime> time) =>
        velocity.Linear = new Vector2(walk.Velocity.X, walk.Gravity == 0f ? walk.Velocity.Y : velocity.Linear.Y + walk.Gravity * time.Value.Delta);
}
