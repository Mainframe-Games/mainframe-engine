using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace MainframeEngine.Cli.Upgrade;

/// <summary>
/// <c>mfe upgrade baseline</c> (issue #430): runs each scene of a game with a seed and its input replay, and saves
/// watched values, events and a few screenshots to <c>upgrade/baseline/</c>; <c>--check</c> runs them again and
/// compares (docs/upgrade/2.0/sameness.md).
/// </summary>
internal static class BaselineCommand
{
    public const string Usage = """
        mfe upgrade baseline — record what a game does, to compare after an upgrade

          mfe upgrade baseline            Run each scene and save upgrade/baseline/<name>/: watch.jsonl (watched values per
                                          tick, and scene changes, sounds started and saves written) and four screenshots.
          mfe upgrade baseline --check    Run them again and compare with the saved baseline. Exit code 1 on a difference.
          mfe upgrade verify              The same as --check, for a game that was brought to 2.0: runs with
                                          --float-delta, as 1.x rounded the time of a frame.

        Scenes: the project's main scene and every scene with a replay in upgrade/replays/<name>.mfinput (record one with
        the game's --record-input). A scene with a replay runs it; one without runs its first frames with no input.
        Watched values: upgrade/watch.json, or every moving physics body's position and rotation.
        Every run uses a seed, --fixed-fps 60 and --sync-load, hidden.

        Options: --project <dir>, --scene <path> (only this scene; may repeat), --frames <n> (default 300, or the replay's
        length plus 60), --seed <n> (default 1; a replay has its own), --desktop <csproj> (the game's executable project;
        default: the only *.Desktop.csproj in the project), --baseline <dir> (where baselines are saved and read; default
        upgrade/baseline), --no-build (the game's Release build is up to date: run it as it is).
        Each run gets an empty user-data folder (MAINFRAME_USER_DATA), so it starts without saves or settings and leaves
        the player's own untouched.
        Pictures are compared only on the device that recorded them. Tolerances: docs/upgrade/2.0/sameness.md.
        """;

    private const int DefaultFrames = 300;
    private const int FramesAfterReplay = 60;
    private const int Shots = 4;

    private sealed record Unit(string Name, string Scene, string? Replay, int Frames);

    /// <param name="args">The arguments after the command.</param>
    /// <param name="output">Where results go.</param>
    /// <param name="error">Where the output of the game goes.</param>
    /// <param name="from1x">The baseline is one of 1.x, whose deltas were floats.</param>
    public static int Run(string[] args, TextWriter output, TextWriter error, bool from1x = false)
    {
        if (args.Length > 0 && args[^1] is "help" or "--help" or "-h")
        {
            output.WriteLine(Usage);
            return 0;
        }

        var command = new CommandLine(args, MfeCli.Flags);
        var check = command.Flag("--check");
        var noBuild = command.Flag("--no-build");
        var scenes = command.Many("--scene");
        var frames = Number(command.Option("--frames"), "--frames");
        var seed = Number(command.Option("--seed"), "--seed") ?? 1;
        var desktop = command.Option("--desktop");
        var folder = command.Option("--baseline");
        using var project = MfeProject.Open(command.Option("--project"));
        command.EnsureAllUsed();
        if (command.Positionals.Count > 0)
            throw new UsageException($"unexpected argument '{command.Positionals[0]}'");

        var root = project.Root;
        var baseline = folder is not null ? Path.GetFullPath(folder) : Path.Combine(root, "upgrade", "baseline");
        var shown = folder is not null ? baseline : "upgrade/baseline";
        var units = Units(root, project.Settings.MainScene, scenes, frames);
        if (units.Count == 0)
            throw new InputException("no scene to run: the project has no main scene and no replay in upgrade/replays (pass --scene <path>).");
        if (check && units.Find(u => !File.Exists(Path.Combine(baseline, u.Name, Baseline.WatchFile))) is { } missing)
            throw new InputException($"{shown}/{missing.Name} has no baseline; record it with 'mfe upgrade baseline'.");
        var executable = desktop is not null ? Path.GetFullPath(desktop, root) : FindDesktop(root);
        var watch = Path.Combine(root, "upgrade", "watch.json");
        // With a watch list the run writes the names of the list, which are those of the recording.
        var maps = check && !File.Exists(watch) ? NodeUpgrade.ReadMap(Path.Combine(root, NodeUpgrade.MapFileName)) : [];
        var failures = 0;
        foreach (var unit in units)
        {
            var saved = Path.Combine(baseline, unit.Name);
            var target = check ? Directory.CreateTempSubdirectory("mfe-baseline").FullName : saved;
            try
            {
                if (!check && Directory.Exists(saved))
                {
                    foreach (var old in Directory.GetFiles(saved))
                        File.Delete(old);
                }

                var gameArgs = GameArguments(unit.Scene, unit.Replay, unit.Frames, seed, target, File.Exists(watch) ? watch : null, from1x);
                if (RunGame(executable, noBuild, gameArgs, error) is var code and not 0)
                {
                    error.WriteLine($"mfe: {unit.Scene}: the game exited with code {code}.");
                    failures++;
                    continue;
                }

                if (!check)
                {
                    output.WriteLine($"{unit.Scene}: recorded {unit.Frames} frames to {shown}/{unit.Name}{(unit.Replay is null ? " (no replay: no input)" : string.Empty)}");
                    continue;
                }

                var result = Baseline.Compare(saved, target, maps.GetValueOrDefault(unit.Scene));
                if (result.Failure is { } failure)
                {
                    failures++;
                    output.WriteLine($"{unit.Scene}\n{failure}");
                }
                else
                {
                    var pictures = result.PicturesSkipped ?? $"{result.Pictures} pictures";
                    output.WriteLine($"{unit.Scene}: OK ({result.Ticks} ticks, {result.Events} events, {pictures})");
                }
            }
            finally
            {
                if (check)
                    Directory.Delete(target, recursive: true);
            }
        }

        return failures == 0 ? 0 : 1;
    }

    private static int? Number(string? text, string name) => text is null
        ? null
        : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : throw new UsageException($"{name} needs a whole number above 0");

    private static List<Unit> Units(string root, string? mainScene, List<string> only, int? frames)
    {
        var units = new List<Unit>();
        var replays = Path.Combine(root, "upgrade", "replays");
        if (Directory.Exists(replays))
        {
            foreach (var replay in Directory.GetFiles(replays, "*.mfinput").Order(StringComparer.Ordinal))
            {
                var (scene, lastTick) = ReadReplay(replay);
                units.Add(new Unit(Path.GetFileNameWithoutExtension(replay), scene, replay, frames ?? (int)lastTick + FramesAfterReplay));
            }
        }

        foreach (var scene in only.Count > 0 ? only : mainScene is { Length: > 0 } ? [mainScene] : [])
        {
            if (!units.Exists(u => u.Scene == scene))
                units.Add(new Unit(Path.GetFileNameWithoutExtension(scene).ToLowerInvariant(), scene, null, frames ?? DefaultFrames));
        }

        if (only.Count > 0)
            units.RemoveAll(u => !only.Contains(u.Scene));
        return units;
    }

    // The scene a replay starts in (its header) and its last tick.
    private static (string Scene, long LastTick) ReadReplay(string path)
    {
        try
        {
            string? scene = null;
            long last = 0;
            foreach (var line in File.ReadLines(path))
            {
                if (line.Length == 0)
                    continue;
                using var document = JsonDocument.Parse(line);
                if (scene is null)
                    scene = document.RootElement.GetProperty("scene").GetString() ?? "";
                else if (document.RootElement.TryGetProperty("tick", out var tick))
                    last = Math.Max(last, tick.GetInt64());
            }

            return (scene ?? throw new InputException($"{path} is empty."), last);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InputException($"{path}: {e.Message}");
        }
    }

    internal static string FindDesktop(string root)
    {
        var found = Directory.GetFiles(root, "*.Desktop.csproj", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2 });
        return found.Length == 1
            ? found[0]
            : throw new InputException($"{root} has {found.Length} *.Desktop.csproj projects; pass --desktop <csproj>.");
    }

    internal static List<string> GameArguments(string scene, string? replay, int frames, int seed, string target, string? watch, bool from1x = false)
    {
        var shots = string.Join(',', Enumerable.Range(1, Shots).Select(i => Math.Max(i, frames * i / (Shots + 1))).Distinct());
        List<string> args =
        [
            "--hidden", "--no-log-file", "--max-frames", frames.ToString(CultureInfo.InvariantCulture),
            "--screenshot-at", shots, "--screenshot-dir", target, "--watch-out", Path.Combine(target, Baseline.WatchFile),
        ];
        if (from1x)
            args.Add("--float-delta");
        if (watch is not null)
            args.AddRange(["--watch", watch]);
        if (replay is not null) // the replay's header sets the scene, the seed, the fixed rate and the synchronous load
            args.AddRange(["--replay-input", replay]);
        else
            args.AddRange(["--scene", scene, "--seed", seed.ToString(CultureInfo.InvariantCulture), "--fixed-fps", "60", "--sync-load"]);
        return args;
    }

    private static int RunGame(string project, bool noBuild, List<string> gameArgs, TextWriter error)
    {
        // An empty user-data folder: the run starts without saves or settings, and the player's own are not touched.
        var userData = Directory.CreateTempSubdirectory("mfe-baseline-user").FullName;
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["MAINFRAME_USER_DATA"] = userData;
        foreach (var argument in (string[])["run", "-c", "Release", .. (string[])(noBuild ? ["--no-build"] : []), "--project", project, "--", .. gameArgs])
            start.ArgumentList.Add(argument);
        try
        {
            using var game = Process.Start(start)!;
            var errors = game.StandardError.ReadToEndAsync();
            var log = game.StandardOutput.ReadToEnd();
            game.WaitForExit();
            if (game.ExitCode != 0)
            {
                error.WriteLine(log);
                error.WriteLine(errors.Result);
            }

            return game.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new InputException("dotnet is not on the PATH.");
        }
        finally
        {
            Directory.Delete(userData, recursive: true);
        }
    }
}
