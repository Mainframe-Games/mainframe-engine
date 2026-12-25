using MainframeEngine.Ecs;

namespace MainframeEngine.Audio;

/// <summary>
/// The sound of one emitter that is playing, whether it is heard or not (docs/audio/audio.md#virtual-voices). While it has a voice, the audio thread knows where it is
/// in the sound; without one, that is worked out from the time.
/// </summary>
internal sealed class EmitterVoice
{
    // What it plays, as of its start.
    public AudioSource? Source;
    public int Bus;
    public int Layout; // the AudioServer.Layout that Bus is of
    public bool Loop;
    public bool Positional;
    public long LoopStart;
    public long LoopEnd;
    public long Length; // in frames; 0 is not known, or endless
    public double From;
    public float Variation;
    public VirtualMode Mode;

    // As of this frame.
    public int Priority;
    public bool Active; // not held by a pause
    public VoiceParams Params;
    public VoiceTrack Track;
    public GranularParams Grains;
    public float Loudness; // with its buses, for whether it is heard

    // What is in its way, for one in 3D.
    public Entity Emitter;
    public AudioServer.Wall Wall; // as it is heard
    public AudioServer.Wall WallTo;
    public double WallAt; // when that was looked at, on the server's clock

    // Its voice.
    public AudioVoiceHandle Handle; // which the server clears when the sound has ended or lost its voice
    public GranularParams Sent;
    public double Position; // in frames, at Since; with a voice, where that one started
    public double Since; // on the server's clock

    public bool IsNew; // has not been heard, and has not had a frame to be
    public bool IsFar; // from getting a voice: it is not looked at each frame
    public bool IsLost; // is not heard any more, but plays until its time is up
    public bool HasEnded;

    /// <summary>Whether <see cref="Position"/> says when it ends, so that it can go on unheard.</summary>
    public bool CanWait => Length > 0 || Loop;

    /// <summary>For another entity.</summary>
    public void Clear()
    {
        (Source, Handle, Track, Grains, Sent) = (null, default, VoiceTrack.None, default, default);
        (Wall, WallTo, WallAt) = (default, default, double.NegativeInfinity);
        (IsNew, IsFar, IsLost, HasEnded) = (true, false, false, false);
    }
}
