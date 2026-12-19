using MainframeEngine.Audio;
using SoundFlow.Abstracts;
using SoundFlow.Components;
using SoundFlow.Enums;
using SoundFlow.Modifiers;
using SoundFlow.Structs;

namespace MainframeEngine.Cli.Sfx;

/// <summary>The source of a placeholder: one of SoundFlow's oscillator shapes, or seeded white noise.</summary>
internal enum SfxWave
{
    Sine,
    Square,
    Sawtooth,
    Triangle,
    Noise,
}

/// <summary>
/// A placeholder sound: a source whose pitch sweeps (exponentially) from <see cref="StartHz"/> to <see cref="EndHz"/>
/// over <see cref="SweepSeconds"/>, optionally jumping by <see cref="JumpRatio"/> at <see cref="JumpAt"/>; a low-pass
/// whose cutoff sweeps over the whole sound; an ADSR envelope held at <see cref="Sustain"/> for <see cref="Hold"/>.
/// </summary>
internal sealed record SfxRecipe(
    string Name,
    string Description,
    SfxWave Wave,
    float StartHz,
    float EndHz,
    float SweepSeconds,
    float Attack,
    float Decay,
    float Sustain,
    float Hold,
    float Release,
    float CutoffStartHz,
    float CutoffEndHz,
    float Volume = 0.7f,
    float JumpAt = 0f,
    float JumpRatio = 1f)
{
    public float Seconds => Attack + Decay + Hold + Release;
}

/// <summary>
/// Renders <see cref="SfxRecipe"/>s offline through SoundFlow's own components (<see cref="Oscillator"/>,
/// <see cref="EnvelopeGenerator"/>, the <see cref="Filter"/> modifier) on the engine's device-less
/// <see cref="NullAudioEngine"/>: 44.1 kHz mono floats, the same samples for the same recipe and seed.
/// </summary>
internal static class SfxRenderer
{
    public const int SampleRate = 44100;
    private const int Block = 64; // pitch and cutoff move once per block (1.5 ms)

    public static float[] Render(SfxRecipe recipe, int seed)
    {
        var random = new Random(seed);
        var detune = 1f + 0.06f * (2f * (float)random.NextDouble() - 1f); // ±6 % pitch: a different take per seed
        var format = new AudioFormat { Format = SampleFormat.F32, Channels = 1, Layout = ChannelLayout.Mono, SampleRate = SampleRate };
        using var engine = new NullAudioEngine();

        Oscillator? oscillator = null;
        SoundComponent source = recipe.Wave == SfxWave.Noise
            ? new SeededNoise(engine, format, random.Next())
            : oscillator = new Oscillator(engine, format) { Type = Shape(recipe.Wave), Amplitude = 1f };
        var filter = new Filter(format) { Type = FilterType.LowPass, CutoffFrequency = recipe.CutoffStartHz, Resonance = 0.7f };
        source.AddModifier(filter);
        var envelope = new EnvelopeGenerator(engine, format)
        {
            AttackTime = recipe.Attack,
            DecayTime = recipe.Decay,
            SustainLevel = recipe.Sustain,
            ReleaseTime = recipe.Release,
        };
        envelope.TriggerOn();

        var total = (int)MathF.Ceiling(recipe.Seconds * SampleRate);
        var samples = new float[total];
        var levels = new float[Block];
        var releaseAt = recipe.Attack + recipe.Decay + recipe.Hold;
        var released = false;
        for (var start = 0; start < total; start += Block)
        {
            var count = Math.Min(Block, total - start);
            var time = start / (float)SampleRate;
            if (oscillator is not null)
                oscillator.Frequency = FrequencyAt(recipe, time) * detune;
            filter.CutoffFrequency = Exponential(recipe.CutoffStartHz, recipe.CutoffEndHz, time / recipe.Seconds);
            if (!released && time >= releaseAt)
            {
                envelope.TriggerOff();
                released = true;
            }

            var block = samples.AsSpan(start, count);
            source.Process(block, 1);
            var level = levels.AsSpan(0, count);
            level.Clear();
            envelope.Process(level, 1);
            for (var i = 0; i < count; i++)
                block[i] *= level[i] * recipe.Volume;
        }

        return samples;
    }

    public static float FrequencyAt(SfxRecipe recipe, float time)
    {
        var hz = Exponential(recipe.StartHz, recipe.EndHz, recipe.SweepSeconds <= 0f ? 1f : time / recipe.SweepSeconds);
        return recipe.JumpAt > 0f && time >= recipe.JumpAt ? hz * recipe.JumpRatio : hz;
    }

    private static float Exponential(float from, float to, float t) => from * MathF.Pow(to / from, Math.Clamp(t, 0f, 1f));

    private static Oscillator.WaveformType Shape(SfxWave wave) => wave switch
    {
        SfxWave.Sine => Oscillator.WaveformType.Sine,
        SfxWave.Square => Oscillator.WaveformType.Square,
        SfxWave.Sawtooth => Oscillator.WaveformType.Sawtooth,
        SfxWave.Triangle => Oscillator.WaveformType.Triangle,
        _ => throw new ArgumentOutOfRangeException(nameof(wave), wave, null),
    };

    /// <summary>White noise from a seeded <see cref="Random"/>: SoundFlow's noise oscillator is not seedable.</summary>
    private sealed class SeededNoise : SoundComponent
    {
        private readonly Random _random;

        public SeededNoise(AudioEngine engine, AudioFormat format, int seed)
            : base(engine, format)
        {
            _random = new Random(seed);
            Name = "Seeded noise";
        }

        protected override void GenerateAudio(Span<float> buffer, int channels)
        {
            for (var i = 0; i < buffer.Length; i++)
                buffer[i] = 2f * (float)_random.NextDouble() - 1f;
        }
    }
}
