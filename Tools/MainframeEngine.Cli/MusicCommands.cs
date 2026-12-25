using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using MainframeEngine.Audio;
using MainframeEngine.Audio.Music;
using MainframeEngine.Studio;

namespace MainframeEngine.Cli;

/// <summary><c>mfe music …</c>: songs read, edited, checked, rendered and baked without a window (docs/audio/studio-cli.md).</summary>
internal static class MusicCommands
{
    public const string Usage = """
        mfe music — songs without a window (docs/audio/studio-cli.md)

          list
                The project's songs: tempo, length, tracks, and whether the bake of an adaptive one is up to date.
          new <song>
                An empty song: a name makes Assets/Music/<name>.mfsong, or give a path in the project. `edit` fills it.
          describe <song> [--no-notes]
                Tempo, tracks, clips, notes, sections, layers, parameters and transitions. As JSON the notes go back into
                `edit` as they are.
          edit <song> <edits.json|-> [--check]
                Makes a list of edits ({"op": "setNotes", …}) and saves the song; nothing is saved when one of them fails.
                --check only says whether they would work. - reads the edits from standard input.
          check <song>
                Problems an ear would find: silent tracks, sounds and stems that are gone, clipping, loops that click, adaptive
                music that cannot work; and the peak and loudness of the song and its sections. Exit code 1 on errors.
          render <song>
                The song's sound file, at the output its render settings name.
          render <song> --out <file.wav|.ogg> [--from <bar>] [--to <bar>] [--section <name>]
                A part of it to a file of your own: the bars from --from up to and including --to, or one section.
          bake <song>
                The stems and .mfmusic an adaptive song plays from in the game. Only what changed is rendered again.
          open [<song>] [--track <name>] [--bar <n>] [--pane roll|mixer|curves|none] [--debug-port <n>]
                Builds the game and opens Studio's window with the song, or with the list of songs, until it is closed. A song
                that `edit` or anybody else saves meanwhile is loaded into the window.
          snapshot <song> --out <file.png> [--track <name>] [--bar <n>] [--pane roll|mixer|curves|none]
                A picture of that window: the song from the bar on, and a track's notes. Needs a GPU.
          presets
                The wavetable synth's presets: the factory's and the project's.
          effects [<id>]
                The built-in effects, or the parameters of one (`wavetable` for the synth's).
          plugins [--rescan] [--add-folder <dir>] [--remove-folder <dir>]
                This computer's VST3 instruments and effects. New ones are looked for each time; --rescan asks all of them again.
                A folder is looked into besides the usual ones from then on.

        open and snapshot also take --desktop <csproj> and --no-build. The game needs Studio in its Debug builds.

        <song> is a .mfsong of the project (Assets/Music/Theme.mfsong), or its name when only one has it. open and snapshot
        also take the .mfres of an ImpactSound or a GranularSound (mfe sfx makes and renders them).
        """;

    private static readonly JsonWriterOptions JsonOptions = new() { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
        {
            output.WriteLine(Usage);
            return args.Length == 0 ? 2 : 0;
        }

        var command = new CommandLine(args[1..], MfeCli.Flags);
        var json = command.Flag("--json");
        // What the engine logs would stand in the middle of the JSON: warnings go to the error output, the rest is left out.
        // `check` reports what it finds itself.
        var log = new ErrorSink(args[0] == "check" ? TextWriter.Null : error);
        var console = Log.RemoveSink(Log.ConsoleSink);
        Log.AddSink(log);
        try
        {
            return args[0] switch
            {
                "list" => List(command, json, output),
                "new" => New(command, json, output),
                "describe" => Describe(command, json, output),
                "edit" => Edit(command, json, output),
                "check" => Check(command, json, output),
                "render" => Render(command, json, output),
                "bake" => Bake(command, json, output),
                "open" => OpenWindow(command, error),
                "snapshot" => Snapshot(command, json, output, error),
                "presets" => Presets(command, json, output),
                "effects" => Effects(command, json, output),
                "plugins" => Plugins(command, json, output),
                _ => throw new UsageException($"unknown music command '{args[0]}'"),
            };
        }
        catch (SongEditException e)
        {
            error.WriteLine($"mfe: {e.Message}");
            error.WriteLine("Nothing was written.");
            return 2;
        }
        catch (SongBakeException e)
        {
            error.WriteLine($"mfe: {e.Message}");
            foreach (var detail in e.Details)
                error.WriteLine($"  {detail}");
            return 1;
        }
        catch (PluginHostException e)
        {
            error.WriteLine($"mfe: {e.Message}");
            return 1;
        }
        finally
        {
            Log.RemoveSink(log);
            if (console)
                Log.AddSink(Log.ConsoleSink);
        }
    }

    // --- songs ------------------------------------------------------------------------------------

    /// <summary>A song of the project: its document, its project path and its name.</summary>
    private sealed record OpenSong(SongDocument Document, string Path)
    {
        public Song Song => Document.Song;

        public string Name => Document.Name;
    }

    private static IEnumerable<string> SongFiles(MfeProject project)
    {
        var content = Path.Combine(project.Root, AssetDatabase.ContentFolder);
        return Directory.Exists(content)
            ? Directory.EnumerateFiles(content, "*" + SongFormat.Extension, SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            : [];
    }

    private static OpenSong Open(MfeProject project, CommandLine command)
    {
        if (command.Positionals.Count == 0)
            throw new UsageException("which song? `mfe music list` shows them");
        var given = command.Positionals[0];
        var path = File.Exists(given) ? Path.GetFullPath(given) : MfeProject.Absolute(given);
        if (!File.Exists(path))
        {
            var named = SongFiles(project).Where(f => string.Equals(Path.GetFileNameWithoutExtension(f), given, StringComparison.OrdinalIgnoreCase)).ToList();
            path = named switch
            {
                [var only] => only,
                [] => throw new InputException($"there is no song '{given}' in {project.Root}; `mfe music list` shows them."),
                _ => throw new InputException($"several songs are named '{given}': {string.Join(", ", named.Select(MfeProject.ProjectPath))}."),
            };
        }

        return new OpenSong(SongDocument.Load(path), MfeProject.ProjectPath(path));
    }

    // A song that can be read, or an impact or granular sound.
    private static string ForWindow(MfeProject project, CommandLine command)
    {
        if (command.Positionals.Count > 1)
            throw new UsageException($"unexpected '{command.Positionals[1]}'");
        if (command.Positionals is [var given] && given.EndsWith(FileExtensions.Resource, StringComparison.OrdinalIgnoreCase))
        {
            var path = File.Exists(given) ? Path.GetFullPath(given) : MfeProject.Absolute(given);
            return File.Exists(path) ? MfeProject.ProjectPath(path) : throw new InputException($"there is no file {path}.");
        }

        using var song = Open(project, command).Document;
        return MfeProject.ProjectPath(song.FilePath);
    }

    private static int OpenWindow(CommandLine command, TextWriter error)
    {
        using var project = MfeProject.Open(command.Option("--project"));
        if (command.Positionals.Count == 0)
            return MusicWindow.Open(null, command, project.Root, error);
        return MusicWindow.Open(ForWindow(project, command), command, project.Root, error);
    }

    private static int Snapshot(CommandLine command, bool json, TextWriter output, TextWriter error)
    {
        using var project = MfeProject.Open(command.Option("--project"));
        var exit = MusicWindow.Snapshot(ForWindow(project, command), command, project.Root, error, out var picture);
        if (exit != 0)
            return exit;
        if (json)
            WriteJson(output, w => w.WriteString("path", picture));
        else
            output.WriteLine(picture);
        return 0;
    }

    private static void Positionals(CommandLine command, int most)
    {
        command.EnsureAllUsed();
        if (command.Positionals.Count > most)
            throw new UsageException($"unexpected '{command.Positionals[most]}'");
    }

    private static int List(CommandLine command, bool json, TextWriter output)
    {
        using var project = MfeProject.Open(command.Option("--project"));
        Positionals(command, 0);
        var songs = SongFiles(project).Select(f => new OpenSong(SongDocument.Load(f), MfeProject.ProjectPath(f))).ToList();
        if (!json)
        {
            foreach (var s in songs)
            {
                var state = SongBaker.StateOf(s.Song, s.Name, AssetDatabase.Current, out _);
                output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{s.Path}: {s.Song.Tempo:0.###} bpm, {SongDescription.Bars(s.Song)} bars, {s.Song.TicksToSeconds(s.Song.EndTick):0.0} s, {s.Song.Tracks.Count} tracks{BakeText(state)}"));
            }

            if (songs.Count == 0)
                output.WriteLine($"No songs ({SongFormat.Extension}) under {AssetDatabase.ContentFolder}.");
            return 0;
        }

        WriteJson(output, w =>
        {
            w.WriteStartArray("songs");
            foreach (var s in songs)
            {
                w.WriteStartObject();
                w.WriteString("path", s.Path);
                w.WriteNumber("tempo", s.Song.Tempo);
                w.WriteNumber("bars", SongDescription.Bars(s.Song));
                w.WriteNumber("seconds", Math.Round(s.Song.TicksToSeconds(s.Song.EndTick), 3));
                w.WriteNumber("tracks", s.Song.Tracks.Count);
                WriteBake(w, SongBaker.StateOf(s.Song, s.Name, AssetDatabase.Current, out _));
                if (s.Song.Adaptive is not null)
                    w.WriteString("music", SongBaker.ManifestPathFor(s.Song, s.Name));
                w.WriteEndObject();
            }

            w.WriteEndArray();
        });
        return 0;
    }

    private static int Describe(CommandLine command, bool json, TextWriter output)
    {
        using var project = MfeProject.Open(command.Option("--project"));
        var notes = !command.Flag("--no-notes");
        Positionals(command, 1);
        var song = Open(project, command);
        if (json)
        {
            WriteJson(output, w =>
            {
                w.WriteString("song", song.Path);
                SongDescription.Write(w, song.Song, notes, KnownPlugins);
            });
        }
        else
        {
            output.Write(SongDescription.Text(song.Song, song.Path, notes, KnownPlugins));
        }

        return 0;
    }

    private static int New(CommandLine command, bool json, TextWriter output)
    {
        using var project = MfeProject.Open(command.Option("--project"));
        Positionals(command, 1);
        if (command.Positionals.Count != 1)
            throw new UsageException("new needs a name for the song");
        var given = command.Positionals[0];
        if (!given.EndsWith(SongFormat.Extension, StringComparison.OrdinalIgnoreCase))
            given += SongFormat.Extension;
        var isName = !given.AsSpan().ContainsAny('/', '\\');
        var full = Path.GetFullPath(isName ? Path.Combine(AssetDatabase.ContentFolder, "Music", given) : given, project.Root);
        if (File.Exists(full))
            throw new InputException($"{MfeProject.ProjectPath(full)} exists already.");
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        SongFormat.Save(Song.CreateNew(), full);
        if (json)
            WriteJson(output, w => w.WriteString("song", MfeProject.ProjectPath(full)));
        else
            output.WriteLine(MfeProject.ProjectPath(full));
        return 0;
    }

    private static int Edit(CommandLine command, bool json, TextWriter output)
    {
        using var project = MfeProject.Open(command.Option("--project"));
        var only = command.Flag("--check");
        Positionals(command, 2);
        if (command.Positionals.Count != 2)
            throw new UsageException("edit needs a song and a file of edits (- for standard input)");
        var song = Open(project, command);
        var file = command.Positionals[1];
        if (file != "-" && !File.Exists(file))
            throw new InputException($"there is no file {file}.");
        IReadOnlyList<SongEditCreated> created;
        try
        {
            using var edits = JsonDocument.Parse(file == "-" ? Console.In.ReadToEnd() : File.ReadAllText(file),
                new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            created = SongEdits.Apply(song.Document, edits.RootElement, project.Root);
        }
        catch (JsonException e)
        {
            throw new InputException($"{file} is not JSON: {e.Message}");
        }

        // A list of edits that changes nothing leaves the file, and its date, as they are.
        var changed = !SongFormat.Write(song.Song).AsSpan().SequenceEqual(File.ReadAllBytes(song.Document.FilePath));
        if (changed && !only)
            song.Document.Save();
        if (json)
        {
            WriteJson(output, w =>
            {
                w.WriteString("song", song.Path);
                w.WriteBoolean("changed", changed);
                w.WriteBoolean("saved", changed && !only);
                w.WriteStartArray("created");
                foreach (var c in created)
                {
                    w.WriteStartObject();
                    w.WriteNumber("edit", c.Edit);
                    if (int.TryParse(c.Id, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                        w.WriteNumber(c.Kind, index);
                    else
                        w.WriteString(c.Kind, c.Id);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
            });
            return 0;
        }

        output.WriteLine(!changed ? $"{song.Path} is that already." : only ? $"{song.Path} would change." : $"Saved {song.Path}.");
        foreach (var c in created)
            output.WriteLine($"  edit {c.Edit} made {c.Kind} {c.Id}");
        return 0;
    }

    private static int Check(CommandLine command, bool json, TextWriter output)
    {
        using var project = MfeProject.Open(command.Option("--project"));
        Positionals(command, 1);
        var song = Open(project, command);
        var (rack, catalog) = PluginsFor(song);
        var report = SongCheck.Run(song.Song, song.Name, AssetDatabase.Current, plugins: rack, catalog: catalog);
        if (json)
        {
            WriteJson(output, w =>
            {
                w.WriteString("song", song.Path);
                w.WriteBoolean("ok", !report.HasErrors);
                WriteBake(w, report.Bake);
                w.WriteStartArray("problems");
                foreach (var p in report.Problems)
                {
                    w.WriteStartObject();
                    w.WriteString("severity", p.Severity == SongProblemSeverity.Error ? "error" : "warning");
                    w.WriteString("code", p.Code);
                    w.WriteString("message", p.Message);
                    if (p.Subject is { } subject)
                        w.WriteString("subject", subject);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteStartArray("levels");
                foreach (var level in report.Levels)
                {
                    w.WriteStartObject();
                    w.WriteString("name", level.Name);
                    WriteLevel(w, level);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
            });
        }
        else
        {
            foreach (var p in report.Problems)
                output.WriteLine($"{(p.Severity == SongProblemSeverity.Error ? "error" : "warning")} {p.Code}: {p.Message}");
            foreach (var level in report.Levels)
                output.WriteLine(LevelText(level));
            output.WriteLine($"{song.Path}: {report.Problems.Count(static p => p.Severity == SongProblemSeverity.Error)} errors, {report.Problems.Count(static p => p.Severity == SongProblemSeverity.Warning)} warnings{BakeText(report.Bake)}");
        }

        return report.HasErrors ? 1 : 0;
    }

    // --- sound ------------------------------------------------------------------------------------

    private static int Render(CommandLine command, bool json, TextWriter output)
    {
        using var project = MfeProject.Open(command.Option("--project"));
        // -o is --output; the proposal and `mfe anim render` call it --out.
        var target = command.Option("--out") ?? command.Option("--output");
        var (from, to) = (Bar(command, "--from"), Bar(command, "--to"));
        var section = command.Option("--section");
        Positionals(command, 1);
        var song = Open(project, command);
        if (target is null && (from is not null || to is not null || section is not null))
            throw new UsageException("a part of the song needs --out <file.wav>: the song's own output is all of it");
        if (section is not null && (from is not null || to is not null))
            throw new UsageException("give a section or bars, not both");
        using var encoder = PluginHostClient.TryCreate();
        var (rack, catalog) = PluginsFor(song);
        string path;
        SongLevel level;
        var loops = false;
        if (target is null)
        {
            var result = SongRenderer.Render(song.Song, song.Name, AssetDatabase.Current, encoder: encoder, plugins: rack);
            (path, loops) = (result.OutputPath, result.Loop);
            level = default(SongLevel) with { Name = path, Seconds = result.Seconds };
        }
        else
        {
            path = Path.GetFullPath(target);
            var samples = Part(song.Song, from, to, section, rack);
            var rate = Math.Clamp(song.Song.Render.SampleRate, 8000, 192000);
            WriteSound(path, samples, rate, song.Song, encoder);
            level = SongCheck.LevelOf(path, samples, rate);
        }

        var unplayed = song.Song.Tracks.Select(t => (Track: t.Name, What: SongCheck.Unplayed(t, catalog))).Where(static t => t.What is not null).ToList();
        if (json)
        {
            WriteJson(output, w =>
            {
                w.WriteString("path", path);
                w.WriteBoolean("loops", loops);
                WriteLevel(w, level, measured: target is not null);
                w.WriteStartArray("notPlayed");
                foreach (var (track, what) in unplayed)
                    w.WriteStringValue($"{track}: {what}");
                w.WriteEndArray();
            });
            return 0;
        }

        output.WriteLine(target is null
            ? string.Create(CultureInfo.InvariantCulture, $"Wrote {path}: {level.Seconds:0.00} s{(loops ? ", loops" : "")}")
            : "Wrote " + LevelText(level));
        foreach (var (track, what) in unplayed)
            output.WriteLine($"  not played: {track}: {what}");
        return 0;
    }

    // What is known to be here, without a look for more.
    private static PluginCatalog? KnownPlugins => PluginHostClient.IsAvailable ? PluginCatalog.Current : null;

    // The song's plugins and what is known of them; the computer is looked through when one of them is not known. Nulls when the song has none, or there is no helper.
    private static (Func<int, PluginRack?>? Rack, PluginCatalog? Catalog) PluginsFor(OpenSong song)
    {
        if (SongRenderJob.OfflinePlugins(song.Song, song.Name) is not { } rack)
            return (null, null);
        var used = song.Song.Tracks.SelectMany(static t => t.Inserts).Concat(song.Song.Master.Inserts).Select(static i => i.Plugin).Concat(song.Song.Tracks.Select(static t => t.Instrument?.Plugin));
        if (used.Any(static p => p is not null && PluginCatalog.Current.Find(p.ClassId) is null))
            PluginScanner.Rescan(force: false);
        return (rack, PluginCatalog.Current);
    }

    // Bars count from 1.
    private static int? Bar(CommandLine command, string option)
    {
        if (command.Option(option) is not { } text)
            return null;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var bar) && bar >= 1
            ? bar
            : throw new UsageException($"{option} is a bar, counted from 1, not '{text}'");
    }

    private static float[] Part(Song song, int? from, int? to, string? section, Func<int, PluginRack?>? plugins)
    {
        if (section is not null)
        {
            var found = song.Adaptive?.FindSection(section) ?? song.Adaptive?.Sections.Find(s => string.Equals(s.Name, section, StringComparison.OrdinalIgnoreCase))
                ?? throw new InputException($"the song has no section '{section}'.");
            var stem = SongBaker.RenderStem(song, found.Id, layerId: null, new SongBakeOptions { Plugins = plugins });
            return stem.Tail is { } tail ? [.. stem.Body, .. tail] : stem.Body;
        }

        // Played from the start of the song, so what still sounds at --from is in it; cut at the end of --to.
        var copy = song.Clone();
        var first = (from ?? 1) - 1;
        var last = to ?? SongDescription.Bars(song);
        if (first >= last)
            throw new InputException($"there is nothing from bar {first + 1} to bar {last}.");
        (copy.Loop.Enabled, copy.Render.SeamlessLoop) = (to is not null, false);
        (copy.Loop.Start, copy.Loop.End) = (0, last * copy.TicksPerBar);
        var samples = SongRenderer.RenderToBuffer(copy, out _, plugins: plugins);
        var skip = (long)Math.Round(copy.TicksToSeconds(first * copy.TicksPerBar) * Math.Clamp(copy.Render.SampleRate, 8000, 192000)) * 2;
        return skip == 0 ? samples : samples[(int)Math.Min(skip, samples.Length)..];
    }

    private static void WriteSound(string path, float[] samples, int rate, Song song, PluginHostClient? encoder)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".wav":
                WavWriter.Write(path, samples, 2, rate, song.Render.SampleFormat == SongSampleFormat.Pcm16 ? WavSampleFormat.Pcm16 : WavSampleFormat.IeeeFloat);
                break;
            case ".ogg" when encoder is not null:
                var temp = path + ".rendering.tmp";
                try
                {
                    WavWriter.Write(temp, samples, 2, rate, WavSampleFormat.IeeeFloat);
                    encoder.Encode(temp, path, Math.Clamp(song.Render.Quality, 0, 10));
                }
                finally
                {
                    File.Delete(temp);
                }

                break;
            case ".ogg":
                throw new InputException($"writing .ogg needs the helper {PluginHostClient.ExecutableName}, which is not here ({PluginHostClient.PathVariable} names one); write a .wav.");
            default:
                throw new UsageException("--out is a .wav or an .ogg file");
        }
    }

    private static int Bake(CommandLine command, bool json, TextWriter output)
    {
        using var project = MfeProject.Open(command.Option("--project"));
        Positionals(command, 1);
        var song = Open(project, command);
        using var encoder = PluginHostClient.TryCreate();
        var result = SongBaker.Bake(song.Song, song.Name, AssetDatabase.Current, new SongBakeOptions { Encoder = encoder, Plugins = PluginsFor(song).Rack });
        if (json)
        {
            WriteJson(output, w =>
            {
                w.WriteString("music", result.ManifestPath);
                Strings("rendered", result.Rendered);
                Strings("reused", result.Reused);
                Strings("deleted", result.Deleted);

                void Strings(string name, IReadOnlyList<string> values)
                {
                    w.WriteStartArray(name);
                    foreach (var value in values)
                        w.WriteStringValue(value);
                    w.WriteEndArray();
                }
            });
        }
        else
        {
            output.WriteLine($"Baked {result.ManifestPath} ({result.Summary}).");
        }

        return 0;
    }

    // --- what there is to choose from -------------------------------------------------------------

    private static int Presets(CommandLine command, bool json, TextWriter output)
    {
        using var project = MfeProject.Open(command.Option("--project"));
        Positionals(command, 0);
        var presets = SynthPresets.All(project.Root);
        if (json)
        {
            WriteJson(output, w =>
            {
                w.WriteStartArray("presets");
                foreach (var p in presets)
                {
                    w.WriteStartObject();
                    w.WriteString("name", p.Category + "/" + p.Name);
                    if (p.Path is { } path)
                        w.WriteString("path", MfeProject.ProjectPath(path));
                    w.WriteEndObject();
                }

                w.WriteEndArray();
            });
            return 0;
        }

        foreach (var group in presets.GroupBy(static p => p.Category))
            output.WriteLine($"{group.Key}: {string.Join(", ", group.Select(static p => p.Name))}");
        return 0;
    }

    private static int Plugins(CommandLine command, bool json, TextWriter output)
    {
        _ = command.Option("--project"); // the plugins are the computer's
        var force = command.Flag("--rescan");
        var (add, remove) = (command.Option("--add-folder"), command.Option("--remove-folder"));
        Positionals(command, 0);
        if (!PluginHostClient.IsAvailable)
            throw new InputException($"VST3 plugins need the helper {PluginHostClient.ExecutableName}, which is not here ({PluginHostClient.PathVariable} names one).");
        if (add is not null && !Directory.Exists(add))
            throw new InputException($"there is no folder {add}.");
        if (add is not null || remove is not null)
        {
            var gone = remove is null ? null : Path.GetFullPath(remove);
            if (gone is not null && !PluginScanner.ExtraFolders.Contains(gone))
                throw new InputException($"{gone} is not one of the added folders.");
            PluginScanner.SetExtraFolders([.. PluginScanner.ExtraFolders.Where(f => f != gone), .. add is null ? [] : (string[])[add]]);
        }

        var catalog = PluginScanner.Rescan(force) ?? PluginCatalog.Current;
        if (json)
        {
            WriteJson(output, w =>
            {
                w.WriteStartArray("plugins");
                foreach (var p in catalog.Plugins)
                {
                    w.WriteStartObject();
                    w.WriteString("id", p.ClassId);
                    w.WriteString("name", p.Name);
                    w.WriteString("vendor", p.Vendor);
                    w.WriteString("version", p.Version);
                    w.WriteString("kind", p.IsInstrument ? "instrument" : "effect");
                    w.WriteString("path", p.BundlePath);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteStartArray("failed");
                foreach (var (bundle, error) in catalog.Failures)
                {
                    w.WriteStartObject();
                    w.WriteString("path", bundle);
                    w.WriteString("error", error);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteStartArray("folders");
                foreach (var folder in PluginScanner.DefaultFolders().Concat(PluginScanner.ExtraFolders))
                    w.WriteStringValue(folder);
                w.WriteEndArray();
            });
            return 0;
        }

        foreach (var p in catalog.Plugins)
            output.WriteLine($"{p.ClassId} {(p.IsInstrument ? "instrument" : "effect"),-10} {p.DisplayName}");
        foreach (var (bundle, error) in catalog.Failures)
            output.WriteLine($"not loaded: {bundle}: {error}");
        if (catalog.Plugins.Count == 0)
            output.WriteLine($"No VST3 plugins in {string.Join(", ", PluginScanner.DefaultFolders().Concat(PluginScanner.ExtraFolders))}.");
        return 0;
    }

    private static int Effects(CommandLine command, bool json, TextWriter output)
    {
        _ = command.Option("--project"); // every command takes it; the effects are the same in all of them
        Positionals(command, 1);
        var one = command.Positionals.Count == 0 ? null
            : command.Positionals[0] == InstrumentDescriptor.WavetableBuiltin ? SynthParams.Info
            : BuiltinEffects.Find(command.Positionals[0]) ?? throw new InputException($"there is no effect '{command.Positionals[0]}'; `mfe music effects` lists them.");
        if (json)
        {
            WriteJson(output, w =>
            {
                w.WriteStartArray("effects");
                foreach (var info in one is null ? BuiltinEffects.All : [one])
                {
                    w.WriteStartObject();
                    w.WriteString("id", info.Id);
                    w.WriteString("name", info.Name);
                    w.WriteString("about", info.Tooltip);
                    if (one is not null)
                        WriteParams(w, info);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
            });
            return 0;
        }

        if (one is null)
        {
            foreach (var info in BuiltinEffects.All)
                output.WriteLine($"{info.Id,-14} {info.Tooltip}");
            return 0;
        }

        foreach (var p in one.Params)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{p.Id,-18} {(p.Choices is { } choices ? string.Join(", ", choices.Select(static (c, i) => $"{i} {c}")) : $"{p.Min:0.###} to {p.Max:0.###} {p.Unit}".TrimEnd())}, {p.Default:0.###} at first"));
        }

        return 0;
    }

    private static void WriteParams(Utf8JsonWriter w, BuiltinEffectInfo info)
    {
        w.WriteStartArray("params");
        foreach (var p in info.Params)
        {
            w.WriteStartObject();
            w.WriteString("id", p.Id);
            w.WriteString("name", p.Name);
            if (p.Unit.Length > 0)
                w.WriteString("unit", p.Unit);
            w.WriteNumber("min", p.Min);
            w.WriteNumber("max", p.Max);
            w.WriteNumber("default", p.Default);
            if (p.Choices is { } choices)
            {
                w.WriteStartArray("choices");
                foreach (var choice in choices)
                    w.WriteStringValue(choice);
                w.WriteEndArray();
            }

            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    // --- writing ----------------------------------------------------------------------------------

    private static string BakeText(SongBakeState state) => state switch
    {
        SongBakeState.NotAdaptive => "",
        SongBakeState.None => ", adaptive, not baked",
        SongBakeState.Stale => ", adaptive, bake out of date",
        _ => ", adaptive, baked",
    };

    private static void WriteBake(Utf8JsonWriter w, SongBakeState state)
    {
        if (state != SongBakeState.NotAdaptive)
            w.WriteString("bake", state switch { SongBakeState.None => "none", SongBakeState.Stale => "stale", _ => "current" });
    }

    private static string LevelText(SongLevel level) => string.Create(CultureInfo.InvariantCulture,
        $"{level.Name}: {level.Seconds:0.00} s, {(double.IsFinite(level.Lufs) ? string.Create(CultureInfo.InvariantCulture, $"peak {level.PeakDb:0.0} dB, {level.Lufs:0.0} LUFS") : "silent")}");

    private static void WriteLevel(Utf8JsonWriter w, SongLevel level, bool measured = true)
    {
        w.WriteNumber("seconds", Math.Round(level.Seconds, 3));
        if (!measured)
            return;
        w.WriteNumber("peakDb", Math.Round(level.PeakDb, 2));
        if (double.IsFinite(level.Lufs))
            w.WriteNumber("lufs", Math.Round(level.Lufs, 2));
        else
            w.WriteNull("lufs"); // silence has no loudness
    }

    private static void WriteJson(TextWriter output, Action<Utf8JsonWriter> body)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, JsonOptions))
        {
            w.WriteStartObject();
            body(w);
            w.WriteEndObject();
        }

        output.WriteLine(Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length));
    }

    private sealed class ErrorSink(TextWriter error) : ILogSink
    {
        private readonly TextWriter _error = TextWriter.Synchronized(error);

        public void Write(in LogEntry entry)
        {
            if (entry.Level >= Log.Level.Warning && entry.Level < Log.Level.Verbose)
                _error.WriteLine(entry.Message);
        }
    }
}
