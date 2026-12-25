using System.Diagnostics;
using System.Globalization;

namespace MainframeEngine.Cli;

/// <summary><c>mfe music open</c> and <c>snapshot</c>: the game's Debug build with Studio's window and nothing else (docs/audio/daw.md).</summary>
internal static class MusicWindow
{
    private const string Configuration = "Debug"; // no other build has Studio
    private const string SnapshotFrames = "20"; // for the pictures of long sounds and the zoom

    private static readonly string[] Panes = ["roll", "mixer", "curves", "none"];

    /// <summary>Opens the window and waits until it is closed.</summary>
    /// <param name="song">Its path in the project; null for the list of songs.</param>
    public static int Open(string? song, CommandLine command, string root, TextWriter error)
    {
        List<string> args = ["--music", song ?? "", .. View(command, fits: false)];
        string? folder = null;
        if (command.Option("--debug-port") is { } port)
        {
            folder = Path.Combine(root, "artifacts", "run"); // where mfe debug looks for the port
            args.AddRange(["--debug-port", port, "--report", Path.Combine(folder, "report.json")]);
        }

        var (desktop, build) = Desktop(command, root);
        command.EnsureAllUsed();
        if (build && !RunCommand.Build(root, desktop, Configuration, error))
            return RunCommand.BuildFailed;
        if (folder is not null)
            RunCommand.Clear(folder);
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = root };
        foreach (var argument in (string[])["run", "--no-build", "-c", Configuration, "--project", desktop, "--", .. args])
            start.ArgumentList.Add(argument);
        try
        {
            using var game = Process.Start(start)!;
            game.WaitForExit();
            return game.ExitCode;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            throw new InputException("dotnet is not on the PATH.");
        }
    }

    /// <summary>Writes a picture of the window, which is not on the screen meanwhile.</summary>
    /// <param name="song">Its path in the project.</param>
    /// <param name="picture">Where the picture was written.</param>
    public static int Snapshot(string song, CommandLine command, string root, TextWriter error, out string picture)
    {
        picture = Path.GetFullPath(command.Required("--out"));
        if (!string.Equals(Path.GetExtension(picture), ".png", StringComparison.OrdinalIgnoreCase))
            throw new UsageException("--out needs a .png");
        var view = View(command, fits: true);
        var (desktop, build) = Desktop(command, root);
        command.EnsureAllUsed();
        if (build && !RunCommand.Build(root, desktop, Configuration, error))
            return RunCommand.BuildFailed;
        var folder = Directory.CreateTempSubdirectory("mfe-snapshot").FullName;
        try
        {
            File.Delete(picture);
            Directory.CreateDirectory(Path.GetDirectoryName(picture)!);
            List<string> args =
            [
                "--hidden", "--no-log-file", "--timeout", "120", "--report", Path.Combine(folder, "report.json"), "--fail-on", "error",
                "--max-frames", SnapshotFrames, "--screenshot", picture, "--music", song, .. view,
            ];
            var report = RunCommand.Play(root, desktop, Configuration, args, folder, timeoutSeconds: 120f);
            if (report.Exit.Code == 0 && File.Exists(picture))
                return 0;
            error.WriteLine($"mfe: no picture was made: {report.Exit.Detail ?? report.Exit.Reason}");
            return report.Exit.Code == 0 ? 1 : report.Exit.Code;
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static (string Desktop, bool Build) Desktop(CommandLine command, string root) =>
        (command.Option("--desktop") is { } given ? Path.GetFullPath(given, root) : Upgrade.BaselineCommand.FindDesktop(root), !command.Flag("--no-build"));

    // As the game takes it: pane=mixer&track=Bass&bar=5&fit.
    internal static string[] View(CommandLine command, bool fits)
    {
        var parts = new List<string>();
        if (command.Option("--pane") is { } pane)
            parts.Add("pane=" + (Panes.Contains(pane) ? pane : throw new UsageException($"--pane is one of {string.Join(", ", Panes)}")));
        if (command.Option("--track") is { } track)
            parts.Add("track=" + Uri.EscapeDataString(track));
        if (command.Option("--bar") is { } bar)
            parts.Add("bar=" + (int.TryParse(bar, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0 ? bar : throw new UsageException("--bar needs a number from 1")));
        if (fits)
            parts.Add("fit");
        return parts.Count == 0 ? [] : ["--music-view", string.Join('&', parts)];
    }
}
