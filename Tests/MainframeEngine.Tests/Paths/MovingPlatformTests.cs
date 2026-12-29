using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;

namespace MainframeEngine.Tests.Paths;

/// <summary>Falls, and keeps its speed to the side.</summary>
[Component]
internal struct Rider;

internal static partial class RiderSystems
{
    [System(Schedule.FixedUpdate)]
    [With(typeof(Rider))]
    private static void Fall3D(ref BodyVelocity3D velocity, Res<ScheduleTime> time) => velocity.Linear.Y -= 9.81f * (float)time.Value.Delta;

    [System(Schedule.FixedUpdate)]
    [With(typeof(Rider))]
    private static void Fall2D(ref BodyVelocity2D velocity, Res<ScheduleTime> time) => velocity.Linear.Y += 980f * (float)time.Value.Delta;
}

/// <summary>G13.5 in 3D: kinematic bodies that follow a path or that a system moves carry a <see cref="Character3D"/>.</summary>
public sealed class MovingPlatformTests : IDisposable
{
    private readonly PhysicsHarness3D _h = new();

    public MovingPlatformTests()
    {
        PathFollowers.AddSystems(_h.Tree.Schedules);
        RiderSystems.AddSystems(_h.Tree.Schedules);
    }

    private World World => _h.Tree.World;

    public void Dispose() => _h.Dispose();

    // A platform (3 × 0.5 × 3 m box) on a straight path.
    private Entity PlatformOnPath(Vector3 from, Vector3 to, float speed, bool pingPong, uint layer = CollisionLayers.Default)
    {
        var curve = new Curve3D { BakeInterval = 0.05f };
        curve.AddPoint(from);
        curve.AddPoint(to);
        return World.Spawn(new LocalTransform(from), default(GlobalTransform), new Body3D(BodyMode.Kinematic) { Layer = layer }, new Collider3D(new BoxShape3D { Size = new Vector3(3, 0.5f, 3) }),
            new PathFollower3D(ResourceHandle.Of(curve), speed) { Loop = false, PingPong = pingPong, RotationMode = PathRotationMode.None, FixedStep = true });
    }

    private Entity AddRider(Vector3 position, Character3D? character = null, uint mask = CollisionLayers.Default)
    {
        var rider = World.Spawn(new LocalTransform(position), default(GlobalTransform), new Body3D(BodyMode.Kinematic) { Mask = mask },
            new Collider3D(new CapsuleShape3D { Radius = 0.3f, Height = 1.6f }), default(BodyVelocity3D));
        World.Add(rider, character ?? new Character3D());
        World.Add(rider, default(Rider));
        return rider;
    }

    private Vector3 PositionOf(Entity entity) => World.Read<LocalTransform>(entity).Translation;

    [Fact]
    public void ARiderStaysOnALiftThatGoesUpAndDown()
    {
        var lift = PlatformOnPath(Vector3.Zero, new Vector3(0, 4, 0), speed: 1.5f, pingPong: true);
        var rider = AddRider(new Vector3(0.4f, 1.1f, -0.2f));
        _h.RunSeconds(0.5f);
        var offset = PositionOf(rider) - PositionOf(lift);
        for (var i = 0; i < 600; i++) // 10 s: three turns at the ends
        {
            _h.Run(1);
            var now = PositionOf(rider) - PositionOf(lift);
            Assert.True(Vector3.Distance(now, offset) < 0.01f, $"frame {i}: offset {now} drifted from {offset}");
        }

        Assert.True(World.Read<Character3D>(rider).OnFloor);
        Assert.Equal(lift, World.Read<Character3D>(rider).Floor);
    }

    [Fact]
    public void ARiderIsCarriedSidewaysAndKnowsTheVelocityOfItsPlatform()
    {
        var platform = PlatformOnPath(new Vector3(-6, 0, 0), new Vector3(6, 0, 0), speed: 2f, pingPong: true);
        var rider = AddRider(new Vector3(-5.5f, 1.1f, 0));
        _h.RunSeconds(0.5f);
        var offset = PositionOf(rider) - PositionOf(platform);
        _h.RunSeconds(3f);
        Assert.Equal(1f, PositionOf(platform).X, 0.05f); // 7 m of its 12
        Assert.True(Vector3.Distance(PositionOf(rider) - PositionOf(platform), offset) < 0.01f);
        Assert.Equal(2f, World.Read<Character3D>(rider).PlatformVelocity.X, 2);
    }

    [Fact]
    public void ARiderTurnsWithATurntableWithoutDriftingOutward()
    {
        var table = World.Spawn(new LocalTransform(Vector3.Zero), new Body3D(BodyMode.Kinematic), new Collider3D(new CylinderShape3D { Radius = 4f, Height = 0.5f }));
        var rider = AddRider(new Vector3(2f, 1.1f, 0));
        var turned = 0f;
        void Turn(float seconds)
        {
            for (var i = 0; i < seconds * 60f; i++)
            {
                turned += MathF.PI / 2f / 60f;
                World.Get<LocalTransform>(table).Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, turned);
                _h.Run(1);
            }
        }

        Vector3 OnTable() => Vector3.Transform(PositionOf(rider), Quaternion.CreateFromAxisAngle(Vector3.UnitY, -turned));
        Turn(0.5f);
        var local = OnTable();
        Turn(10f); // 900° more
        Assert.True(Vector3.Distance(OnTable(), local) < 0.02f, $"{OnTable()} vs {local}");
        Assert.Equal(new Vector2(local.X, local.Z).Length(), new Vector2(PositionOf(rider).X, PositionOf(rider).Z).Length(), 0.01f);
    }

    [Theory]
    [InlineData(PlatformOnLeave.AddVelocity, 2f, 2f)]
    [InlineData(PlatformOnLeave.AddUpwardVelocity, 2f, 0f)]
    [InlineData(PlatformOnLeave.DoNothing, 0f, 0f)]
    public void JumpingOffKeepsThePlatformsVelocityAsAsked(PlatformOnLeave mode, float addedUp, float addedSide)
    {
        // A lift moving up and to the side at 2 m/s each, long enough not to turn.
        PlatformOnPath(Vector3.Zero, new Vector3(40, 40, 0), speed: 2f * MathF.Sqrt(2), pingPong: false);
        var rider = AddRider(new Vector3(0, 1.1f, 0), new Character3D { PlatformOnLeave = mode });
        _h.RunSeconds(0.5f);
        Assert.True(World.Read<Character3D>(rider).OnFloor);
        const float g = 9.81f * PhysicsHarness3D.Step;
        World.Get<BodyVelocity3D>(rider).Linear.Y = 5f + g;
        _h.Run(2); // the jump, then the step that leaves the platform
        Assert.False(World.Read<Character3D>(rider).OnFloor);
        var velocity = World.Read<BodyVelocity3D>(rider).Linear;
        Assert.Equal(5f + addedUp - g, velocity.Y, 1);
        Assert.Equal(addedSide, velocity.X, 1);
    }

    [Fact]
    public void FloorsOutsidePlatformFloorLayersDoNotCarry()
    {
        PlatformOnPath(new Vector3(-6, 0, 0), new Vector3(6, 0, 0), speed: 2f, pingPong: false, layer: 2);
        var rider = AddRider(new Vector3(-6, 1.1f, 0), new Character3D { PlatformFloorLayers = 1 }, mask: 3);
        _h.RunSeconds(0.5f);
        Assert.True(World.Read<Character3D>(rider).OnFloor);
        var x = PositionOf(rider).X;
        _h.RunSeconds(0.2f);
        Assert.Equal(x, PositionOf(rider).X, 0.05f); // the platform slid under it
        Assert.Equal(Vector3.Zero, World.Read<Character3D>(rider).PlatformVelocity);
    }

    [Fact]
    public void APlatformPushesABox()
    {
        World.Spawn(new LocalTransform(new Vector3(0, -0.5f, 0)), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = new Vector3(40, 1, 40) }));
        PlatformOnPath(new Vector3(-6, 0.3f, 0), new Vector3(6, 0.3f, 0), speed: 2f, pingPong: false);
        var box = World.Spawn(new LocalTransform(new Vector3(0, 0.5f, 0)), new Body3D(BodyMode.Dynamic), new Collider3D(new BoxShape3D()));
        _h.RunSeconds(4f);
        Assert.True(PositionOf(box).X > 1f, $"box at {PositionOf(box)}");
    }
}

/// <summary>G13.5 in 2D: kinematic bodies that follow a path carry a <see cref="Character2D"/>.</summary>
[Collection(nameof(SerialBox2D))]
public sealed class MovingPlatform2DTests : IDisposable
{
    private readonly PhysicsHarness2D _h = new();

    public MovingPlatform2DTests()
    {
        PathFollowers.AddSystems(_h.Tree.Schedules);
        RiderSystems.AddSystems(_h.Tree.Schedules);
    }

    private World World => _h.Tree.World;

    public void Dispose() => _h.Dispose();

    private Entity PlatformOnPath(Vector2 from, Vector2 to, float speed, bool pingPong)
    {
        var curve = new Curve2D { BakeInterval = 1f };
        curve.AddPoint(from);
        curve.AddPoint(to);
        return World.Spawn(new LocalTransform2D(from), default(GlobalTransform2D), new Body2D(BodyMode.Kinematic), new Collider2D(new RectangleShape2D { Size = new Vector2(200, 20) }),
            new PathFollower2D(ResourceHandle.Of(curve), speed) { Loop = false, PingPong = pingPong, Rotates = false, FixedStep = true });
    }

    private Entity AddRider(Vector2 position, Character2D? character = null)
    {
        var rider = World.Spawn(new LocalTransform2D(position), default(GlobalTransform2D), new Body2D(BodyMode.Kinematic),
            new Collider2D(new RectangleShape2D { Size = new Vector2(30, 60) }), default(BodyVelocity2D));
        World.Add(rider, character ?? new Character2D());
        World.Add(rider, default(Rider));
        return rider;
    }

    private Vector2 PositionOf(Entity entity) => World.Read<LocalTransform2D>(entity).Translation;

    [Fact]
    public void ARiderStaysOnALiftThatGoesUpAndDown()
    {
        var lift = PlatformOnPath(Vector2.Zero, new Vector2(0, -300), speed: 120f, pingPong: true);
        var rider = AddRider(new Vector2(20, -41));
        _h.RunSeconds(0.5f);
        var offset = PositionOf(rider) - PositionOf(lift);
        for (var i = 0; i < 600; i++)
        {
            _h.Run(1);
            var now = PositionOf(rider) - PositionOf(lift);
            Assert.True(Vector2.Distance(now, offset) < 1f, $"frame {i}: offset {now} drifted from {offset}"); // 1 px = 1 cm
        }

        Assert.True(World.Read<Character2D>(rider).OnFloor);
    }

    [Fact]
    public void ARiderIsCarriedSidewaysAndKnowsTheVelocityOfItsPlatform()
    {
        var platform = PlatformOnPath(new Vector2(-500, 0), new Vector2(500, 0), speed: 150f, pingPong: true);
        var rider = AddRider(new Vector2(-480, -41));
        _h.RunSeconds(0.5f);
        var offset = PositionOf(rider) - PositionOf(platform);
        _h.RunSeconds(3f);
        Assert.Equal(25f, PositionOf(platform).X, 3f); // 3.5 s
        Assert.True(Vector2.Distance(PositionOf(rider) - PositionOf(platform), offset) < 1f);
        Assert.Equal(150f, World.Read<Character2D>(rider).PlatformVelocity.X, 0);
    }

    [Theory]
    [InlineData(PlatformOnLeave.AddVelocity, 150f)]
    [InlineData(PlatformOnLeave.DoNothing, 0f)]
    public void JumpingOffKeepsThePlatformsVelocityAsAsked(PlatformOnLeave mode, float addedSide)
    {
        PlatformOnPath(new Vector2(-1000, 0), new Vector2(3000, 0), speed: 150f, pingPong: false);
        var rider = AddRider(new Vector2(-1000, -41), new Character2D { PlatformOnLeave = mode });
        _h.RunSeconds(0.5f);
        World.Get<BodyVelocity2D>(rider).Linear.Y = -400f;
        _h.Run(4);
        Assert.False(World.Read<Character2D>(rider).OnFloor);
        Assert.Equal(addedSide, World.Read<BodyVelocity2D>(rider).Linear.X, 0);
    }
}
