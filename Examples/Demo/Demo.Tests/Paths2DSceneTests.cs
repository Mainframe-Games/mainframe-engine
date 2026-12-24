using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo.Tests;

[Collection(nameof(SerialRmlUi))]
public sealed class Paths2DSceneTests() : SceneTest("paths_2d")
{
    private float LengthOf(string follower) => Read<PathFollower2D>(follower).Curve.Value!.GetBakedLength();

    [Fact]
    public void CarsLapTheTrackTurningWithIt()
    {
        var frames = (int)MathF.Ceiling(LengthOf("car0") / Paths2DScene.CarSpeeds[0] * 60f) + 5;
        var start = Read<LocalTransform2D>("car0").Rotation;
        Tick(frames / 4);
        Assert.NotEqual(start, Read<LocalTransform2D>("car0").Rotation);
        Assert.True(Count("car0", PathStepEvent.Looped, frames) >= 1);
    }

    [Fact]
    public void TheLiftTurnsBackAtTheEnds()
    {
        var length = LengthOf("lift");
        Assert.True(Count("lift", PathStepEvent.EndReached, (int)(length / Paths2DScene.LiftSpeed * 60f * 2.2f)) >= 2);
        Assert.InRange(Read<PathFollower2D>("lift").Progress, 0f, length);
    }

    [Fact]
    public void TheGuardJoinsTheRouteAndCompletesALap()
    {
        var curve = Read<Guard2D>("guard").Route.Value!;
        var length = curve.GetBakedLength();
        Tick((int)((length + 200f) / Read<Guard2D>("guard").Speed * 60f * 1.3f));
        Assert.True(Read<Guard2D>("guard").Travelled >= length, $"walked {Read<Guard2D>("guard").Travelled} of {length}");
        var at = Read<LocalTransform2D>("guard").Translation;
        Assert.True(Vector2.Distance(curve.GetClosestPoint(at), at) < 6f);
        Assert.InRange(Vector2.Distance(Read<LocalTransform2D>("carrot").Translation, at), 20f, 50f);
    }

    [Fact]
    public void TheControlsScaleAndHoldEverything()
    {
        Panel.Set("speed", 2f);
        Tick();
        Assert.Equal(Paths2DScene.CarSpeeds[1] * 2f, Read<PathFollower2D>("car1").Speed);
        Panel.Set("paused", true);
        Tick();
        var (progress, guard) = (Read<PathFollower2D>("car1").Progress, Read<LocalTransform2D>("guard").Translation);
        Tick(10);
        Assert.Equal((progress, guard), (Read<PathFollower2D>("car1").Progress, Read<LocalTransform2D>("guard").Translation));
        Panel.Set("paused", false);
        Tick();
        Assert.Equal(Paths2DScene.CarSpeeds[1] * 2f, Read<PathFollower2D>("car1").Speed);
    }

    private int Count(string follower, PathStepEvent what, int frames)
    {
        var count = 0;
        for (var i = 0; i < frames; i++)
        {
            Tick();
            count += Read<PathFollower2D>(follower).Event == what ? 1 : 0;
        }

        return count;
    }
}
