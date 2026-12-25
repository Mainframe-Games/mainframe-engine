namespace MainframeEngine;

/// <summary>What the steps of a character sound like on each kind of ground, such as those of boots (docs/audio/impacts.md#footsteps).</summary>
[EditorIcon("wave-sine")]
public sealed class StepSounds : Resource
{
    /// <summary>The kinds of ground. The first one is also heard on ground that has no tag, or one that is not here.</summary>
    [Export]
    public List<StepSurface> Surfaces { get; set; } = [];

    /// <summary>The one for <paramref name="tag"/>; null when there is none at all.</summary>
    /// <param name="tag">Of the ground; null when it has none.</param>
    public StepSurface? Find(string? tag)
    {
        if (tag is not null)
        {
            foreach (var surface in Surfaces)
            {
                if (surface is not null && string.Equals(surface.Tag, tag, StringComparison.Ordinal))
                    return surface;
            }
        }

        return Surfaces.Count > 0 ? Surfaces[0] : null;
    }
}

/// <summary>What steps sound like on one kind of ground.</summary>
[EditorIcon("wave-sine")]
public sealed class StepSurface : Resource
{
    /// <summary>No sound yet.</summary>
    public StepSurface()
    {
    }

    /// <summary>A kind of ground.</summary>
    /// <param name="tag"><see cref="Tag"/>.</param>
    /// <param name="sound"><see cref="Sound"/>.</param>
    public StepSurface(string tag, AudioStream sound) => (Tag, Sound) = (tag, sound);

    /// <summary>The <see cref="Ecs.SurfaceTag"/> of a body, the <see cref="TerrainLayer.Tag"/> of a terrain's layer, or <c>water</c> where a terrain is under water.</summary>
    [Export]
    public string Tag { get; set; } = "";

    /// <summary>
    /// The step. An <see cref="ImpactSound"/> for hard ground: it is hit as hard as the foot comes down. A short <see cref="GranularSound"/> for soft ground: its
    /// parameters <c>speed</c>, in m/s, and <c>weight</c>, in kg, are set where it has them. Or a recording.
    /// </summary>
    [Export]
    public AudioStream? Sound { get; set; }

    /// <summary>Volume in dB.</summary>
    [Export(Range = "-80,24,0.1")]
    public float VolumeDb { get; set; }
}
