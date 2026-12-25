using System.Globalization;
using System.Text;
using System.Text.Json;
using MainframeEngine.Audio.Music;

namespace MainframeEngine.Studio;

/// <summary>
/// A song written out for a reader that has no view (<c>mfe music describe</c>, docs/audio/studio-cli.md#describe): as JSON with everything
/// <see cref="SongEdits"/> can change, under the names it uses, or as text with the notes bar by bar.
/// </summary>
public static class SongDescription
{
    /// <summary>
    /// Writes the song's properties into the current object of <paramref name="w"/>. Notes are <c>["A2", start, length, velocity]</c> in ticks from
    /// their clip's start, in the song's order, and can be passed to <c>setNotes</c> as they are.
    /// </summary>
    /// <param name="notes">False leaves the notes out and gives their number.</param>
    /// <param name="plugins">The plugins that can be played; null for none.</param>
    public static void Write(Utf8JsonWriter w, Song song, bool notes = true, PluginCatalog? plugins = null)
    {
        ArgumentNullException.ThrowIfNull(w);
        ArgumentNullException.ThrowIfNull(song);
        w.WriteNumber("tempo", song.Tempo);
        w.WriteStartArray("timeSignature");
        w.WriteNumberValue(song.TimeSignature[0]);
        w.WriteNumberValue(song.TimeSignature[1]);
        w.WriteEndArray();
        w.WriteNumber("ticksPerBeat", SongGrid.TicksPerBeat(song));
        w.WriteNumber("ticksPerBar", song.TicksPerBar);
        w.WriteNumber("bars", Bars(song));
        w.WriteNumber("seconds", Math.Round(song.TicksToSeconds(song.EndTick), 3));
        w.WriteNumber("volumeDb", song.Master.VolumeDb);
        w.WriteStartObject("loop");
        w.WriteBoolean("enabled", song.Loop.Enabled);
        w.WriteNumber("start", song.Loop.Start);
        w.WriteNumber("end", song.Loop.End);
        w.WriteEndObject();
        w.WritePropertyName("render");
        JsonSerializer.Serialize(w, song.Render, SongJsonContext.Default.SongRenderSettings);
        WriteInserts(w, song.Master.Inserts, plugins);

        w.WriteStartArray("tracks");
        foreach (var track in song.Tracks)
            WriteTrack(w, song, track, notes, plugins);
        w.WriteEndArray();
        if (song.Adaptive is { } adaptive)
            WriteAdaptive(w, song, adaptive);
    }

    private static void WriteTrack(Utf8JsonWriter w, Song song, SongTrack track, bool notes, PluginCatalog? plugins)
    {
        w.WriteStartObject();
        w.WriteString("id", track.Id);
        w.WriteString("name", track.Name);
        w.WriteString("kind", SongEditReader.NameOf(track.Kind, SongJsonContext.Default.SongTrackKind));
        w.WriteNumber("volumeDb", track.VolumeDb);
        w.WriteNumber("pan", track.Pan);
        w.WriteBoolean("mute", track.Mute);
        w.WriteBoolean("solo", track.Solo);
        if (track.Color is { } color)
            w.WriteString("color", color);
        if (track.Layer is { } layer)
            w.WriteString("layer", layer);
        if (track.Kind == SongTrackKind.Instrument)
        {
            w.WriteString("instrument", track.Instrument?.DisplayName);
            if (track.Instrument?.Plugin?.ClassId is { } classId)
                w.WriteString("plugin", classId);
            if (track.Instrument?.Preset is { } preset)
                w.WriteString("preset", preset);
            if (track.Instrument is { IsWavetable: true, Patch: { } patch })
            {
                w.WritePropertyName("patch");
                JsonSerializer.Serialize(w, patch, SongJsonContext.Default.SynthPatch);
            }
        }

        if (SongCheck.Unplayed(track, plugins) is { } unplayed)
            w.WriteString("notPlayed", unplayed);
        WriteInserts(w, track.Inserts, plugins);
        w.WriteStartArray("clips");
        foreach (var clip in track.Clips)
            WriteClip(w, song, clip, notes);
        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static void WriteInserts(Utf8JsonWriter w, List<PluginInsert> inserts, PluginCatalog? plugins)
    {
        w.WriteStartArray("inserts");
        foreach (var insert in inserts)
        {
            w.WriteStartObject();
            if (insert.Builtin is { } id)
                w.WriteString("effect", id);
            else if (insert.Plugin?.ClassId is { } classId)
                w.WriteString("plugin", classId);
            if (insert.Builtin is null)
                w.WriteString(SongCheck.IsUnplayed(insert, plugins) ? "notPlayed" : "name", insert.DisplayName);
            if (insert.Bypass)
                w.WriteBoolean("bypass", true);
            if (insert.Params is { } values)
            {
                w.WriteStartObject("params");
                foreach (var (name, value) in values)
                    w.WriteNumber(name, value);
                w.WriteEndObject();
            }

            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    private static void WriteClip(Utf8JsonWriter w, Song song, SongClip clip, bool notes)
    {
        w.WriteStartObject();
        w.WriteString("at", SongTime.Position(clip.Start, song));
        w.WriteNumber("start", clip.Start);
        w.WriteNumber("length", clip.Length);
        if (clip is AudioClip audio)
        {
            w.WriteString("file", audio.File);
            w.WriteNumber("offset", audio.Offset);
            w.WriteNumber("gainDb", audio.GainDb);
        }
        else if (clip is MidiClip midi)
        {
            if (!notes)
            {
                w.WriteNumber("noteCount", midi.Notes.Count);
            }
            else
            {
                w.WriteStartArray("notes");
                foreach (var note in midi.Notes)
                {
                    // One note a line, whatever the writer's indentation: a song has thousands.
                    w.WriteRawValue(string.Create(CultureInfo.InvariantCulture,
                        $"[\"{SongGrid.NoteName(note.Pitch)}\", {note.Start}, {note.Length}, {note.Velocity}]"));
                }

                w.WriteEndArray();
            }
        }

        w.WriteEndObject();
    }

    private static void WriteAdaptive(Utf8JsonWriter w, Song song, SongAdaptive adaptive)
    {
        w.WriteStartObject("adaptive");
        if (adaptive.Start is { } start)
            w.WriteString("start", start);
        if (adaptive.Output is { } output)
            w.WriteString("output", output);
        w.WriteNumber("tailSeconds", adaptive.TailSeconds);
        w.WriteStartArray("sections");
        foreach (var section in adaptive.Sections)
        {
            w.WriteStartObject();
            w.WriteString("id", section.Id);
            w.WriteString("name", section.Name);
            w.WriteString("kind", SongEditReader.NameOf(section.Kind, SongJsonContext.Default.MusicSectionKind));
            w.WriteString("at", SongTime.Position(section.Start, song));
            w.WriteNumber("start", section.Start);
            w.WriteNumber("end", section.End);
            w.WriteBoolean("loop", section.Loop);
            if (section.Then is { } then)
                w.WriteString("then", then);
            if (section.Kind == MusicSectionKind.Stinger)
            {
                w.WriteString("quantize", SongEditReader.NameOf(section.Quantize ?? MusicQuantize.Beat, SongJsonContext.Default.MusicQuantize));
                w.WriteNumber("pickupBeats", section.PickupBeats);
            }

            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteStartArray("markers");
        foreach (var marker in adaptive.Markers)
        {
            w.WriteStartObject();
            w.WriteString("id", marker.Id);
            w.WriteString("name", marker.Name);
            w.WriteString("at", SongTime.Position(marker.Tick, song));
            w.WriteBoolean("exit", marker.Exit);
            w.WriteBoolean("tail", marker.Tail);
            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteStartArray("layers");
        foreach (var layer in adaptive.Layers)
        {
            w.WriteStartObject();
            w.WriteString("id", layer.Id);
            w.WriteString("name", layer.Name);
            w.WriteString("filter", SongEditReader.NameOf(layer.Filter, SongJsonContext.Default.MusicLayerFilter));
            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WritePropertyName("parameters");
        JsonSerializer.Serialize(w, adaptive.Parameters, SongJsonContext.Default.ListMusicParameterInfo);
        w.WritePropertyName("curves");
        JsonSerializer.Serialize(w, adaptive.Curves, SongJsonContext.Default.ListMusicCurveInfo);
        w.WritePropertyName("transitions");
        JsonSerializer.Serialize(w, adaptive.Transitions, SongJsonContext.Default.ListMusicTransitionInfo);
        w.WriteEndObject();
    }

    /// <summary>The song as text; a note is <c>pitch@beat+beats</c>, on the line of its bar (a clip that is the same bar again and again says so).</summary>
    public static string Text(Song song, string name, bool notes = true, PluginCatalog? plugins = null)
    {
        ArgumentNullException.ThrowIfNull(song);
        var text = new StringBuilder();
        Line(text, $"{name}: {song.Tempo:0.###} bpm, {song.TimeSignature[0]}/{song.TimeSignature[1]}, {Bars(song)} bars, {song.TicksToSeconds(song.EndTick):0.00} s, master {song.Master.VolumeDb:0.#} dB{Chain(song.Master.Inserts)}");
        if (song.Loop.Enabled)
            Line(text, $"Loops {Range(song, song.Loop.Start, song.Loop.End)}");
        foreach (var track in song.Tracks)
        {
            text.AppendLine();
            var sound = track.Kind == SongTrackKind.Audio ? "audio" : track.Instrument?.DisplayName ?? "no instrument";
            Line(text, $"{track.Id} {track.Name}: {sound}, {track.VolumeDb:0.#} dB{(track.Pan == 0 ? "" : $", pan {track.Pan:0.##}")}{(track.Mute ? ", muted" : "")}{(track.Solo ? ", solo" : "")}{(track.Layer is { } layer ? $", layer {layer}" : "")}{Chain(track.Inserts)}");
            if (SongCheck.Unplayed(track, plugins) is { } unplayed)
                Line(text, $"  not played: {unplayed}");
            for (var i = 0; i < track.Clips.Count; i++)
            {
                var clip = track.Clips[i];
                Line(text, $"  clip {i}, {Range(song, clip.Start, clip.End)}{(clip is AudioClip audio ? $": {audio.File}, {audio.GainDb:0.#} dB" : $": {((MidiClip)clip).Notes.Count} notes")}");
                if (notes && clip is MidiClip midi)
                    Notes(text, song, midi);
            }
        }

        if (song.Adaptive is { } adaptive)
            Adaptive(text, song, adaptive);
        return text.ToString();
    }

    private static void Notes(StringBuilder text, Song song, MidiClip clip)
    {
        double beat = SongGrid.TicksPerBeat(song);
        var bar = song.TicksPerBar;
        var bars = clip.Notes.OrderBy(static n => n.Start).ThenBy(static n => n.Pitch).GroupBy(n => SongGrid.Floor(clip.Start + n.Start, bar) / bar + 1)
            .Select(g => (Bar: g.Key, Notes: string.Join(' ', g.Select(n =>
                string.Create(CultureInfo.InvariantCulture, $"{SongGrid.NoteName(n.Pitch)}@{((clip.Start + n.Start) % bar) / beat + 1:0.###}+{n.Length / beat:0.###}")))))
            .ToList();
        for (var i = 0; i < bars.Count;)
        {
            var last = i;
            while (last + 1 < bars.Count && bars[last + 1].Bar == bars[last].Bar + 1 && bars[last + 1].Notes == bars[i].Notes)
                last++;
            Line(text, $"    {(last == i ? $"bar {bars[i].Bar}" : $"bars {bars[i].Bar}-{bars[last].Bar}, each")}: {bars[i].Notes}");
            i = last + 1;
        }
    }

    private static void Adaptive(StringBuilder text, Song song, SongAdaptive adaptive)
    {
        text.AppendLine();
        Line(text, $"Adaptive, starts with {Name(adaptive, adaptive.Start)}, tails of {adaptive.TailSeconds:0.##} s");
        foreach (var s in adaptive.Sections)
        {
            var then = s.Loop ? ", loops" : s.Then is { } next ? $", then {Name(adaptive, next)}" : "";
            Line(text, $"  {SongEditReader.NameOf(s.Kind, SongJsonContext.Default.MusicSectionKind)} {s.Id} {s.Name}: {Range(song, s.Start, s.End)}{then}");
        }

        foreach (var m in adaptive.Markers)
            Line(text, $"  marker {m.Id} {m.Name} at {SongTime.Position(m.Tick, song)}{(m.Exit ? ", exit" : "")}{(m.Tail ? ", tail" : "")}");
        foreach (var l in adaptive.Layers)
            Line(text, $"  layer {l.Id} {l.Name}: {string.Join(", ", song.Tracks.Where(t => t.Layer == l.Id).Select(static t => t.Name))}");
        foreach (var p in adaptive.Parameters)
            Line(text, $"  parameter {p.Name}: {(p.Labels is { } labels ? string.Join(", ", labels) : $"{p.Min:0.###} to {p.Max:0.###}")}, starts at {(p.Labels is { } names && p.Default >= 0 && p.Default < names.Count ? names[(int)p.Default] : p.Default.ToString("0.###", CultureInfo.InvariantCulture))}");
        for (var i = 0; i < adaptive.Curves.Count; i++)
        {
            var c = adaptive.Curves[i];
            Line(text, $"  curve {i}: {c.Layer} {SongEditReader.NameOf(c.Target, SongJsonContext.Default.MusicCurveTarget)} over {c.Parameter}: {string.Join(", ", c.Points.Select(static p => string.Create(CultureInfo.InvariantCulture, $"{p.X:0.###}→{p.Y:0.###}")))}");
        }

        for (var i = 0; i < adaptive.Transitions.Count; i++)
        {
            var t = adaptive.Transitions[i];
            var segment = t.Segment is null ? "" : $", through {Name(adaptive, t.Segment)}";
            Line(text, $"  transition {i}: {string.Join(", ", t.From.Select(f => Name(adaptive, f)))} to {Name(adaptive, t.To)}{Condition(t.When)}, at {SongEditReader.NameOf(t.Quantize, SongJsonContext.Default.MusicQuantize)}{segment}");
        }
    }

    private static string Condition(MusicConditionGroup? when)
    {
        if (when is null)
            return ", only when the game asks";
        var parts = new List<string>();
        if (when.All is { Count: > 0 } all)
            parts.Add(string.Join(" and ", all.Select(One)));
        if (when.Any is { Count: > 0 } any)
            parts.Add((parts.Count > 0 ? "one of " : "") + string.Join(" or ", any.Select(One)));
        return parts.Count == 0 ? "" : " when " + string.Join(" and ", parts);

        static string One(MusicComparison c) => $"{c.Parameter} {SongEditReader.NameOf(c.Op, SongJsonContext.Default.MusicCompare)} {c.Value}";
    }

    private static string Name(SongAdaptive adaptive, string? id) => adaptive.FindSection(id)?.Name ?? id ?? "nothing";

    private static string Chain(List<PluginInsert> inserts) =>
        inserts.Count == 0 ? "" : ", through " + string.Join(", ", inserts.Select(static i => i.DisplayName + (i.Bypass ? " (off)" : "")));

    private static string Range(Song song, long start, long end) =>
        start % song.TicksPerBar == 0 && end % song.TicksPerBar == 0 && end > start
            ? end - start == song.TicksPerBar ? $"bar {start / song.TicksPerBar + 1}" : $"bars {start / song.TicksPerBar + 1}-{end / song.TicksPerBar}"
            : $"{SongTime.Position(start, song)} to {SongTime.Position(end, song)}";

    /// <summary>The bars the song's clips reach into.</summary>
    public static long Bars(Song song)
    {
        ArgumentNullException.ThrowIfNull(song);
        return SongGrid.Ceiling(song.EndTick, song.TicksPerBar) / Math.Max(1, song.TicksPerBar);
    }

    private static void Line(StringBuilder text, FormattableString line) => text.AppendLine(line.ToString(CultureInfo.InvariantCulture));
}
