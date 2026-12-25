namespace MainframeEngine.Studio;

/// <summary>
/// Integrated loudness by ITU-R BS.1770-4, as streaming services and broadcasters measure it: the two K-weighting filters, 400 ms blocks every
/// 100 ms, and the gates at −70 LUFS and 10 LU below the ungated mean.
/// </summary>
public static class LoudnessMeter
{
    /// <summary>What <see cref="Integrated"/> gives for silence, or for less than one 400 ms block.</summary>
    public const double Silence = double.NegativeInfinity;

    /// <summary>The loudness of interleaved stereo in LUFS (a full-scale sine at 997 Hz on one channel is −3.01).</summary>
    public static double Integrated(ReadOnlySpan<float> stereo, int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        var step = sampleRate / 10;
        var steps = stereo.Length / 2 / step;
        if (steps < 4)
            return Silence;
        // Energy of each 100 ms step; a block is four of them.
        var energy = new double[steps];
        for (var channel = 0; channel < 2; channel++)
        {
            var (shelf, highPass) = (Shelf(sampleRate), HighPass(sampleRate));
            for (var i = 0; i < steps; i++)
            {
                double sum = 0;
                for (var f = i * step; f < (i + 1) * step; f++)
                {
                    var y = highPass.Next(shelf.Next(stereo[f * 2 + channel]));
                    sum += y * y;
                }

                energy[i] += sum / step;
            }
        }

        var blocks = new double[steps - 3];
        for (var i = 0; i < blocks.Length; i++)
            blocks[i] = (energy[i] + energy[i + 1] + energy[i + 2] + energy[i + 3]) / 4;
        var gate = Math.Pow(10, (-70 + 0.691) / 10);
        gate = Math.Max(gate, MeanAbove(blocks, gate) * 0.1);
        var mean = MeanAbove(blocks, gate);
        return mean > 0 ? -0.691 + 10 * Math.Log10(mean) : Silence;
    }

    private static double MeanAbove(double[] blocks, double gate)
    {
        double sum = 0;
        var count = 0;
        foreach (var block in blocks)
        {
            if (block <= gate)
                continue;
            sum += block;
            count++;
        }

        return count == 0 ? 0 : sum / count;
    }

    // The standard gives the filters' coefficients at 48 kHz only; these are the analog prototypes they come from, at any rate.
    private static Biquad Shelf(int rate)
    {
        const double f0 = 1681.974450955533, gain = 3.999843853973347, q = 0.7071752369554196;
        var k = Math.Tan(Math.PI * f0 / rate);
        var vh = Math.Pow(10, gain / 20);
        var vb = Math.Pow(vh, 0.4996667741545416);
        var a0 = 1 + k / q + k * k;
        return new Biquad((vh + vb * k / q + k * k) / a0, 2 * (k * k - vh) / a0, (vh - vb * k / q + k * k) / a0, 2 * (k * k - 1) / a0, (1 - k / q + k * k) / a0);
    }

    private static Biquad HighPass(int rate)
    {
        const double f0 = 38.13547087602444, q = 0.5003270373238773;
        var k = Math.Tan(Math.PI * f0 / rate);
        var a0 = 1 + k / q + k * k;
        return new Biquad(1, -2, 1, 2 * (k * k - 1) / a0, (1 - k / q + k * k) / a0);
    }

    private struct Biquad(double b0, double b1, double b2, double a1, double a2)
    {
        private double _z1, _z2;

        public double Next(double x)
        {
            var y = b0 * x + _z1;
            _z1 = b1 * x - a1 * y + _z2;
            _z2 = b2 * x - a2 * y;
            return y;
        }
    }
}
