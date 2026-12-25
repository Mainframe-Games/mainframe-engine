using System.Numerics;
using System.Runtime.InteropServices;
using MainframeEngine.Audio.Dsp;
using MainframeEngine.Audio.Music;

namespace MainframeEngine.Audio;

/// <summary>
/// Plays a <see cref="GranularProgram"/> on the audio thread, for one <see cref="AudioVoice"/>: starts grains, moves the parameters and mixes the layers.
/// The voice keeps it from its first granular sound on; after that nothing allocates.
/// </summary>
/// <remarks>
/// Parameters, curves and starts of grains are worked out every <see cref="TickFrames"/> frames from the start of the sound, not once a block, so the
/// output for a seed does not depend on the size of the device's blocks.
/// </remarks>
internal sealed class GranularSource
{
    private const int TickFrames = 64;
    private const float SmoothSeconds = 0.010f; // of volume and cutoff, as SpatialSmoother has
    private const int FadeSteps = 1024;
    private const double Whole = 1L << 32; // one frame of a recording

    private static readonly float[] s_fade = CreateFade();

    private readonly int _rate;
    private readonly float _smooth;
    private readonly Grain[] _grains = new Grain[GranularSound.MaxGrains];
    private readonly LayerState[] _layers = new LayerState[GranularSound.MaxLayers];
    private readonly float[] _values = new float[GranularSound.MaxParameters];
    private readonly float[] _targets = new float[GranularSound.MaxParameters];
    private readonly float[] _mix = new float[TickFrames * 2];

    private GranularProgram? _program;
    private int _count; // grains
    private int _tickLeft;
    private long _spawnFrames; // for how long grains still start
    private uint _random;
    private bool _moved; // a parameter did: the curves have to be read again

    public GranularSource(int deviceRate)
    {
        _rate = deviceRate;
        _smooth = 1f - MathF.Exp(-TickFrames / (SmoothSeconds * deviceRate));
    }

    /// <summary>Frames played at the device's rate.</summary>
    public long FramesRendered { get; private set; }

    /// <summary>The last grain of a sound with an end has ended.</summary>
    public bool Ended { get; private set; }

    /// <summary>Grains that sound (tests).</summary>
    public int ActiveGrains => _count;

    public void Start(GranularProgram program, uint seed, bool endless, double startFrame = 0)
    {
        _program = program;
        _count = 0;
        _tickLeft = 0;
        _random = seed != 0 ? seed : 1u;
        _spawnFrames = endless || program.Duration <= 0f ? long.MaxValue : Math.Max(1, (long)((program.Duration - startFrame / program.SampleRate) * _rate));
        _moved = true;
        FramesRendered = 0;
        Ended = false;
        Array.Clear(_layers);
        for (var i = 0; i < program.Parameters.Count; i++)
            _values[i] = _targets[i] = program.Parameters.DefaultOf(i);
    }

    public void Release()
    {
        _program = null;
        _count = 0;
        Array.Clear(_grains); // they hold recordings
    }

    /// <summary>A parameter goes to a value the game thread has clamped. Before the first frame it is there at once.</summary>
    public void SetParameter(int index, float value)
    {
        if (_program is not { } program || (uint)index >= (uint)program.Parameters.Count)
            return;
        _targets[index] = value;
        if (FramesRendered != 0 && program.Parameters.SeekSpeedOf(index) > 0f)
            return;
        _values[index] = value;
        _moved = true;
    }

    /// <summary>Fills <paramref name="buffer"/> with stereo; returns the frames before the end.</summary>
    public int Render(Span<float> buffer, int frames, float startPitch, float endPitch)
    {
        if (_program is not { } program)
            return 0;
        var done = 0;
        while (done < frames)
        {
            if (_tickLeft == 0)
            {
                if (_spawnFrames == 0 && _count == 0)
                {
                    Ended = true;
                    break;
                }

                BeginTick(program);
            }

            var n = Math.Min(_tickLeft, frames - done);
            var pitch = startPitch + (endPitch - startPitch) * ((done + n * 0.5f) / frames);
            var output = buffer.Slice(done * 2, n * 2);
            output.Clear();
            for (var i = 0; i < program.Layers.Length; i++)
                MixLayer(i, program.Layers[i].Filtered, output, n, pitch);
            _tickLeft -= n;
            if (_tickLeft == 0)
                TakeOutEnded(); // not between blocks: the order they are added in would change
            done += n;
        }

        FramesRendered += done;
        return done;
    }

    private void BeginTick(GranularProgram program)
    {
        _tickLeft = TickFrames;
        var parameters = program.Parameters;
        for (var i = 0; i < parameters.Count; i++)
        {
            if (_values[i] == _targets[i])
                continue;
            var step = parameters.SeekSpeedOf(i) * TickFrames / _rate;
            var left = _targets[i] - _values[i];
            _values[i] = MathF.Abs(left) <= step ? _targets[i] : _values[i] + MathF.CopySign(step, left);
            _moved = true;
        }

        var spawn = (int)Math.Min(TickFrames, _spawnFrames);
        if (_spawnFrames != long.MaxValue)
            _spawnFrames -= spawn;
        for (var i = 0; i < program.Layers.Length; i++)
        {
            var layer = program.Layers[i];
            ref var state = ref _layers[i];
            if (_moved)
                ReadCurves(layer, ref state);
            Smooth(layer, ref state);
            var before = _count;
            StartGrains(layer, i, ref state, spawn);
            state.Sounds = _count > before || HasGrains(i);
            state.Tail = state.Sounds ? _rate / 10 : Math.Max(0, state.Tail - TickFrames);
        }

        _moved = false;
    }

    private bool HasGrains(int layer)
    {
        for (var i = 0; i < _count; i++)
        {
            if (_grains[i].Layer == layer)
                return true;
        }

        return false;
    }

    private void ReadCurves(GranularProgram.Layer layer, ref LayerState state)
    {
        var (volume, density, length, pitch, cutoff) = (layer.VolumeDb, layer.Density, layer.Length, layer.Pitch, layer.CutoffHz);
        foreach (ref readonly var curve in layer.Curves.AsSpan())
        {
            var value = curve.Values.Evaluate(_values[curve.Parameter]);
            switch (curve.Target)
            {
                case GranularTarget.Volume:
                    volume = Math.Max(AudioMath.SilenceDb, volume + value);
                    break;
                case GranularTarget.Density:
                    density *= value;
                    break;
                case GranularTarget.Length:
                    length *= value;
                    break;
                case GranularTarget.Pitch:
                    pitch += value;
                    break;
                case GranularTarget.Cutoff:
                    cutoff = Math.Min(cutoff, value);
                    break;
            }
        }

        state.TargetGain = AudioMath.DbToLinear(Math.Min(volume, 24f));
        state.Density = Math.Min(density, GranularProgram.MaxDensity);
        state.Length = Math.Clamp(length, 0.001f, 2f);
        state.Pitch = Math.Clamp(pitch, -48f, 48f);
        state.TargetCutoff = cutoff;
    }

    private void Smooth(GranularProgram.Layer layer, ref LayerState state)
    {
        if (!state.Started)
        {
            state.Started = true;
            state.Gain = state.TargetGain; // GainStep is 0
            state.Cutoff = 0f; // the filter is set below
        }

        state.Gain += state.GainStep * TickFrames;
        state.GainStep = (state.TargetGain - state.Gain) * _smooth / TickFrames;
        if (!layer.Filtered || state.Cutoff == state.TargetCutoff)
            return;
        var next = state.Cutoff + (state.TargetCutoff - state.Cutoff) * _smooth;
        state.Cutoff = state.Cutoff == 0f || MathF.Abs(next - state.TargetCutoff) < 0.5f ? state.TargetCutoff : next;
        state.Left.Set(state.Cutoff, Svf.ButterworthQ, _rate);
        state.Right.CopyCoefficients(state.Left);
    }

    private void StartGrains(GranularProgram.Layer layer, int index, ref LayerState state, int frames)
    {
        if (frames == 0 || state.Density <= 0f)
            return;
        var perFrame = state.Density / _rate;
        state.UntilNext -= perFrame * frames;
        while (state.UntilNext <= 0f)
        {
            StartGrain(layer, index, state, Math.Clamp(frames + (int)(state.UntilNext / perFrame), 0, frames - 1));
            // Between even steps and those of events that come at any time (exponential).
            var random = -MathF.Log(1f - NextRandom());
            state.UntilNext += Math.Max(1e-3f, 1f + (random - 1f) * layer.TimingRandomness);
        }
    }

    private void StartGrain(GranularProgram.Layer layer, int index, in LayerState state, int delay)
    {
        // As many random numbers for each, so one that is left out does not change those after it.
        ref readonly var clip = ref layer.Clips[(int)(NextRandom() * layer.Clips.Length)];
        var length = state.Length * (1f + layer.LengthRandomness * (2f * NextRandom() - 1f));
        var pitch = state.Pitch + layer.PitchSpread * (2f * NextRandom() - 1f);
        var place = NextRandom();
        var quieter = layer.VolumeSpreadDb * NextRandom();
        AudioMath.PanGains(layer.StereoSpread * (2f * NextRandom() - 1f), out var left, out var right);
        if (_count == _grains.Length)
            return;

        var step = (double)clip.SampleRate / _rate * MathF.Pow(2f, pitch / 12f);
        var region = clip.End - clip.Start;
        var frames = Math.Clamp((int)(length * _rate), 16, Math.Max(16, (int)(region / step)));
        var room = Math.Max(0.0, region - frames * step);
        // Grains that overlap add up like noise: with their power held, density changes the texture and not the volume.
        var overlap = state.Density * state.Length * (1f - 0.625f * layer.Fade);
        var gain = MathF.Pow(10f, -quieter / 20f) / MathF.Sqrt(Math.Max(1f, overlap));
        _grains[_count++] = new Grain
        {
            Samples = clip.Samples,
            Stereo = clip.Stereo,
            ClipFrames = clip.Frames,
            Position = (long)((clip.Start + room * place) * Whole),
            Step = step * Whole,
            Layer = index,
            Delay = delay,
            Frame = 0,
            Frames = frames,
            FadeScale = 2f * FadeSteps / (layer.Fade * frames),
            Left = gain * left,
            Right = gain * right,
        };
    }

    private void MixLayer(int index, bool filtered, Span<float> output, int frames, float pitch)
    {
        ref var state = ref _layers[index];
        if (!state.Sounds && !(filtered && state.Tail > 0)) // a filter rings on for a while
            return;
        var mix = _mix.AsSpan(0, frames * 2);
        mix.Clear();
        for (var i = 0; i < _count; i++)
        {
            if (_grains[i].Layer == index)
                AddGrain(ref _grains[i], mix, frames, pitch);
        }

        if (filtered)
        {
            for (var i = 0; i < mix.Length; i += 2)
            {
                mix[i] = state.Left.Process(mix[i], out _, out _);
                mix[i + 1] = state.Right.Process(mix[i + 1], out _, out _);
            }

            if (frames == _tickLeft)
            {
                state.Left.Flush();
                state.Right.Flush();
            }
        }

        var at = TickFrames - _tickLeft;
        for (var i = 0; i < frames; i++)
        {
            var gain = state.Gain + state.GainStep * (at + i);
            output[2 * i] += mix[2 * i] * gain;
            output[2 * i + 1] += mix[2 * i + 1] * gain;
        }
    }

    private static void AddGrain(ref Grain grain, Span<float> mix, int frames, float pitch)
    {
        var from = Math.Min(grain.Delay, frames);
        grain.Delay -= from;
        var count = Math.Min(frames - from, grain.Frames - grain.Frame);
        if (count <= 0)
            return;
        var step = (long)(grain.Step * pitch);
        var length = (long)grain.ClipFrames << 32;
        if (step >= length)
        {
            grain.Frame = grain.Frames; // a recording of a few samples: nothing to hear
            return;
        }

        var samples = grain.Samples;
        var fade = s_fade.AsSpan(0, FadeSteps + 2);
        var (position, frame) = (grain.Position, grain.Frame);
        var (gainLeft, gainRight) = (grain.Left, grain.Right);
        var output = MemoryMarshal.Cast<float, Vector2>(mix).Slice(from, count);
        for (var f = 0; f < output.Length; f++, frame++)
        {
            if (position >= length)
                position -= length; // only when the voice's pitch went up after it was cut
            var i0 = (int)(position >> 32);
            var t = (int)((position & uint.MaxValue) >> 1) * (1f / int.MaxValue);
            var i1 = i0 + 1 < grain.ClipFrames ? i0 + 1 : i0;
            position += step;

            var x = Math.Min(Math.Min(frame, grain.Frames - frame) * grain.FadeScale, FadeSteps);
            var at = (int)x;
            var window = fade[at] + (fade[at + 1] - fade[at]) * (x - at);

            if (grain.Stereo)
            {
                var left = samples[2 * i0] + (samples[2 * i1] - samples[2 * i0]) * t;
                var right = samples[2 * i0 + 1] + (samples[2 * i1 + 1] - samples[2 * i0 + 1]) * t;
                output[f] += new Vector2(left * window * gainLeft, right * window * gainRight);
            }
            else
            {
                var sample = (samples[i0] + (samples[i1] - samples[i0]) * t) * window;
                output[f] += new Vector2(sample * gainLeft, sample * gainRight);
            }
        }

        grain.Position = position;
        grain.Frame = frame;
    }

    private void TakeOutEnded()
    {
        for (var i = _count - 1; i >= 0; i--)
        {
            if (_grains[i].Frame < _grains[i].Frames)
                continue;
            _grains[i] = _grains[--_count];
            _grains[_count].Samples = null!;
        }
    }

    // xorshift32, in [0, 1).
    private float NextRandom()
    {
        _random = AudioRandom.Next(_random);
        return AudioRandom.Unit(_random);
    }

    // Half a cosine, from 0 to 1.
    private static float[] CreateFade()
    {
        var fade = new float[FadeSteps + 2]; // the last one twice, to interpolate up to
        for (var i = 0; i <= FadeSteps; i++)
            fade[i] = 0.5f - 0.5f * MathF.Cos(MathF.PI * i / FadeSteps);
        fade[^1] = 1f;
        return fade;
    }

    private struct Grain
    {
        public float[] Samples;
        public bool Stereo;
        public int ClipFrames;
        public long Position; // 32.32 fixed point
        public double Step; // in the same units
        public int Layer;
        public int Delay;
        public int Frame;
        public int Frames;
        public float FadeScale;
        public float Left;
        public float Right;
    }

    private struct LayerState
    {
        public bool Started;
        public float UntilNext; // in steps between grains
        public float Density;
        public float Length;
        public float Pitch;
        public float TargetGain;
        public float Gain;
        public float GainStep;
        public float TargetCutoff;
        public float Cutoff;
        public bool Sounds;
        public int Tail;
        public Svf Left;
        public Svf Right;
    }
}

/// <summary>xorshift32, for the random choices of the audio code.</summary>
internal static class AudioRandom
{
    /// <summary>The state after <paramref name="state"/>, which must not be 0.</summary>
    public static uint Next(uint state)
    {
        state ^= state << 13;
        state ^= state >> 17;
        state ^= state << 5;
        return state;
    }

    /// <summary>A state as a number in [0, 1).</summary>
    public static float Unit(uint state) => (state >> 8) * (1f / (1 << 24));
}
