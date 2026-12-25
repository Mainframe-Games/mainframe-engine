namespace MainframeEngine.Ecs;

/// <summary>
/// What the surface of a static <see cref="Body3D"/> does to sound that hits it, beside it, for the reverb of the place (docs/audio/audio.md#the-reverb-of-a-place). Bodies without one are
/// like <see cref="SoundReflection()"/>.
/// </summary>
/// <param name="low">How much of the low tones, around 400 Hz, it swallows: 0 is none and 1 all.</param>
/// <param name="middle">The same around 2.5 kHz.</param>
/// <param name="high">The same around 15 kHz.</param>
[Component]
public struct SoundReflection(float low, float middle, float high)
{
    /// <summary>A bit of everything: 10, 20 and 30 %.</summary>
    public SoundReflection()
        : this(0.1f, 0.2f, 0.3f)
    {
    }

    /// <summary>How much it swallows around 400 Hz, from 0 to 1.</summary>
    public float Low = low;

    /// <summary>How much it swallows around 2.5 kHz, from 0 to 1.</summary>
    public float Middle = middle;

    /// <summary>How much it swallows around 15 kHz, from 0 to 1.</summary>
    public float High = high;

    /// <summary>How much of the rest goes in all directions, as from a rough wall, and not as from a mirror.</summary>
    public float Scattering = 0.05f;

    /// <summary>Bricks: rings for long.</summary>
    public static SoundReflection Brick => new(0.03f, 0.04f, 0.07f);

    /// <summary>Concrete, tiles and stone floors.</summary>
    public static SoundReflection Concrete => new(0.05f, 0.07f, 0.08f);

    /// <summary>Boards and panels.</summary>
    public static SoundReflection Wood => new(0.11f, 0.07f, 0.06f);

    /// <summary>Plaster and plasterboard.</summary>
    public static SoundReflection Plaster => new(0.12f, 0.06f, 0.04f);

    /// <summary>Window panes.</summary>
    public static SoundReflection Glass => new(0.06f, 0.03f, 0.02f);

    /// <summary>Sheets and grates.</summary>
    public static SoundReflection Metal => new(0.2f, 0.07f, 0.06f);

    /// <summary>The walls of a cave.</summary>
    public static SoundReflection Rock => new(0.13f, 0.2f, 0.24f);

    /// <summary>Carpets and curtains: dry.</summary>
    public static SoundReflection Carpet => new(0.24f, 0.69f, 0.73f);

    /// <summary>Gravel, soil and grass: hardly anything comes back.</summary>
    public static SoundReflection Ground => new(0.6f, 0.7f, 0.8f);
}
