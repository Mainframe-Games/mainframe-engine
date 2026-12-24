using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo.Tests;

[Collection(nameof(SerialRmlUi))]
public sealed class SkyCloudsSceneTests() : SceneTest("sky_clouds")
{
    private Sky Sky => World.Resource<SceneEnvironment>().Sky!;

    [Fact]
    public void ThePhysicalSkyHasCloudsThatTheWindDrifts()
    {
        Assert.Equal(SkyEnvironmentType.Physical, Sky.Mode);
        Assert.True(Sky.CloudsActive);
        var before = Sky.CloudOffset;
        Tick(30);
        Assert.NotEqual(before, Sky.CloudOffset);
    }

    [Fact]
    public void TheControlsSetTheHourAndTheClouds()
    {
        var morning = Read<DayCycle>("day").SunElevation;
        Assert.True(Read<DirectionalLightSource>("sun").Shadow.Casts);
        Panel.Set("time", 23f);
        Panel.Set("coverage", 0.8f);
        Panel.Set("wind", 100f);
        Panel.Set("shadows", 0.5f);
        Tick();
        Assert.True(morning > 30f && Read<DayCycle>("day").SunElevation < 0f);
        Assert.True(Read<DirectionalLightSource>("moon").Shadow.Casts);
        Assert.Equal((0.8f, 100f, 0.5f), (Sky.CloudCoverage, Sky.CloudWindSpeed, Sky.CloudShadowStrength));
    }
}
