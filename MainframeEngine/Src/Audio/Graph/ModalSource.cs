using System.Runtime.Intrinsics;

namespace MainframeEngine.Audio;

/// <summary>
/// Plays a hit on an <see cref="ImpactProgram"/>: each tone is a point that turns around a circle that shrinks, four at a time, and the click is noise that
/// dies away. Nothing allocates after the voice's first one.
/// </summary>
internal sealed class ModalSource(int deviceRate) : SynthSource
{
    private const int Lanes = 4;
    private const float Floor = 3e-4f; // -70 dB: a tone below it is left out

    private readonly float[] _frequencies = new float[ImpactSound.MaxModes];
    private readonly float[] _decays = new float[ImpactSound.MaxModes]; // per frame
    private readonly float[] _cos = new float[ImpactSound.MaxModes]; // of a step, with the decay
    private readonly float[] _sin = new float[ImpactSound.MaxModes];
    private readonly float[] _x = new float[ImpactSound.MaxModes];
    private readonly float[] _y = new float[ImpactSound.MaxModes]; // what is heard
    private readonly int[] _ends = new int[ImpactSound.MaxModes / Lanes]; // when all four are below the floor

    private int _modes;
    private int _end;
    private int _frame;
    private float _pitch;
    private float _click;
    private float _clickDecay;
    private float _clickSmooth;
    private float _clickLow;
    private int _clickEnd;
    private uint _random;

    /// <summary>Tones that ring (tests).</summary>
    public int Modes => _modes;

    public void Start(ImpactProgram program, in ImpactHit hit, uint seed, float pitch)
    {
        _random = seed != 0 ? seed : 1u;
        _frame = 0;
        _modes = 0;
        _end = 0;
        FramesRendered = 0;
        Ended = false;

        var hardness = program.HardnessOf(hit.Impulse);
        var gain = program.GainOf(hit.Impulse);
        var bright = program.BrightnessHz * MathF.Sqrt(hardness); // a harder hit is over sooner, and a short push shakes the high tones too
        var size = hit.Size > 0f && float.IsFinite(hit.Size) ? Math.Clamp(hit.Size, 0.01f, 100f) : program.Size;
        var middle = 1f - (float.IsFinite(hit.Edge) ? Math.Clamp(hit.Edge, 0f, 1f) : 0.7f);
        var detune = 1f + 0.02f * (2f * NextRandom() - 1f);
        Array.Clear(_ends);
        for (var i = 0; i < program.Modes.Length; i++)
        {
            var mode = program.Modes[i];
            var (off, louder) = (NextRandom(), NextRandom()); // as many for each, whether it is heard or not
            var frequency = mode.Frequency / size * detune * (1f + 0.004f * (2f * off - 1f));
            var decay = mode.Decay * size * deviceRate;
            var place = Math.Max(0.15f, MathF.Abs(MathF.Cos(i * MathF.PI * 0.5f * middle))); // the nodes of every other one are in the middle
            var over = frequency / bright;
            var amplitude = gain * mode.Gain * place * (0.85f + 0.3f * louder) / (1f + over * over);
            if (!(amplitude > Floor) || !(frequency * pitch < 0.45f * deviceRate))
                continue;
            var end = (int)Math.Min(decay * MathF.Log10(amplitude / Floor) / 3f, 60f * deviceRate) + 1;
            _frequencies[_modes] = frequency;
            _decays[_modes] = MathF.Pow(10f, -3f / decay);
            _x[_modes] = amplitude;
            _y[_modes] = 0f;
            ref var last = ref _ends[_modes / Lanes];
            last = Math.Max(last, end);
            _end = Math.Max(_end, end);
            _modes++;
        }

        for (var i = _modes; i % Lanes != 0; i++)
            (_frequencies[i], _decays[i], _x[i], _y[i]) = (0f, 0f, 0f, 0f);
        SetPitch(pitch);

        _click = gain * program.Click;
        _clickDecay = MathF.Pow(10f, -3f / Math.Max(1f, program.ClickSeconds * 2f * deviceRate));
        _clickSmooth = 1f - MathF.Exp(-2f * MathF.PI * Math.Min(bright, 0.4f * deviceRate) / deviceRate);
        _clickLow = 0f;
        _clickEnd = _click > Floor ? (int)(MathF.Log(Floor / _click) / MathF.Log(_clickDecay)) + 1 : 0;
        _end = Math.Max(_end, _clickEnd);
    }

    public override void Release()
    {
        _modes = 0;
        _end = 0;
    }

    public override int Render(Span<float> buffer, int frames, float startPitch, float endPitch)
    {
        if (endPitch != _pitch)
            SetPitch(endPitch);
        frames = Math.Min(frames, _end - _frame);
        if (frames <= 0)
        {
            Ended = true;
            return 0;
        }

        // Mono in the first half, and spread to both sides at the end.
        var mono = buffer[..frames];
        mono.Clear();
        for (var i = 0; i < _modes; i += Lanes)
        {
            var count = Math.Min(frames, _ends[i / Lanes] - _frame);
            if (count > 0)
                Ring(i, mono[..count]);
        }

        AddClick(mono);
        for (var i = frames - 1; i >= 0; i--)
            buffer[2 * i] = buffer[2 * i + 1] = mono[i];
        _frame += frames;
        FramesRendered = _frame;
        return frames;
    }

    private void Ring(int first, Span<float> output)
    {
        var (cos, sin) = (Of(_cos, first), Of(_sin, first));
        var (x, y) = (Of(_x, first), Of(_y, first));
        for (var i = 0; i < output.Length; i++)
        {
            output[i] += Vector128.Sum(y);
            var next = x * cos - y * sin;
            y = x * sin + y * cos;
            x = next;
        }

        x.CopyTo(_x, first);
        y.CopyTo(_y, first);
    }

    private static Vector128<float> Of(float[] values, int first) => Vector128.Create(values, first);

    private void AddClick(Span<float> output)
    {
        var count = Math.Min(output.Length, _clickEnd - _frame);
        for (var i = 0; i < count; i++)
        {
            _clickLow += (2f * NextRandom() - 1f - _clickLow) * _clickSmooth;
            output[i] += _clickLow * _click;
            _click *= _clickDecay;
        }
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
