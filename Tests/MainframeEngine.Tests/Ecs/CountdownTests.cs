using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Ecs;

/// <summary>#370: when a <see cref="Countdown"/> times out.</summary>
public sealed class CountdownTests
{
    /// <summary>The time left is a double and runs out below zero, as in Godot: a second at 60 frames a second ends on the 60th (ADR 0135).</summary>
    [Theory]
    [InlineData(1f, false, 1f / 60f, 59, 119, 179)]
    [InlineData(0.25f, false, 0.03f, 8, 16, 25)]
    [InlineData(0.5f, true, 1f / 60f, 29)]
    [InlineData(0.01f, false, 0.025f, 0, 1, 2)] // shorter than a frame: one timeout a frame
    public void ItTimesOutOnTheFrameThatPassesItsTime(float wait, bool oneShot, float delta, params int[] expected)
    {
        var tree = new SceneTree();
        Countdowns.AddSystems(tree.Schedules);
        var entity = tree.World.Spawn(new Countdown(wait, oneShot));
        var frames = new List<int>();
        for (var frame = 0; frame < 180; frame++)
        {
            tree.Tick(new GameTime { DeltaTime = delta });
            if (tree.World.Read<Countdown>(entity).TimedOut)
                frames.Add(frame);
        }

        Assert.Equal(expected, frames.Take(3));
        Assert.Equal(!oneShot, tree.World.Read<Countdown>(entity).Running);
        tree.Shutdown();
    }

    [Theory]
    [InlineData(0.1, 6)]
    [InlineData(0.25, 15)]
    [InlineData(1.0, 60)]
    [InlineData(1.5, 90)]
    [InlineData(5.0, 300)]
    public void SixtyStepsAreASecondHoweverTheyRound(double wait, int steps)
    {
        var tree = new SceneTree();
        var countdown = new Countdown(wait);
        var fired = 0;
        tree.CreateTimer(wait).Timeout += () => fired++;
        for (var step = 1; step <= steps; step++)
        {
            Assert.Equal(step == steps, countdown.Advance(1.0 / 60));
            tree.Tick(new GameTime { DeltaTime = 1.0 / 60 });
            Assert.Equal(step == steps ? 1 : 0, fired);
        }

        tree.Shutdown();
    }

    [Fact]
    public void ItPausesStopsAndStartsAgain()
    {
        var countdown = new Countdown(1f, oneShot: true);
        Assert.False(countdown.Advance(0.75f));
        countdown.Paused = true;
        Assert.False(countdown.Advance(1f));
        Assert.Equal(0.25f, countdown.TimeLeft);
        countdown.Paused = false;
        Assert.True(countdown.Advance(0.5f));
        Assert.False(countdown.Running);
        Assert.False(countdown.Advance(5f));
        Assert.False(countdown.TimedOut);
        countdown.Start();
        Assert.Equal(1f, countdown.TimeLeft);
        countdown.Stop();
        Assert.False(countdown.Advance(5f));
        Assert.False(default(Countdown).Advance(1f));
    }
}
