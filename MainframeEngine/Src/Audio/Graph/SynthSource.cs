namespace MainframeEngine.Audio;

/// <summary>What makes a sound on the audio thread while it plays, for one <see cref="AudioVoice"/>, which keeps it for the next sound of its kind.</summary>
internal abstract class SynthSource
{
    /// <summary>Frames played at the device's rate.</summary>
    public long FramesRendered { get; protected set; }

    /// <summary>It has nothing more to play.</summary>
    public bool Ended { get; protected set; }

    /// <summary>Fills <paramref name="buffer"/> with stereo; returns the frames before the end.</summary>
    public abstract int Render(Span<float> buffer, int frames, float startPitch, float endPitch);

    /// <summary>One of the values that the sound follows; the game thread has clamped it.</summary>
    public virtual void SetParameter(int index, float value)
    {
    }

    /// <summary>It is no longer played: lets go of what it reads.</summary>
    public abstract void Release();
}
