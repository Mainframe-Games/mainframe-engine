using MainframeEngine.Ecs;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Crash;

/// <summary>
/// The exception filter around systems (G15): an exception that leaves one is noted with the system and its schedule before the
/// stack unwinds, and propagates unchanged (same object, type and stack), so <c>Tick</c> still throws.
/// </summary>
public sealed class SystemExceptionFilterTests
{
    private static GameTime Frame => new() { DeltaTime = 1f / 60f, FrameCount = 1 };

    private static Exception? s_thrown;

    private static void Fail(World world)
    {
        s_thrown = new InvalidOperationException("thrown in a system");
        throw s_thrown;
    }

    private static (Exception Caught, string System) Run(Schedule schedule)
    {
        var tree = new SceneTree();
        var system = new CallSystem(schedule, Fail);
        tree.Schedules.Add(system);
        try
        {
            return (Assert.ThrowsAny<Exception>(() => tree.Tick(Frame)), system.Name);
        }
        finally
        {
            tree.Shutdown();
        }
    }

    [Theory]
    [InlineData(nameof(Schedule.Update))]
    [InlineData(nameof(Schedule.FixedUpdate))]
    public void TickThrowsTheSameExceptionAndNotesTheSystem(string schedule)
    {
        var (caught, system) = Run(Enum.Parse<Schedule>(schedule));

        Assert.Same(s_thrown, caught);
        Assert.Contains(nameof(Fail), caught.StackTrace, StringComparison.Ordinal); // the throw site's stack is intact
        Assert.Equal(new CrashContext.SystemNote(system, schedule), CrashContext.SystemOf(caught));
    }

    [Fact]
    public void AWrappedExceptionStillFindsItsSystem()
    {
        var (caught, system) = Run(Schedule.Update);
        var wrapped = new AggregateException(new InvalidOperationException("outer", caught));

        Assert.Equal(system, CrashContext.SystemOf(wrapped)!.System);
        Assert.Null(CrashContext.SystemOf(new InvalidOperationException("never thrown in a system")));
    }
}
