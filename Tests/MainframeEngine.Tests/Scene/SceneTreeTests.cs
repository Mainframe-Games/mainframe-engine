using MainframeEngine.Ecs;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Scene;

/// <summary>One frame of the tree: fixed steps, timers, systems, deferred calls.</summary>
public sealed class SceneTreeTests : IDisposable
{
    private readonly SceneTree _tree = new();
    private readonly List<string> _log = [];
    private readonly List<double> _steps = [];

    public void Dispose() => _tree.Shutdown();

    private static GameTime Frame(double dt = 1.0 / 60) => new() { DeltaTime = dt, FrameCount = 1 };

    private void On(Schedule schedule, Action<World> run) => _tree.Schedules.Add(new CallSystem(schedule, run));

    private void RecordSteps() => On(Schedule.FixedUpdate, world => _steps.Add(world.Resource<ScheduleTime>().Delta));

    private sealed class CountingStepServer : IFixedStepServer
    {
        public int Steps { get; private set; }

        public void FixedStep(double delta) => Steps++;

        public void Dispose()
        {
        }
    }

    [Fact]
    public void PhysicsUsesAFixedStepAccumulator()
    {
        RecordSteps();

        _tree.Tick(Frame(1f / 60f));
        Assert.Single(_steps);

        _tree.Tick(Frame(1f / 120f)); // half a step: no physics this frame
        Assert.Single(_steps);
        Assert.Equal(1f / 120f, _tree.ProcessDeltaTime, 1e-6f); // nothing dropped: Update gets the frame's delta
        Assert.InRange(_tree.PhysicsInterpolationFraction, 0.49f, 0.51f);

        _tree.Tick(Frame(1f / 120f)); // completes the step
        Assert.Equal(2, _steps.Count);
        Assert.All(_steps, d => Assert.Equal(1f / 60f, d, 1e-6f));

        _tree.Tick(Frame(3f / 60f)); // three steps
        Assert.Equal(5, _steps.Count);
        Assert.Equal(5ul, _tree.PhysicsFrames);
        Assert.Equal(4ul, _tree.ProcessFrames);
    }

    [Fact]
    public void TheClockOfTheGameIsTheSumOfItsSteps()
    {
        var (update, step) = (default(ScheduleTime), default(ScheduleTime));
        On(Schedule.Update, world => update = world.Resource<ScheduleTime>());
        On(Schedule.FixedUpdate, world => step = world.Resource<ScheduleTime>());

        for (var i = 0; i < 6; i++)
            _tree.Tick(Frame(1.0 / 120));
        Assert.Equal(6 / 120.0, update.Elapsed, 1e-12);
        Assert.Equal(3 / 60.0, step.Elapsed, 1e-12);
        Assert.Equal((6ul, 3ul), (update.Tick, step.Tick));

        _tree.Paused = true; // no time passes
        _tree.Tick(Frame(0.1));
        Assert.Equal(6 / 120.0, _tree.GameSeconds, 1e-12);

        (_tree.Paused, _tree.TimeScale) = (false, 2f);
        _tree.Tick(Frame());
        Assert.Equal((6 / 120.0) + (2 / 60.0), update.Elapsed, 1e-12);
        Assert.Equal(7ul, update.Tick);
        Assert.Equal(update.Elapsed, _tree.GameSeconds);
        Assert.Equal(1.0 / 60 * 2, update.Delta);
    }

    [Fact]
    public void PhysicsClampsLongFramesAndCapsSubsteps()
    {
        RecordSteps();

        _tree.Tick(Frame(10f)); // clamped to 0.25 s = 15 steps, capped at 5
        Assert.Equal(5, _steps.Count);
        // Update sees only the time physics ran (Godot drops the skipped steps from process_step too).
        Assert.Equal(5f / 60f, _tree.ProcessDeltaTime, 1e-5f);

        // The backlog is dropped, not carried into the next frames.
        _tree.Tick(Frame(0));
        Assert.Equal(5, _steps.Count);

        _tree.PhysicsTicksPerSecond = 30;
        _tree.Tick(Frame(1f / 30f));
        Assert.Equal(1f / 30f, _steps[^1], 1e-6f);
    }

    [Fact]
    public void FixedDeltaEqualToTheStepAlwaysStepsOnce()
    {
        RecordSteps();
        for (var i = 0; i < 1000; i++)
            _tree.Tick(Frame(1f / 60f));
        Assert.Equal(1000, _steps.Count);
    }

    [Fact]
    public void APausedTreeStillExtractsButNeitherUpdatesNorSteps()
    {
        var server = new CountingStepServer();
        _tree.Servers.Register(server);
        On(Schedule.FixedUpdate, _ => _log.Add("fixed"));
        On(Schedule.Update, _ => _log.Add("update"));
        On(Schedule.Extract, _ => _log.Add("extract"));

        _tree.Tick(Frame());
        Assert.Equal(["fixed", "update", "extract"], _log);
        Assert.Equal(1, server.Steps);

        _tree.Paused = true;
        _log.Clear();
        _tree.Tick(Frame());
        Assert.Equal(["extract"], _log);
        Assert.Equal(1, server.Steps);
    }

    [Fact]
    public void DeferredCallsRunBeforeAndAfterTheSystemsInOrder()
    {
        On(Schedule.Update, _ =>
        {
            _log.Add("update");
            _tree.CallDeferred(() => _log.Add("deferred 1"));
            _tree.CallDeferred(static s => ((List<string>)s!).Add("deferred 2"), _log);
            _tree.CallDeferred(() =>
            {
                _log.Add("deferred 3");
                _tree.CallDeferred(() => _log.Add("queued during flush"));
            });
        });
        _tree.CallDeferred(() => _log.Add("before the frame"));

        _tree.Tick(Frame(0));

        Assert.Equal(["before the frame", "update", "deferred 1", "deferred 2", "deferred 3", "queued during flush"], _log);
    }

    [Fact]
    public void CallsDeferredByAFixedStepRunBeforeUpdateLikeGodotsMessageQueue()
    {
        On(Schedule.FixedUpdate, _ => _tree.CallDeferred(() => _log.Add("deferred by the step")));
        On(Schedule.Update, _ => _log.Add("update"));

        _tree.Tick(Frame());

        Assert.Equal(["deferred by the step", "update"], _log);
    }

    [Fact]
    public void TimersFireOnceAndRespectPause()
    {
        var fired = 0;
        var timer = _tree.CreateTimer(0.05f, processAlways: false);
        timer.Timeout += () => fired++;

        _tree.Tick(Frame(0.03f));
        Assert.Equal(0, fired);
        _tree.Paused = true;
        _tree.Tick(Frame(0.03f));
        Assert.Equal(0, fired);
        _tree.Paused = false;
        _tree.Tick(Frame(0.03f));
        Assert.Equal(1, fired);
        _tree.Tick(Frame(1f));
        Assert.Equal(1, fired);
    }

    [Fact]
    public void ProcessFrameEventsFire()
    {
        int process = 0, physics = 0;
        _tree.ProcessFrame += () => process++;
        _tree.PhysicsFrame += () => physics++;
        _tree.Tick(Frame(2f / 60f));
        Assert.Equal(1, process);
        Assert.Equal(2, physics);
        Assert.Equal(1ul, _tree.ProcessFrames);
    }

    [Fact]
    public void ShutdownEndsTheWorldAndRejectsFurtherTicks()
    {
        var tree = new SceneTree();
        var world = tree.World;
        world.Spawn(new LocalTransform(System.Numerics.Vector3.Zero));
        tree.Shutdown();

        Assert.Throws<ObjectDisposedException>(() => tree.Tick(Frame()));
        Assert.Throws<ObjectDisposedException>(() => world.Spawn());
        tree.Shutdown(); // idempotent
    }
}
