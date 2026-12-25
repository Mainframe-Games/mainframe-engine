using System.Globalization;
using MainframeEngine.Audio;
using MainframeEngine.Audio.Music;

namespace MainframeEngine.Studio;

public enum SongProblemSeverity
{
    Warning,

    /// <summary>The song is broken or cannot be baked.</summary>
    Error,
}

/// <summary>A problem of a song: a <paramref name="Code"/> to look for, and what it is in words.</summary>
/// <param name="Subject">The track, section or file it is about, or null for the whole song.</param>
public readonly record struct SongProblem(SongProblemSeverity Severity, string Code, string Message, string? Subject = null);

/// <summary>How loud a part of the song is.</summary>
/// <param name="Name">The section, or <c>song</c>.</param>
/// <param name="PeakDb">The highest sample in dB of full scale.</param>
/// <param name="Lufs">Integrated loudness (<see cref="LoudnessMeter"/>).</param>
public readonly record struct SongLevel(string Name, double Seconds, double PeakDb, double Lufs);

public sealed record SongCheckReport(IReadOnlyList<SongProblem> Problems, IReadOnlyList<SongLevel> Levels, SongBakeState Bake)
{
    public bool HasErrors => Problems.Any(static p => p.Severity == SongProblemSeverity.Error);
}

/// <summary>
/// What can be said about a song without hearing it (<c>mfe music check</c>, docs/audio/studio-cli.md#check): the adaptive validator's findings, tracks
/// that make no sound, sounds and stems that are gone, samples over full scale, a click where a loop starts again, and how loud each part is.
/// </summary>
public static class SongCheck
{
    /// <summary>A track that never gets above this is silent.</summary>
    public const float SilentDb = -60;

    /// <summary>The smallest jump at a loop's seam that is called a click, as a part of full scale.</summary>
    private const float ClickLevel = 0.03f;

    // How much larger than the steps around it the seam's must be; a loud high note has large steps everywhere.
    private const float ClickRatio = 4;

    /// <summary>What of a track is left out of playing (plugins this computer does not have, unknown built-ins), or null when all of it plays.</summary>
    /// <param name="plugins">The plugins that can be played; null for none.</param>
    public static string? Unplayed(SongTrack track, PluginCatalog? plugins = null)
    {
        ArgumentNullException.ThrowIfNull(track);
        var names = new List<string>();
        if (track.Kind == SongTrackKind.Instrument && track.Instrument is { IsWavetable: false } instrument && !Has(plugins, instrument.Plugin))
            names.Add(instrument.DisplayName);
        names.AddRange(track.Inserts.Where(i => IsUnplayed(i, plugins)).Select(static i => i.DisplayName));
        return names.Count == 0 ? null : string.Join(", ", names);
    }

    /// <summary>An insert that lets the sound through unchanged because its plugin or effect is not there.</summary>
    public static bool IsUnplayed(PluginInsert insert, PluginCatalog? plugins)
    {
        ArgumentNullException.ThrowIfNull(insert);
        return !insert.Bypass && (insert.Builtin is { } id ? BuiltinEffects.Find(id) is null : !Has(plugins, insert.Plugin));
    }

    private static bool Has(PluginCatalog? plugins, PluginDescriptor? plugin) => plugins?.Find(plugin?.ClassId) is not null;

    /// <summary>Checks <paramref name="song"/>, rendering it once and each section once.</summary>
    /// <param name="plugins">See <see cref="SongBakeOptions.Plugins"/>; null: plugins are not played.</param>
    /// <param name="catalog">The plugins that <paramref name="plugins"/> can play; null for <see cref="PluginCatalog.Current"/>.</param>
    public static SongCheckReport Run(Song song, string songName, AssetDatabase database, Func<SongTrack, int, IInstrument?>? instrumentFactory = null,
        Func<string, AudioStream?>? clipLoader = null, Func<int, PluginRack?>? plugins = null, PluginCatalog? catalog = null, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(song);
        ArgumentNullException.ThrowIfNull(database);
        catalog = plugins is null ? null : catalog ?? PluginCatalog.Current;
        var problems = new List<SongProblem>();
        foreach (var p in SongAdaptiveValidator.Validate(song))
            problems.Add(new(p.Severity == AdaptiveProblemSeverity.Error ? SongProblemSeverity.Error : SongProblemSeverity.Warning, "adaptive", p.Message, p.Subject));
        Tracks(song, database, catalog, problems);
        var bake = SongBaker.StateOf(song, songName, database, out var missing);
        foreach (var path in missing)
            problems.Add(new(SongProblemSeverity.Error, "missing-stem", $"The baked stem {path} is gone; bake the song again.", path));
        if (bake == SongBakeState.Stale && missing.Count == 0)
            problems.Add(new(SongProblemSeverity.Warning, "stale-bake", "The song changed since it was baked: games still play the old one."));

        var levels = new List<SongLevel>();
        if (song.EndTick > 0)
        {
            Whole(song, problems, levels, instrumentFactory, clipLoader, plugins, catalog, cancellation);
            Sections(song, problems, levels, instrumentFactory, clipLoader, plugins, cancellation);
        }
        else
        {
            problems.Add(new(SongProblemSeverity.Warning, "empty", "The song has no clips."));
        }

        return new SongCheckReport(problems, levels, bake);
    }

    /// <summary>The level of interleaved stereo <paramref name="samples"/>.</summary>
    public static SongLevel LevelOf(string name, ReadOnlySpan<float> samples, int rate)
    {
        float peak = 0;
        foreach (var sample in samples)
            peak = Math.Max(peak, Math.Abs(sample));
        return new SongLevel(name, samples.Length / 2.0 / rate, 20 * Math.Log10(Math.Max(peak, 1e-10)), LoudnessMeter.Integrated(samples, rate));
    }

    private static void Tracks(Song song, AssetDatabase database, PluginCatalog? catalog, List<SongProblem> problems)
    {
        foreach (var track in song.Tracks)
        {
            if (Unplayed(track, catalog) is { } unplayed)
                problems.Add(new(SongProblemSeverity.Warning, "not-played", $"{track.Name}: {unplayed} is not played, as it is not here.", track.Id));
            foreach (var clip in track.Clips)
            {
                if (clip is not AudioClip audio)
                    continue;
                var path = AssetUid.IsUid(audio.File) ? database.GetPath(audio.File) : audio.File;
                if (path is null || !File.Exists(database.ToAbsolutePath(path)))
                {
                    problems.Add(new(SongProblemSeverity.Error, "missing-sound",
                        $"{track.Name}: the clip at {SongTime.Position(audio.Start, song)} plays {audio.File}, which is not in the project.", track.Id));
                }
            }
        }

        foreach (var insert in song.Master.Inserts)
        {
            if (IsUnplayed(insert, catalog))
                problems.Add(new(SongProblemSeverity.Warning, "not-played", $"Master: {insert.DisplayName} is not played, as it is not here."));
        }
    }

    // The song from its start to its end once, whatever its loop, for the tracks' levels; then the seam of its loop.
    private static void Whole(Song song, List<SongProblem> problems, List<SongLevel> levels, Func<SongTrack, int, IInstrument?>? instrumentFactory,
        Func<string, AudioStream?>? clipLoader, Func<int, PluginRack?>? plugins, PluginCatalog? catalog, CancellationToken cancellation)
    {
        var once = song.Clone();
        once.Loop.Enabled = false;
        var tracks = new Dictionary<string, (float Peak, string? Status)>(StringComparer.Ordinal);
        var samples = SongRenderer.RenderToBuffer(once, tracks, out _, instrumentFactory, clipLoader, plugins, cancellation);
        var rate = SongBaker.RateOf(song);
        Level(song.Adaptive is null ? "song" : "song, start to end", samples, rate, problems, levels, clipping: song.Adaptive is null);
        var anySolo = song.Tracks.Exists(static t => t.Solo);
        foreach (var track in song.Tracks)
        {
            if (Unplayed(track, catalog) is not null)
                continue;
            var (peak, status) = tracks.GetValueOrDefault(track.Id);
            if (status is not null)
                problems.Add(new(SongProblemSeverity.Warning, "sound", $"{track.Name}: {status}.", track.Id));
            if (track.Mute || (anySolo && !track.Solo))
                continue;
            if (track.Clips.Count == 0)
                problems.Add(new(SongProblemSeverity.Warning, "silent-track", $"{track.Name} has no clips.", track.Id));
            else if (AudioMath.LinearToDb(peak) < SilentDb)
                problems.Add(new(SongProblemSeverity.Warning, "silent-track", $"{track.Name} has clips but makes no sound.", track.Id));
        }

        if (song.Loop.Enabled && song.Loop.End > song.Loop.Start && song.Adaptive is null)
        {
            var looped = SongRenderer.RenderToBuffer(song, out var loop, instrumentFactory, clipLoader, progress: null, plugins, cancellation);
            Seam(looped, looped, (int)Math.Round(loop.LoopStart * rate), "The song", null, problems);
        }
    }

    private static void Sections(Song song, List<SongProblem> problems, List<SongLevel> levels, Func<SongTrack, int, IInstrument?>? instrumentFactory,
        Func<string, AudioStream?>? clipLoader, Func<int, PluginRack?>? plugins, CancellationToken cancellation)
    {
        if (song.Adaptive is not { } adaptive)
            return;
        var options = new SongBakeOptions { InstrumentFactory = instrumentFactory, ClipLoader = clipLoader, Plugins = plugins };
        foreach (var section in adaptive.Sections)
        {
            if (section.End <= section.Start)
                continue; // the validator said so
            var stem = SongBaker.RenderStem(song, section.Id, layerId: null, options, cancellation);
            Level(section.Name, stem.Body, SongBaker.RateOf(song), problems, levels, clipping: true, section.Id);
            if (!section.Loop || section.Kind != MusicSectionKind.Section)
                continue;
            // The next pass starts with the tail of this one on top.
            var next = stem.Body;
            if (stem.Tail is { } tail)
            {
                next = [.. stem.Body];
                for (var i = 0; i < Math.Min(tail.Length, next.Length); i++)
                    next[i] += tail[i];
            }

            Seam(stem.Body, next, 0, section.Name, section.Id, problems);
        }
    }

    private static void Level(string name, float[] samples, int rate, List<SongProblem> problems, List<SongLevel> levels, bool clipping, string? subject = null)
    {
        var level = LevelOf(name, samples, rate);
        levels.Add(level);
        if (clipping && level.PeakDb > 0)
        {
            var over = samples.Count(static s => Math.Abs(s) > 1);
            problems.Add(new(SongProblemSeverity.Warning, "clipping",
                string.Create(CultureInfo.InvariantCulture, $"{name} is {level.PeakDb:0.0} dB over full scale at its loudest ({over} samples): turn it down."), subject));
        }
    }

    // Whether the step from the last frame of `body` to frame `start` of `next` stands out from the steps on both sides of it.
    private static void Seam(float[] body, float[] next, int start, string name, string? subject, List<SongProblem> problems)
    {
        const int around = 64;
        if (body.Length < around * 4 || next.Length - start * 2 < around * 4)
            return;
        for (var channel = 0; channel < 2; channel++)
        {
            var largest = 0f;
            for (var i = 1; i < around; i++)
            {
                var before = body.Length - 2 * i + channel;
                largest = Math.Max(largest, Math.Abs(body[before] - body[before - 2]));
                var after = (start + i) * 2 + channel;
                largest = Math.Max(largest, Math.Abs(next[after] - next[after - 2]));
            }

            var step = Math.Abs(next[start * 2 + channel] - body[body.Length - 2 + channel]);
            if (step < ClickLevel || step < largest * ClickRatio)
                continue;
            problems.Add(new(SongProblemSeverity.Warning, "loop-click",
                string.Create(CultureInfo.InvariantCulture, $"{name} clicks where its loop starts again: the sound jumps by {step:0.00} of full scale."), subject));
            return;
        }
    }
}
