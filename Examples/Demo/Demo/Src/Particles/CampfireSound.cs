using MainframeEngine;
using MainframeEngine.Audio.Music;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>A <see cref="GranularSound"/> with a parameter that a slider of the panel sets.</summary>
[Component]
public struct SetBySlider(StringName name, float start)
{
    /// <summary>Of the slider's value and of the parameter.</summary>
    public StringName Name = name;

    /// <summary>Until the slider is moved.</summary>
    public float Start = start;
}

/// <summary>
/// The Particles scene's wind and fire (docs/audio/granular.md): grains of three short recordings (Assets/Audio/SOURCES.md) that never repeat, and
/// follow the sliders.
/// </summary>
public static partial class CampfireSound
{
    /// <summary>The parameters, and the names of the sliders.</summary>
    public const string Wind = "wind", Fire = "fire";

    /// <summary>One layer: with more wind it is louder, higher, brighter and more restless.</summary>
    public static GranularSound WindSound() => new()
    {
        ResourceName = "Wind",
        Parameters = [new GranularParameter { Name = Wind, Default = 0.4f, SeekSpeed = 0.5f }],
        Layers =
        [
            new GranularLayer
            {
                Clips = [new AudioStream { File = "Assets/Audio/wind.ogg" }],
                Density = 8f,
                LengthMs = 900f,
                LengthRandomness = 0.4f,
                PitchSpread = 1.5f,
                VolumeSpreadDb = 6f,
                StereoSpread = 0.7f,
                Curves =
                [
                    Over(Wind, GranularTarget.Volume, (0f, -80f), (0.05f, -30f), (0.5f, -12f), (1f, 0f)),
                    Over(Wind, GranularTarget.Pitch, (0f, -5f), (1f, 3f)),
                    Over(Wind, GranularTarget.Length, (0f, 1.4f), (1f, 0.6f)),
                    Over(Wind, GranularTarget.Cutoff, (0f, 500f), (0.5f, 2500f), (1f, 12000f)),
                ],
            },
        ],
    };

    /// <summary>Two layers: a smooth roar, and crackles that keep their attack. A larger fire roars more, a small one mostly crackles.</summary>
    public static GranularSound FireSound() => new()
    {
        ResourceName = "Fire",
        Parameters = [new GranularParameter { Name = Fire, Default = 0.5f, SeekSpeed = 1f }],
        Layers =
        [
            new GranularLayer
            {
                Clips = [new AudioStream { File = "Assets/Audio/fire_roar.ogg" }],
                Density = 14f,
                LengthMs = 450f,
                PitchSpread = 2f,
                Curves =
                [
                    Over(Fire, GranularTarget.Volume, (0f, -80f), (0.1f, -24f), (1f, 0f)),
                    Over(Fire, GranularTarget.Pitch, (0f, 2f), (1f, -4f)),
                    Over(Fire, GranularTarget.Cutoff, (0f, 800f), (1f, 6000f)),
                ],
            },
            new GranularLayer
            {
                Clips = [new AudioStream { File = "Assets/Audio/fire_crackle.ogg" }],
                Density = 14f,
                TimingRandomness = 1f,
                LengthMs = 90f,
                LengthRandomness = 0.6f,
                Fade = 0.15f,
                PitchSpread = 4f,
                VolumeSpreadDb = 14f,
                Curves =
                [
                    Over(Fire, GranularTarget.Density, (0f, 0f), (0.1f, 0.3f), (1f, 2f)),
                    Over(Fire, GranularTarget.Volume, (0f, -6f), (1f, 0f)),
                ],
            },
        ],
    };

    private static GranularCurve Over(string parameter, GranularTarget target, params (float X, float Y)[] points) =>
        new() { Parameter = parameter, Target = target, Shape = MusicCurveShape.Linear, Points = [.. points.Select(p => new System.Numerics.Vector2(p.X, p.Y))] };

    [System]
    private static void Follow(in SetBySlider slider, ref GranularParams sound, ResMut<UiPages> pages, Res<SceneEntities> scene) =>
        sound.Set(slider.Name, pages.Value[scene.Value["panel"]].Get(slider.Name, slider.Start));
}
