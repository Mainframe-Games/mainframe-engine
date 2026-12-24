using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text.Json;

namespace MainframeEngine.Cli;

/// <summary><c>mfe debug</c> (issue #423): one request to a running game (docs/tools/debug-link.md).</summary>
internal static class DebugCommand
{
    public const string Usage = """
        mfe debug — ask a running game, or tell it what to do

          mfe run --scene Assets/Scenes/Level.mfscene --debug-port 0 --frames 0 &
          mfe debug --wait 60 run.pause                 Waits until the game's scene is there
          mfe debug                                     Lists the methods
          mfe debug inspect.get Player
          mfe debug inspect.set Player BodyVelocity3D.Linear [0,5,0]
          mfe debug input.send '[{"action": "jump", "hold": 6}]'
          mfe debug run.step 30
          mfe debug capture.screenshot after-jump.png
          mfe debug watch.start Player position --seconds 5
          mfe debug run.quit

        The values of a method are given in its order, or as name=value: inspect.find component=CameraView limit=5. One that is not JSON is a text.

        Options: --out <dir> of the run (default artifacts/run), --project <dir>, --port <n> and --token <text> (for a game that mfe run did not
        start: its log has them), --wait <seconds> for the game to start and load, --seconds <n> that a watch prints changes for (default 10).

        Exit codes: 0 done, 1 the game answered with an error, or there is no game, 2 usage.
        """;

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length > 0 && args[0] is "help" or "--help" or "-h")
        {
            output.WriteLine(Usage);
            return 0;
        }

        var command = new CommandLine(args, MfeCli.Flags);
        var given = Address(command);
        var folder = given is null ? Folder(command.Option("--out") ?? Path.Combine("artifacts", "run"), command.Option("--project")) : "";
        var wait = Seconds(command, "--wait", 0);
        var watched = Seconds(command, "--seconds", 10);
        command.EnsureAllUsed();
        try
        {
            var started = Stopwatch.GetTimestamp();
            using var client = Connect(given, folder, wait);
            while (client.Call("run.status", []).GetProperty("loading").GetBoolean() && Stopwatch.GetElapsedTime(started).TotalSeconds < wait)
                Thread.Sleep(50);
            return Ask(client, command.Positionals, watched, output);
        }
        catch (Exception e) when (e is InputException or IOException or SocketException)
        {
            error.WriteLine($"mfe: {e.Message}");
            return 1;
        }
    }

    // Relative to the project, as for mfe run; a full path needs none.
    private static string Folder(string path, string? project) =>
        Path.IsPathFullyQualified(path) ? path : Path.GetFullPath(path, MfeProject.FindRoot(project));

    private static (int Port, string Token)? Address(CommandLine command)
    {
        if (command.Option("--port") is not { } port)
            return null;
        return int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && command.Option("--token") is { } token
            ? (number, token)
            : throw new UsageException("--port needs a number, and --token");
    }

    private static double Seconds(CommandLine command, string name, double without) =>
        command.Option(name) is not { } text ? without
        : double.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds) ? seconds
        : throw new UsageException($"{name} needs seconds");

    private static DebugClient Connect((int Port, string Token)? given, string folder, double wait)
    {
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            try
            {
                if ((given ?? DebugClient.ReadFile(folder)) is var (port, token))
                    return new DebugClient(port, token);
            }
            catch (SocketException) when (Stopwatch.GetElapsedTime(started).TotalSeconds < wait)
            {
                // The file of a run that was killed: the next one replaces it.
            }

            if (Stopwatch.GetElapsedTime(started).TotalSeconds >= wait)
                throw new InputException($"No game with a debug link wrote to {folder} (start one with: mfe run --debug-port 0 --frames 0).");
            Thread.Sleep(100);
        }
    }

    private static int Ask(DebugClient client, List<string> words, double watched, TextWriter output)
    {
        var methods = client.Call("rpc.methods", []);
        if (words.Count == 0)
        {
            foreach (var each in methods.EnumerateArray())
                output.WriteLine($"{each.GetProperty("name").GetString() + " " + string.Join(' ', Parameters(each)),-48}  {each.GetProperty("summary").GetString()}");
            return 0;
        }

        var method = methods.EnumerateArray().FirstOrDefault(m => m.GetProperty("name").GetString() == words[0]);
        if (method.ValueKind == JsonValueKind.Undefined)
            throw new UsageException($"the game has no method '{words[0]}'; mfe debug lists them");
        output.WriteLine(Indented(client.Call(words[0], Values(Parameters(method), words))));
        if (words[0] != "watch.start")
            return 0;

        var started = Stopwatch.GetTimestamp();
        while (TimeSpan.FromSeconds(watched) - Stopwatch.GetElapsedTime(started) is { Ticks: > 0 } left && client.Next(left) is { } change)
            output.WriteLine(change.GetProperty("params").GetRawText());
        return 0;
    }

    private static string[] Parameters(JsonElement method) => [.. method.GetProperty("parameters").EnumerateArray().Select(static p => p.GetString()!)];

    /// <summary>The words after the method: in the order of its parameters, or <c>name=value</c>.</summary>
    internal static List<(string Name, JsonElement Value)> Values(string[] parameters, List<string> words)
    {
        var names = Array.ConvertAll(parameters, static name => name.TrimEnd('?'));
        var values = new List<(string Name, JsonElement Value)>();
        var next = 0;
        foreach (var word in words.Skip(1))
        {
            var equals = word.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0 && names.Contains(word[..equals]))
                values.Add((word[..equals], Value(word[(equals + 1)..])));
            else if (next < names.Length)
                values.Add((names[next++], Value(word)));
            else
                throw new UsageException($"{words[0]} takes: {(parameters.Length == 0 ? "nothing" : string.Join(' ', parameters))}");
        }

        return values;
    }

    private static JsonElement Value(string word)
    {
        try
        {
            return JsonElement.Parse(word);
        }
        catch (JsonException)
        {
            return JsonSerializer.SerializeToElement(word);
        }
    }

    private static readonly JsonSerializerOptions s_indented = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Indented(JsonElement value) => JsonSerializer.Serialize(value, s_indented);
}
