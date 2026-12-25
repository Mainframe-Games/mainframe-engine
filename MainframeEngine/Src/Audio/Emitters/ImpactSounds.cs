using MainframeEngine.Audio;

namespace MainframeEngine.Ecs;

/// <summary>
/// Has a body in 3D sound when it hits something, and while it scrapes or rolls over it (docs/audio/impacts.md), beside its <see cref="Body3D"/>. One of the two bodies has to have
/// <see cref="Body3D.ReportsContacts"/>; the tree's <see cref="AudioServer"/> does the rest. Each of the two sounds that has one.
/// </summary>
/// <param name="sound">The sound, from <see cref="ResourceHandle.Of{T}"/>.</param>
[Component]
public struct ImpactSounds(ResourceHandle<ImpactSound> sound)
{
    /// <summary>How it sounds.</summary>
    public ResourceHandle<ImpactSound> Sound = sound;

    /// <summary>The bus it plays on.</summary>
    public AudioBusName Bus = "SFX";

    /// <summary>Volume in dB.</summary>
    public float VolumeDb;

    /// <summary>Of scraping and rolling, on top of <see cref="VolumeDb"/>. −80 or less is none.</summary>
    public float SlideVolumeDb;

    /// <summary>
    /// Its largest side in metres. 0 takes that of the collider, up to 3 m, where that is a box, a sphere, a capsule or a cylinder, and else the
    /// <see cref="ImpactSound.Size"/>.
    /// </summary>
    public float Size;

    /// <summary>Slower than this, in metres a second towards each other, they touch without a sound.</summary>
    public float MinSpeed = 0.3f;

    /// <summary>When the bus has no voice left, the lowest goes first.</summary>
    public int Priority;

    [NoStateHash] // only where there is an audio server
    internal double QuietUntil; // on the server's clock

    [NoStateHash]
    internal int Slide; // where it is in the server's list, from 1

    /// <summary>No sound yet.</summary>
    public ImpactSounds()
        : this(default(ResourceHandle<ImpactSound>))
    {
    }
}
