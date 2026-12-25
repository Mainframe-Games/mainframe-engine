using System.Numerics;
using System.Runtime.CompilerServices;
using SoundFlow.Abstracts;

namespace MainframeEngine.Audio;

/// <summary>
/// The way of sounds in 3D to an <see cref="AudioAcoustics"/> and back: voices add what they play to <see cref="Input"/>, and <see cref="RoomReturn"/> adds the reverb to the master bus.
/// The server has one for all its graphs, as the audio thread mixes one at a time.
/// </summary>
internal sealed class RoomMix(int sampleRate)
{
    /// <summary>The longest block with a reverb.</summary>
    public const int MaxBlock = 8192;

    private readonly float[] _input = new float[MaxBlock];
    private readonly float _step = 1f / (0.05f * sampleRate); // of the fade between two of them
    private AudioAcoustics? _wanted;
    private AudioAcoustics? _playing;
    private float _level;
    private int _frames; // of this block; 0 when nobody listens
    private long _turnXy, _turnZw;

    /// <summary>Game thread: what makes the reverb from now on.</summary>
    public AudioAcoustics? Acoustics
    {
        get => Volatile.Read(ref _wanted);
        set => Volatile.Write(ref _wanted, value);
    }

    /// <summary>Game thread: how the listener is turned. Halves of two frames that follow each other may be read together, which is a turn in between.</summary>
    public void Turn(Quaternion listener)
    {
        if (Quaternion.Dot(listener, Turned()) < 0f)
            listener = -listener;
        Volatile.Write(ref _turnXy, Unsafe.BitCast<Vector2, long>(new Vector2(listener.X, listener.Y)));
        Volatile.Write(ref _turnZw, Unsafe.BitCast<Vector2, long>(new Vector2(listener.Z, listener.W)));
    }

    /// <summary>Audio thread, before the voices.</summary>
    public void Begin(int frames)
    {
        var wanted = Acoustics;
        if (_playing != wanted && _level <= 0f)
        {
            _playing = wanted;
            _playing?.Start();
        }

        _frames = _playing is null || frames > MaxBlock ? 0 : frames;
        _input.AsSpan(0, _frames).Clear();
    }

    /// <summary>Audio thread: what the voices of this block add to; empty when there is no reverb.</summary>
    public Span<float> Input(int frames) => frames == _frames ? _input.AsSpan(0, frames) : default;

    /// <summary>Audio thread, after the voices: adds the reverb.</summary>
    public void End(Span<float> stereo)
    {
        if (_playing is not { } acoustics || _frames != stereo.Length / 2)
            return;
        Span<float> wet = stackalloc float[AudioAcoustics.MaxFrames * 2];
        var turned = Quaternion.Normalize(Turned());
        if (float.IsNaN(turned.X))
            turned = Quaternion.Identity;
        var step = Acoustics == acoustics ? _step : -_step;
        for (var at = 0; at < _frames; at += AudioAcoustics.MaxFrames)
        {
            var frames = Math.Min(_frames - at, AudioAcoustics.MaxFrames);
            acoustics.Process(_input.AsSpan(at, frames), wet[..(2 * frames)], turned);
            for (var i = 0; i < frames; i++)
            {
                _level = Math.Clamp(_level + step, 0f, 1f);
                stereo[2 * (at + i)] += wet[2 * i] * _level;
                stereo[2 * (at + i) + 1] += wet[2 * i + 1] * _level;
            }
        }
    }

    private Quaternion Turned()
    {
        var xy = Unsafe.BitCast<long, Vector2>(Volatile.Read(ref _turnXy));
        var zw = Unsafe.BitCast<long, Vector2>(Volatile.Read(ref _turnZw));
        return new Quaternion(xy.X, xy.Y, zw.X, zw.Y);
    }
}

/// <summary>The first effect of the master bus: adds the reverb that <see cref="RoomMix"/> made of its voices, so that the master's effects and fader count for it.</summary>
internal sealed class RoomReturn(RoomMix room) : SoundModifier
{
    public override void Process(Span<float> buffer, int channels)
    {
        if (channels == 2)
            room.End(buffer);
    }

    public override float ProcessSample(float sample, int channel) => sample;
}
