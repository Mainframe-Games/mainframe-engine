namespace MainframeEngine.Ecs;

/// <summary>
/// What becomes of an emitter's sound while it has no voice, because it is too quiet to be heard or other sounds of its bus matter more
/// (docs/audio/audio.md#virtual-voices). It counts as playing all the time.
/// </summary>
public enum VirtualMode
{
    /// <summary><see cref="Resume"/>, or <see cref="Drop"/> for a sound under two seconds that does not loop.</summary>
    Auto,

    /// <summary>It goes on unheard, and is heard again from where it would be by then.</summary>
    Resume,

    /// <summary>It waits, and is heard from its start: a line that nobody may miss.</summary>
    Restart,

    /// <summary>It is not heard again, and ends when it would have ended.</summary>
    Drop,
}
