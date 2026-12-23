using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Ecs;

public readonly record struct Hit(int Number);

public sealed record Said(string Text);

public struct HitLog()
{
    public List<int> Update = [];
    public List<int> Fixed = [];
}

public struct HitCount
{
    public int Value;
}

public struct HitSource
{
    public int PerRun;
    public int Next;
}

public static partial class HitSystems
{
    [System]
    private static void Shoot(ResMut<HitSource> source, EventWriter<Hit> hits)
    {
        for (var i = 0; i < source.Value.PerRun; i++)
            hits.Send(new Hit(source.Value.Next++));
    }

    [System, After(typeof(HitSystems), nameof(Shoot))]
    private static void Log(EventReader<Hit> hits, ResMut<HitLog> log)
    {
        foreach (ref readonly var hit in hits)
            log.Value.Update.Add(hit.Number);
    }

    [System(Schedule.FixedUpdate)]
    private static void LogFixed(EventReader<Hit> hits, ResMut<HitLog> log)
    {
        foreach (ref readonly var hit in hits)
            log.Value.Fixed.Add(hit.Number);
    }
}

public static partial class HitCountSystems
{
    [System]
    private static void Count(ref HitCount count, EventReader<Hit> hits) => count.Value += hits.Count;
}

/// <summary>Events (docs/engine/ecs.md#events): each system sees each once, whichever schedule it runs in.</summary>
public sealed class EventsTests : IDisposable
{
    private readonly World _world = new();
    private readonly JobScheduler _jobs = new(2, "Test job worker");
    private readonly Schedules _schedules;

    public EventsTests() => _schedules = new Schedules(_world, _jobs);

    public void Dispose()
    {
        _jobs.Dispose();
        _world.Dispose();
    }

    [Fact]
    public void EachSystemSeesEachEventOnce()
    {
        HitSystems.AddSystems(_schedules);
        _world.SetResource(new HitSource { PerRun = 2 });
        _world.SetResource(new HitLog());
        _world.SendEvent(new Hit(100)); // before anything has run

        _schedules.Run(Schedule.Update);
        ref var log = ref _world.Resource<HitLog>();
        Assert.Equal([100, 0, 1], log.Update); // the writer's in the same run

        _schedules.Run(Schedule.Update); // two frames without a physics step
        _schedules.Run(Schedule.FixedUpdate);
        _schedules.Run(Schedule.FixedUpdate); // and one with two
        Assert.Equal([100, 0, 1, 2, 3], log.Update);
        Assert.Equal(log.Update, log.Fixed);
    }

    [Fact]
    public void EveryEntityOfASystemSeesTheSameEvents()
    {
        HitCountSystems.AddSystems(_schedules);
        for (var i = 0; i < 20_000; i++) // many jobs
            _world.Spawn(new HitCount());
        for (var i = 0; i < 3; i++)
            _world.SendEvent(new Hit(i));

        _schedules.Run(Schedule.Update);
        _schedules.Run(Schedule.Update);
        _world.SendEvent(new Hit(3));
        _schedules.Run(Schedule.Update);

        foreach (var chunk in _world.Query<HitCount>())
        {
            foreach (ref readonly var count in chunk.ReadColumn<HitCount>())
                Assert.Equal(4, count.Value);
        }
    }

    [Fact]
    public void EventsOfASystemWithoutEntitiesAreOver()
    {
        HitCountSystems.AddSystems(_schedules);
        _world.SendEvent(new Hit(0));
        _schedules.Run(Schedule.Update);
        Assert.True(_world.EventsOf<Hit>().From(_world.EventsOf<Hit>().Next).IsEmpty);

        var late = _world.Spawn(new HitCount());
        _schedules.Run(Schedule.Update);

        Assert.Equal(0, _world.Read<HitCount>(late).Value);
    }

    [Fact]
    public void CodeOutsideSystemsReadsWithACursor()
    {
        _world.SendEvent(new Said("nobody listens"));
        using var cursor = _world.ReadEvents<Said>();
        Assert.True(cursor.Read().IsEmpty);

        _world.SendEvent(new Said("a"));
        _world.SendEvent(new Said("b"));
        Assert.Equal(["a", "b"], cursor.Read().ToArray().Select(static s => s.Text));
        Assert.True(cursor.Read().IsEmpty);

        cursor.Dispose();
        _world.SendEvent(new Said("c"));
        Assert.Throws<ObjectDisposedException>(() => cursor.Read().Length);
    }

    [Fact]
    public void SeenEventsAreLetGo()
    {
        using var fast = _world.ReadEvents<Said>();
        using var slow = _world.ReadEvents<Said>();
        var events = _world.EventsOf<Said>();
        for (var i = 0; i < 1000; i++)
        {
            _world.SendEvent(new Said(i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            fast.Read();
        }

        Assert.Equal(1000, slow.Read().Length);
        events.Trim();
        Assert.Equal(1000, events.Next);
        Assert.True(events.From(1000).IsEmpty);
        _world.SendEvent(new Said("last"));
        Assert.Equal("last", Assert.Single(slow.Read().ToArray()).Text);
    }

    [Fact]
    public void WritersAndReadersWaitForEachOther()
    {
        HitSystems.AddSystems(_schedules);
        HitCountSystems.AddSystems(_schedules);
        const string Of = "MainframeEngine.Tests.Ecs.";
        Assert.Equal($"{Of}HitCountSystems.Count\n{Of}HitSystems.Shoot <- {Of}HitCountSystems.Count\n{Of}HitSystems.Log <- {Of}HitSystems.Shoot\n",
            _schedules.Describe(Schedule.Update));
    }

    [Fact]
    public void EventsAllocateNothingOnceWarm()
    {
        HitCountSystems.AddSystems(_schedules);
        _world.Spawn(new HitCount());
        Frame();

        Assert.Equal(0, AllocationGate.SmallestWindow(Frame));

        void Frame()
        {
            for (var i = 0; i < 100; i++)
                _world.SendEvent(new Hit(i));
            _schedules.Run(Schedule.Update);
        }
    }
}
