namespace MainframeEngine.Audio.Music;

/// <summary>
/// Breakpoints over a parameter's value, sorted by x: what <see cref="MusicCurve"/> and a granular sound's curves share. Values outside the points
/// hold the end values. Evaluation does not allocate.
/// </summary>
internal sealed class ParameterCurve
{
    private readonly float[] _x;
    private readonly float[] _y;
    private readonly MusicCurveShape _shape;
    private readonly bool _stepped;
    private readonly bool _logarithmic;

    /// <summary>Takes both arrays (sorting them together). <paramref name="logarithmic"/> interpolates between the values' logarithms, which must be positive.</summary>
    public ParameterCurve(float[] x, float[] y, MusicCurveShape shape, bool stepped, bool logarithmic)
    {
        if (x.Length == 0)
            throw new ArgumentException("A curve needs at least one point.", nameof(x));
        (_x, _y, _shape, _stepped, _logarithmic) = (x, y, shape, stepped, logarithmic);
        Array.Sort(_x, _y);
        if (!logarithmic)
            return;
        for (var i = 0; i < _y.Length; i++)
            _y[i] = MathF.Log(_y[i]);
    }

    public float Evaluate(float x)
    {
        var y = EvaluateRaw(x);
        return _logarithmic ? MathF.Exp(y) : y;
    }

    private float EvaluateRaw(float x)
    {
        var last = _x.Length - 1;
        if (float.IsNaN(x) || x <= _x[0])
            return _y[0];
        if (x >= _x[last])
            return _y[last];
        var i = 1;
        while (_x[i] < x)
            i++;
        // _x[i - 1] < x <= _x[i]
        if (_stepped)
            return x == _x[i] ? _y[i] : _y[i - 1];
        var span = _x[i] - _x[i - 1];
        var t = span > 0 ? (x - _x[i - 1]) / span : 1f;
        if (_shape == MusicCurveShape.Smooth)
            t = (1f - MathF.Cos(MathF.PI * t)) * 0.5f;
        return _y[i - 1] + (_y[i] - _y[i - 1]) * t;
    }
}
