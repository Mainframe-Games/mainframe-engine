using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;

namespace MainframeEngine.DevTools;

/// <summary>An assembly of the running game, with the project it is built from.</summary>
internal sealed record GameCode(Assembly Assembly, string Project)
{
    public string Name => Assembly.GetName().Name!;
}

/// <summary>Builds a game's projects in the background, without touching the files that the running game was started from.</summary>
internal static class CodeBuild
{
    /// <summary>Debug builds of a game's assemblies name their project (build/MainframeGame.props).</summary>
    private const string ProjectKey = "MainframeProject";

    private const int MaxErrors = 20;

    /// <summary>The project that an assembly names; null for one that is not a game's, or that was built elsewhere.</summary>
    public static string? ProjectOf(Assembly assembly) =>
        assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(static data => data.Key == ProjectKey)?.Value is { } path && File.Exists(path) ? path : null;

    /// <summary>Compiles the projects of the assemblies.</summary>
    /// <returns>The file of each new assembly by its name, or the compiler's errors.</returns>
    public static (Dictionary<string, string> Files, string? Error) Run(IReadOnlyList<GameCode> code)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in InOrder(code))
        {
            // Compiled into obj and read from there. One that others refer to has to be built, for them to see it: the game does not run from the output folder of a library.
            var isReferred = code.Any(other => other != part && RefersTo(other, part));
            var (exitCode, output, errors) = Start(
                "build", part.Project, "-c", part.Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "Debug", $"-t:{(isReferred ? "Build" : "Compile")}",
                "-p:BuildProjectReferences=false", "--no-restore", "-m:1", "-nologo", "-getItem:IntermediateAssembly");
            if (exitCode != 0)
                return (files, Errors(errors + output));
            files[part.Name] = AssemblyIn(output, part.Project);
        }

        return (files, null);
    }

    private static bool RefersTo(GameCode code, GameCode other) => Array.Exists(code.Assembly.GetReferencedAssemblies(), name => name.Name == other.Name);

    // Each after those it refers to.
    private static List<GameCode> InOrder(IReadOnlyList<GameCode> code)
    {
        var ordered = new List<GameCode>();
        foreach (var part in code)
            Add(part);
        return ordered;

        void Add(GameCode part)
        {
            if (ordered.Contains(part))
                return;
            foreach (var other in code.Where(other => other != part && RefersTo(part, other)))
                Add(other);
            ordered.Add(part);
        }
    }

    private static string AssemblyIn(string output, string project)
    {
        try
        {
            using var json = JsonDocument.Parse(output);
            return json.RootElement.GetProperty("Items").GetProperty("IntermediateAssembly")[0].GetProperty("FullPath").GetString()!;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or IndexOutOfRangeException)
        {
            throw new InvalidDataException($"The build of {Path.GetFileName(project)} did not say where its assembly is: {output}");
        }
    }

    private static string Errors(string output)
    {
        string[] lines = [.. output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct()];
        var errors = Array.FindAll(lines, static line => line.Contains(": error ", StringComparison.Ordinal));
        return string.Join('\n', (errors.Length > 0 ? errors : lines).Take(MaxErrors).Select(static line => line.LastIndexOf(" [", StringComparison.Ordinal) is > 0 and var project ? line[..project] : line));
    }

    private static (int ExitCode, string Output, string Errors) Start(params string[] arguments)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        // What dotnet run or dotnet watch gave the game is not for the build.
        foreach (string name in Environment.GetEnvironmentVariables().Keys.Cast<string>().Where(static name => name.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("DOTNET_WATCH", StringComparison.Ordinal) || name.StartsWith("DOTNET_HOTRELOAD", StringComparison.Ordinal)
            || name is "DOTNET_STARTUP_HOOKS" or "DOTNET_MODIFIABLE_ASSEMBLIES").ToArray())
            start.Environment.Remove(name);
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en"; // ": error " is looked for
        using var process = Process.Start(start)!;
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, errors.GetAwaiter().GetResult());
    }
}
