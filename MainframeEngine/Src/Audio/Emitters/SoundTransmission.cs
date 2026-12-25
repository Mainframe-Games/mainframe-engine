namespace MainframeEngine.Ecs;

/// <summary>
/// How much of a sound comes through a <see cref="Body3D"/> that is in the way (docs/audio/audio.md#sounds-behind-walls), beside it. Bodies without one are like
/// <see cref="SoundTransmission()"/>.
/// </summary>
/// <param name="transmissionDb">How loud it is still, in dB.</param>
/// <param name="lowPassHz">Above this it is muffled.</param>
[Component]
public struct SoundTransmission(float transmissionDb, float lowPassHz)
{
    /// <summary>A wall of a house: -15 dB and 1,500 Hz.</summary>
    public SoundTransmission()
        : this(-15f, 1500f)
    {
    }

    /// <summary>How loud it is still, in dB: 0 lets everything through, -80 nothing.</summary>
    public float TransmissionDb = transmissionDb;

    /// <summary>The cutoff in Hz of the low-pass it goes through.</summary>
    public float LowPassHz = lowPassHz;
}
