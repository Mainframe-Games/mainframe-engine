using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine.Ecs;

namespace MainframeEngine.Audio;

/// <summary>
/// Starts, places and stops the sounds of a world's emitters, once a frame before the server goes through its voices (#370). Every emitter that
/// plays has an <see cref="EmitterVoice"/>; which of them are heard, the server chooses afterwards.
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
    protected readonly record struct Sound(ResourceHandle<AudioStream> Stream, AudioBusName Bus, float From, int Priority, bool Loop, bool Paused, bool PlaysWhilePaused, VirtualMode Mode, bool ThroughWalls = true)
    {
        public bool RunsWhile(bool gamePaused) => !Paused && (!gamePaused || PlaysWhilePaused);
    }

    /// <summary>Emitters that play.</summary>
    public int Playing => _voices.InUse;

    protected virtual bool IsPositional => true;

    protected abstract Query QueryOf(World world);

    protected abstract bool IsIdle(in T emitter); // not playing, and nothing to stop

    protected abstract Sound SoundOf(in T emitter);

    protected abstract VoiceParams Place(AudioServer server, in T emitter, in ChunkView view, int row, ref VoiceTrack track);

    /// <summary>As <see cref="Place"/>, only the gain, and the pitch without doppler.</summary>
    protected abstract (float Gain, float Pitch) Estimate(AudioServer server, in T emitter, in ChunkView view, int row);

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
            if (Follow(server, view, row, index, paused))
                return;
            playing = false; // it ended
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
        if (!server.Prepare(voice, stream, sound.Bus.Value, sound.From, sound.Loop, sound.Mode))
        {
            Free(index);
            return 0;
        }

        voice.Positional = IsPositional;
        voice.Priority = sound.Priority;
        voice.Active = sound.RunsWhile(paused);
        AskForVoice(server, view, row, voice);
        return index;
    }

    // A sound that plays goes on. False when it has ended.
    private bool Follow(AudioServer server, in ChunkView view, int row, int index, bool paused)
    {
        ref readonly var emitter = ref view.ReadColumn<T>()[row];
        var voice = _voices[index];
        if (voice.HasEnded || voice.Layout != server.Layout)
            return false;
        var sound = SoundOf(emitter);
        var runs = sound.RunsWhile(paused);
        if (voice.Handle.IsValid)
        {
            voice.Priority = sound.Priority;
            voice.Active = runs;
            voice.Params = Place(server, emitter, view, row, ref voice.Track);
            voice.Loudness = server.LoudnessOf(voice, voice.Params.Gain);
            ReadGrains(view, row, voice);
            if (!IsSame(voice.Grains, voice.Sent))
            {
                voice.Sent = voice.Grains;
                voice.Grains.SendTo(server, voice.Handle);
            }

            server.Hear(voice, view.Entities[row], sound.ThroughWalls);
            return true;
        }

        if (voice.IsFar && voice.Active == runs && ((index + server.FrameIndex) & 3) != 0)
            return true;
        if (!server.Advance(voice))
            return false;
        if (voice.Active && !voice.IsLost)
        {
            // It could have had a voice in the last frame.
            if (voice.Mode == VirtualMode.Drop)
                server.Lose(voice);
            voice.IsNew = false;
            if (voice.HasEnded)
                return false;
        }

        voice.Priority = sound.Priority;
        voice.Active = runs;
        AskForVoice(server, view, row, voice);
        return true;
    }

    private void AskForVoice(AudioServer server, in ChunkView view, int row, EmitterVoice voice)
    {
        ref readonly var emitter = ref view.ReadColumn<T>()[row];
        (var gain, voice.Params.Pitch) = Estimate(server, emitter, view, row);
        voice.Loudness = server.LoudnessOf(voice, gain);
        voice.IsFar = voice.IsLost || !voice.Active || server.IsFar(voice);
        if (voice.IsLost || !voice.Active || (voice.IsFar && voice.CanWait && !voice.IsNew))
            return;
        voice.Params = Place(server, emitter, view, row, ref voice.Track);
        ReadGrains(view, row, voice);
        server.Hear(voice, view.Entities[row], SoundOf(emitter).ThroughWalls);
    }

    private static void ReadGrains(in ChunkView view, int row, EmitterVoice voice)
    {
        if (view.Has<GranularParams>())
            voice.Grains = view.ReadColumn<GranularParams>()[row];
    }

    private static bool IsSame(in GranularParams a, in GranularParams b) =>
        MemoryMarshal.AsBytes(new ReadOnlySpan<GranularParams>(in a)).SequenceEqual(MemoryMarshal.AsBytes(new ReadOnlySpan<GranularParams>(in b)));

    private void Free(int index)
    {
        Stop(_voices[index]);
        _voices.Free(index);
    }

    private void Stop(EmitterVoice voice)
    {
        _server!.Stop(voice.Handle);
        voice.Clear(); // not to hold on to the recording
    }
}

/// <summary>The <see cref="AudioEmitter"/>s, which have no place.</summary>
internal sealed class EmitterVoicesAnywhere : EmitterVoices<AudioEmitter>
{
    protected override bool IsPositional => false;

    protected override Query QueryOf(World world) => world.Query<AudioEmitter>();

    protected override bool IsIdle(in AudioEmitter emitter) => !emitter.Playing && emitter.Voice == 0;

    protected override Sound SoundOf(in AudioEmitter e) => new(e.Stream, e.Bus, e.From, e.Priority, e.Loop, e.Paused, e.PlaysWhilePaused, e.VirtualMode);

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

    protected override (float Gain, float Pitch) Estimate(AudioServer server, in AudioEmitter e, in ChunkView view, int row) => (AudioMath.DbToLinear(e.VolumeDb), e.PitchScale);
}

/// <summary>The <see cref="AudioEmitter3D"/>s.</summary>
internal sealed class EmitterVoices3D : EmitterVoices<AudioEmitter3D>
{
    protected override Query QueryOf(World world) => world.Query<AudioEmitter3D, LocalTransform>();

    protected override bool IsIdle(in AudioEmitter3D emitter) => !emitter.Playing && emitter.Voice == 0;

    protected override Sound SoundOf(in AudioEmitter3D e) =>
        new(e.Stream, e.Bus, e.From, e.Priority, e.Loop, e.Paused, e.PlaysWhilePaused, e.VirtualMode, e.ThroughWalls);

    protected override (bool Playing, bool Restart, int Voice) StateOf(in AudioEmitter3D emitter) => (emitter.Playing, emitter.Restart, emitter.Voice);

    protected override void SetState(ref AudioEmitter3D emitter, bool playing, int voice) =>
        (emitter.Playing, emitter.Restart, emitter.Voice) = (playing, false, voice);

    protected override VoiceParams Place(AudioServer server, in AudioEmitter3D e, in ChunkView view, int row, ref VoiceTrack track) =>
        VoiceSpace.Place(server, new VoiceSpace3D(e.VolumeDb, e.PitchScale, e.AttenuationModel, e.UnitSize, e.MaxDistance, e.RolloffFactor,
            e.LowPassAtMaxDistance, e.PanningStrength, e.DopplerTracking), EntityPlace.In3D(view, row, server.Tree!.Root.World3D.OriginCell), ref track);

    protected override (float Gain, float Pitch) Estimate(AudioServer server, in AudioEmitter3D e, in ChunkView view, int row)
    {
        var distance = Vector3.Distance(server.Listener3D.Origin, EntityPlace.In3D(view, row, server.Tree!.Root.World3D.OriginCell));
        var gain = AudioMath.Attenuation(e.AttenuationModel, distance, e.UnitSize, e.MaxDistance, e.RolloffFactor);
        return (gain > 0f ? gain * AudioMath.DbToLinear(e.VolumeDb) : 0f, e.PitchScale);
    }
}

/// <summary>The <see cref="AudioEmitter2D"/>s.</summary>
internal sealed class EmitterVoices2D : EmitterVoices<AudioEmitter2D>
{
    protected override Query QueryOf(World world) => world.Query<AudioEmitter2D, LocalTransform2D>();

    protected override bool IsIdle(in AudioEmitter2D emitter) => !emitter.Playing && emitter.Voice == 0;

    protected override Sound SoundOf(in AudioEmitter2D e) => new(e.Stream, e.Bus, e.From, e.Priority, e.Loop, e.Paused, e.PlaysWhilePaused, e.VirtualMode);

    protected override (bool Playing, bool Restart, int Voice) StateOf(in AudioEmitter2D emitter) => (emitter.Playing, emitter.Restart, emitter.Voice);

    protected override void SetState(ref AudioEmitter2D emitter, bool playing, int voice) =>
        (emitter.Playing, emitter.Restart, emitter.Voice) = (playing, false, voice);

    protected override VoiceParams Place(AudioServer server, in AudioEmitter2D e, in ChunkView view, int row, ref VoiceTrack track) =>
        VoiceSpace.Place(server, new VoiceSpace2D(e.VolumeDb, e.PitchScale, e.MaxDistance, e.Attenuation, e.PanningStrength), EntityPlace.In2D(view, row));

    protected override (float Gain, float Pitch) Estimate(AudioServer server, in AudioEmitter2D e, in ChunkView view, int row)
    {
        var track = VoiceTrack.None;
        return (Place(server, e, view, row, ref track).Gain, e.PitchScale);
    }
}
