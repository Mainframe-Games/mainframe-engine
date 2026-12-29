using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Physics;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Scene;

/// <summary>
/// <see cref="SceneTree.TimeScale"/> (Godot's <c>Engine.time_scale</c>) and <c>--time-scale</c>: process and physics
/// deltas, countdowns, bodies and characters run at the scale; the number of physics steps per real second does not.
/// </summary>
[Collection(nameof(SerialBox2D))]
public sealed class TimeScaleTests : IDisposable
{
    private const float Frame = 1f / 60f;
    private readonly PhysicsHarness2D _h = new();

    public void Dispose() => _h.Dispose();

    private World World => _h.Tree.World;

    [Fact]
    public void ProcessAndPhysicsDeltasScaleButThePhysicsStepCountDoesNot()
    {
        var (frame, step) = (0.0, 0.0);
        _h.Tree.Schedules.Add(new CallSystem(Schedule.Update, world => frame = world.Resource<ScheduleTime>().Delta));
        _h.Tree.Schedules.Add(new CallSystem(Schedule.FixedUpdate, world => step = world.Resource<ScheduleTime>().Delta));
        _h.Tree.TimeScale = 8;
        var steps = _h.Tree.PhysicsFrames;
        _h.Run(15, Frame); // 0.25 s of real time

        Assert.Equal(steps + 15, _h.Tree.PhysicsFrames); // still 60 steps per real second
        Assert.Equal(8 * Frame, frame, 5);
        Assert.Equal(8 * Frame, step, 5);
        Assert.Equal(8 * Frame, _h.Tree.ProcessDeltaTime, 5);
        Assert.Equal(8 * Frame, _h.Tree.PhysicsDeltaTime, 5);
    }

    [Fact]
    public void ATwoSecondCountdownEndsAfterAQuarterSecondAtEightTimes()
    {
        Countdowns.AddSystems(_h.Tree.Schedules);
        _h.Tree.TimeScale = 8;
        var ended = 0;
        var countdown = World.Spawn(new Countdown(2f, oneShot: true));
        _h.Tree.Schedules.Add(new CallSystem(Schedule.PostUpdate, world => ended += world.Read<Countdown>(countdown).TimedOut ? 1 : 0));

        _h.Run(14, Frame); // 14/60 s real = 1.87 s game
        Assert.Equal(0, ended);
        _h.Run(2, Frame); // just past 0.25 s real = 2 s game (the countdown subtracts floats: allow one more frame)
        Assert.Equal(1, ended);
    }

    [Fact]
    public void BodiesAndCharactersMoveEightTimesAsFarPerFrame()
    {
        var falling = World.Spawn(new LocalTransform2D(new Vector2(0, -100000)), new Body2D(BodyMode.Dynamic) { LinearDamping = 0f },
            new Collider2D(new RectangleShape2D { Size = new Vector2(50) }), default(BodyVelocity2D));
        var walker = World.Spawn(new LocalTransform2D(new Vector2(5000, 0)), new Body2D(BodyMode.Kinematic), new Collider2D(new CircleShape2D { Radius = 10 }),
            new BodyVelocity2D(new Vector2(100, 0)), new Character2D { MotionMode = CharacterMotionMode2D.Floating });
        _h.Run(2, Frame); // let both settle into the space
        var start = World.Read<LocalTransform2D>(walker).Translation.X;

        _h.Tree.TimeScale = 8;
        _h.Run(15, Frame); // 0.25 s real = 2 s game
        Assert.InRange(World.Read<BodyVelocity2D>(falling).Linear.Y, 980 * 2 * 0.95f, 980 * 2.1f + 980 * 2 * Frame); // g × ~2 s of game time
        Assert.InRange(World.Read<LocalTransform2D>(walker).Translation.X - start, 195f, 205f); // 100 px/s for 2 s of game time
    }

    [Fact]
    public void TimeScaleZeroFreezesGameTimeAndBadValuesAreRejected()
    {
        Countdowns.AddSystems(_h.Tree.Schedules);
        var box = World.Spawn(new LocalTransform2D(new Vector2(0, -1000)), new Body2D(BodyMode.Dynamic), new Collider2D(new RectangleShape2D { Size = new Vector2(50) }));
        _h.Run(1, Frame);
        var held = World.Read<LocalTransform2D>(box).Translation;
        _h.Tree.TimeScale = 0;
        var countdown = World.Spawn(new Countdown(0.01f));
        _h.Run(30, Frame);
        Assert.Equal(held, World.Read<LocalTransform2D>(box).Translation);
        Assert.False(World.Read<Countdown>(countdown).TimedOut);
        _h.Tree.TimeScale = 1;
        _h.Run(1, Frame);
        Assert.True(World.Read<Countdown>(countdown).TimedOut);

        Assert.Throws<ArgumentOutOfRangeException>(() => _h.Tree.TimeScale = -1);
        Assert.Throws<ArgumentOutOfRangeException>(() => _h.Tree.TimeScale = float.NaN);
        Assert.Throws<ArgumentOutOfRangeException>(() => _h.Tree.TimeScale = float.PositiveInfinity);
    }

    [Fact]
    public void TheTimeScaleFlagReachesTheEngineOptions()
    {
        var options = GameHostOptions.Parse(["--time-scale", "8", "--fixed-fps", "60"]);
        Assert.Equal(8f, options.TimeScale);
        var engine = options.Apply(new EngineOptions { GameName = "Test" });
        Assert.Equal(8f, engine.TimeScale);
        Assert.Equal(1.0 / 60, engine.FixedDeltaTime);
        Assert.Equal((double)(1f / 60f), GameHostOptions.Parse(["--fixed-fps", "60", "--float-delta"]).Apply(new EngineOptions { GameName = "Test" }).FixedDeltaTime);
        Assert.Equal(1f, GameHostOptions.Parse([]).Apply(new EngineOptions { GameName = "Test" }).TimeScale);
        Assert.Throws<ArgumentException>(() => GameHostOptions.Parse(["--time-scale", "-2"]));
        Assert.Throws<ArgumentException>(() => GameHostOptions.Parse(["--time-scale", "fast"]));
    }
}
