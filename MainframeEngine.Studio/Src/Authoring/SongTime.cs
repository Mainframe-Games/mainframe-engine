using System.Globalization;

namespace MainframeEngine.Studio;

/// <summary>
/// Times and pitches as text, for people and agents that write songs without the view: a position is <c>bar:beat</c> or
/// <c>bar:beat:ticks</c> (bars and beats from 1), a length is <c>2 bars</c>, <c>1.5 beats</c>, a note value (<c>1/8</c>, dotted <c>1/8.</c>,
/// triplet <c>1/8t</c>) or a number of ticks, and a pitch is <c>C#4</c> or <c>Db4</c> (60 = C4).
/// </summary>
public static class SongTime
{
    /// <summary><paramref name="tick"/> as <c>bar:beat</c>, with <c>:ticks</c> when it is not on a beat.</summary>
    public static string Position(long tick, Song song)
    {
        ArgumentNullException.ThrowIfNull(song);
        var (bar, beat) = (Math.Max(1, song.TicksPerBar), Math.Max(1, SongGrid.TicksPerBeat(song)));
        var within = SongGrid.Floor(tick, bar);
        var rest = (tick - within) % beat;
        var text = string.Create(CultureInfo.InvariantCulture, $"{within / bar + 1}:{(tick - within) / beat + 1}");
        return rest == 0 ? text : string.Create(CultureInfo.InvariantCulture, $"{text}:{rest}");
    }

    /// <summary>Reads a position (<c>3:1</c>, <c>3:2.5</c>, <c>3:2:480</c>) or a number of ticks.</summary>
    public static bool TryParsePosition(string? text, Song song, out long tick)
    {
        ArgumentNullException.ThrowIfNull(song);
        tick = 0;
        var parts = (text ?? "").Split(':', StringSplitOptions.TrimEntries);
        if (parts.Length == 1)
            return long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out tick);
        if (parts.Length > 3 || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var bar) || bar < 1
            || !Number(parts[1], out var beat) || beat < 1)
            return false;
        long rest = 0;
        if (parts.Length == 3 && !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out rest))
            return false;
        tick = (bar - 1) * song.TicksPerBar + (long)Math.Round((beat - 1) * SongGrid.TicksPerBeat(song)) + rest;
        return true;
    }

    /// <summary>Reads a length: <c>2 bars</c>, <c>1.5 beats</c>, <c>1/16</c>, <c>1/8.</c>, <c>1/8t</c> or ticks. A leading <c>-</c> makes it negative.</summary>
    public static bool TryParseLength(string? text, Song song, out long ticks)
    {
        ArgumentNullException.ThrowIfNull(song);
        ticks = 0;
        var value = (text ?? "").Trim();
        var negative = value.StartsWith('-');
        if (negative)
            value = value[1..].TrimStart();
        if (!Unsigned(value, song, out var length))
            return false;
        ticks = (long)Math.Round(negative ? -length : length);
        return true;
    }

    private static bool Unsigned(string value, Song song, out double ticks)
    {
        ticks = 0;
        if (Strip(value, "bars", "bar") is { } bars && Number(bars, out var count))
        {
            ticks = count * song.TicksPerBar;
            return true;
        }

        if (Strip(value, "beats", "beat") is { } beats && Number(beats, out count))
        {
            ticks = count * SongGrid.TicksPerBeat(song);
            return true;
        }

        if (value.Split('/') is [var top, var bottom])
        {
            var factor = 1.0;
            if (bottom.EndsWith('.'))
                (bottom, factor) = (bottom[..^1], 1.5);
            else if (bottom.EndsWith('t'))
                (bottom, factor) = (bottom[..^1], 2.0 / 3);
            if (!Number(top, out var over) || !Number(bottom, out var under) || under <= 0)
                return false;
            ticks = song.Ppq * 4.0 * over / under * factor;
            return true;
        }

        return Number(value, out ticks);
    }

    /// <summary>Reads a pitch: <c>A2</c>, <c>C#4</c>, <c>Bb3</c>, or a MIDI number.</summary>
    public static bool TryParsePitch(string? text, out int pitch)
    {
        pitch = 0;
        var value = (text ?? "").Trim();
        if (value.Length == 0)
            return false;
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out pitch))
            return pitch <= SongDocument.MaxPitch;
        var step = "C D EF G A B".IndexOf(char.ToUpperInvariant(value[0]), StringComparison.Ordinal);
        if (step < 0 || value[0] == ' ')
            return false;
        var at = 1;
        for (; at < value.Length && value[at] is '#' or 'b'; at++)
            step += value[at] == '#' ? 1 : -1;
        if (!int.TryParse(value.AsSpan(at), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var octave) || octave is < -1 or > 9)
            return false;
        pitch = (octave + 1) * 12 + step;
        return pitch is >= SongDocument.MinPitch and <= SongDocument.MaxPitch;
    }

    private static string? Strip(string value, params ReadOnlySpan<string> units)
    {
        foreach (var unit in units)
        {
            if (value.EndsWith(unit, StringComparison.Ordinal))
                return value[..^unit.Length].TrimEnd();
        }

        return null;
    }

    private static bool Number(string text, out double value) =>
        double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value);
}
