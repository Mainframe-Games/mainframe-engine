using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine.Audio;

/// <summary>The voice of one entity: what the server asks a node for, it finds here, as of this frame's <see cref="EmitterVoices{T}.Update"/>.</summary>
internal sealed class EmitterVoice : IAudioVoiceOwner
{
    public AudioVoiceHandle Handle;
    public VoiceParams Params;
    public VoiceTrack Track;
    public bool Active;
    public GranularParams Sent;

    bool IAudioVoiceOwner.VoicesActive => Active;

    void IAudioVoiceOwner.UpdateVoice(AudioServer server, ref VoiceParams parameters) => parameters = Params;

    void IAudioVoiceOwner.OnVoiceEnded(AudioVoiceHandle handle, bool finished)
    {
        if (handle == Handle)
            Handle = default;
    }
}

/// <summary>
/// Starts, places and stops the sounds of a world's emitters, once a frame before the server goes through its voices (#370). Only an emitter that
/// is heard has an <see cref="EmitterVoice"/>, so there are never more of those than voices.
/// </summary>
/// <typeparam name="T">The component.</typeparam>
internal abstract class EmitterVoices<T>
    where T : unmanaged
{
    private readonly EntitySlots<EmitterVoice> _voices = new();
    private readonly Action<EmitterVoice> _stop;
    private AudioServer? _server;
    private World? _world;
    private Query? _query;

    protected EmitterVoices() => _stop = Stop;

    /// <summary>What every kind of emitter has.</summary>
    protected readonly record struct Sound(ResourceHandle<AudioStream> Stream, AudioBusName Bus, float From, int Priority, bool Loop, bool Paused, bool PlaysWhilePaused)
    {
        public bool RunsWhile(bool gamePaused) => !Paused && (!gamePaused || PlaysWhilePaused);
    }

    protected virtual bool IsPositional => true;

    protected abstract Query QueryOf(World world);

    protected abstract bool IsIdle(in T emitter); // not playing, and nothing to stop

    protected abstract Sound SoundOf(in T emitter);

    protected abstract VoiceParams Place(AudioServer server, in T emitter, in ChunkView view, int row, ref VoiceTrack track);

    /// <summary>The emitter's own part: whether it plays, whether it starts again, and its voice from 1.</summary>
    protected abstract (bool Playing, bool Restart, int Voice) StateOf(in T emitter);

    protected abstract void SetState(ref T emitter, bool playing, int voice);

    public void Update(AudioServer server, World? world, bool paused)
    {
        _server = server;
        if (!ReferenceEquals(world, _world))
        {
            _voices.Clear(_stop);
            _world = world;
            _query = world is null ? null : QueryOf(world);
        }

        if (_query is null)
            return;
        _voices.Begin();
        foreach (var chunk in _query)
        {
            var emitters = chunk.ReadColumn<T>();
            for (var i = 0; i < emitters.Length; i++)
            {
                if (!IsIdle(emitters[i]))
                    Update(server, chunk, i, paused);
            }
        }

        _voices.TakeBack(_stop);
    }

    private void Update(AudioServer server, in ChunkView view, int row, bool paused)
    {
        ref readonly var emitter = ref view.ReadColumn<T>()[row];
        var entity = view.Entities[row];
        var (playing, restart, index) = StateOf(emitter);
        var had = _voices.Meet(index, entity);
        if (had && playing && !restart)
        {
            var voice = _voices[index];
            if (server.IsCurrent(voice.Handle))
            {
                voice.Active = SoundOf(emitter).RunsWhile(paused);
                voice.Params = Place(server, emitter, view, row, ref voice.Track);
                SendParams(server, view, row, voice);
                return;
            }

            playing = false; // it ended, or another sound took the voice
        }

        if (had)
        {
            Free(index);
            index = 0;
        }

        if (playing)
            index = Start(server, view, row, entity, paused);
        SetState(ref view.Column<T>()[row], playing && index > 0, playing ? index : 0);
    }

    // Returns the voice's number; 0 when the sound does not play.
    private int Start(AudioServer server, in ChunkView view, int row, Entity entity, bool paused)
    {
        ref readonly var emitter = ref view.ReadColumn<T>()[row];
        var sound = SoundOf(emitter);
        if (sound.Stream.Value is not { } stream)
            return 0;
        var index = _voices.Give(entity, static () => new EmitterVoice());
        var voice = _voices[index];
        voice.Active = sound.RunsWhile(paused);
        voice.Track = VoiceTrack.None;
        voice.Params = Place(server, emitter, view, row, ref voice.Track);
        voice.Handle = server.PlayForOwner(voice, stream, sound.Bus.Value, sound.Priority, sound.From, sound.Loop, IsPositional, voice.Params);
        if (voice.Handle.IsValid)
        {
            voice.Sent = default;
            SendParams(server, view, row, voice);
            return index;
        }

        Free(index);
        return 0;
    }

    // A granular sound's parameters, when they have changed.
    private static void SendParams(AudioServer server, in ChunkView view, int row, EmitterVoice voice)
    {
        if (!view.Has<GranularParams>())
            return;
        ref readonly var now = ref view.ReadColumn<GranularParams>()[row];
        if (MemoryMarshal.AsBytes(new ReadOnlySpan<GranularParams>(in now)).SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<GranularParams>(in voice.Sent))))
            return;
        voice.Sent = now;
        now.SendTo(server, voice.Handle);
    }

    private void Free(int index)
    {
        Stop(_voices[index]);
        _voices.Free(index);
    }

    private void Stop(EmitterVoice voice)
    {
        _server!.Stop(voice.Handle);
        voice.Handle = default;
    }
}

/// <summary>The <see cref="AudioEmitter"/>s, which have no place.</summary>
internal sealed class EmitterVoicesAnywhere : EmitterVoices<AudioEmitter>
{
    protected override bool IsPositional => false;

    protected override Query QueryOf(World world) => world.Query<AudioEmitter>();

    protected override bool IsIdle(in AudioEmitter emitter) => !emitter.Playing && emitter.Voice == 0;

    protected override Sound SoundOf(in AudioEmitter e) => new(e.Stream, e.Bus, e.From, e.Priority, e.Loop, e.Paused, e.PlaysWhilePaused);

    protected override (bool Playing, bool Restart, int Voice) StateOf(in AudioEmitter emitter) => (emitter.Playing, emitter.Restart, emitter.Voice);

    protected override void SetState(ref AudioEmitter emitter, bool playing, int voice) =>
        (emitter.Playing, emitter.Restart, emitter.Voice) = (playing, false, voice);

    protected override VoiceParams Place(AudioServer server, in AudioEmitter e, in ChunkView view, int row, ref VoiceTrack track)
    {
        var parameters = VoiceParams.Default;
        parameters.Gain = AudioMath.DbToLinear(e.VolumeDb);
        parameters.Pitch = e.PitchScale;
        return parameters;
    }
}

/// <summary>The <see cref="AudioEmitter3D"/>s.</summary>
internal sealed class EmitterVoices3D : EmitterVoices<AudioEmitter3D>
{
    protected override Query QueryOf(World world) => world.Query<AudioEmitter3D, LocalTransform>();

    protected override bool IsIdle(in AudioEmitter3D emitter) => !emitter.Playing && emitter.Voice == 0;

    protected override Sound SoundOf(in AudioEmitter3D e) => new(e.Stream, e.Bus, e.From, e.Priority, e.Loop, e.Paused, e.PlaysWhilePaused);

    protected override (bool Playing, bool Restart, int Voice) StateOf(in AudioEmitter3D emitter) => (emitter.Playing, emitter.Restart, emitter.Voice);

    protected override void SetState(ref AudioEmitter3D emitter, bool playing, int voice) =>
        (emitter.Playing, emitter.Restart, emitter.Voice) = (playing, false, voice);

    protected override VoiceParams Place(AudioServer server, in AudioEmitter3D e, in ChunkView view, int row, ref VoiceTrack track) =>
        VoiceSpace.Place(server, new VoiceSpace3D(e.VolumeDb, e.PitchScale, e.AttenuationModel, e.UnitSize, e.MaxDistance, e.RolloffFactor,
            e.LowPassAtMaxDistance, e.PanningStrength, e.DopplerTracking), EntityPlace.In3D(view, row, server.Tree!.Root.World3D.OriginCell), ref track);
}

/// <summary>The <see cref="AudioEmitter2D"/>s.</summary>
internal sealed class EmitterVoices2D : EmitterVoices<AudioEmitter2D>
{
    protected override Query QueryOf(World world) => world.Query<AudioEmitter2D, LocalTransform2D>();

    protected override bool IsIdle(in AudioEmitter2D emitter) => !emitter.Playing && emitter.Voice == 0;

    protected override Sound SoundOf(in AudioEmitter2D e) => new(e.Stream, e.Bus, e.From, e.Priority, e.Loop, e.Paused, e.PlaysWhilePaused);

    protected override (bool Playing, bool Restart, int Voice) StateOf(in AudioEmitter2D emitter) => (emitter.Playing, emitter.Restart, emitter.Voice);

    protected override void SetState(ref AudioEmitter2D emitter, bool playing, int voice) =>
        (emitter.Playing, emitter.Restart, emitter.Voice) = (playing, false, voice);

    protected override VoiceParams Place(AudioServer server, in AudioEmitter2D e, in ChunkView view, int row, ref VoiceTrack track) =>
        VoiceSpace.Place(server, new VoiceSpace2D(e.VolumeDb, e.PitchScale, e.MaxDistance, e.Attenuation, e.PanningStrength), EntityPlace.In2D(view, row));
}
