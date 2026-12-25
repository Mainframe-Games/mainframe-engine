using System.Numerics;
using SoundFlow.Abstracts;

namespace MainframeEngine.Audio;

/// <summary>
/// The last stage of every voice (a SoundFlow <see cref="SoundModifier"/>): applies gain, stereo pan and the
/// distance low-pass, ramping each towards its target with a ~10 ms one-pole smoother per sample so per-frame
/// parameter updates (attenuation, panning, volume changes) never step audibly ("zipper noise"). Positional
/// voices are folded to mono before panning. Stops fade out over ~3 ms.
/// </summary>
/// <remarks>Runs on the audio thread only; the game thread reaches it through voice commands. No allocation, no locks.</remarks>
internal sealed class SpatialSmoother : SoundModifier
{
    /// <summary>Smoothing time constant for parameter changes.</summary>
    public const float RampSeconds = 0.010f;

    /// <summary>Fade-out time constant on stop.</summary>
    public const float FadeSeconds = 0.003f;

    private readonly int _sampleRate;
    private readonly float _ramp;
    private readonly float _fade;

    private float _gain, _targetGain;
    private float _left, _targetLeft;
    private float _right, _targetRight;
    private float _lowPass = 1f, _targetLowPass = 1f; // one-pole coefficient: 1 = open
    private float _filterLeft, _filterRight;
    private bool _positional;
    private Vector3 _direction; // 1 long
    private float _amount;
    private float _placed, _targetPlaced; // 0 is panned and 1 is placed by the spatializer
    private AudioSpatialVoice? _placing; // it has heard this sound so far
    private float _room, _targetRoom;
    private bool _fading;
    private readonly VoiceSource? _source;
    private float _edge = 1f; // of a fade over a set time, on top of the gain
    private float _edgeStep; // for each frame; 0 when there is none

    /// <param name="sampleRate">Of the mix.</param>
    /// <param name="source">What the voice plays: a fade in waits for its first samples.</param>
    public SpatialSmoother(int sampleRate, VoiceSource? source = null)
    {
        _source = source;
        _sampleRate = sampleRate;
        _ramp = 1f - MathF.Exp(-1f / (RampSeconds * sampleRate));
        _fade = 1f - MathF.Exp(-1f / (FadeSeconds * sampleRate));
        Name = "Spatial Smoother";
    }

    /// <summary>What places the voice in 3D where its parameters have a <see cref="VoiceParams.Direction"/>. Set by the game thread before the command with the first one.</summary>
    public AudioSpatialVoice? Spatial { get; set; }

    /// <summary>Game thread: what made <see cref="Spatial"/>.</summary>
    public AudioSpatializer? SpatialOf { get; set; }

    /// <summary>Where sounds in 3D go beside their bus, for the reverb.</summary>
    public RoomMix? Room { get; init; }

    /// <summary>Of the voice's bus, whose volume counts for the reverb too.</summary>
    public BusProcessor? Fader { get; init; }

    /// <summary>True once a fade-out has reached silence.</summary>
    public bool FadedOut { get; private set; }

    /// <summary>False until the first block after <see cref="Reset"/> has been processed (nothing audible yet).</summary>
    public bool HasRendered { get; private set; }

    /// <summary>Current (smoothed) gain, for tests and meters.</summary>
    public float CurrentGain => _gain;

    /// <summary>Jumps straight to <paramref name="parameters"/> (a new sound starts at its level, not from silence).</summary>
    /// <param name="parameters">What it starts with.</param>
    /// <param name="positional">Folded to mono and panned.</param>
    /// <param name="fadeInSeconds">Rises from silence for this long; 0 for a new sound.</param>
    public void Reset(in VoiceParams parameters, bool positional, float fadeInSeconds = 0f)
    {
        SetTarget(parameters);
        _gain = _targetGain;
        _left = _targetLeft;
        _right = _targetRight;
        _lowPass = _targetLowPass;
        _filterLeft = _filterRight = 0f;
        _positional = positional;
        _placed = _targetPlaced;
        _placing = null;
        _room = _targetRoom * (Fader?.GainToMaster ?? 1f);
        _fading = false;
        (_edge, _edgeStep) = fadeInSeconds > 0f ? (0f, 1f / (fadeInSeconds * _sampleRate)) : (1f, 0f);
        FadedOut = false;
        HasRendered = false;
    }

    public void SetTarget(in VoiceParams parameters)
    {
        if (_fading)
            return;
        _targetGain = Sanitize(parameters.Gain, 0f, 16f);
        _targetLeft = Sanitize(parameters.PanLeft, 0f, 1f);
        _targetRight = Sanitize(parameters.PanRight, 0f, 1f);
        _targetLowPass = AudioMath.LowPassCoefficient(parameters.LowPassHz, _sampleRate);
        _targetRoom = Sanitize(parameters.Room, 0f, 64f);
        _targetPlaced = 0f;
        if (parameters.Direction != default)
        {
            _targetPlaced = 1f;
            _amount = parameters.Direction.Length();
            _direction = parameters.Direction / _amount;
        }
    }

    /// <param name="seconds">How long to silence; 0 is a few milliseconds.</param>
    public void FadeOut(float seconds = 0f)
    {
        _fading = true;
        if (seconds > 0f)
        {
            _edgeStep = -1f / (seconds * _sampleRate);
            FadedOut = _edge <= 0f;
            return;
        }

        _targetGain = 0f;
        FadedOut = _gain <= 1e-4f;
    }

    public override void Process(Span<float> buffer, int channels)
    {
        HasRendered = true;
        if (_edgeStep != 0f)
            FadeEdge(buffer, channels);
        if (channels < 2)
        {
            ProcessMono(buffer);
            return;
        }

        // What the reverb gets of this block: empty when it gets nothing.
        var room = _positional && channels == 2 && (_room > 0f || _targetRoom > 0f) && Room is { } mix ? mix.Input(buffer.Length / 2) : default;
        var roomTarget = room.IsEmpty ? 0f : _targetRoom * (Fader?.GainToMaster ?? 1f);
        if (_positional && channels == 2 && (_placed > 0f || _targetPlaced > 0f) && Spatial is { } spatial)
        {
            Place(buffer, spatial, room, roomTarget);
            return;
        }

        var k = _fading ? _fade : _ramp;
        float gain = _gain, left = _left, right = _right, lowPass = _lowPass;
        float fl = _filterLeft, fr = _filterRight;
        float tg = _targetGain, tl = _targetLeft, tr = _targetRight, tlp = _targetLowPass;
        var positional = _positional;
        var send = _room;

        for (var i = 0; i + 1 < buffer.Length; i += channels)
        {
            gain += (tg - gain) * k;
            left += (tl - left) * _ramp;
            right += (tr - right) * _ramp;
            lowPass += (tlp - lowPass) * _ramp;

            float l = buffer[i], r = buffer[i + 1];
            if (positional)
                l = r = (l + r) * 0.5f;
            if (lowPass < 0.9999f)
            {
                fl += (l - fl) * lowPass;
                fr += (r - fr) * lowPass;
                l = fl;
                r = fr;
            }
            else
            {
                fl = l;
                fr = r;
            }

            if (!room.IsEmpty)
            {
                send += (roomTarget - send) * _ramp;
                room[i / 2] += l * gain * send;
            }

            buffer[i] = l * gain * left;
            buffer[i + 1] = r * gain * right;
            for (var c = 2; c < channels; c++)
                buffer[i + c] *= gain;
        }

        _room = send < 1e-5f && roomTarget == 0f ? 0f : send;
        _gain = gain;
        _left = left;
        _right = right;
        _lowPass = lowPass;
        _filterLeft = fl;
        _filterRight = fr;
        if (_fading && gain <= 1e-4f)
            FadedOut = true;
    }

    // As Process, but a spatializer makes both sides. While it starts and ends, the panned sound fades into its own.
    private void Place(Span<float> buffer, AudioSpatialVoice spatial, Span<float> room, float roomTarget)
    {
        if (_placing != spatial)
        {
            spatial.Start();
            _placing = spatial;
        }

        Span<float> mono = stackalloc float[AudioSpatialVoice.MaxFrames];
        Span<float> placed = stackalloc float[AudioSpatialVoice.MaxFrames * 2];
        var k = _fading ? _fade : _ramp;
        while (buffer.Length >= 2)
        {
            var frames = Math.Min(buffer.Length / 2, AudioSpatialVoice.MaxFrames);
            for (var i = 0; i < frames; i++)
            {
                _gain += (_targetGain - _gain) * k;
                _lowPass += (_targetLowPass - _lowPass) * _ramp;
                var sample = (buffer[2 * i] + buffer[2 * i + 1]) * 0.5f;
                _filterLeft = _lowPass < 0.9999f ? _filterLeft + (sample - _filterLeft) * _lowPass : sample;
                mono[i] = _filterLeft * _gain;
            }

            if (!room.IsEmpty)
            {
                for (var i = 0; i < frames; i++)
                {
                    _room += (roomTarget - _room) * _ramp;
                    room[i] += mono[i] * _room;
                }

                room = room[frames..];
            }

            _filterRight = _filterLeft;
            spatial.Process(mono[..frames], placed[..(2 * frames)], _direction, _amount);
            for (var i = 0; i < frames; i++)
            {
                _left += (_targetLeft - _left) * _ramp;
                _right += (_targetRight - _right) * _ramp;
                _placed += (_targetPlaced - _placed) * _ramp;
                buffer[2 * i] = mono[i] * _left + (placed[2 * i] - mono[i] * _left) * _placed;
                buffer[2 * i + 1] = mono[i] * _right + (placed[2 * i + 1] - mono[i] * _right) * _placed;
            }

            buffer = buffer[(2 * frames)..];
        }

        if (_targetPlaced == 0f && _placed < 1e-4f)
            (_placed, _placing) = (0f, null);
        if (_fading && _gain <= 1e-4f)
            FadedOut = true;
    }

    // Before the gain, so that a move during the fade is smoothed as ever.
    private void FadeEdge(Span<float> buffer, int channels)
    {
        if (_edgeStep > 0f && _source is { HasStarted: false })
            return; // silence until the first samples are decoded
        for (var i = 0; i + channels <= buffer.Length; i += channels)
        {
            _edge = Math.Clamp(_edge + _edgeStep, 0f, 1f);
            for (var c = 0; c < channels; c++)
                buffer[i + c] *= _edge;
        }

        if (_edgeStep > 0f && _edge >= 1f)
            _edgeStep = 0f;
        else if (_edgeStep < 0f && _edge <= 0f)
            FadedOut = true;
    }

    private void ProcessMono(Span<float> buffer)
    {
        var k = _fading ? _fade : _ramp;
        var gain = _gain;
        for (var i = 0; i < buffer.Length; i++)
        {
            gain += (_targetGain - gain) * k;
            buffer[i] *= gain;
        }

        _gain = gain;
        if (_fading && gain <= 1e-4f)
            FadedOut = true;
    }

    public override float ProcessSample(float sample, int channel) => sample * _gain;

    private static float Sanitize(float value, float min, float max) => float.IsNaN(value) ? min : Math.Clamp(value, min, max);
}
