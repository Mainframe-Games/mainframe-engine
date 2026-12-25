namespace MainframeEngine.Studio;

/// <summary>How <see cref="ModeFit"/> looks at a recording.</summary>
/// <param name="Size">The largest side in metres of what was hit.</param>
/// <param name="FullImpulse">How hard it was hit, in kg m/s: a hit like this will be as loud as the sound gets.</param>
/// <param name="MaxModes">The most tones to find.</param>
public sealed record ModeFitOptions(float Size = 1f, float FullImpulse = 10f, int MaxModes = ImpactSound.MaxModes);

/// <summary>
/// Finds the tones that an object rings with in the recording of a hit, for an <see cref="ImpactSound"/> that plays it at any force and size (docs/audio/impacts.md#from-a-recording).
/// </summary>
/// <remarks>
/// The strongest tone is found, matched with a sine that dies away, and taken out of the recording; then the next one, until what is left is noise. What is left in the first
/// milliseconds is the click.
/// </remarks>
public sealed class ModeFit
{
    private const double SkipSeconds = 0.003; // the click, which is no tone
    private const double MaxSeconds = 3;
    private const double ClickSeconds = 0.004;
    private const double MinHz = 30;
    private const double MaxHz = 16000;
    private const double Floor = 1e-3; // -60 dB beside the loudest tone
    private const double NoisePeak = 40;
    private const double MinDecay = 0.01;
    private const double MaxDecay = 4; // times the length of the recording: that much is not seen in it any more

    private ModeFit(ImpactSound sound, float explained, float startSeconds) => (Sound, Explained, StartSeconds) = (sound, explained, startSeconds);

    /// <summary>The sound, with the tones from low to high.</summary>
    public ImpactSound Sound { get; }

    /// <summary>The share of the recording's energy that is in the tones, from 0 to 1. The rest is its click, noise and the room. Little means that the object does not ring, or that there is more than one hit.</summary>
    public float Explained { get; }

    /// <summary>Where in the recording the hit is.</summary>
    public float StartSeconds { get; }

    /// <summary>Finds the tones of the loudest hit in a recording.</summary>
    /// <param name="samples">Mono.</param>
    /// <param name="sampleRate">In Hz.</param>
    /// <param name="options">What was hit, and how hard.</param>
    /// <exception cref="InvalidDataException">There is no hit in it, or none that rings.</exception>
    public static ModeFit Of(ReadOnlySpan<float> samples, int sampleRate, ModeFitOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 8000);
        var start = FindHit(samples);
        var skipped = (int)(SkipSeconds * sampleRate);
        var hit = samples[start..Math.Min(samples.Length, start + skipped + (int)(MaxSeconds * sampleRate))];
        if (hit.Length < skipped + sampleRate / 50)
            throw new InvalidDataException("The recording ends right after the hit: at least 0.03 s of it are needed.");

        var rest = new double[hit.Length - skipped];
        for (var i = 0; i < rest.Length; i++)
            rest[i] = hit[skipped + i];
        var whole = Energy(rest);
        var tones = FindTones(rest, sampleRate, Math.Clamp(options.MaxModes, 1, ImpactSound.MaxModes));
        if (tones.Count == 0)
            throw new InvalidDataException("No tone was found in the recording.");

        // As it was when it was hit, before what was left out.
        for (var i = 0; i < tones.Count; i++)
            tones[i] = tones[i] with { Gain = tones[i].Gain * Math.Pow(10, 3 * Math.Min(1, SkipSeconds / tones[i].Decay)) };
        tones.Sort(static (a, b) => b.Gain.CompareTo(a.Gain));
        tones.RemoveAll(tone => tone.Gain < tones[0].Gain * Floor);
        return new ModeFit(ToSound(tones, hit, sampleRate, options), (float)Math.Clamp(1 - Energy(rest) / whole, 0, 1), (float)start / sampleRate);
    }

    // The first sample that belongs to the loudest hit.
    private static int FindHit(ReadOnlySpan<float> samples)
    {
        var (peak, at) = (0f, 0);
        for (var i = 0; i < samples.Length; i++)
        {
            if (Math.Abs(samples[i]) > peak)
                (peak, at) = (Math.Abs(samples[i]), i);
        }

        if (peak < 1e-4f)
            throw new InvalidDataException("The recording is silent.");
        // Back until it has been quiet for a while: tones swing through zero.
        var quiet = 0;
        var start = at;
        for (var i = at; i >= 0 && quiet < 256; i--)
        {
            if (Math.Abs(samples[i]) > 0.05f * peak)
                (start, quiet) = (i, 0);
            else
                quiet++;
        }

        return start;
    }

    private readonly record struct Tone(double Hz, double Decay, double Gain);

    // Takes them out of the signal.
    private static List<Tone> FindTones(double[] signal, int rate, int max)
    {
        var size = 1;
        while (size < signal.Length)
            size *= 2;
        size *= 2; // peaks between the lines are found better
        var (re, im) = (new double[size], new double[size]);
        var tones = new List<(Tone Tone, double Cos, double Sin)>();
        var before = Energy(signal);
        for (var misses = 0; tones.Count < max && misses < 4;)
        {
            var hz = StrongestTone(signal, rate, re, im, tones);
            if (hz <= 0)
                break;
            var (tone, cos, sin) = Match(signal, rate, hz);
            Remove(signal, rate, tone, cos, sin);
            var after = Energy(signal);
            var isNoise = after > before * 0.99999 || (tones.Count > 0 && tone.Gain < tones[0].Tone.Gain * Floor);
            before = after;
            if (isNoise)
            {
                misses++;
                continue;
            }

            tones.Add((tone, cos, sin));
            Rematch(signal, rate, tones, near: tone.Hz);
            before = Energy(signal);
        }

        Rematch(signal, rate, tones, near: null);
        return tones.ConvertAll(static found => found.Tone);
    }

    // A tone was matched while others were still there, or with what was wrongly taken for a part of it: matches again those near a frequency, or all.
    private static void Rematch(double[] signal, int rate, List<(Tone Tone, double Cos, double Sin)> tones, double? near)
    {
        for (var round = 0; round < (near is null ? 2 : 6); round++)
        {
            for (var i = 0; i < tones.Count; i++)
            {
                var (tone, cos, sin) = tones[i];
                if (near is { } hz && (tones.Count == 1 || Math.Abs(tone.Hz - hz) > Math.Max(30, 0.1 * hz)))
                    continue;
                Remove(signal, rate, tone, -cos, -sin);
                tones[i] = Refine(signal, rate, tone.Hz, tone.Decay);
                Remove(signal, rate, tones[i].Tone, tones[i].Cos, tones[i].Sin);
            }
        }
    }

    private static double StrongestTone(double[] signal, int rate, double[] re, double[] im, List<(Tone Tone, double Cos, double Sin)> known)
    {
        Array.Clear(im);
        Array.Clear(re);
        // The end of a hit is noise: what matters is weighed by its start.
        for (var i = 0; i < signal.Length; i++)
            re[i] = signal[i] * (0.5 + 0.5 * Math.Cos(Math.PI * i / signal.Length));
        Fft.Transform(re, im, inverse: false);
        var perLine = (double)rate / re.Length;
        var (best, line) = (0.0, 0);
        var last = (int)(Math.Min(MaxHz, 0.45 * rate) / perLine);
        for (var i = Math.Max(1, (int)(MinHz / perLine)); i < last; i++)
        {
            var power = Power(i);
            if (power > best && power >= Power(i - 1) && power >= Power(i + 1) && !IsKnown(i * perLine))
                (best, line) = (power, i);
        }

        if (line == 0 || best < NoisePeak * MedianPower(line))
            return 0;
        var (left, middle, right) = (Math.Log(Power(line - 1) + 1e-30), Math.Log(best + 1e-30), Math.Log(Power(line + 1) + 1e-30));
        var curve = left - 2 * middle + right;
        return (line + (curve < 0 ? Math.Clamp(0.5 * (left - right) / curve, -0.5, 0.5) : 0)) * perLine;

        // From a third of its frequency to three times that. The top of noise is some 15 times as high as its middle.
        double MedianPower(int at)
        {
            var (from, to) = (Math.Max(1, at / 3), Math.Min(re.Length / 2, at * 3 + 16));
            var powers = new double[to - from];
            for (var i = from; i < to; i++)
                powers[i - from] = Power(i);
            Array.Sort(powers);
            return powers[powers.Length / 2];
        }

        double Power(int i) => re[i] * re[i] + im[i] * im[i];

        // What an imperfect match has left of a tone is not another one.
        bool IsKnown(double hz)
        {
            foreach (var (tone, _, _) in known)
            {
                if (Math.Abs(tone.Hz - hz) < Math.Max(4, 0.004 * hz))
                    return true;
            }

            return false;
        }
    }

    // The sine near this frequency that takes the most energy out of the signal, by its pitch and how fast it dies away.
    private static (Tone Tone, double Cos, double Sin) Match(double[] signal, int rate, double hz)
    {
        var (decay, energy) = (MinDecay, -1.0);
        for (var candidate = MinDecay; candidate <= LongestDecay(signal, rate); candidate *= 1.5)
        {
            var taken = Fit(signal, rate, hz, candidate).Energy;
            if (taken > energy)
                (decay, energy) = (candidate, taken);
        }

        return Refine(signal, rate, hz, decay);
    }

    private static (Tone Tone, double Cos, double Sin) Refine(double[] signal, int rate, double hz, double decay)
    {
        var energy = Fit(signal, rate, hz, decay).Energy;
        var (hzStep, decayStep) = (0.25 * Math.Max((double)rate / signal.Length, 1 / decay), 1.25);
        for (var round = 0; round < 18; round++)
        {
            var isBetter = Try(hz + hzStep, decay) || Try(hz - hzStep, decay);
            isBetter |= Try(hz, Math.Min(LongestDecay(signal, rate), decay * decayStep)) || Try(hz, Math.Max(MinDecay, decay / decayStep));
            if (!isBetter)
                (hzStep, decayStep) = (hzStep / 2, Math.Sqrt(decayStep));
        }

        var (cos, sin, _) = Fit(signal, rate, hz, decay);
        return (new Tone(hz, decay, Math.Sqrt(cos * cos + sin * sin)), cos, sin);

        bool Try(double otherHz, double otherDecay)
        {
            var taken = Fit(signal, rate, otherHz, otherDecay).Energy;
            if (taken <= energy)
                return false;
            (hz, decay, energy) = (otherHz, otherDecay, taken);
            return true;
        }
    }

    private static double LongestDecay(double[] signal, int rate) => MaxDecay * signal.Length / rate;

    // Least squares for a cosine and a sine that die away, and the energy that they have of the signal.
    private static (double Cos, double Sin, double Energy) Fit(double[] signal, int rate, double hz, double decay)
    {
        var (stepCos, stepSin) = Step(rate, hz, decay);
        var (c, s) = (1.0, 0.0);
        double cc = 0, ss = 0, cs = 0, xc = 0, xs = 0;
        var end = Math.Min(signal.Length, (int)(decay * rate * 1.5) + 1); // -90 dB
        for (var i = 0; i < end; i++)
        {
            var x = signal[i];
            cc += c * c;
            ss += s * s;
            cs += c * s;
            xc += x * c;
            xs += x * s;
            (c, s) = (c * stepCos - s * stepSin, c * stepSin + s * stepCos);
        }

        var determinant = cc * ss - cs * cs;
        if (determinant < 1e-12)
            return (0, 0, 0);
        var (cos, sin) = ((xc * ss - xs * cs) / determinant, (xs * cc - xc * cs) / determinant);
        return (cos, sin, cos * xc + sin * xs);
    }

    private static void Remove(double[] signal, int rate, Tone tone, double cos, double sin)
    {
        var (stepCos, stepSin) = Step(rate, tone.Hz, tone.Decay);
        var (c, s) = (1.0, 0.0);
        for (var i = 0; i < signal.Length; i++)
        {
            signal[i] -= cos * c + sin * s;
            (c, s) = (c * stepCos - s * stepSin, c * stepSin + s * stepCos);
        }
    }

    private static (double Cos, double Sin) Step(int rate, double hz, double decay)
    {
        var shrink = Math.Pow(10, -3 / (decay * rate));
        var (sin, cos) = Math.SinCos(2 * Math.PI * hz / rate);
        return (cos * shrink, sin * shrink);
    }

    // The sound takes from high tones by its brightness, and its gains add up to 1.
    private static ImpactSound ToSound(List<Tone> tones, ReadOnlySpan<float> hit, int rate, ModeFitOptions options)
    {
        var brightness = 1000.0;
        foreach (var tone in tones)
        {
            if (tone.Gain > tones[0].Gain * 0.01)
                brightness = Math.Max(brightness, tone.Hz);
        }

        brightness = Math.Min(brightness, 20000);
        var modes = new List<ImpactMode>(tones.Count);
        var (loudest, sum) = (0.0, 0.0);
        foreach (var tone in tones)
        {
            loudest = Math.Max(loudest, Lifted(tone));
            sum += tone.Gain;
        }

        foreach (var tone in tones.OrderBy(static t => t.Hz))
            modes.Add(new ImpactMode((float)Math.Round(tone.Hz, 2), (float)Math.Round(tone.Decay, 4), (float)Math.Round(Lifted(tone) / loudest, 5)));
        return new ImpactSound
        {
            Size = options.Size,
            ModesSize = options.Size,
            FullImpulse = options.FullImpulse,
            BrightnessHz = (float)Math.Round(brightness),
            Click = (float)Math.Round(Math.Clamp(ClickOf(tones, hit, rate) / sum, 0, 1), 3),
            Modes = modes,
        };

        double Lifted(Tone tone) => tone.Gain * (1 + tone.Hz / brightness * (tone.Hz / brightness));
    }

    // How loud the first milliseconds are beyond what the tones have there.
    private static double ClickOf(List<Tone> tones, ReadOnlySpan<float> hit, int rate)
    {
        var frames = Math.Min(hit.Length, (int)(ClickSeconds * rate));
        var recorded = 0.0;
        for (var i = 0; i < frames; i++)
            recorded += hit[i] * hit[i];
        var ringing = 0.0; // a sine has half the energy of its peak
        foreach (var tone in tones)
            ringing += 0.5 * tone.Gain * tone.Gain * frames;
        // Noise that dies away has about a sixth of the energy of its start.
        return Math.Sqrt(6 * Math.Max(0, recorded - ringing) / Math.Max(1, frames));
    }

    private static double Energy(double[] signal)
    {
        var sum = 0.0;
        foreach (var x in signal)
            sum += x * x;
        return sum;
    }
}
