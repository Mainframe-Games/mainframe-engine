using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Physics;

/// <summary>#374: what entities touch in 2D, told to systems as events.</summary>
[Collection(nameof(SerialBox2D))]
public sealed class EntityContacts2DTests : IDisposable
{
    private readonly PhysicsHarness2D _h = new();
    private readonly EventCursor<ContactBegan> _began;
    private readonly EventCursor<ContactEnded> _ended;
    private readonly EventCursor<TriggerEntered> _entered;
    private readonly EventCursor<TriggerExited> _exited;

    public EntityContacts2DTests()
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

        World.Get<BodyVelocity2D>(box).Linear = Up(8);
        _h.Run(10);
        Assert.Empty(Began());
        Assert.Equal([new ContactEnded(box, ground)], _ended.Read().ToArray());
    }

    [Fact]
    public void AContactTellsHowTheyMet()
    {
        var ground = SpawnGround(reports: true);
        var box = Spawn(1.5f, reports: true, x: 2);
        World.Get<BodyVelocity2D>(box).Linear = Up(-5);
        ContactBegan[] hits = [];
        for (var i = 0; i < 60 && hits.Length == 0; i++)
        {
            _h.Run(1);
            hits = _began.Read().ToArray();
        }

        var hit = Assert.Single(hits, it => it.Body == box);
        Assert.Equal(ground, hit.Other);
        Assert.Equal(-1f, hit.Normal.Y, 2); // up
        Assert.InRange(hit.Velocity.Y, 500f, 800f);
        Assert.True(hit.Impulse > 0f);
        Assert.Equal(200f, hit.Position.X, 20f);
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

        World.Get<Body2D>(box).ReportsContacts = true;
        _h.Run(2);
        Assert.Equal([new ContactBegan(box, ground)], Began());

        World.Get<Body2D>(box).ReportsContacts = false;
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
        World.Get<Body2D>(noticed).Layer = 2;

        _h.Run(2);
        Assert.Equal([new TriggerEntered(trigger, noticed)], _entered.Read().ToArray());

        World.Get<Trigger2D>(trigger).Mask = 1;
        _h.Run(1);
        Assert.Equal([new TriggerEntered(trigger, other)], _entered.Read().ToArray());
        Assert.Equal([new TriggerExited(trigger, noticed)], _exited.Read().ToArray());
    }

    [Fact]
    public void ATriggerGoesWithItsParentAndDoesNotNoticeItself()
    {
        var target = Spawn(0, x: 10, mode: BodyMode.Static);
        var carrier = World.Spawn(At(0, 0), default(GlobalTransform2D));
        var trigger = SpawnTrigger(0);
        World.Add(trigger, new Body2D(BodyMode.Kinematic));
        World.Add(trigger, new Parent(carrier));
        World.Add(trigger, default(GlobalTransform2D));

        _h.Run(3);
        Assert.Empty(_entered.Read().ToArray());

        World.Get<LocalTransform2D>(carrier) = At(10, 0);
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

        PhysicsSpace2D.MeasureLibraryAllocations = true;
        try
        {
            Assert.Equal(0, AllocationGate.SmallestWindow(
                () =>
                {
                    _h.Run(10);
                    _began.Read();
                    _ended.Read();
                },
                excluded: () => _h.Space.LibraryAllocatedBytes));
        }
        finally
        {
            PhysicsSpace2D.MeasureLibraryAllocations = false;
        }
    }

    // Metres, with Y up, as in the tests of 3D: 100 pixels each, Y down.
    private static LocalTransform2D At(float x, float y) => new(new Vector2(x, -y) * 100);

    private static Vector2 Up(float speed) => new(0, speed * -100);

    private Entity Spawn(float y, float x = 0, bool reports = false, BodyMode mode = BodyMode.Dynamic) =>
        World.Spawn(At(x, y), new Body2D(mode) { ReportsContacts = reports }, new Collider2D(Box(1, 1)), default(BodyVelocity2D));

    private static RectangleShape2D Box(float width, float height) => new() { Size = new Vector2(width, height) * 100 };

    // Its top is at 0.
    private Entity SpawnGround(bool reports) =>
        World.Spawn(At(0, -0.5f), new Body2D(BodyMode.Static) { ReportsContacts = reports }, new Collider2D(Box(100, 1)));

    private Entity SpawnTrigger(float y, uint mask = CollisionLayers.Default) =>
        World.Spawn(At(0, y), new Trigger2D(mask), new Collider2D(Box(1, 1)));
}
