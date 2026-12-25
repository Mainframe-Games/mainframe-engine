using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Physics;

/// <summary>#374: what entities touch in 3D, told to systems as events.</summary>
public sealed class EntityContacts3DTests : IDisposable
{
    private readonly PhysicsHarness3D _h = new();
    private readonly EventCursor<ContactBegan> _began;
    private readonly EventCursor<ContactEnded> _ended;
    private readonly EventCursor<TriggerEntered> _entered;
    private readonly EventCursor<TriggerExited> _exited;

    public EntityContacts3DTests()
    {
        _began = World.ReadEvents<ContactBegan>();
        _ended = World.ReadEvents<ContactEnded>();
        _entered = World.ReadEvents<TriggerEntered>();
        _exited = World.ReadEvents<TriggerExited>();
    }

    public void Dispose() => _h.Dispose();

    private World World => _h.Tree.World;

    private ContactBegan[] Began() => [.. _began.Read().ToArray().Select(static it => new ContactBegan(it.Body, it.Other))]; // who, not how

    [Fact]
    public void AReportingBodyTellsWhatItTouches()
    {
        var ground = SpawnGround(reports: false);
        var box = Spawn(1, reports: true);
        Spawn(1, x: 5);

        _h.Run(5);
        Assert.Empty(Began());

        _h.RunSeconds(3); // it falls, lies still and goes to sleep
        Assert.Equal([new ContactBegan(box, ground)], Began());
        Assert.Empty(_ended.Read().ToArray());

        World.Get<BodyVelocity3D>(box).Linear = Up(8);
        _h.Run(10);
        Assert.Empty(Began());
        Assert.Equal([new ContactEnded(box, ground)], _ended.Read().ToArray());
    }

    [Theory]
    [InlineData(4f, 0f)]
    [InlineData(20f, 0.5f)] // so fast that it is never closer than some centimetres after a step
    public void AContactTellsHowTheyMet(float speed, float bounce)
    {
        var ground = SpawnGround(reports: true);
        var ball = World.Spawn(new LocalTransform(new Vector3(2, 2, 0)), new Collider3D(new SphereShape3D { Radius = 0.5f }), new BodyVelocity3D(new Vector3(1, -speed, 0)),
            new Body3D(3f) { ReportsContacts = true, Bounce = bounce, GravityScale = 0f, LinearDamping = 0f });
        ContactBegan[] hits = [];
        for (var i = 0; i < 60 && hits.Length == 0; i++)
        {
            _h.Run(1);
            hits = _began.Read().ToArray();
        }

        var hit = Assert.Single(hits, it => it.Body == ball);
        Assert.Equal(ground, hit.Other);
        Assert.Equal(1f, hit.Normal.Y, 3);
        Assert.True(Vector3.Distance(new Vector3(1, -speed, 0), hit.Velocity) < 0.05f, $"{hit.Velocity}");
        Assert.InRange(hit.Position.Y, -0.1f, 0.4f);
        Assert.InRange(hit.Position.X, 2f, 2.6f);
        Assert.Equal(3f * speed * (1f + bounce), hit.Impulse, 0.2f);
        var other = Assert.Single(hits, it => it.Body == ground);
        Assert.Equal((-hit.Normal, -hit.Velocity, hit.Impulse, hit.Position), (other.Normal, other.Velocity, other.Impulse, other.Position));
    }

    [Fact]
    public void WhenBothReportBothAreTold()
    {
        var ground = SpawnGround(reports: true);
        var box = Spawn(0.6f, reports: true);

        _h.RunSeconds(1);

        ContactBegan[] expected = [new(ground, box), new(box, ground)];
        Assert.Equal(expected.OrderBy(static pair => pair.Body.Bits), Began());
    }

    [Fact]
    public void ReportingIsTurnedOnAndOffWhileTheyTouch()
    {
        var ground = SpawnGround(reports: false);
        var box = Spawn(0.5f, reports: false);
        _h.RunSeconds(0.5f);
        Assert.Empty(Began());

        World.Get<Body3D>(box).ReportsContacts = true;
        _h.Run(2);
        Assert.Equal([new ContactBegan(box, ground)], Began());

        World.Get<Body3D>(box).ReportsContacts = false;
        _h.Run(2);
        Assert.Equal([new ContactEnded(box, ground)], _ended.Read().ToArray());
    }

    [Fact]
    public void ADespawnedBodyEndsItsContacts()
    {
        var ground = SpawnGround(reports: true);
        var box = Spawn(0.5f);
        _h.RunSeconds(0.5f);
        Assert.Equal([new ContactBegan(ground, box)], Began());

        World.Despawn(box);
        _h.Run(1);

        Assert.Equal([new ContactEnded(ground, box)], _ended.Read().ToArray());
        Assert.False(World.IsAlive(box));
    }

    [Fact]
    public void ATriggerNoticesWhatPassesThrough()
    {
        var trigger = SpawnTrigger(2);
        var box = Spawn(4);

        _h.RunSeconds(3); // nothing stops it

        Assert.Equal([new TriggerEntered(trigger, box)], _entered.Read().ToArray());
        Assert.Equal([new TriggerExited(trigger, box)], _exited.Read().ToArray());
    }

    [Fact]
    public void ATriggerNoticesItsLayersOnly()
    {
        var trigger = SpawnTrigger(0, mask: 2);
        var other = Spawn(0, mode: BodyMode.Static);
        var noticed = Spawn(0, mode: BodyMode.Static);
        World.Get<Body3D>(noticed).Layer = 2;

        _h.Run(2);
        Assert.Equal([new TriggerEntered(trigger, noticed)], _entered.Read().ToArray());

        World.Get<Trigger3D>(trigger).Mask = 1;
        _h.Run(1);
        Assert.Equal([new TriggerEntered(trigger, other)], _entered.Read().ToArray());
        Assert.Equal([new TriggerExited(trigger, noticed)], _exited.Read().ToArray());
    }

    [Fact]
    public void ATriggerGoesWithItsParentAndDoesNotNoticeItself()
    {
        var target = Spawn(0, x: 10, mode: BodyMode.Static);
        var carrier = World.Spawn(At(0, 0), default(GlobalTransform));
        var trigger = SpawnTrigger(0);
        World.Add(trigger, new Body3D(BodyMode.Kinematic));
        World.Add(trigger, new Parent(carrier));
        World.Add(trigger, default(GlobalTransform));

        _h.Run(3);
        Assert.Empty(_entered.Read().ToArray());

        World.Get<LocalTransform>(carrier) = At(10, 0);
        _h.Run(3);
        Assert.Equal([new TriggerEntered(trigger, target)], _entered.Read().ToArray());
    }

    [Fact]
    public void ADespawnedTriggerLetsGo()
    {
        var trigger = SpawnTrigger(0);
        var box = Spawn(0, mode: BodyMode.Static);
        _h.Run(1);
        Assert.Equal([new TriggerEntered(trigger, box)], _entered.Read().ToArray());

        World.Despawn(trigger);
        _h.Run(1);

        Assert.Equal([new TriggerExited(trigger, box)], _exited.Read().ToArray());
    }

    [Fact]
    public void ManyContactsAreReadWithoutAllocating()
    {
        SpawnGround(reports: true);
        SpawnTrigger(0);
        for (var i = 0; i < 100; i++)
            Spawn(0.5f, x: (i % 40 - 20) * 1.1f, reports: true);
        _h.RunSeconds(4);
        Assert.NotEmpty(Began());

        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            _h.Run(10);
            _began.Read();
            _ended.Read();
        }));
    }

    // Metres.
    private static LocalTransform At(float x, float y) => new(new Vector3(x, y, 0));

    private static Vector3 Up(float speed) => new(0, speed, 0);

    private Entity Spawn(float y, float x = 0, bool reports = false, BodyMode mode = BodyMode.Dynamic) =>
        World.Spawn(At(x, y), new Body3D(mode) { ReportsContacts = reports }, new Collider3D(new BoxShape3D()), default(BodyVelocity3D));

    // Its top is at 0.
    private Entity SpawnGround(bool reports) => World.Spawn(
        At(0, -0.5f),
        new Body3D(BodyMode.Static) { ReportsContacts = reports },
        new Collider3D(new BoxShape3D { Size = new Vector3(100, 1, 100) }));

    private Entity SpawnTrigger(float y, uint mask = CollisionLayers.Default) =>
        World.Spawn(At(0, y), new Trigger3D(mask), new Collider3D(new BoxShape3D()));
}
