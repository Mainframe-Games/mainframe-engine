using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MainframeEngine.Cli.Upgrade;

/// <summary>One MF2xxx diagnostic in a game's code.</summary>
internal sealed record CodeDiagnostic(string Id, string File, int Line, string Message);

/// <summary>
/// The MF2xxx list of <c>mfe upgrade --check</c> (issue #426). The readiness rules are info-level, which a command-line
/// build does not print, so the scan builds the game once with a temporary global analyzer config that raises them to
/// warnings (and with warnings never errors), then reads the compiler's lines. Nothing in the project is changed.
/// </summary>
internal static partial class ReadinessScan
{
    /// <summary>The ids the scan raises: the readiness analyzer's rules. The <c>[Obsolete]</c> ids are warnings already.</summary>
    public static IReadOnlyList<string> InfoIds { get; } = ["MF2002", "MF2003", "MF2004", "MF2005", "MF2006", "MF2007"];

    public static IReadOnlyList<CodeDiagnostic> Run(string root, string? solution, TextWriter error)
    {
        var target = solution is not null ? Path.GetFullPath(solution, root) : FindBuildTarget(root);
        if (target is null)
        {
            error.WriteLine("mfe: no single .slnx, .sln or .csproj at the project root; the MF2xxx list is skipped (pass --solution <file>).");
            return [];
        }

        var scratch = Directory.CreateTempSubdirectory("mfe-upgrade-check").FullName;
        try
        {
            var config = Path.Combine(scratch, "readiness.globalconfig");
            File.WriteAllLines(config, ["is_global = true", "global_level = 9999", .. InfoIds.Select(static id => $"dotnet_diagnostic.{id}.severity = warning")]);
            var targets = Path.Combine(scratch, "readiness.targets");
            File.WriteAllText(targets, $"""
                <Project>
                  <!-- EditorConfigFiles, not GlobalAnalyzerConfigFiles: the SDK has copied that list by the time this file is imported. -->
                  <ItemGroup>
                    <EditorConfigFiles Include="{config}" />
                  </ItemGroup>
                </Project>
                """);

            var start = new ProcessStartInfo("dotnet") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in (string[])["build", target, "--no-incremental", "-nologo", "-v:m", "-p:TreatWarningsAsErrors=false", $"-p:CustomAfterMicrosoftCommonTargets={targets}"])
                start.ArgumentList.Add(argument);
            using var build = Process.Start(start)!;
            var errors = build.StandardError.ReadToEndAsync();
            var output = build.StandardOutput.ReadToEnd();
            build.WaitForExit();
            _ = errors.Result;
            if (build.ExitCode != 0)
                error.WriteLine($"mfe: 'dotnet build {Path.GetFileName(target)}' failed; the MF2xxx list may be incomplete.");
            return Parse(output, root);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            error.WriteLine("mfe: dotnet is not on the PATH; the MF2xxx list is skipped.");
            return [];
        }
        finally
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    /// <summary>The MF2xxx lines of a build's output, each once, ordered by file and line.</summary>
    public static IReadOnlyList<CodeDiagnostic> Parse(string buildOutput, string root)
    {
        var found = new HashSet<CodeDiagnostic>();
        foreach (Match match in DiagnosticLine().Matches(buildOutput))
        {
            var file = match.Groups["file"].Value.Trim();
            if (Path.IsPathRooted(file))
                file = Path.GetRelativePath(root, file);
            found.Add(new CodeDiagnostic(match.Groups["id"].Value, file.Replace('\\', '/'),
                int.Parse(match.Groups["line"].Value, CultureInfo.InvariantCulture), match.Groups["message"].Value.Trim()));
        }

        return [.. found.OrderBy(static d => d.File, StringComparer.Ordinal).ThenBy(static d => d.Line).ThenBy(static d => d.Id, StringComparer.Ordinal)];
    }

    private static string? FindBuildTarget(string root)
    {
        foreach (var pattern in (string[])["*.slnx", "*.sln", "*.csproj"])
        {
            var files = Directory.GetFiles(root, pattern);
            if (files.Length == 1)
                return files[0];
            if (files.Length > 1)
                return null;
        }

        return null;
    }

    // "/path/Player.cs(12,5): warning MF2003: message [/path/Game.csproj]"
    [GeneratedRegex(@"^(?<file>[^\r\n(]+)\((?<line>\d+),\d+\): (?:warning|error|info) (?<id>MF2\d{3}): (?<message>.*?)(?: \[[^\]\r\n]*\])?\r?$", RegexOptions.Multiline)]
    private static partial Regex DiagnosticLine();
}
