using System.Runtime.Intrinsics;

namespace MainframeEngine.Audio;

/// <summary>
/// Plays an object that scrapes or rolls over another, with the tones of its <see cref="ImpactProgram"/>: noise keeps them ringing, as loud and as bright as it
/// goes fast, and is heard itself where the two touch. It plays until its voice is stopped. Nothing allocates after the voice's first one.
/// </summary>
internal sealed class SlideSource(int deviceRate) : SynthSource
{
    private const int Lanes = 4;
    private const float Held = 0.35f; // of the time that a tone rings when the object is free: what it lies on damps it
    private const float RollBrightness = 0.2f; // beside a scrape: what rolls is only pushed
    private const float RollLoudness = 0.4f;
    private const float Rub = 0.4f; // how loud the noise itself is, beside the click of a hit

    private readonly float[] _frequencies = new float[ImpactSound.MaxModes];
    private readonly float[] _gains = new float[ImpactSound.MaxModes];
    private readonly float[] _decays = new float[ImpactSound.MaxModes]; // per frame
    private readonly float[] _cos = new float[ImpactSound.MaxModes]; // of a step, with the decay
    private readonly float[] _sin = new float[ImpactSound.MaxModes];
    private readonly float[] _x = new float[ImpactSound.MaxModes];
    private readonly float[] _y = new float[ImpactSound.MaxModes]; // what is heard
    private readonly float[] _push = new float[ImpactSound.MaxModes]; // what the noise adds in each frame
    private readonly float[] _pushTo = new float[ImpactSound.MaxModes];
    private readonly float[] _motion = new float[Parameters];

    private ImpactProgram? _program;
    private int _modes;
    private float _pitch;
    private float _rub;
    private float _low;
    private float _sway;
    private uint _random;

    /// <summary>The speed of a scrape and of a roll in m/s, and the load in N.</summary>
    public const int Parameters = 3;

    public void Start(ImpactProgram program, float size, uint seed, float pitch)
    {
        _program = program;
        _random = seed != 0 ? seed : 1u;
        _modes = 0;
        _rub = 0f;
        _low = 0f;
        _sway = 0.5f;
        FramesRendered = 0;
        Ended = false;
        Array.Clear(_motion);
        Array.Clear(_x);
        Array.Clear(_y);
        Array.Clear(_push);
        Array.Clear(_pushTo);

        size = size > 0f && float.IsFinite(size) ? Math.Clamp(size, 0.01f, 100f) : program.Size;
        var detune = 1f + 0.02f * (2f * NextRandom() - 1f);
        foreach (var mode in program.Modes)
        {
            var frequency = mode.Frequency / size * detune;
            if (!(frequency * pitch < 0.45f * deviceRate))
                continue;
            _frequencies[_modes] = frequency;
            _gains[_modes] = mode.Gain;
            _decays[_modes] = MathF.Pow(10f, -3f / Math.Clamp(mode.Decay * size * Held * deviceRate, 48f, 2f * deviceRate));
            _modes++;
        }

        for (var i = _modes; i % Lanes != 0; i++)
            (_frequencies[i], _gains[i], _decays[i]) = (0f, 0f, 0f);
        SetPitch(pitch);
    }

    public override void SetParameter(int index, float value)
    {
        if ((uint)index < Parameters)
            _motion[index] = value;
    }

    public override void Release() => _program = null;

    public override int Render(Span<float> buffer, int frames, float startPitch, float endPitch)
    {
        if (_program is not { } program || frames <= 0)
            return 0;
        if (endPitch != _pitch)
            SetPitch(endPitch);

        // Every surface is uneven, so it gets louder and quieter as it goes.
        _sway += (NextRandom() - _sway) * 0.25f;
        var (slip, roll, load) = (_motion[0], _motion[1], _motion[2]);
        var scraped = program.SlideGainOf(load, slip) * (0.75f + 0.5f * _sway);
        var rolled = program.SlideGainOf(load, roll) * RollLoudness * (0.4f + 1.2f * _sway);
        var scrapeHz = Math.Clamp(program.BrightnessHz * MathF.Sqrt(slip), 100f, 0.4f * deviceRate);
        var rollHz = Math.Clamp(program.BrightnessHz * RollBrightness * MathF.Sqrt(roll), 60f, 0.4f * deviceRate);
        for (var i = 0; i < _modes; i++)
        {
            var (a, b) = (_frequencies[i] / scrapeHz, _frequencies[i] / rollHz);
            (a, b) = (scraped / (1f + a * a), rolled / (1f + b * b));
            _pushTo[i] = _gains[i] * MathF.Sqrt((a * a + b * b) * (1f - _decays[i] * _decays[i]) * 2f); // so that it rings as loud however long it rings
        }

        var rubTo = MathF.Sqrt(scraped * scraped + rolled * rolled) * program.Click * Rub;
        var smooth = 1f - MathF.Exp(-2f * MathF.PI * (scraped >= rolled ? scrapeHz : rollHz) / deviceRate);
        rubTo *= MathF.Sqrt((2f - smooth) / smooth); // the filter takes loudness away, which is not meant here

        var mono = buffer[..frames];
        var noise = buffer.Slice(frames, frames);
        var rubStep = (rubTo - _rub) / frames;
        for (var i = 0; i < frames; i++)
        {
            var white = 1.732f * (2f * NextRandom() - 1f); // a loudness of 1
            noise[i] = white;
            _low += (white - _low) * smooth;
            _rub += rubStep;
            mono[i] = _low * _rub;
        }

        _rub = rubTo;
        for (var i = 0; i < _modes; i += Lanes)
            Ring(i, noise, mono);
        for (var i = frames - 1; i >= 0; i--)
            buffer[2 * i] = buffer[2 * i + 1] = mono[i];
        FramesRendered += frames;
        return frames;
    }

    private void Ring(int first, ReadOnlySpan<float> noise, Span<float> output)
    {
        var (cos, sin) = (Vector128.Create(_cos, first), Vector128.Create(_sin, first));
        var (x, y) = (Vector128.Create(_x, first), Vector128.Create(_y, first));
        var (push, to) = (Vector128.Create(_push, first), Vector128.Create(_pushTo, first));
        var step = (to - push) / output.Length;
        for (var i = 0; i < output.Length; i++)
        {
            output[i] += Vector128.Sum(y);
            var next = x * cos - y * sin + push * noise[i];
            y = x * sin + y * cos;
            x = next;
            push += step;
        }

        x.CopyTo(_x, first);
        y.CopyTo(_y, first);
        to.CopyTo(_push, first);
    }

    private void SetPitch(float pitch)
    {
        _pitch = pitch;
        for (var i = 0; i < _modes; i++)
        {
            var frequency = Math.Min(_frequencies[i] * pitch, 0.49f * deviceRate);
            var (sin, cos) = MathF.SinCos(2f * MathF.PI * frequency / deviceRate);
            (_cos[i], _sin[i]) = (cos * _decays[i], sin * _decays[i]);
        }

        for (var i = _modes; i % Lanes != 0; i++)
            (_cos[i], _sin[i]) = (0f, 0f);
    }

    private float NextRandom()
    {
        _random = AudioRandom.Next(_random);
        return AudioRandom.Unit(_random);
    }
}
