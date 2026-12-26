namespace MainframeEngine.Tests.Water;

public class StepClockTests
{
    [Fact]
    public void EveryFrameOfTheUsualLengthTakesTheSameSteps()
    {
        var clock = new StepClock(1f / 240, 8);
        for (var i = 0; i < 100_000; i++)
            Assert.Equal(4, clock.Take(1f / 60));
    }

    [Fact]
    public void ShortFramesAddUp()
    {
        var clock = new StepClock(1.0 / 240, 8);
        var steps = 0;
        for (var i = 0; i < 1000; i++)
            steps += clock.Take(1.0 / 1000);
        Assert.InRange(steps, 239, 240);
    }

    [Fact]
    public void ALongFrameIsCutShortAndLeavesNothingOwed()
    {
        var clock = new StepClock(1.0 / 240, 8);
        Assert.Equal(8, clock.Take(1.0));
        Assert.Equal(4, clock.Take(1.0 / 60));
    }
}
