using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Tests.Scene;

/// <summary>#377: a <see cref="DayCycle"/> gives its two lights and the environment what <see cref="DayNightCycle"/> gives its nodes.</summary>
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

    [Fact]
    public void TheLightsAreThoseOfTheNodeAllDay()
    {
        var other = new SceneTree();
        var node = new DayNightCycle { DayOfYear = 100, NorthDegrees = 20f, MoonEnergy = 0.6f };
        var scene = new Node3D();
        scene.AddChild(new WorldEnvironment { Sky = new Sky { Mode = SkyEnvironmentType.Physical } });
        scene.AddChild(node);
        other.ChangeScene(scene);
        var environment = PhysicalSky();
        World.SetResource(environment);
        World.Spawn(LocalTransform.Identity, new DirectionalLightSource()); // the sun comes before it all the same
        var day = Spawn(DayCycle.From(node));

        for (var hour = 0f; hour < 24f; hour += 1.5f)
        {
            node.TimeOfDay = hour;
            node.Apply();
            other.Tick(new GameTime());
            World.Get<DayCycle>(day).TimeOfDay = hour;
            Tick();

            var cycle = World.Read<DayCycle>(day);
            Assert.Equal((node.SunElevation, node.Daylight), (cycle.SunElevation, cycle.Daylight));
            Same(node.Sun, cycle.Sun);
            Same(node.Moon, cycle.Moon);
            var settings = other.Root.World3D.Environment!.Settings;
            Assert.Equal(settings.AmbientEnergy, environment.AmbientEnergy);
            Assert.Equal((settings.Sky!.MoonDirection, settings.Sky.MoonColor), (environment.Sky!.MoonDirection, environment.Sky.MoonColor));

            var first = _tree.Root.World3D.Lights.DirectionalLights[0];
            var sun = (DirectionalLight)node.Sun.Light;
            Assert.Equal(sun.SkyIlluminance, first.SkyIlluminance);
            Assert.Equal(sun.Direction.X, first.Direction.X, 1e-4f);
            Assert.Equal(sun.Direction.Y, first.Direction.Y, 1e-4f);
        }

        other.Shutdown();

        void Same(DirectionalLight3D expected, Entity entity)
        {
            var light = World.Read<DirectionalLightSource>(entity);
            Assert.Equal((expected.Color, expected.Energy, expected.CastsShadows), (light.Color, light.Energy, light.Shadow.Casts));
            Assert.True(MathF.Abs(Quaternion.Dot(expected.Rotation, World.Read<LocalTransform>(entity).Rotation)) > 0.99999f);
        }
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
