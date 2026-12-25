using System.Text.Json;
using MainframeEngine.Audio.Music;

namespace MainframeEngine.Studio.Daw;

/// <summary>
/// The <c>music.*</c> methods of the debug link (docs/tools/debug-link.md#music): what an agent does with Studio while a person listens. They open, play and tell; a song is changed
/// in its file, with <c>mfe music edit</c>.
/// </summary>
internal sealed class StudioMethods(StudioTool tool, SceneTree tree)
{
    // Until what was asked for has reached the audio thread, and the canvases have their sizes.
    private const int FramesToSettle = 8;

    public IReadOnlyList<DebugMethod> All =>
    [
        new("music.open", ["song?", "view?"], "Opens Studio over the game, with a song: its file, or its name. view is as in pane=mixer&track=Bass&bar=5&fit.", Open),
        new("music.close", [], "Closes Studio; the game goes on. The song stays open.", _ => Close()),
        new("music.state", [], "The song that is open, where it plays, its sections and the values of its parameters.", _ => new(WriteState)),
        new("music.play", ["from?"], "Plays the song as it is written, from a position (bar:beat) or from where it stands.", Play),
        new("music.playAdaptive", ["section?"], "Plays the song as the game would, from a section or from its start.", PlayAdaptive),
        new("music.stop", [], "Stops it.", _ => Stop()),
        new("music.seek", ["to"], "Goes to a position (bar:beat).", Seek),
        new("music.reload", [], "Reads the song's file now, instead of a moment after it was written.", _ => Reload()),
        new("music.setParameter", ["name", "value"], "Gives a parameter of the adaptive music a value, a number or one of its labels.", SetParameter),
        new("music.goToSection", ["section"], "Goes to a section at the next bar, while it plays adaptively.", GoToSection),
        new("music.fireStinger", ["section?"], "Fires a stinger, or the first, while it plays adaptively.", FireStinger),
    ];

    private SongTab Tab => tool.Window?.Tab ?? throw Failed("No song is open; music.open opens one.");

    private SongTab ShownTab => tool.IsOpen ? Tab : throw Failed("Studio is closed; music.open opens it.");

    private SongAdaptive Adaptive => Tab.Document.Song.Adaptive ?? throw Failed($"{Tab.DisplayName} is not adaptive.");

    private static DebugException Failed(string message) => new(DebugException.Failed, message);

    private DebugReply Settled()
    {
        var frames = FramesToSettle;
        return new(WriteState, () => frames-- <= 0);
    }

    private DebugReply Open(DebugParams p)
    {
        if (tree.Servers.Get<UiServer>() is null)
            throw Failed("Studio has a window: run the game without --headless.");
        if (tree.IsLoading)
            throw Failed("The scene is still loading; Studio opens after that.");
        var view = p.OptionalText("view") is { } text ? Try(() => SongViewRequest.Parse(text)) : null;
        tool.Open();
        var window = tool.Window!;
        if (p.OptionalText("song") is { } song)
            OpenSong(window, song);
        if (view is not null)
        {
            if (view.Track is { } name && Tab.Document.Song.FindTrackByName(name) is null)
                throw DebugException.Params($"The song has no track '{name}'. It has: {string.Join(", ", Tab.Document.Song.Tracks.Select(static t => t.Name))}.");
            window.ShowView(view);
        }

        return Settled();
    }

    // Without a dialog, which nobody might see.
    private static void OpenSong(DawWindow window, string song)
    {
        var path = Find(window.ProjectRoot, song);
        if (window.Tab is { } open && DawWindow.IsSamePath(open.FilePath, path))
            return;
        window.CapturePlugins(onlyShown: true);
        if (window.HasUnsaved)
            throw Failed($"{window.Tab!.DisplayName} has changes that are not saved. Ask the person to save them (Ctrl+S) first.");
        Try(() =>
        {
            window.OpenSong(path, isGuarded: false);
            return true;
        });
    }

    private static string Find(string root, string song)
    {
        var path = Path.GetFullPath(song, root);
        if (File.Exists(path))
            return path;
        var songs = SongPanel.FindSongs(root, int.MaxValue);
        var named = songs.FindAll(file => string.Equals(Path.GetFileNameWithoutExtension(file), Path.GetFileNameWithoutExtension(song), StringComparison.OrdinalIgnoreCase));
        return !song.AsSpan().ContainsAny('/', '\\') && named.Count == 1 ? named[0]
            : throw DebugException.Params($"There is no song '{song}'. The project has: {string.Join(", ", songs.Select(file => Path.GetRelativePath(root, file).Replace('\\', '/')))}.");
    }

    private static T Try<T>(Func<T> action)
    {
        try
        {
            return action();
        }
        catch (Exception e) when (DawWindow.IsRecoverable(e) && e is not DebugException)
        {
            throw Failed(e.Message);
        }
    }

    private DebugReply Close()
    {
        tool.Close();
        return new(WriteState);
    }

    private DebugReply Play(DebugParams p)
    {
        var tab = ShownTab;
        long? from = p.OptionalText("from") is { } text ? Position(tab, text) : null;
        var wasAdaptive = tab.IsPlayingAdaptive;
        if (wasAdaptive)
            tab.StopAdaptive(); // the audio thread does it, before the next
        if (from is { } tick)
            tab.Player.Seek(tick);
        if (wasAdaptive || !tab.Player.IsPlaying)
            tab.Player.Play();
        return Settled();
    }

    private DebugReply PlayAdaptive(DebugParams p)
    {
        var tab = ShownTab;
        var section = p.OptionalText("section") is { } name ? Section(name, MusicSectionKind.Section) : null;
        _ = Adaptive;
        if (tab.IsPlayingAdaptive)
            tab.StopAdaptive();
        if (!tab.PlayAdaptive(section?.Id))
            throw Failed($"{tab.DisplayName} has no section to play.");
        return Settled();
    }

    private DebugReply Stop()
    {
        var tab = ShownTab;
        if (tab.IsPlayingAdaptive)
            tab.StopAdaptive();
        tab.Player.Stop();
        return Settled();
    }

    private DebugReply Seek(DebugParams p)
    {
        var tab = ShownTab;
        if (tab.IsPlayingAdaptive)
            throw Failed("The song plays adaptively, where sections follow each other: use music.goToSection.");
        tab.Player.Seek(Position(tab, p.Text("to")));
        return Settled();
    }

    private static long Position(SongTab tab, string text) =>
        SongTime.TryParsePosition(text.Contains(':', StringComparison.Ordinal) ? text : text + ":1", tab.Document.Song, out var tick) ? tick
            : throw DebugException.Params($"'{text}' is no position; write bar:beat from 1, as 5:1.");

    private DebugReply Reload()
    {
        _ = ShownTab;
        tool.Window!.CheckFile();
        return Settled();
    }

    private DebugReply SetParameter(DebugParams p)
    {
        var (tab, name) = (ShownTab, p.Text("name"));
        var parameters = Adaptive.Parameters;
        var parameter = parameters.Find(it => string.Equals(it.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? throw DebugException.Params($"The song has no parameter '{name}'. It has: {string.Join(", ", parameters.Select(static it => it.Name))}.");
        tab.SetAudition(parameter.Name, Value(parameter, p));
        tab.Touch();
        return Settled();
    }

    private static float Value(MusicParameterInfo parameter, DebugParams p)
    {
        if (parameter.Labels is { Count: > 0 } labels)
        {
            var text = p.Text("value");
            var index = labels.FindIndex(label => string.Equals(label, text, StringComparison.OrdinalIgnoreCase));
            return index >= 0 ? index : throw DebugException.Params($"'{parameter.Name}' is one of {string.Join(", ", labels)}.");
        }

        return p.Number("value", parameter.Min, parameter.Max);
    }

    private DebugReply GoToSection(DebugParams p)
    {
        var tab = ShownTab;
        var section = Section(p.Text("section"), MusicSectionKind.Section);
        EnsureAdaptive(tab);
        tab.GoToSection(section.Id);
        return Settled();
    }

    private DebugReply FireStinger(DebugParams p)
    {
        var tab = ShownTab;
        var stinger = p.OptionalText("section") is { } name ? Section(name, MusicSectionKind.Stinger)
            : Adaptive.Sections.Find(static s => s.Kind == MusicSectionKind.Stinger) ?? throw Failed("The song has no stinger.");
        EnsureAdaptive(tab);
        tab.TriggerStinger(stinger.Id);
        return Settled();
    }

    private static void EnsureAdaptive(SongTab tab)
    {
        if (!tab.IsPlayingAdaptive)
            throw Failed("The song does not play adaptively; music.playAdaptive starts that.");
    }

    private SongSection Section(string name, MusicSectionKind kind)
    {
        var sections = Adaptive.Sections.FindAll(s => s.Kind == kind);
        return sections.Find(s => s.Id == name) ?? sections.Find(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? throw DebugException.Params($"The song has no {(kind == MusicSectionKind.Stinger ? "stinger" : "section")} '{name}'. It has: {string.Join(", ", sections.Select(static s => s.Name))}.");
    }

    // ── What it says ───────────────────────────────────────────────────────────

    private void WriteState(Utf8JsonWriter json)
    {
        json.WriteStartObject();
        json.WriteBoolean("open", tool.IsOpen);
        if (tool.Window?.Tab is { } tab)
            WriteSong(json, tab, tool.Window);
        json.WriteEndObject();
    }

    private static void WriteSong(Utf8JsonWriter json, SongTab tab, DawWindow window)
    {
        var song = tab.Document.Song;
        json.WriteString("song", Path.GetRelativePath(window.ProjectRoot, tab.FilePath).Replace('\\', '/'));
        json.WriteBoolean("unsaved", window.HasUnsaved);
        if (tab.Document.IsReadOnly)
            json.WriteString("readOnly", tab.Document.ReadOnlyNotice);
        if (window.FileNotice is { } notice)
            json.WriteString("notice", notice);
        var tick = (long)tab.PlayheadTicks;
        json.WriteString("playing", tab.IsPlayingAdaptive ? "adaptive" : tab.Player.IsPlaying ? "timeline" : "no");
        json.WriteString("position", SongTime.Position(tick, song));
        json.WriteNumber("seconds", Math.Round(song.TicksToSeconds(tick), 3));
        json.WriteNumber("tempo", song.Tempo);
        json.WriteBoolean("loop", song.Loop.Enabled);
        json.WriteNumber("gaps", tab.Player.Underruns);
        json.WriteStartArray("tracks");
        foreach (var track in song.Tracks)
        {
            json.WriteStartObject();
            json.WriteString("name", track.Name);
            if (track.Mute)
                json.WriteBoolean("mute", true);
            if (track.Solo)
                json.WriteBoolean("solo", true);
            if (tab.Player.GetTrackStatus(track.Id) is { } status)
                json.WriteString("status", status);
            json.WriteEndObject();
        }

        json.WriteEndArray();
        if (song.Adaptive is { } adaptive)
            WriteAdaptive(json, tab, adaptive, tick);
    }

    private static void WriteAdaptive(Utf8JsonWriter json, SongTab tab, SongAdaptive adaptive, long tick)
    {
        if (tab.IsPlayingAdaptive)
            json.WriteString("section", adaptive.SectionAt(tick)?.Name);
        WriteSections(json, "sections", adaptive, MusicSectionKind.Section);
        WriteSections(json, "stingers", adaptive, MusicSectionKind.Stinger);
        json.WriteStartObject("parameters");
        foreach (var parameter in adaptive.Parameters)
        {
            var value = tab.ParameterValue(parameter.Name);
            if (parameter.Labels is { Count: > 0 } labels && (int)value is var index && (uint)index < (uint)labels.Count)
                json.WriteString(parameter.Name, labels[index]);
            else
                json.WriteNumber(parameter.Name, value);
        }

        json.WriteEndObject();
    }

    private static void WriteSections(Utf8JsonWriter json, string name, SongAdaptive adaptive, MusicSectionKind kind)
    {
        json.WriteStartArray(name);
        foreach (var section in adaptive.Sections)
        {
            if (section.Kind == kind)
                json.WriteStringValue(section.Name);
        }

        json.WriteEndArray();
    }
}
