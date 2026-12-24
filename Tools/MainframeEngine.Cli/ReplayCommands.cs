using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MainframeEngine.Cli.Upgrade;

namespace MainframeEngine.Cli;

/// <summary>
/// <c>mfe replay bisect</c> (issue #421): runs an <c>.mfinput</c> file twice and names the first tick, entity and component
/// that the two runs disagree on (docs/input/input-replay.md#finding-what-does-not-repeat).
/// </summary>
internal static class ReplayCommands
{
    public const string Usage = """
        mfe replay — recorded input and what the game did with it

          mfe replay bisect bug.mfinput                       Runs it twice: what in the game does not repeat?
          mfe replay bisect bug.mfinput --against ../before   Runs it here and in another checkout of the game: what did the change do?

        It compares the hash of the game's state before every fixed step, then writes that state from both runs at the first step they
        disagree on, and prints the entities and components that differ. The file needs no hashes of its own.

        Options: --against <dir>, --ticks <n> (default: to the last line of the file), --project <dir>, --desktop <csproj>,
        --configuration <name> (default Debug), --no-build, --headless (no window or GPU), --timeout <seconds> for each run (default 120),
        --out <dir> (default artifacts/replay in the project), --json.

        Exit codes: 0 the runs are the same, and what the file recorded; 5 they are not; 1 a run failed; 2 usage; 65 the build failed.
        """;

    private const int MaxListed = 10;

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
        {
            output.WriteLine(Usage);
            return args.Length == 0 ? 2 : 0;
        }

        return args[0] == "bisect" ? Bisect(args[1..], output, error) : throw new UsageException($"unknown command 'replay {args[0]}'");
    }

    /// <summary>One game to run: where, and what it is called in the output.</summary>
    private sealed record Game(string Name, string Root, string Desktop);

    /// <summary>What <c>--json</c> prints; <c>tick</c> is null when nothing differs.</summary>
    internal sealed record Difference(string Entity, string? Name, string Component, IReadOnlyList<(string Field, string? First, string? Second)> Fields);

    private static int Bisect(string[] args, TextWriter output, TextWriter error)
    {
        var command = new CommandLine(args, MfeCli.Flags);
        var root = MfeProject.FindRoot(command.Option("--project"));
        var first = new Game("first", root, command.Option("--desktop") is { } given ? Path.GetFullPath(given, root) : BaselineCommand.FindDesktop(root));
        var second = first with { Name = "second" };
        if (command.Option("--against") is { } against)
        {
            var other = MfeProject.FindRoot(Path.GetFullPath(against));
            second = new Game("against", other, BaselineCommand.FindDesktop(other));
            first = first with { Name = "here" };
        }

        var configuration = command.Option("--configuration") ?? "Debug";
        var noBuild = command.Flag("--no-build");
        var window = command.Flag("--headless") ? "--headless" : "--hidden";
        var json = command.Flag("--json");
        var folder = Path.GetFullPath(command.Option("--out") ?? Path.Combine("artifacts", "replay"), root);
        var timeout = Number(command, "--timeout", 120, 3600);
        var ticks = Number(command, "--ticks", 0, int.MaxValue / 1000);
        command.EnsureAllUsed();
        if (command.Positionals is not [var file])
            throw new UsageException("mfe replay bisect needs one .mfinput file");
        file = Path.GetFullPath(file);
        var recording = Load(file);
        if (ticks == 0)
            ticks = (int)Math.Max(recording.LastTick, recording.Hashes.Count > 0 ? recording.Hashes.Keys.Max() : 0) + 1;

        if (!noBuild)
        {
            foreach (var game in (Game[])(first.Desktop == second.Desktop ? [first] : [first, second]))
            {
                var build = RunCommand.Start(["build", game.Desktop, "-c", configuration, "-nologo", "-v", "q"], game.Root, null, TimeSpan.FromMinutes(30));
                if (build.ExitCode == 0)
                    continue;
                error.WriteLine(build.Output);
                error.WriteLine($"mfe: {game.Desktop} did not build.");
                return RunCommand.BuildFailed;
            }
        }

        Directory.CreateDirectory(folder);
        // At least one update a tick, and a few more: updates past the last tick cost little.
        var updates = (ticks + 1) * Math.Max(1, (int)Math.Ceiling(recording.Header.FixedFps / 60.0));
        IReadOnlyDictionary<long, ulong> Hashes(Game game)
        {
            var path = Path.Combine(folder, $"{game.Name}{FileExtensions.InputReplay}");
            Play(game, path, ["--record-input", path, "--max-frames", Text(updates)]);
            return Load(path).Hashes;
        }

        var one = Hashes(first);
        var two = Hashes(second);
        if (FirstDifference(one, two) is not { } tick)
        {
            var recorded = FirstDifference(recording.Hashes, one);
            var same = recorded is null;
            if (json)
            {
                output.WriteLine(new JsonObject { ["same"] = same, ["ticks"] = one.Count, ["recordedDiffersAt"] = recorded }.ToJsonString());
            }
            else
            {
                output.WriteLine($"Both runs did the same for {Text(one.Count)} ticks.");
                if (recorded is { } at)
                {
                    output.WriteLine($"The recording did something else from tick {Text(at)} on, so the game changed since{(recording.Header.Commit is { Length: > 0 } commit ? $" ({commit})" : "")}.");
                    output.WriteLine("Run it with --against <a checkout of that version> to see what is different.");
                }
                else if (recording.Hashes.Count > 0)
                {
                    output.WriteLine("The recording did too.");
                }
            }

            return same ? 0 : (int)ExitCode.Diverged;
        }

        string State(Game game)
        {
            var path = Path.Combine(folder, $"{game.Name}.state.jsonl");
            Play(game, path, ["--state-at", Text(tick), "--state-out", path, "--max-frames", Text(updates)]);
            return path;
        }

        var (from, to) = (State(first), State(second));
        var differences = Compare(File.ReadLines(from), File.ReadLines(to));
        if (json)
            output.WriteLine(ToJson(tick, first, second, differences, from, to).ToJsonString());
        else
            Print(tick, first, second, differences, from, to, output);
        return (int)ExitCode.Diverged;

        void Play(Game game, string written, string[] extra)
        {
            File.Delete(written);
            var userData = Directory.CreateTempSubdirectory("mfe-replay-user").FullName; // no saves or settings, as mfe run
            try
            {
                string[] gameArgs = ["--no-log-file", "--replay-input", file, "--timeout", Text(timeout), window, .. extra];
                var run = RunCommand.Start(["run", "--no-build", "-c", configuration, "--project", game.Desktop, "--", .. gameArgs], game.Root, userData, TimeSpan.FromSeconds(timeout + 30));
                if (run.Killed || run.ExitCode != 0 || !File.Exists(written))
                    throw new InvalidDataException($"The game in {game.Root} ended with {(run.Killed ? "a hang" : ExitCodes.Describe(run.ExitCode))} and did not finish the replay:\n{Tail(run.Output)}");
            }
            finally
            {
                Directory.Delete(userData, recursive: true);
            }
        }
    }

    private static int Number(CommandLine command, string name, int fallback, int most)
    {
        if (command.Option(name) is not { } text)
            return fallback;
        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0 && value <= most
            ? value
            : throw new UsageException($"{name} needs a whole number from 1 to {Text(most)}");
    }

    private static InputReplay Load(string path)
    {
        if (!File.Exists(path))
            throw new InputException($"there is no file {path}");
        try
        {
            return InputReplay.Load(path);
        }
        catch (InvalidDataException e)
        {
            throw new InputException($"{path}: {e.Message}");
        }
    }

    /// <summary>The first tick both have a hash of and the hashes are not the same.</summary>
    internal static long? FirstDifference(IReadOnlyDictionary<long, ulong> one, IReadOnlyDictionary<long, ulong> two)
    {
        foreach (var tick in one.Keys.Order())
        {
            if (two.TryGetValue(tick, out var other) && one[tick] != other)
                return tick;
        }

        return null;
    }

    /// <summary>What is not the same in two <c>--state-out</c> files, in the order of the entities. A missing component has null fields.</summary>
    internal static List<Difference> Compare(IEnumerable<string> one, IEnumerable<string> two)
    {
        var other = two.Select(Read).ToDictionary(static line => line.Key);
        var differences = new List<Difference>();
        foreach (var line in one.Select(Read))
        {
            other.Remove(line.Key, out var match);
            if (match is null)
                differences.Add(new Difference(line.Key.Entity, line.Name, line.Key.Component, [("(component)", "there", null)]));
            else if (line.Hash != match.Hash)
                differences.Add(new Difference(line.Key.Entity, line.Name, line.Key.Component, Fields(line, match)));
        }

        differences.AddRange(other.Values.Select(static line => new Difference(line.Key.Entity, line.Name, line.Key.Component, [("(component)", null, "there")])));
        return differences;
    }

    private sealed record StateLine((string Entity, string Component) Key, string? Name, string? Hash, List<(string Name, string Value)> Fields);

    private static StateLine Read(string text)
    {
        using var document = JsonDocument.Parse(text);
        var line = document.RootElement;
        return new StateLine(
            (line.GetProperty("entity").GetString()!, line.GetProperty("component").GetString()!),
            line.TryGetProperty("name", out var name) ? name.GetString() : null,
            line.TryGetProperty("hash", out var hash) ? hash.GetString() : null,
            [.. line.GetProperty("fields").EnumerateObject().Select(static field => (field.Name, field.Value.GetString() ?? ""))]);
    }

    private static List<(string, string?, string?)> Fields(StateLine one, StateLine two)
    {
        var fields = new List<(string, string?, string?)>();
        foreach (var (name, value) in one.Fields)
        {
            var other = two.Fields.FirstOrDefault(field => field.Name == name).Value;
            if (value != other)
                fields.Add((name, value, other));
        }

        if (fields.Count == 0)
            fields.Add(("(a field shown as text that is the same)", null, null)); // a buffer, whose text is its length
        return fields;
    }

    private static void Print(long tick, Game first, Game second, List<Difference> differences, string from, string to, TextWriter output)
    {
        output.WriteLine($"The runs differ from tick {Text(tick)} on: step {Text(tick - 1)} was the first to do something else.");
        foreach (var difference in differences.Take(MaxListed))
        {
            var who = difference.Entity.Length == 0 ? difference.Component : $"entity {difference.Entity}{(difference.Name is { } name ? $" '{name}'" : "")}, {difference.Component}";
            output.WriteLine($"  {who}");
            foreach (var (field, one, two) in difference.Fields)
                output.WriteLine(one is null && two is null ? $"    {field}" : $"    {field}: {first.Name} {one ?? "none"}, {second.Name} {two ?? "none"}");
        }

        if (differences.Count > MaxListed)
            output.WriteLine($"  and {Text(differences.Count - MaxListed)} more components");
        if (differences.Count == 0)
            output.WriteLine("  Every component is the same when written out: the game did something else in this third and fourth run, or the entities are in another order in memory.");
        output.WriteLine($"  states  {from}");
        output.WriteLine($"          {to}");
    }

    private static JsonObject ToJson(long tick, Game first, Game second, List<Difference> differences, string from, string to) => new()
    {
        ["same"] = false,
        ["tick"] = tick,
        ["components"] = differences.Count,
        ["differences"] = new JsonArray([.. differences.Take(MaxListed).Select(difference => (JsonNode)new JsonObject
        {
            ["entity"] = difference.Entity,
            ["name"] = difference.Name,
            ["component"] = difference.Component,
            ["fields"] = new JsonArray([.. difference.Fields.Select(field => (JsonNode)new JsonObject { ["field"] = field.Field, [first.Name] = field.First, [second.Name] = field.Second })]),
        })]),
        ["states"] = new JsonArray(from, to),
    };

    private static string Tail(string text) => string.Join('\n', text.TrimEnd().Split('\n').TakeLast(15));

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);
}
