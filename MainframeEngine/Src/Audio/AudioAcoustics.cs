using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <summary>
/// The reverb of the place where the listener is, worked out from the surfaces around (docs/audio/audio.md#the-reverb-of-a-place). Give one to <see cref="AudioServer.Acoustics"/>.
/// MainframeEngine.SteamAudio has one.
/// </summary>
/// <remarks>
/// The server calls it from three threads: <see cref="Prepare"/> on the game thread before the others, <see cref="SetSurfaces"/> and <see cref="Update"/> on a thread of their own,
/// one after the other, and <see cref="Start"/> and <see cref="Process"/> on the audio thread, beside those.
/// </remarks>
public abstract class AudioAcoustics : IDisposable
{
    /// <summary>The most frames that <see cref="Process"/> gets at once.</summary>
    public const int MaxFrames = 256;

    /// <summary>How far from the listener surfaces count, in metres.</summary>
    public virtual float Reach => 40f;

    /// <summary>Called once, before anything else.</summary>
    /// <param name="sampleRate">Of the mix.</param>
    public abstract void Prepare(int sampleRate);

    /// <summary>What is around the listener now, in place of what was. It is asked for again when that changes or the listener gets far from where it was.</summary>
    /// <param name="corners">Three for each triangle, around a point near the listener.</param>
    /// <param name="kinds">For each triangle, which of <paramref name="surfaces"/> it is.</param>
    /// <param name="surfaces">What sound does there.</param>
    public abstract void SetSurfaces(ReadOnlySpan<Vector3> corners, ReadOnlySpan<int> kinds, ReadOnlySpan<SoundReflection> surfaces);

    /// <summary>Works the reverb out. It may take many frames' time.</summary>
    /// <param name="listener">Where the listener is, around the same point as the surfaces.</param>
    public abstract void Update(Vector3 listener);

    /// <summary>Forget what was heard before: it was not in use for a while. It must not allocate, lock or throw.</summary>
    public abstract void Start();

    /// <summary>Makes the reverb of what is heard. Called for silence too, as the reverb goes on. It must not allocate, lock or throw.</summary>
    /// <param name="mono">All sounds in 3D.</param>
    /// <param name="stereo">Where their reverb alone goes, left and right by turns: twice as long as <paramref name="mono"/>.</param>
    /// <param name="listener">How the listener is turned.</param>
    public abstract void Process(ReadOnlySpan<float> mono, Span<float> stereo, Quaternion listener);

    /// <summary>Called by the <see cref="AudioServer"/> as it ends, after its threads.</summary>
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
