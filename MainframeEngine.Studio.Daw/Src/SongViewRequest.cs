using System.Globalization;

namespace MainframeEngine.Studio.Daw;

/// <summary>What of a song is to be on the screen when it opens (<c>--music-view</c>, for <c>mfe music open</c> and <c>snapshot</c>).</summary>
/// <param name="Pane">Under the tracks; null for what is there.</param>
/// <param name="Track">The track to select, by name or id; null for the first.</param>
/// <param name="Bar">The first bar shown, from 1; null for the start.</param>
/// <param name="Fits">Zooms so that the whole song, and in the piano roll the whole clip, are seen from there.</param>
internal sealed record SongViewRequest(SongBottomPanel? Pane, string? Track, int? Bar, bool Fits)
{
    /// <summary>Reads <c>pane=roll&amp;track=Bass&amp;bar=5&amp;fit</c>, with names escaped as in a URL.</summary>
    /// <exception cref="FormatException">It is something else.</exception>
    public static SongViewRequest Parse(string text)
    {
        var request = new SongViewRequest(null, null, null, false);
        foreach (var part in text.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var split = part.IndexOf('=', StringComparison.Ordinal);
            var (name, value) = split < 0 ? (part, "") : (part[..split], Uri.UnescapeDataString(part[(split + 1)..]));
            request = name switch
            {
                "pane" => request with { Pane = PaneOf(value) },
                "track" => request with { Track = value },
                "bar" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var bar) && bar > 0 => request with { Bar = bar },
                "fit" => request with { Fits = true },
                _ => throw new FormatException($"'{part}' is no part of a view: pane=roll|mixer|curves|none, track=<name>, bar=<n>, fit"),
            };
        }

        return request;
    }

    private static SongBottomPanel PaneOf(string name) => name switch
    {
        "roll" => SongBottomPanel.PianoRoll,
        "mixer" => SongBottomPanel.Mixer,
        "curves" => SongBottomPanel.Curves,
        "none" => SongBottomPanel.None,
        _ => throw new FormatException($"'{name}' is no pane: roll, mixer, curves, none"),
    };

    /// <summary>Selects what it names, and scrolls and zooms to it. The canvases have their sizes.</summary>
    /// <exception cref="ArgumentException">The song has no such track.</exception>
    public void ApplyTo(SongTab tab)
    {
        var song = tab.Document.Song;
        var from = ((Bar ?? 1) - 1) * song.TicksPerBar;
        var track = Track is null ? tab.SelectedTrack
            : song.FindTrack(Track) ?? song.Tracks.Find(t => string.Equals(t.Name, Track, StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException($"There is no track '{Track}'.");
        var clip = track?.Clips.Where(c => c.End > from).MinBy(static c => c.Start) ?? track?.Clips.FirstOrDefault();
        tab.SelectClip(track, clip);
        var controller = tab.Controller;
        tab.ArrangeScrollTick = from;
        if (clip is not null)
            tab.RollScrollTick = Math.Max(0, from - clip.Start);
        if (!Fits)
            return;
        controller.ZoomArrangement((controller.ArrangeSize.X - 16) / Math.Max(song.TicksPerBar, song.EndTick - from));
        if (clip is not null)
            controller.ZoomRoll((controller.RollSize.X - SongCanvasController.KeyboardWidth - 16) / Math.Max(song.TicksPerBar, clip.Length - tab.RollScrollTick));
    }
}
