using System.Globalization;
using System.Text.Json;

namespace MainframeEngine.Studio;

/// <summary>Says in words how two versions of a song differ.</summary>
internal static class SongChanges
{
    // The properties of a track in its file, and what they are called.
    private static readonly (string Property, string Name)[] TrackParts =
    [
        ("name", "name"), ("instrument", "instrument"), ("inserts", "effects"), ("volumeDb", "volume"), ("pan", "pan"), ("mute", "mute"), ("solo", "solo"), ("layer", "layer"), ("color", "colour"),
    ];

    /// <summary>One line for each thing that is different, such as <c>Bass: notes in bars 5-8, volume</c>. Empty for two that are the same.</summary>
    public static List<string> Between(Song before, Song after)
    {
        using var a = JsonDocument.Parse(SongFormat.Write(before));
        using var b = JsonDocument.Parse(SongFormat.Write(after));
        var lines = new List<string>();
        if (before.Tempo != after.Tempo)
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"Tempo: {after.Tempo:0.###}, was {before.Tempo:0.###}"));
        foreach (var (property, name) in ((string, string)[])[("timeSignature", "Time signature"), ("loop", "Loop"), ("render", "Render settings"), ("master", "Master"), ("adaptive", "Adaptive music")])
        {
            if (!AreEqual(a.RootElement, b.RootElement, property))
                lines.Add(name);
        }

        foreach (var track in before.Tracks)
        {
            if (IndexIn(after, track) < 0)
                lines.Add($"{track.Name}: removed");
        }

        for (var i = 0; i < after.Tracks.Count; i++)
        {
            var track = after.Tracks[i];
            var old = IndexIn(before, track);
            if (old < 0)
            {
                lines.Add($"{track.Name}: new");
                continue;
            }

            var parts = TrackDifferences(before, before.Tracks[old], a.RootElement.GetProperty("tracks")[old], after, track, b.RootElement.GetProperty("tracks")[i]);
            if (parts.Count > 0)
                lines.Add($"{track.Name}: {string.Join(", ", parts)}");
        }

        return lines;
    }

    /// <summary>Whether they are written the same.</summary>
    public static bool AreEqual(SongTrack a, SongTrack b) =>
        JsonElement.DeepEquals(JsonSerializer.SerializeToElement(a, SongJsonContext.Default.SongTrack), JsonSerializer.SerializeToElement(b, SongJsonContext.Default.SongTrack));

    // Ids are used again once a track is gone.
    private static int IndexIn(Song song, SongTrack track) => song.Tracks.FindIndex(t => t.Id == track.Id && t.Kind == track.Kind);

    private static bool AreEqual(JsonElement a, JsonElement b, string property)
    {
        var (inA, inB) = (a.TryGetProperty(property, out var x), b.TryGetProperty(property, out var y));
        return inA == inB && (!inA || JsonElement.DeepEquals(x, y));
    }

    private static List<string> TrackDifferences(Song before, SongTrack old, JsonElement oldJson, Song after, SongTrack track, JsonElement json)
    {
        var parts = new List<string>();
        if (!AreEqual(oldJson, json, "clips"))
            parts.Add(NotesText(before, old, after, track) ?? "clips");
        foreach (var (property, name) in TrackParts)
        {
            if (!AreEqual(oldJson, json, property))
                parts.Add(name);
        }

        return parts;
    }

    // The bars in which other notes stand; null when all of them are the same.
    private static string? NotesText(Song before, SongTrack old, Song after, SongTrack track)
    {
        var notes = Notes(old);
        notes.SymmetricExceptWith(Notes(track));
        if (notes.Count == 0)
            return null;
        var perBar = Math.Max(1, Math.Min(before.TicksPerBar, after.TicksPerBar));
        var first = (notes.Min(static n => n.Start) / perBar) + 1;
        var last = (notes.Max(static n => n.Start) / perBar) + 1;
        return first == last ? string.Create(CultureInfo.InvariantCulture, $"notes in bar {first}") : string.Create(CultureInfo.InvariantCulture, $"notes in bars {first}-{last}");
    }

    private static HashSet<(long Start, long Length, int Pitch, int Velocity)> Notes(SongTrack track)
    {
        var notes = new HashSet<(long, long, int, int)>();
        foreach (var clip in track.Clips.OfType<MidiClip>())
        {
            foreach (var note in clip.Notes)
                notes.Add((clip.Start + note.Start, note.Length, note.Pitch, note.Velocity));
        }

        return notes;
    }
}
