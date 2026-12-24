using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>A light that a switch of the page turns on and off.</summary>
[Component]
public struct Switched
{
    /// <summary>It is one of the lamps, not the sun.</summary>
    public bool Lamp;

    /// <summary>Its energy while it is on.</summary>
    public float Energy;
}

/// <summary>The Basic 3D scene's controls: holding the camera, the switches of the sun and the lamps, and the exposure.</summary>
public static partial class Basic3D
{
    private static readonly StringName s_paused = "paused", s_sun = "sun", s_lamps = "lamps", s_exposure = "exposure";

    [System]
    private static void SwitchSun(ref DirectionalLightSource light, in Switched on, ResMut<UiPages> pages, Res<SceneEntities> scene) =>
        light.Energy = IsOn(on, pages.Value[scene.Value["panel"]]) ? on.Energy : 0f;

    [System]
    private static void SwitchOmni(ref OmniLightSource light, in Switched on, ResMut<UiPages> pages, Res<SceneEntities> scene) =>
        light.Energy = IsOn(on, pages.Value[scene.Value["panel"]]) ? on.Energy : 0f;

    [System]
    private static void SwitchSpot(ref SpotLightSource light, in Switched on, ResMut<UiPages> pages, Res<SceneEntities> scene) =>
        light.Energy = IsOn(on, pages.Value[scene.Value["panel"]]) ? on.Energy : 0f;

    private static bool IsOn(in Switched light, UiValues values) => values.Get(light.Lamp ? s_lamps : s_sun, true);

    [System]
    [With(typeof(Basic3DView))]
    private static void Control(ref OrbitView view, ResMut<ServerRegistry> servers, ResMut<BorrowedSettings> settings, ResMut<UiPages> pages, Res<SceneEntities> scene)
    {
        var values = pages.Value[scene.Value["panel"]];
        view.Paused = values.Get(s_paused, false);
        if (servers.Value.Render?.Vulkan is { } vulkan)
            settings.Value.For(scene.Value).Set(vulkan, static v => v.Exposure, static (v, exposure) => v.Exposure = exposure, values.Get(s_exposure, vulkan.Exposure));
    }
}

/// <summary>On the camera of the Basic 3D scene.</summary>
[Component]
public struct Basic3DView;
