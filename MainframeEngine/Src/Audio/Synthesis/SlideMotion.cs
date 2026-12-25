namespace MainframeEngine;

/// <summary>How something moves over what it lies on, for <see cref="AudioServer.PlaySlide"/>.</summary>
/// <param name="scrape">How fast it scrapes, in m/s.</param>
/// <param name="load">How heavily it presses, in N: its mass in kg times 9.81 where it lies.</param>
public readonly struct SlideMotion(float scrape, float load)
{
    /// <summary>How fast the two surfaces go past each other where they touch, in m/s. Faster is louder and brighter.</summary>
    public float Scrape { get; init; } = scrape;

    /// <summary>How fast it rolls, in m/s. That is quieter than a scrape, and duller.</summary>
    public float Roll { get; init; }

    /// <summary>In N.</summary>
    public float Load { get; init; } = load;

    /// <summary>Its largest side in metres; 0 is the <see cref="ImpactSound.Size"/>. It stays as it was at the start.</summary>
    public float Size { get; init; }
}
