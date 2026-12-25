using MainframeEngine.Audio;

namespace MainframeEngine.Ecs;

/// <summary>
/// Has the steps of a <see cref="Walker"/> sound, beside it, as the ground under them does (docs/audio/impacts.md#footsteps). What walks in another way calls
/// <see cref="AudioServer.PlayStep"/>.
/// </summary>
/// <param name="sounds">The sounds, from <see cref="ResourceHandle.Of{T}"/>.</param>
[Component]
public struct Footsteps(ResourceHandle<StepSounds> sounds)
{
    /// <summary>What is heard on which ground.</summary>
    public ResourceHandle<StepSounds> Sounds = sounds;

    /// <summary>The bus they play on.</summary>
    public AudioBusName Bus = "SFX";

    /// <summary>Volume in dB.</summary>
    public float VolumeDb;

    /// <summary>In kg. A heavier walker treads harder.</summary>
    public float Weight = 75f;

    /// <summary>When the bus has no voice left, the lowest goes first.</summary>
    public int Priority;

    /// <summary>No sounds yet.</summary>
    public Footsteps()
        : this(default(ResourceHandle<StepSounds>))
    {
    }
}

/// <summary>
/// What a <see cref="Body3D"/> is made of on top, beside it, for the <see cref="Footsteps"/> on it. A terrain does not need it: its layers have a
/// <see cref="TerrainLayer.Tag"/>.
/// </summary>
/// <param name="tag">Such as <c>wood</c>: a <see cref="StepSurface.Tag"/>.</param>
[Component]
public struct SurfaceTag(StringName tag)
{
    /// <summary>A <see cref="StepSurface.Tag"/>.</summary>
    public StringName Tag = tag;
}
