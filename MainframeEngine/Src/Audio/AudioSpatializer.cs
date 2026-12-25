using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Places sounds in 3D around the listener in place of the engine's panning, for example for headphones (docs/audio/audio.md#spatializers). Give one to
/// <see cref="AudioServer.Spatializer"/>. MainframeEngine.SteamAudio has one.
/// </summary>
public abstract class AudioSpatializer : IDisposable
{
    /// <summary>What places one voice. Called on the game thread, once for each of the server's voices that needs one; the voice keeps it for its later sounds.</summary>
    /// <param name="sampleRate">Of the mix.</param>
    public abstract AudioSpatialVoice CreateVoice(int sampleRate);

    /// <summary>Called by the <see cref="AudioServer"/> as it ends, after the last voice is gone.</summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Lets go of what it holds.</summary>
    protected virtual void Dispose(bool disposing)
    {
    }
}

/// <summary>Places one voice for an <see cref="AudioSpatializer"/>. All but its creation is on the audio thread: it must not allocate, lock or throw.</summary>
public abstract class AudioSpatialVoice : IDisposable
{
    /// <summary>The most frames that <see cref="Process"/> gets at once.</summary>
    public const int MaxFrames = 256;

    /// <summary>Another sound starts: forget the last one.</summary>
    public abstract void Start();

    /// <summary>Makes both sides of what is heard. The volume, the distance and the walls are in <paramref name="mono"/> already.</summary>
    /// <param name="mono">The sound.</param>
    /// <param name="stereo">Where it goes, left and right by turns: twice as long as <paramref name="mono"/>.</param>
    /// <param name="direction">To the sound as the listener sees it, 1 long: X is right, Y up and −Z ahead.</param>
    /// <param name="amount">From 0, from everywhere, to 1, from there alone.</param>
    public abstract void Process(ReadOnlySpan<float> mono, Span<float> stereo, Vector3 direction, float amount);

    /// <summary>Called once it is no longer used.</summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Lets go of what it holds.</summary>
    protected virtual void Dispose(bool disposing)
    {
    }
}
