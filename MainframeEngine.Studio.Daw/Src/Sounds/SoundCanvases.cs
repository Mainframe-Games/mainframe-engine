using MainframeEngine.Audio;
using MainframeEngine.Audio.Music;
using System.Globalization;
using System.Numerics;

namespace MainframeEngine.Studio.Daw;

/// <summary>A picture of the panel of a sound: what it draws, and where things are in it.</summary>
internal abstract class SoundCanvas : ToolCanvas
{
    public const float Left = 44f;
    public const float Top = 12f;
    public const float Right = 14f;
    public const float Bottom = 26f;
    public const float Reach = 10f;

    protected static readonly Vector4 Back = Rgb(0x15, 0x17, 0x1c);
    protected static readonly Vector4 Grid = Rgb(0x2a, 0x2d, 0x36);
    protected static readonly Vector4 Label = Rgb(0x8b, 0x93, 0xa5);
    protected static readonly Vector4 White = Rgb(0xe8, 0xeb, 0xf2);
    protected static readonly Vector4 Blue = Rgb(0x60, 0xa5, 0xfa);
    protected static readonly Vector4 Amber = Rgb(0xfb, 0xbf, 0x24);

    protected float PlotWidth => MathF.Max(1f, ViewSize.X - Left - Right);

    protected float PlotHeight => MathF.Max(1f, ViewSize.Y - Top - Bottom);

    protected static float LogAt(float value, float min, float max) => MathF.Log(Math.Clamp(value, min, max) / min) / MathF.Log(max / min);

    protected static float LogFrom(float at, float min, float max) => min * MathF.Pow(max / min, Math.Clamp(at, 0f, 1f));

    protected void XTick(float x, string label)
    {
        Line(x, Top, x, Top + PlotHeight, Grid);
        Text(label, x - 6f, Top + PlotHeight + 15f, 10f, Label);
    }

    protected void YTick(float y, string label)
    {
        Line(Left, y, Left + PlotWidth, y, Grid);
        Text(label, 6f, y + 4f, 10f, Label);
    }

    protected void Dot(float x, float y, float radius, Vector4 color) => DrawCircle(new Vector2(x, y) * PixelScale, radius * PixelScale, color);
}

/// <summary>The tones of an <see cref="ImpactSound"/>, at the size of its object: pitch to the right, loudness upwards, and a tail as long as it rings.</summary>
internal sealed class TonesCanvas : SoundCanvas
{
    private const float MinHz = 20f;
    private const float MaxHz = 20000f;
    private const float FloorDb = -60f;
    private const float MaxTail = 90f;

    private static readonly (float Hz, string Label)[] s_ticks =
        [(50, "50"), (100, "100"), (200, "200"), (500, "500"), (1000, "1k"), (2000, "2k"), (5000, "5k"), (10000, "10k")];

    private static readonly (float Db, string Label)[] s_levels = [(0, "0 dB"), (-12, "-12"), (-24, "-24"), (-36, "-36"), (-48, "-48")];

    public readonly record struct Tone(float Hz, float Decay, float Gain);

    public List<Tone> Tones { get; } = [];

    /// <summary>They are the sound's own, and not of its material.</summary>
    public bool IsOwn { get; set; }

    public int Selected { get; set; } = -1;

    public float X(float hz) => Left + PlotWidth * LogAt(hz, MinHz, MaxHz);

    public float Y(float gain) => Top + PlotHeight * Math.Clamp(20f * MathF.Log10(MathF.Max(gain, 1e-6f)) / FloorDb, 0f, 1f);

    public float Hz(float x) => LogFrom((x - Left) / PlotWidth, MinHz, MaxHz);

    public float Gain(float y) => MathF.Pow(10f, Math.Clamp((y - Top) / PlotHeight, 0f, 1f) * FloorDb / 20f);

    /// <summary>The nearest tone in reach, or -1.</summary>
    public int Find(Vector2 point)
    {
        var (best, distance) = (-1, Reach);
        for (var i = 0; i < Tones.Count; i++)
        {
            var d = Vector2.Distance(point, new Vector2(X(Tones[i].Hz), Y(Tones[i].Gain)));
            if (d <= distance)
                (best, distance) = (i, d);
        }

        return best;
    }

    protected override void OnDraw()
    {
        Box(0, 0, ViewSize.X, ViewSize.Y, Back);
        foreach (var (hz, label) in s_ticks)
            XTick(X(hz), label);
        foreach (var (db, label) in s_levels)
            YTick(Top + PlotHeight * db / FloorDb, label);
        for (var i = 0; i < Tones.Count; i++)
        {
            var tone = Tones[i];
            var (x, y) = (X(tone.Hz), Y(tone.Gain));
            var color = i == Selected ? Amber : IsOwn ? Blue : Label;
            Line(x, y, x, Top + PlotHeight, WithAlpha(color, 0.45f), 2f);
            Line(x, y, MathF.Min(x + MaxTail * LogAt(tone.Decay, 0.01f, 10f), Left + PlotWidth), y, WithAlpha(color, 0.8f), 2f);
            Dot(x, y, i == Selected ? 6f : 4.5f, color);
        }

        if ((uint)Selected < (uint)Tones.Count)
        {
            var tone = Tones[Selected];
            var x = MathF.Min(X(tone.Hz) + 10f, Left + PlotWidth - 170f);
            Text(string.Create(CultureInfo.InvariantCulture, $"{tone.Hz:0.#} Hz · {tone.Decay:0.00} s · {20f * MathF.Log10(MathF.Max(tone.Gain, 1e-6f)):0.0} dB"), x, MathF.Max(Y(tone.Gain) - 9f, 11f), 11f, White);
        }
    }
}

/// <summary>What an impact is tried on: the size of the object to the right, and how hard it is hit upwards.</summary>
internal sealed class HitPad : SoundCanvas
{
    public const float MinSize = 0.05f;
    public const float MaxSize = 10f;
    private const float MinForce = 0.003f;
    private const float MaxForce = 3f;

    private static readonly (float Size, string Label)[] s_sizes = [(0.1f, "0.1 m"), (0.3f, "0.3 m"), (1f, "1 m"), (3f, "3 m")];
    private static readonly (float Force, string Label)[] s_forces = [(1f, "full"), (0.3f, "30 %"), (0.1f, "10 %"), (0.03f, "3 %"), (0.01f, "1 %")];

    /// <summary>Of the sound, in metres.</summary>
    public float Size { get; set; }

    /// <summary>The last hit: metres, and the share of the full impulse.</summary>
    public (float Size, float Force)? Last { get; set; }

    public Vector2 PointOf(float size, float force) => new(Left + PlotWidth * LogAt(size, MinSize, MaxSize), Top + PlotHeight * (1f - LogAt(force, MinForce, MaxForce)));

    public (float Size, float Force) At(Vector2 point) => (LogFrom((point.X - Left) / PlotWidth, MinSize, MaxSize), LogFrom(1f - (point.Y - Top) / PlotHeight, MinForce, MaxForce));

    protected override void OnDraw()
    {
        Box(0, 0, ViewSize.X, ViewSize.Y, Back);
        foreach (var (size, label) in s_sizes)
            XTick(PointOf(size, 1f).X, label);
        foreach (var (force, label) in s_forces)
            YTick(PointOf(1f, force).Y, label);
        var own = PointOf(Size, 1f).X;
        Line(own, Top, own, Top + PlotHeight, WithAlpha(Blue, 0.7f), 1.5f);
        if (Last is not { } last)
        {
            Text("Click to hit it: larger to the right, harder upwards", Left + 10f, Top + PlotHeight - 10f, 11f, Label);
            return;
        }

        var at = PointOf(last.Size, last.Force);
        Dot(at.X, at.Y, 5f + 9f * MathF.Sqrt(last.Force / MaxForce), WithAlpha(Amber, 0.35f));
        Dot(at.X, at.Y, 4f, Amber);
    }
}

/// <summary>A recording that grains are cut from, with the part of it that they are cut from.</summary>
internal sealed class RegionCanvas : SoundCanvas
{
    private static readonly float[] s_steps = [0.01f, 0.02f, 0.05f, 0.1f, 0.2f, 0.5f, 1f, 2f, 5f, 10f, 30f, 60f, 300f];

    private (float Low, float High)[] _peaks = [];
    private AudioClipData? _peaksOf;

    /// <summary>Null when there is none, or it cannot be read.</summary>
    public AudioClipData? Clip { get; set; }

    public string Notice { get; set; } = "";

    public float Start { get; set; }

    public float End { get; set; }

    public float Seconds => Clip is { SampleRate: > 0 } clip ? (float)clip.Frames / clip.SampleRate : 0f;

    public float X(float seconds) => Left + PlotWidth * (Seconds > 0f ? Math.Clamp(seconds / Seconds, 0f, 1f) : 0f);

    public float SecondsAt(float x) => Math.Clamp((x - Left) / PlotWidth, 0f, 1f) * Seconds;

    protected override void OnDraw()
    {
        Box(0, 0, ViewSize.X, ViewSize.Y, Back);
        if (Clip is not { } clip)
        {
            Text(Notice, 16f, 28f, 12f, Label);
            return;
        }

        var step = Array.Find(s_steps, s => Seconds / s <= 12f);
        if (step == 0f)
            step = Seconds / 10f;
        for (var t = 0f; t <= Seconds; t += step)
            XTick(X(t), string.Create(CultureInfo.InvariantCulture, $"{t:0.##} s"));

        var columns = (int)PlotWidth;
        if (_peaks.Length != columns || !ReferenceEquals(_peaksOf, clip))
            (_peaks, _peaksOf) = (PeaksOf(clip, columns), clip);
        var (x0, x1) = (X(Start), X(End));
        Box(x0, Top, x1 - x0, PlotHeight, WithAlpha(Blue, 0.12f));
        var middle = Top + PlotHeight * 0.5f;
        for (var i = 0; i < _peaks.Length; i++)
        {
            var x = Left + i;
            var (low, high) = _peaks[i];
            Box(x, middle - high * PlotHeight * 0.5f, 1f, MathF.Max(1f, (high - low) * PlotHeight * 0.5f), x >= x0 && x <= x1 ? Blue : WithAlpha(Label, 0.5f));
        }

        Box(x0 - 1f, Top, 2f, PlotHeight, Amber);
        Box(x1 - 1f, Top, 2f, PlotHeight, Amber);
    }

    /// <summary>The lowest and highest sample of each column.</summary>
    internal static (float Low, float High)[] PeaksOf(AudioClipData clip, int columns)
    {
        var peaks = new (float Low, float High)[columns];
        for (var i = 0; i < columns; i++)
        {
            var from = clip.Samples.Length * (long)i / columns;
            var to = Math.Max(from + 1, clip.Samples.Length * (long)(i + 1) / columns);
            var (low, high) = (1f, -1f);
            for (var s = from; s < to && s < clip.Samples.Length; s++)
                (low, high) = (MathF.Min(low, clip.Samples[s]), MathF.Max(high, clip.Samples[s]));
            peaks[i] = low > high ? (0f, 0f) : (MathF.Max(low, -1f), MathF.Min(high, 1f));
        }

        return peaks;
    }
}

/// <summary>A setting of a layer over a parameter of the game: a <see cref="GranularCurve"/>.</summary>
internal sealed class GrainCurveCanvas : SoundCanvas
{
    private static readonly (float Hz, string Label)[] s_cutoffs = [(20f, "20 Hz"), (100f, "100"), (300f, "300"), (1000f, "1k"), (3000f, "3k"), (10000f, "10k"), (20000f, "20k")];

    private ParameterCurve? _compiled;

    public GranularCurve? Curve { get; private set; }

    public GranularParameter? Parameter { get; private set; }

    /// <summary>What the parameter is set to here.</summary>
    public float Value { get; set; }

    public string Notice { get; set; } = "";

    public void Show(GranularCurve? curve, GranularParameter? parameter)
    {
        (Curve, Parameter, _compiled) = (curve, parameter, null);
        if (curve is null || parameter is null || curve.Points.Length == 0)
            return;
        var points = Array.ConvertAll(curve.Points, p => new Vector2(p.X, Limit(curve.Target, p.Y)));
        _compiled = new ParameterCurve(Array.ConvertAll(points, static p => p.X), Array.ConvertAll(points, static p => p.Y), curve.Shape, stepped: false, logarithmic: curve.Target == GranularTarget.Cutoff);
    }

    /// <summary>What the picture goes from and to. A curve that goes beyond it has a larger one.</summary>
    internal static (float Min, float Max) RangeOf(GranularCurve curve)
    {
        switch (curve.Target)
        {
            case GranularTarget.Volume: return (-60f, 12f);
            case GranularTarget.Pitch: return (-24f, 24f);
            case GranularTarget.Cutoff: return (20f, 20000f);
        }

        var max = 4f;
        foreach (var point in curve.Points)
        {
            while (point.Y > max && max < 100f)
                max *= 2f;
        }

        return (0f, max);
    }

    /// <summary>What does nothing, for a new curve.</summary>
    public static float NeutralOf(GranularTarget target) => target switch
    {
        GranularTarget.Volume or GranularTarget.Pitch => 0f,
        GranularTarget.Cutoff => 20000f,
        _ => 1f,
    };

    private static float Limit(GranularTarget target, float y) => target switch
    {
        GranularTarget.Volume => Math.Clamp(y, -80f, 24f),
        GranularTarget.Pitch => Math.Clamp(y, -48f, 48f),
        GranularTarget.Cutoff => Math.Clamp(y, 20f, 20000f),
        _ => Math.Clamp(y, 0f, 100f),
    };

    public Vector2 PointOf(Vector2 value)
    {
        var (min, max) = RangeOf(Curve!);
        var width = Parameter!.Max - Parameter.Min;
        var x = width > 0f ? Math.Clamp((value.X - Parameter.Min) / width, 0f, 1f) : 0f;
        var y = Curve!.Target == GranularTarget.Cutoff ? LogAt(value.Y, min, max) : Math.Clamp((value.Y - min) / (max - min), 0f, 1f);
        return new Vector2(Left + PlotWidth * x, Top + PlotHeight * (1f - y));
    }

    public Vector2 ValueAt(Vector2 point)
    {
        var (min, max) = RangeOf(Curve!);
        var x = Math.Clamp((point.X - Left) / PlotWidth, 0f, 1f);
        var y = Math.Clamp(1f - (point.Y - Top) / PlotHeight, 0f, 1f);
        return new Vector2(Rounded(Parameter!.Min + (Parameter.Max - Parameter.Min) * x), Rounded(Curve!.Target == GranularTarget.Cutoff ? LogFrom(y, min, max) : min + (max - min) * y));
    }

    // Three digits that say something, for files that can be read.
    private static float Rounded(float value) => value == 0f ? 0f : float.Parse(value.ToString("G3", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    /// <summary>The nearest point in reach, or -1.</summary>
    public int Find(Vector2 at)
    {
        if (Curve is null || Parameter is null)
            return -1;
        var (best, distance) = (-1, Reach);
        for (var i = 0; i < Curve.Points.Length; i++)
        {
            var d = Vector2.Distance(at, PointOf(Curve.Points[i]));
            if (d <= distance)
                (best, distance) = (i, d);
        }

        return best;
    }

    protected override void OnDraw()
    {
        Box(0, 0, ViewSize.X, ViewSize.Y, Back);
        if (Curve is not { } curve || Parameter is not { } parameter || _compiled is not { } compiled)
        {
            Text(Notice, 16f, 28f, 12f, Label);
            return;
        }

        var (min, max) = RangeOf(curve);
        if (curve.Target == GranularTarget.Cutoff)
        {
            foreach (var (hz, label) in s_cutoffs)
                YTick(Top + PlotHeight * (1f - LogAt(hz, min, max)), label);
        }

        for (var i = 0; i <= 4; i++)
        {
            if (curve.Target != GranularTarget.Cutoff)
                YTick(Top + PlotHeight * (1f - i / 4f), string.Create(CultureInfo.InvariantCulture, $"{min + (max - min) * i / 4f:0.#}"));
            var x = parameter.Min + (parameter.Max - parameter.Min) * i / 4f;
            XTick(Left + PlotWidth * i / 4f, string.Create(CultureInfo.InvariantCulture, $"{x:0.##}"));
        }

        var steps = Math.Max(2, (int)(PlotWidth / 4f));
        var before = default(Vector2);
        for (var i = 0; i <= steps; i++)
        {
            var x = parameter.Min + (parameter.Max - parameter.Min) * i / steps;
            var at = PointOf(new Vector2(x, compiled.Evaluate(x)));
            if (i > 0)
                Line(before.X, before.Y, at.X, at.Y, Blue, 2f);
            before = at;
        }

        foreach (var point in curve.Points)
        {
            var at = PointOf(point);
            Dot(at.X, at.Y, 5f, White);
        }

        var now = PointOf(new Vector2(Value, min)).X;
        Line(now, Top, now, Top + PlotHeight, Amber, 1.5f);
    }
}
