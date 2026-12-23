using MainframeEngine.Ecs;

namespace MainframeEngine.Audio;

/// <summary>The voice of one entity: what the server asks a node for, it finds here, as of this frame's <see cref="EmitterVoices{T}.Update"/>.</summary>
internal sealed class EmitterVoice : IAudioVoiceOwner
{
    public Entity Emitter; // Null while it is free
    public AudioVoiceHandle Handle;
    public VoiceParams Params;
    public VoiceTrack Track;
    public bool Active;
    public long Seen; // the last frame that met the entity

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
    private readonly List<EmitterVoice> _voices = [];
    private readonly Stack<int> _free = new();
    private World? _world;
    private Query? _query;

    /// <summary>What every kind of emitter has.</summary>
    protected readonly record struct Sound(ResourceHandle<AudioStream> Stream, AudioBusName Bus, float From, int Priority, bool Loop, bool Paused);

    protected abstract Query QueryOf(World world);

    protected abstract bool IsIdle(in T emitter); // not playing, and nothing to stop

    protected abstract Sound SoundOf(in T emitter);

    protected abstract VoiceParams Place(AudioServer server, in T emitter, in ChunkView view, int row, ref VoiceTrack track);

    /// <summary>The emitter's own part: whether it plays, whether it starts again, and its voice from 1.</summary>
    protected abstract (bool Playing, bool Restart, int Voice) StateOf(in T emitter);

    protected abstract void SetState(ref T emitter, bool playing, int voice);

    public void Update(AudioServer server, World? world, bool paused)
    {
        if (!ReferenceEquals(world, _world))
        {
            StopUnseen(server, long.MaxValue);
            _world = world;
            _query = world is null ? null : QueryOf(world);
        }

        if (_query is null)
            return;
        foreach (var chunk in _query)
        {
            var emitters = chunk.ReadColumn<T>();
            for (var i = 0; i < emitters.Length; i++)
            {
                if (!IsIdle(emitters[i]))
                    Update(server, chunk, i, paused);
            }
        }

        StopUnseen(server, server.FrameIndex);
    }

    private void Update(AudioServer server, in ChunkView view, int row, bool paused)
    {
        ref readonly var emitter = ref view.ReadColumn<T>()[row];
        var entity = view.Entities[row];
        var (playing, restart, index) = StateOf(emitter);
        var had = index > 0 && index <= _voices.Count && _voices[index - 1].Emitter == entity; // a copy comes with the original's
        if (had && playing && !restart)
        {
            var voice = _voices[index - 1];
            if (server.IsCurrent(voice.Handle))
            {
                voice.Seen = server.FrameIndex;
                voice.Active = !paused && !SoundOf(emitter).Paused;
                voice.Params = Place(server, emitter, view, row, ref voice.Track);
                return;
            }

            playing = false; // it ended, or another sound took the voice
        }

        if (had)
        {
            Free(server, index);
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
        if (!_free.TryPop(out var index))
        {
            _voices.Add(new EmitterVoice());
            index = _voices.Count;
        }

        var voice = _voices[index - 1];
        voice.Emitter = entity;
        voice.Seen = server.FrameIndex;
        voice.Active = !paused && !sound.Paused;
        voice.Track = VoiceTrack.None;
        voice.Params = Place(server, emitter, view, row, ref voice.Track);
        voice.Handle = server.PlayForOwner(voice, stream, sound.Bus.Value, sound.Priority, sound.From, sound.Loop, positional: true, voice.Params);
        if (voice.Handle.IsValid)
            return index;
        Free(server, index);
        return 0;
    }

    private void Free(AudioServer server, int index)
    {
        var voice = _voices[index - 1];
        server.Stop(voice.Handle);
        voice.Handle = default;
        voice.Emitter = Entity.Null;
        _free.Push(index);
    }

    private void StopUnseen(AudioServer server, long frame)
    {
        for (var i = 0; i < _voices.Count; i++)
        {
            if (_voices[i].Emitter != Entity.Null && _voices[i].Seen < frame)
                Free(server, i + 1);
        }
    }
}

/// <summary>The <see cref="AudioEmitter3D"/>s.</summary>
internal sealed class EmitterVoices3D : EmitterVoices<AudioEmitter3D>
{
    protected override Query QueryOf(World world) => world.Query<AudioEmitter3D, LocalTransform>();

    protected override bool IsIdle(in AudioEmitter3D emitter) => !emitter.Playing && emitter.Voice == 0;

    protected override Sound SoundOf(in AudioEmitter3D e) => new(e.Stream, e.Bus, e.From, e.Priority, e.Loop, e.Paused);

    protected override (bool Playing, bool Restart, int Voice) StateOf(in AudioEmitter3D emitter) => (emitter.Playing, emitter.Restart, emitter.Voice);

    protected override void SetState(ref AudioEmitter3D emitter, bool playing, int voice) =>
        (emitter.Playing, emitter.Restart, emitter.Voice) = (playing, false, voice);

    protected override VoiceParams Place(AudioServer server, in AudioEmitter3D e, in ChunkView view, int row, ref VoiceTrack track) =>
        VoiceSpace.Place(server, new VoiceSpace3D(e.VolumeDb, e.PitchScale, e.AttenuationModel, e.UnitSize, e.MaxDistance, e.RolloffFactor,
            e.LowPassAtMaxDistance, e.PanningStrength, e.DopplerTracking), EntityPlace.In3D(view, row), ref track);
}

/// <summary>The <see cref="AudioEmitter2D"/>s.</summary>
internal sealed class EmitterVoices2D : EmitterVoices<AudioEmitter2D>
{
    protected override Query QueryOf(World world) => world.Query<AudioEmitter2D, LocalTransform2D>();

    protected override bool IsIdle(in AudioEmitter2D emitter) => !emitter.Playing && emitter.Voice == 0;

    protected override Sound SoundOf(in AudioEmitter2D e) => new(e.Stream, e.Bus, e.From, e.Priority, e.Loop, e.Paused);

    protected override (bool Playing, bool Restart, int Voice) StateOf(in AudioEmitter2D emitter) => (emitter.Playing, emitter.Restart, emitter.Voice);

    protected override void SetState(ref AudioEmitter2D emitter, bool playing, int voice) =>
        (emitter.Playing, emitter.Restart, emitter.Voice) = (playing, false, voice);

    protected override VoiceParams Place(AudioServer server, in AudioEmitter2D e, in ChunkView view, int row, ref VoiceTrack track) =>
        VoiceSpace.Place(server, new VoiceSpace2D(e.VolumeDb, e.PitchScale, e.MaxDistance, e.Attenuation, e.PanningStrength), EntityPlace.In2D(view, row));
}
