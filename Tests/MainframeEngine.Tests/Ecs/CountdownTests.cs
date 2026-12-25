using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Ecs;

/// <summary>#370: a <see cref="Countdown"/> times out in the frames a <see cref="Timer"/> node does.</summary>
public sealed class CountdownTests
{
    [Theory]
    [InlineData(1f, false, 1f / 60f)]
    [InlineData(0.25f, false, 0.03f)]
    [InlineData(0.5f, true, 1f / 60f)]
    [InlineData(0.01f, false, 0.025f)] // shorter than a frame: one timeout a frame
    public void ItTimesOutWhenTheNodeDoes(float wait, bool oneShot, float delta)
    {
        var tree = new SceneTree();
        var timer = new Timer { WaitTime = wait, OneShot = oneShot, Autostart = true };
        var node = new List<int>();
        var entity = new List<int>();
        var frame = 0;
        timer.Timeout += () => node.Add(frame);
        tree.Root.AddChild(timer);
        Countdowns.AddSystems(tree.Schedules);
        var e = tree.World.Spawn(new Countdown(wait, oneShot));
        for (; frame < 200; frame++)
        {
            tree.Tick(new GameTime { DeltaTime = delta });
            if (tree.World.Read<Countdown>(e).TimedOut)
                entity.Add(frame);
            Assert.Equal(timer.TimeLeft, tree.World.Read<Countdown>(e).TimeLeft);
        }

        Assert.NotEmpty(node);
        Assert.Equal(node, entity);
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
