namespace MainframeEngine.Studio;

/// <summary>What a <see cref="NoteEvent"/> carries: a note, or a live MIDI controller (keyboard input, not recorded).</summary>
public enum NoteEventKind : byte
{
    Note,

    /// <summary>Pitch bend: <see cref="NoteEvent.Velocity"/> is the 14-bit value (0…16383, 8192 = centre).</summary>
    PitchBend,

    /// <summary>Mod wheel (CC 1): <see cref="NoteEvent.Velocity"/> is 0…127.</summary>
    ModWheel,

    /// <summary>Channel aftertouch: <see cref="NoteEvent.Velocity"/> is 0…127.</summary>
    Aftertouch,
}

/// <summary>
/// A note (or controller) event for one block: <see cref="Offset"/> frames into the block. Controller events have
/// <see cref="Kind"/> set, their value in <see cref="Velocity"/> and no pitch; instruments that do not use them skip them.
/// </summary>
public readonly record struct NoteEvent(int Offset, int Pitch, int Velocity, bool On, NoteEventKind Kind = NoteEventKind.Note)
{
    /// <summary>Sort key: by offset, note-offs before note-ons at the same frame.</summary>
    internal long Key => ((long)Offset << 1) | (On ? 1L : 0L);

    public bool IsNote => Kind == NoteEventKind.Note;
}

/// <summary>
/// A track's sound source on the render thread: the built-in <see cref="WavetableSynth"/>, or a VST3 <see cref="PluginInstrument"/>. Implementations must not allocate in <see cref="Process"/> or <see cref="AllNotesOff"/>.
/// </summary>
public interface IInstrument
{
    /// <summary>Output delay in frames (plugin delay compensation; 0 for built-ins).</summary>
    int LatencyFrames { get; }

    /// <summary>
    /// Renders one block: applies <paramref name="events"/> (sorted, offsets inside the block) at their frames and
    /// <b>adds</b> its stereo output into <paramref name="stereo"/> (interleaved, block frames × 2). The context carries the
    /// tempo and song position (tempo-synced LFOs).
    /// </summary>
    void Process(TrackSnapshot track, ReadOnlySpan<NoteEvent> events, Span<float> stereo, in EffectContext context);

    /// <summary>Releases every sounding note quickly (stop, seek).</summary>
    void AllNotesOff();
}

/// <summary>What an effect knows about the song for one block (tempo-synced delays and LFOs).</summary>
/// <param name="SampleRate">The engine's rate.</param>
/// <param name="Tempo">Beats per minute.</param>
/// <param name="Playing">The transport is running (synced LFOs free-run while stopped).</param>
/// <param name="PositionFrames">The song position of the block's first frame.</param>
public readonly record struct EffectContext(int SampleRate, double Tempo, bool Playing, long PositionFrames)
{
    public double FramesPerBeat => SampleRate * 60.0 / Tempo;

    /// <summary>The block's song position in beats.</summary>
    public double PositionBeats => PositionFrames / FramesPerBeat;
}

/// <summary>
/// A built-in instrument that takes its whole configuration from the track's <see cref="InstrumentDescriptor"/> (the
/// wavetable synth): the snapshot builder calls <see cref="Apply"/> on every build (UI thread), as it does for built-in
/// effects, so parameter edits reach the running instance without recreating it.
/// </summary>
public interface IBuiltinInstrument : IInstrument
{
    /// <summary>UI thread: the descriptor changed (or the song was rebuilt). Hands values and structure to the render thread.</summary>
    void Apply(InstrumentDescriptor descriptor);

    /// <summary>A problem to show on the track ("missing wavetable: …"), or null.</summary>
    string? Status { get; }
}

/// <summary>
/// A track or master insert on the render thread: a <see cref="BuiltinEffect"/> in this process, or a VST3 <see cref="PluginEffect"/> in the helper. Must not allocate in <see cref="Process"/>.
/// </summary>
public interface IEffect
{
    int LatencyFrames { get; }

    /// <summary>Processes interleaved stereo in place.</summary>
    void Process(Span<float> stereo, in EffectContext context);

    /// <summary>Clears tails (stop, seek).</summary>
    void Reset();
}
