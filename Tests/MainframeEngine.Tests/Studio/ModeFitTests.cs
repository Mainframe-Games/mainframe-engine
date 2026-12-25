using MainframeEngine.Studio;

namespace MainframeEngine.Tests.Studio;

/// <summary>The tones of an object found in the recording of a hit (docs/audio/impacts.md#from-a-recording, issue #407).</summary>
public sealed class ModeFitTests
{
    private const int Rate = 48000;

    // A hit after some silence, with noise under it.
    private static float[] Record(double seconds, double noise, double click, params (double Hz, double Decay, double Gain)[] tones)
    {
        var random = new Random(3);
        var samples = new float[(int)(seconds * Rate)];
        const int Start = 4000;
        for (var i = 0; i < samples.Length; i++)
        {
            var x = noise * (2 * random.NextDouble() - 1);
            var t = (double)(i - Start) / Rate;
            if (t >= 0)
            {
                x += click * Math.Pow(10, -3 * t / 0.004) * (2 * random.NextDouble() - 1);
                foreach (var (hz, decay, gain) in tones)
                    x += gain * Math.Pow(10, -3 * t / decay) * Math.Sin(2 * Math.PI * hz * t);
            }

            samples[i] = (float)x;
        }

        return samples;
    }

    [Fact]
    public void FindsTheTonesOfABell()
    {
        (double Hz, double Decay, double Gain)[] tones = [(212.4, 2.1, 0.3), (589.7, 1.4, 0.2), (601.2, 0.9, 0.1), (1377, 0.6, 0.15), (3120.5, 0.25, 0.05)];
        var fit = ModeFit.Of(Record(2.5, noise: 0.0005, click: 0.05, tones), Rate, new ModeFitOptions(Size: 0.4f, FullImpulse: 3f));

        Assert.InRange(fit.Explained, 0.99f, 1f);
        Assert.InRange(fit.StartSeconds, 0.082f, 0.085f);
        var sound = fit.Sound;
        Assert.Equal((0.4f, 0.4f, 3f), (sound.Size, sound.ModesSize, sound.FullImpulse));
        Assert.InRange(sound.Modes.Count, tones.Length, tones.Length + 4);
        foreach (var (hz, decay, gain) in tones)
        {
            var mode = sound.Modes.MinBy(m => Math.Abs(m.Frequency - hz))!;
            Assert.InRange(mode.Frequency, hz - 0.5, hz + 0.5);
            Assert.InRange(mode.Decay, decay * 0.93, decay * 1.07);
            // As it is heard: the brightness takes from the high ones.
            var over = mode.Frequency / sound.BrightnessHz;
            var low = sound.Modes.MinBy(m => Math.Abs(m.Frequency - 212.4))!;
            var lowOver = low.Frequency / sound.BrightnessHz;
            Assert.InRange(mode.Gain / (1 + over * over) / (low.Gain / (1 + lowOver * lowOver)), gain / 0.3 * 0.9, gain / 0.3 * 1.1);
        }
    }

    [Fact]
    public void AShortThudWithNoiseHasFewTones()
    {
        var fit = ModeFit.Of(Record(0.6, noise: 0.002, click: 0.3, (96, 0.18, 0.5), (171, 0.12, 0.3)), Rate, new ModeFitOptions());
        var loud = fit.Sound.Modes.Where(static m => m.Gain > 0.3f).ToList();
        Assert.Equal(2, loud.Count);
        Assert.InRange(loud[0].Frequency, 95f, 97f);
        Assert.InRange(loud[1].Frequency, 169f, 173f);
        Assert.InRange(loud[0].Decay, 0.16f, 0.2f);
        Assert.InRange(fit.Sound.Click, 0.1f, 1f);
        Assert.InRange(fit.Explained, 0.95f, 1f);
    }

    [Fact]
    public void WithoutAHitItSaysSo()
    {
        Assert.Throws<InvalidDataException>(() => ModeFit.Of(new float[Rate], Rate, new ModeFitOptions()));
        Assert.Throws<InvalidDataException>(() => ModeFit.Of(Record(0.09, 0, 0, (400, 1, 0.5)), Rate, new ModeFitOptions()));

        var random = new Random(1); // noise does not ring
        var noise = new float[Rate];
        for (var i = 0; i < noise.Length; i++)
            noise[i] = 0.2f * (2f * random.NextSingle() - 1f);
        Assert.Throws<InvalidDataException>(() => ModeFit.Of(noise, Rate, new ModeFitOptions()));
    }
}
