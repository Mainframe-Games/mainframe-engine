using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Scene;

/// <summary>#377: a <see cref="DayCycle"/> turns, colours and dims its two lights, and gives the environment its night.</summary>
public sealed class DayCycleTests : IDisposable
{
    private readonly SceneTree _tree = new();

    public void Dispose() => _tree.Shutdown();

    private World World => _tree.World;

    private void Tick(float delta = 1f / 60f) => _tree.Tick(new GameTime { DeltaTime = delta });

    private Entity Spawn(DayCycle day)
    {
        day.Sun = World.Spawn(LocalTransform.Identity, new DirectionalLightSource());
        day.Moon = World.Spawn(LocalTransform.Identity, new DirectionalLightSource());
        return World.Spawn(day);
    }

    private static SceneEnvironment PhysicalSky() => new() { Sky = new Sky { Mode = SkyEnvironmentType.Physical } };

    private DayCycle At(Entity day, float hours)
    {
        World.Get<DayCycle>(day).TimeOfDay = hours;
        Tick();
        return World.Read<DayCycle>(day);
    }

    private DirectionalLightSource Light(Entity light) => World.Read<DirectionalLightSource>(light);

    [Fact]
    public void AllDayTheSunIsFirstAndTheHigherLightCastsTheShadows()
    {
        World.SetResource(PhysicalSky());
        World.Spawn(LocalTransform.Identity, new DirectionalLightSource { SkyIlluminance = new Vector4(9f) }); // the sun comes before it all the same
        var day = Spawn(new DayCycle());
        for (var hours = 0f; hours < 24f; hours += 0.5f)
        {
            var cycle = At(day, hours);
            Assert.Equal(3, _tree.Root.World3D.Lights.DirectionalLights.Count);
            var first = _tree.Root.World3D.Lights.DirectionalLights[0];
            Assert.Equal(new Vector4(1f, 1f, 1f, cycle.SunIlluminance), first.SkyIlluminance);
            var towards = SolarPosition.SunDirection(hours, cycle.Latitude, cycle.DayOfYear, cycle.NorthDegrees);
            Assert.True(Vector3.Distance(-towards, first.Direction) < 1e-3f, $"hour {hours}");
            var (sun, moon) = (Light(cycle.Sun), Light(cycle.Moon));
            Assert.True(sun.Shadow.Casts ^ moon.Shadow.Casts, $"hour {hours}");
            Assert.True(MathF.Abs(cycle.SunElevation + 4f) < 0.1f || sun.Shadow.Casts == cycle.SunElevation > -4f, $"hour {hours}"); // they swap 4 degrees below the horizon
        }
    }

    // As floats, the step of a fast frame was lost at once in the hours, and a long day never went on.
    [Fact]
    public void ALongDayPassesAtAnyFrameRate()
    {
        const double year = 365 * 86400.0;
        var day = Spawn(new DayCycle { DayLengthSeconds = year, TimeOfDay = 23 });
        for (var i = 0; i < 1000; i++)
            _tree.Tick(new GameTime { DeltaTime = 1.0 / 1000 });

        Assert.Equal(23 + (24 / year), World.Read<DayCycle>(day).TimeOfDay, 1e-11);
    }

    [Fact]
    public void TheSunReddensAndGoesOutAtTheHorizon()
    {
        World.SetResource(PhysicalSky());
        var day = Spawn(new DayCycle());
        var noon = Light(At(day, 12f).Sun);
        Assert.Equal(1f, World.Read<DayCycle>(day).Daylight);
        var evening = Light(At(day, 19f).Sun);
        Assert.True(evening.Color.X / evening.Color.Z > 2f * noon.Color.X / noon.Color.Z);
        var night = Light(At(day, 23f).Sun);
        Assert.Equal(0f, night.Energy);
        Assert.True(night.SkyIlluminance!.Value.W > 0f); // the sky dims by itself

        var hours = 18f;
        while (At(day, hours += 0.02f).SunElevation > -3f)
        {
        }

        Assert.InRange(World.Read<DayCycle>(day).Daylight, 0.001f, 0.999f);
        Assert.Equal(0f, At(day, 0f).Daylight);
    }

    [Fact]
    public void TheMoonRisesWithoutAPopOnALongNight()
    {
        var day = Spawn(new DayCycle { DayOfYear = 355 }); // and without a sky
        var last = Light(At(day, 0f).Moon).Energy;
        Assert.True(last > 0f);
        for (var hours = 0.01f; hours < 24f; hours += 0.01f)
        {
            var energy = Light(At(day, hours).Moon).Energy;
            Assert.True(MathF.Abs(energy - last) <= 0.05f, $"hour {hours}: {last} -> {energy}");
            last = energy;
        }
    }

    [Fact]
    public void AStepIsOneForEveryStepDegreesAndMidnightIsNoJump()
    {
        var day = Spawn(new DayCycle());
        var first = At(day, 8f);
        var last = SolarPosition.SunDirection(8f, first.Latitude, first.DayOfYear, first.NorthDegrees);
        var travelled = 0f;
        for (var i = 1; i <= 400; i++)
        {
            var hours = 8f + i * 0.01f;
            At(day, hours);
            var direction = SolarPosition.SunDirection(hours, first.Latitude, first.DayOfYear, first.NorthDegrees);
            travelled += float.RadiansToDegrees(MathF.Acos(Math.Clamp(Vector3.Dot(last, direction), -1f, 1f)));
            last = direction;
        }

        // Each step overshoots by less than one 0.01 h move (0.15 degrees at most).
        var steps = World.Read<DayCycle>(day).SunSteps - first.SunSteps;
        Assert.InRange(steps, travelled / (first.SunStepDegrees + 0.16f), travelled / first.SunStepDegrees + 1f);

        var before = At(day, 23.99f);
        var turn = World.Read<LocalTransform>(before.Sun).Rotation;
        var after = At(day, 24.01f); // over 24 is the next day
        Assert.InRange(after.SunSteps - before.SunSteps, 0, 1);
        Assert.True(MathF.Abs(Quaternion.Dot(turn, World.Read<LocalTransform>(after.Sun).Rotation)) > 0.99996f);
        Assert.Equal((23.0, 1.0, 0.0), (DayCycle.Wrap(-1), DayCycle.Wrap(25), DayCycle.Wrap(48)));
        Assert.InRange(DayCycle.Wrap(-1e-20), 0, Math.BitDecrement(24.0));
    }

    [Fact]
    public void WhatIsSetTakesEffectWhileTheClockStands()
    {
        World.SetResource(PhysicalSky());
        var day = Spawn(new DayCycle());
        var cycle = At(day, 12f);
        var sun = Light(cycle.Sun).Energy;
        World.Get<DayCycle>(day).SunIlluminance *= 2f;
        Tick();
        Assert.Equal(sun * 2f, Light(cycle.Sun).Energy, 4);
        At(day, 0f);
        var moon = Light(cycle.Moon).Energy;
        World.Get<DayCycle>(day).MoonEnergy *= 2f;
        Tick();
        Assert.Equal(moon * 2f, Light(cycle.Moon).Energy, 4);
        var steps = World.Read<DayCycle>(day).SunSteps;
        Tick();
        Assert.Equal(steps, World.Read<DayCycle>(day).SunSteps);
    }

    [Fact]
    public void TheEnvironmentHasItsNight()
    {
        var environment = PhysicalSky();
        var sky = environment.Sky!;
        World.SetResource(environment);
        var day = Spawn(new DayCycle { NorthDegrees = 30f });
        At(day, 12f);
        Assert.Equal((1f, 0f, Vector3.Zero), (environment.AmbientEnergy, sky.NightFactor, sky.MoonColor));
        var night = At(day, 0f);
        Assert.Equal(night.NightAmbientFloor, environment.AmbientEnergy, 4);
        Assert.Equal(1f, sky.NightFactor);
        Assert.Equal(SolarPosition.MoonDirection(0f, night.Latitude, night.DayOfYear, night.NorthDegrees), sky.MoonDirection);
        Assert.True(Vector3.Distance(night.MoonColor * (Light(night.Moon).Energy / night.MoonEnergy), sky.MoonColor) < 1e-5f);

        // The sky turns as one: the stars' turn between two steps carries the sun along its path.
        At(day, 7f);
        var stars = sky.StarsRotation;
        At(day, 10f);
        var turn = sky.StarsRotation * Quaternion.Conjugate(stars);
        Vector3 Sun(float hours) => SolarPosition.SunDirection(hours, night.Latitude, night.DayOfYear, night.NorthDegrees);
        Assert.True(Vector3.Distance(Vector3.Transform(Sun(7f), turn), Sun(10f)) < 1e-3f);
    }

    [Fact]
    public void ASkyThatIsNotPhysicalStillHasLights()
    {
        World.SetResource(new SceneEnvironment { Sky = new Sky() });
        var day = Spawn(new DayCycle());
        Assert.True(Light(At(day, 12f).Sun).Energy > 0f);
    }

    [Fact]
    public void TimePassesInStepsAndNotWhilePaused()
    {
        World.SetResource(PhysicalSky());
        var day = Spawn(new DayCycle { DayLengthSeconds = 24f, SunStepDegrees = 5f });
        Tick(0f);
        Assert.Equal(1, World.Read<DayCycle>(day).SunSteps);
        Tick(0.01f); // 36 s of the day
        Assert.Equal(1, World.Read<DayCycle>(day).SunSteps);
        for (var i = 0; i < 20; i++)
            Tick(0.05f);
        Assert.Equal(13.01f, World.Read<DayCycle>(day).TimeOfDay, 1e-3f);
        Assert.InRange(World.Read<DayCycle>(day).SunSteps, 2, 5);

        _tree.Paused = true;
        var steps = World.Read<DayCycle>(day).SunSteps;
        Tick(1f);
        Assert.Equal(13.01f, World.Read<DayCycle>(day).TimeOfDay, 1e-3f);
        World.Get<DayCycle>(day).TimeOfDay = 20f; // but it can be set
        Tick(1f);
        Assert.Equal((20f, steps + 1), (World.Read<DayCycle>(day).TimeOfDay, World.Read<DayCycle>(day).SunSteps));
    }

    [Fact]
    public void AProbeThatFollowsTheSunIsCapturedWhenItMoves()
    {
        var day = Spawn(new DayCycle());
        World.Spawn(new LocalTransform(Vector3.Zero), new ReflectionProbe { FollowsSun = true });
        World.Spawn(new LocalTransform(Vector3.One), new ReflectionProbe());
        Tick();
        var probes = _tree.Root.World3D.ReflectionProbeList;
        Assert.Equal(2, probes.Count);
        foreach (var probe in probes)
            probe.CapturePending = false; // as the renderer does
        Tick();
        Assert.All(probes, probe => Assert.False(probe.CapturePending));
        World.Get<DayCycle>(day).TimeOfDay = 15f;
        Tick();
        Assert.True(Assert.Single(probes, probe => probe.CapturePending).Center == Vector3.Zero);
    }

    [Fact]
    public void ACycleWithoutLightsOrSkyIsNoError()
    {
        var day = World.Spawn(new DayCycle { TimeOfDay = 0f });
        Tick();
        Assert.True(World.Read<DayCycle>(day).SunElevation < 0f);
    }

    [Fact]
    public void ARunningDayAllocatesNothing()
    {
        World.SetResource(PhysicalSky());
        Spawn(new DayCycle { DayLengthSeconds = 4f });
        World.Spawn(new LocalTransform(Vector3.Zero), new ReflectionProbe { FollowsSun = true });
        void Frames()
        {
            for (var i = 0; i < 20; i++)
                Tick();
        }

        Frames();
        Assert.Equal(0, AllocationGate.SmallestWindow(Frames));
    }
}
