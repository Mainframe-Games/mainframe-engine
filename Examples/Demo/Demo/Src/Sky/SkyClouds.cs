using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>On the page with the controls of the sky.</summary>
[Component]
public struct SkyPanel;

/// <summary>The Sky &amp; Clouds scene's controls: time of day, cloud coverage, wind speed and the shadows' strength.</summary>
public static partial class SkyClouds
{
    public const float StartHour = 9.5f, StartCoverage = 0.4f, StartWind = 40f;

    private static readonly StringName s_time = "time", s_coverage = "coverage", s_wind = "wind", s_shadows = "shadows";

    [System]
    [With(typeof(SkyPanel))]
    private static void SetSky(Entity page, ResMut<UiPages> pages, ResMut<SceneEnvironment> environment)
    {
        if (environment.Value?.Sky is not { } sky)
            return;
        var values = pages.Value[page];
        sky.CloudCoverage = values.Get(s_coverage, StartCoverage);
        sky.CloudWindSpeed = values.Get(s_wind, StartWind);
        sky.CloudShadowStrength = values.Get(s_shadows, 1f);
    }

    [System]
    private static void SetHour(ref DayCycle day, ResMut<UiPages> pages, Res<SceneEntities> scene)
    {
        if (scene.Value.Find("panel") is { IsNull: false } page)
            day.TimeOfDay = pages.Value[page].Get(s_time, StartHour);
    }
}
