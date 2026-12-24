namespace MainframeEngine.Audio.Music;

/// <summary>
/// A compiled <see cref="MusicCurveInfo"/>: a layer's volume (dB) or filter cutoff (Hz) over one parameter. Volume is
/// interpolated in dB, cutoff on a log-frequency scale; over a discrete or labeled parameter the curve is a step
/// function (each value holds the last point at or below it). Evaluation does not allocate.
/// </summary>
public sealed class MusicCurve
{
    /// <summary>The lowest cutoff a curve may ask for.</summary>
    public const float MinCutoffHz = 20f;

    /// <summary>The highest cutoff (and an open low-pass).</summary>
    public const float MaxCutoffHz = 20000f;

    private readonly ParameterCurve _curve;

    public MusicCurve(int layer, MusicCurveTarget target, int parameter, MusicCurveShape shape, bool stepped, ReadOnlySpan<MusicCurvePoint> points)
    {
        if (points.Length == 0)
            throw new ArgumentException("A curve needs at least one point.", nameof(points));
        Layer = layer;
        Target = target;
        Parameter = parameter;
        Shape = shape;
        Stepped = stepped;
        var x = new float[points.Length];
        var y = new float[points.Length];
        for (var i = 0; i < points.Length; i++)
        {
            x[i] = points[i].X;
            y[i] = target == MusicCurveTarget.Cutoff
                ? Math.Clamp(points[i].Y, MinCutoffHz, MaxCutoffHz)
                : Math.Clamp(points[i].Y, AudioMath.SilenceDb, 24f);
        }

        _curve = new ParameterCurve(x, y, shape, stepped, logarithmic: target == MusicCurveTarget.Cutoff);
    }

    public int Layer { get; }

    public MusicCurveTarget Target { get; }

    public int Parameter { get; }

    public MusicCurveShape Shape { get; }

    /// <summary>Over a discrete or labeled parameter: a step function.</summary>
    public bool Stepped { get; }

    /// <summary>The curve's value at <paramref name="x"/>: dB for volume, Hz for cutoff.</summary>
    public float Evaluate(float x) => _curve.Evaluate(x);
}
