using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>On the page with the controls of the particles.</summary>
[Component]
public struct ParticlesPanel;

/// <summary>An emitter that the "Rain" switch turns on and off. Its streaks finish falling when it stops.</summary>
[Component]
public struct Raining;

/// <summary>An emitter that the button fires: every spark at once.</summary>
[Component]
public struct Bursting;

/// <summary>The Particles scene's controls: rain on and off, glow on and off, and a burst of sparks.</summary>
public static partial class ParticlesSystems
{
    private static readonly StringName s_rain = "rain", s_glow = "glow", s_burst = "burst";

    [System]
    [With(typeof(ParticlesPanel))]
    private static void SetGlow(Entity page, ResMut<UiPages> pages, ResMut<SceneEnvironment> environment)
    {
        if (environment.Value?.PostProcess is { } post)
            post.GlowEnabled = pages.Value[page].Get(s_glow, true);
    }

    [System]
    [With(typeof(Raining))]
    private static void SetRain(ref ParticleEmitter3D rain, ResMut<UiPages> pages, Res<SceneEntities> scene) =>
        rain.Emitting = pages.Value[scene.Value["panel"]].Get(s_rain, true);

    [System]
    [With(typeof(Bursting))]
    private static void Burst(ref ParticleEmitter3D sparks, EventReader<UiAction> actions)
    {
        foreach (ref readonly var it in actions)
        {
            if (it.Action == s_burst)
                sparks.Restart();
        }
    }
}
