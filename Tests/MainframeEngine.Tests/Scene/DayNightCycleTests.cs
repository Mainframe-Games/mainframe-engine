using System.Numerics;

namespace MainframeEngine.Tests.Scene;

public sealed class DayNightCycleTests
{
    private static (SceneTree Tree, DayNightCycle Cycle, Node Scene) Make(bool physicalSky)
    {
        var tree = new SceneTree();
        var scene = new Node3D { Name = "Scene" };
        if (physicalSky)
            scene.AddChild(new WorldEnvironment { Sky = new Sky { Mode = SkyEnvironmentType.Physical } });
        var cycle = new DayNightCycle();
        scene.AddChild(cycle);
        tree.ChangeScene(scene);
        return (tree, cycle, scene);
    }

    private static LightEnvironment Lights(SceneTree tree) => tree.Root.World3D.Lights;

    private static void At(DayNightCycle c, float hours)
    {
        c.TimeOfDay = hours;
        c.Apply();
    }

    private static object State(DirectionalLight3D l) =>
        (l.Rotation, l.Color, l.Energy, l.CastsShadows, l.SkyIlluminance);

    [Fact]
    public void SunLeadsUnlessAnotherDirectionalLightIsRegisteredFirst()
    {
        Assert.True(Make(true).Cycle.SunLeads());

        var tree = new SceneTree();
        var scene = new Node3D { Name = "Scene" };
        scene.AddChild(new DirectionalLight3D());
        var cycle = new DayNightCycle();
        scene.AddChild(cycle);
        tree.ChangeScene(scene);
        Assert.False(cycle.SunLeads());
    }

    [Fact]
    public void SunStaysFirstDirectionalLightAllDay()
    {
        var (tree, c, _) = Make(true);
        for (var h = 0f; h < 24f; h += 0.5f)
        {
            At(c, h);
            Assert.Same(c.Sun.Light, Lights(tree).DirectionalLights[0]);
        }
    }

    [Fact]
    public void ExactlyOneLightCastsShadows()
    {
        var (_, c, _) = Make(true);
        for (var h = 0f; h < 24f; h += 0.5f)
        {
            At(c, h);
            Assert.True(c.Sun.CastsShadows ^ c.Moon.CastsShadows, $"hour {h}");
        }
    }

    [Fact]
    public void ShadowsSwapNearMinusFourDegrees()
    {
        var (_, c, _) = Make(true);
        for (var h = 0f; h < 24f; h += 0.05f)
        {
            At(c, h);
            if (c.SunElevation > -3.9f) Assert.True(c.Sun.CastsShadows, $"hour {h}");
            else if (c.SunElevation < -4.1f) Assert.True(c.Moon.CastsShadows, $"hour {h}");
        }
    }

    [Fact]
    public void SunsetLightIsWarmerThanNoon()
    {
        var (_, c, _) = Make(true);
        At(c, 12f);
        var noon = c.Sun.Color.X / c.Sun.Color.Z;
        At(c, 19f);
        Assert.True(c.Sun.Color.X / c.Sun.Color.Z > noon * 2f);
    }

    [Fact]
    public void SunEnergyZeroBelowHorizonSkyKept()
    {
        var (_, c, _) = Make(true);
        At(c, 23f);
        Assert.Equal(0f, c.Sun.Energy);
        Assert.True(c.Sun.SkyIlluminance!.Value.W > 0f);
    }

    [Fact]
    public void NoStepWhileTimeIsUnchanged()
    {
        var (_, c, _) = Make(true);
        At(c, 10.5f);
        var steps = c.SunSteps;
        var sun = State(c.Sun);
        var moon = State(c.Moon);
        for (var i = 0; i < 100; i++)
            At(c, 10.5f);
        Assert.Equal(steps, c.SunSteps);
        Assert.Equal(sun, State(c.Sun));
        Assert.Equal(moon, State(c.Moon));
    }

    [Fact]
    public void StepsOnlyPastStepDegrees()
    {
        var (_, c, _) = Make(true);
        At(c, 8f);
        var steps = c.SunSteps;
        var prev = SolarPosition.SunDirection(8f, c.Latitude, c.DayOfYear, c.NorthDegrees);
        var travelled = 0f;
        for (var i = 1; i <= 400; i++)
        {
            var h = 8f + i * 0.01f;
            At(c, h);
            var d = SolarPosition.SunDirection(h, c.Latitude, c.DayOfYear, c.NorthDegrees);
            travelled += MathF.Acos(Math.Clamp(Vector3.Dot(prev, d), -1f, 1f)) * 180f / MathF.PI;
            prev = d;
        }

        // Each step overshoots by less than one 0.01 h move (0.15 deg at most).
        Assert.InRange(c.SunSteps - steps, travelled / (c.SunStepDegrees + 0.16f), travelled / c.SunStepDegrees + 1f);
    }

    [Fact]
    public void WrapAroundMidnightIsOneSmallStep()
    {
        var (_, c, _) = Make(true);
        At(c, 23.99f);
        var steps = c.SunSteps;
        var before = c.Sun.Rotation;
        At(c, 24.01f);
        Assert.InRange(c.SunSteps - steps, 0, 1);
        Assert.True(Quaternion.Dot(before, c.Sun.Rotation) is > 0.99996f or < -0.99996f);
    }

    [Fact]
    public void TimeOfDayNormalizes()
    {
        var c = new DayNightCycle();
        c.TimeOfDay = -1f;
        Assert.Equal(23f, c.TimeOfDay);
        c.TimeOfDay = 25f;
        Assert.Equal(1f, c.TimeOfDay);
        c.TimeOfDay = 48f;
        Assert.Equal(0f, c.TimeOfDay);
        c.TimeOfDay = -1e-9f;
        Assert.InRange(c.TimeOfDay, 0f, 23.999999f);
    }

    [Fact]
    public void WorksWithoutWorldEnvironment()
    {
        var (_, c, _) = Make(false);
        At(c, 12f);
        Assert.True(c.Sun.Energy > 0f);
        At(c, 0f);
        Assert.Equal(0f, c.Sun.Energy);
        Assert.True(c.Moon.Energy > 0f);
    }

    [Fact]
    public void NonPhysicalSkyStillDrivesLights()
    {
        var tree = new SceneTree();
        var scene = new Node3D();
        scene.AddChild(new WorldEnvironment { Sky = new Sky() });
        var c = new DayNightCycle();
        scene.AddChild(c);
        tree.ChangeScene(scene);
        At(c, 12f);
        Assert.True(c.Sun.Energy > 0f);
    }

    [Fact]
    public void ReaddedCycleKeepsSunFirst()
    {
        var (tree, c, scene) = Make(true);
        scene.RemoveChild(c);
        scene.AddChild(c);
        At(c, 12f);
        Assert.Same(c.Sun.Light, Lights(tree).DirectionalLights[0]);
        Assert.Equal(2, Lights(tree).DirectionalLights.Count);
    }

    [Fact]
    public void DaylightIsOneAtNoonZeroAtMidnight()
    {
        var (_, c, _) = Make(true);
        At(c, 12f);
        Assert.Equal(1f, c.Daylight);
        At(c, 0f);
        Assert.Equal(0f, c.Daylight);
        var h = 18f;
        do { At(c, h += 0.01f); } while (c.SunElevation > -3f);
        Assert.InRange(c.Daylight, 0.001f, 0.999f);
    }

    [Fact]
    public void AmbientFollowsDaylight()
    {
        var (_, c, scene) = Make(true);
        var env = (WorldEnvironment)scene.GetChild(0);
        At(c, 12f);
        Assert.Equal(1f, env.AmbientEnergy);
        At(c, 0f);
        Assert.Equal(c.NightAmbientFloor, env.AmbientEnergy, 4);
    }

    [Fact]
    public void ProcessAdvancesTimeWhenNotPaused()
    {
        var (tree, c, _) = Make(true);
        c.DayLengthSeconds = 24f;
        c.TimeOfDay = 6f;
        tree.Tick(new GameTime { DeltaTime = 0.5f, FrameCount = 1 });
        Assert.Equal(6f + tree.ProcessDeltaTime, c.TimeOfDay, 3);
    }

    [Fact]
    public void ChangedPropertiesTakeEffectWhileTimeStandsStill()
    {
        var (_, c, _) = Make(true);
        At(c, 12f);
        var sun = c.Sun.Energy;
        c.SunIlluminance = 2.4f;
        c.Apply();
        Assert.Equal(sun * 2f, c.Sun.Energy, 4);
        At(c, 0f);
        c.MoonEnergy = 0.5f;
        var moon = c.Moon.Energy;
        c.Apply();
        Assert.Equal(moon * 2f, c.Moon.Energy, 4);
        var steps = c.SunSteps;
        c.Apply();
        Assert.Equal(steps, c.SunSteps);
    }

    [Fact]
    public void MoonEnergyHasNoPopsOnALongNight()
    {
        var (_, c, _) = Make(true);
        c.DayOfYear = 355;
        At(c, 0f);
        var prev = c.Moon.Energy;
        for (var h = 0.01f; h < 24f; h += 0.01f)
        {
            At(c, h);
            Assert.True(MathF.Abs(c.Moon.Energy - prev) <= 0.05f, $"hour {h}: {prev} -> {c.Moon.Energy}");
            prev = c.Moon.Energy;
        }
    }

    [Fact]
    public void SettingAPropertyToItsValueCausesNoStep()
    {
        var (_, c, _) = Make(true);
        At(c, 10.5f);
        var steps = c.SunSteps;
        c.Latitude = c.Latitude;
        c.DayOfYear = c.DayOfYear;
        c.NorthDegrees = c.NorthDegrees;
        c.SunIlluminance = c.SunIlluminance;
        c.MoonEnergy = c.MoonEnergy;
        c.MoonColor = c.MoonColor;
        c.NightAmbientFloor = c.NightAmbientFloor;
        c.Apply();
        Assert.Equal(steps, c.SunSteps);
    }

    [Fact]
    public void DrivesTheNightSky()
    {
        var (_, c, scene) = Make(true);
        var sky = ((WorldEnvironment)scene.GetChild(0)).Sky!;
        At(c, 12f);
        Assert.Equal(0f, sky.NightFactor);
        Assert.Equal(Vector3.Zero, sky.MoonColor);
        At(c, 0f);
        Assert.Equal(1f, sky.NightFactor);
        Assert.Equal(SolarPosition.MoonDirection(0f, c.Latitude, c.DayOfYear, c.NorthDegrees), sky.MoonDirection);
        Assert.Equal(c.MoonColor * (c.Moon.Energy / c.MoonEnergy), sky.MoonColor);
    }

    [Fact]
    public void StarsTurnWithTheSun()
    {
        var (_, c, scene) = Make(true);
        c.NorthDegrees = 30f;
        var sky = ((WorldEnvironment)scene.GetChild(0)).Sky!;
        At(c, 7f);
        var r0 = sky.StarsRotation;
        var sun0 = SolarPosition.SunDirection(7f, c.Latitude, c.DayOfYear, c.NorthDegrees);
        At(c, 10f);
        // The sky turns as one: the rotation between the two steps carries the sun along its path.
        var turn = sky.StarsRotation * Quaternion.Conjugate(r0);
        var expected = SolarPosition.SunDirection(10f, c.Latitude, c.DayOfYear, c.NorthDegrees);
        Assert.True(Vector3.Distance(Vector3.Transform(sun0, turn), expected) < 1e-3f);
    }
}
