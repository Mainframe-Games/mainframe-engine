using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MainframeEngine.Serialization;

namespace MainframeEngine.Cli.Upgrade;

/// <summary>One file <c>mfe upgrade</c> renames or rewrites.</summary>
internal sealed class FileChange
{
    /// <summary>The project-relative path, after any rename.</summary>
    public required string Path { get; init; }

    /// <summary>The legacy name the file had (ADR 0249), or null.</summary>
    public string? RenamedFrom { get; init; }

    /// <summary>The <see cref="FileFormat.Name"/> when the file's format was old.</summary>
    public string? Kind { get; set; }

    public int From { get; set; }

    public int To { get; set; }

    /// <summary>The per-type upgrades inside a scene or resource file.</summary>
    public List<TypeUpgrade> Types { get; } = [];

    /// <summary>True when legacy file names inside the file were moved to the current ones.</summary>
    public bool PathsRewritten { get; set; }

    /// <summary>The new bytes; null when the file is only renamed.</summary>
    public byte[]? Content { get; set; }
}

/// <summary>What <c>mfe upgrade</c> would do to a project; <see cref="ProjectUpgrade.Apply"/> does it.</summary>
internal sealed class UpgradePlan
{
    public List<FileChange> Files { get; } = [];

    /// <summary>Legacy-named files left alone because their new name is already taken.</summary>
    public List<string> Skipped { get; } = [];

    /// <summary>Entries the tool could not upgrade (a type without a migration); the file's other changes still apply.</summary>
    public List<string> Warnings { get; } = [];

    /// <summary>Files that stop the upgrade: written by a newer engine, or not valid.</summary>
    public List<string> Errors { get; } = [];

    public bool UpToDate => Files.Count == 0 && Errors.Count == 0;
}

/// <summary>
/// <c>mfe upgrade</c> on a 1.x project (issue #425): legacy file names (ADR 0249), then every <see cref="FileFormats"/>
/// kind a tool upgrades (<c>project.mfproj</c>, scenes, resources, sidecars) and the per-type versions inside scenes and
/// resources. <see cref="Plan"/> reads only; a plan with <see cref="UpgradePlan.Errors"/> is never applied, so a file a
/// newer engine wrote stops the whole run before anything is written. Running it again on its own output plans nothing.
/// </summary>
internal static class ProjectUpgrade
{
    public const string ReportFileName = "upgrade-report.json";

    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase) { "bin", "obj", "artifacts", "node_modules" };

    public static UpgradePlan Plan(string root)
    {
        var plan = new UpgradePlan();
        var assets = System.IO.Path.Combine(root, ContentPaths.FolderName) + System.IO.Path.DirectorySeparatorChar;
        foreach (var file in Walk(root).Order(StringComparer.Ordinal))
        {
            var name = System.IO.Path.GetFileName(file);
            var relative = Relative(root, file);
            if (relative is ReportFileName or NodeUpgrade.MapFileName)
                continue;

            var target = file;
            if (file.StartsWith(assets, StringComparison.Ordinal) && LegacyFileNames.UpgradedName(name) is { } upgradedName)
            {
                target = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(file)!, upgradedName);
                if (File.Exists(target))
                {
                    plan.Skipped.Add(relative);
                    continue;
                }
            }

            var renamed = !ReferenceEquals(target, file);
            var format = FormatOf(root, target);
            var isText = LegacyFileNames.IsTextFile(target);
            if (!renamed && format is null && !isText)
                continue;

            var change = new FileChange { Path = Relative(root, target), RenamedFrom = renamed ? relative : null };
            if (format is not null || isText)
                ReadChange(file, relative, format, isText, change, plan);
            if (renamed || change.Content is not null)
                plan.Files.Add(change);
        }

        return plan;
    }

    /// <summary>Renames and rewrites the plan's files, then writes <see cref="ReportFileName"/>.</summary>
    public static void Apply(string root, UpgradePlan plan, IReadOnlyList<CodeDiagnostic>? code = null)
    {
        Rewrite(root, plan);
        File.WriteAllBytes(System.IO.Path.Combine(root, ReportFileName), Report(plan, code, applied: true));
    }

    /// <summary>Renames and rewrites the plan's files.</summary>
    public static void Rewrite(string root, UpgradePlan plan)
    {
        if (plan.Errors.Count > 0)
            throw new InvalidOperationException("A plan with errors is not applied.");
        foreach (var change in plan.Files)
        {
            var path = System.IO.Path.Combine(root, change.Path);
            if (change.RenamedFrom is { } old)
                File.Move(System.IO.Path.Combine(root, old), path);
            if (change.Content is { } content)
                File.WriteAllBytes(path, content);
        }
    }

    /// <summary>
    /// The paths <c>git status</c> reports under <paramref name="root"/> (the report file aside); empty when the tree is
    /// clean, null when <paramref name="root"/> is not in a git repository, or when git is not installed.
    /// </summary>
    public static IReadOnlyList<string>? UncommittedChanges(string root)
    {
        try
        {
            var start = new ProcessStartInfo("git") { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in (string[])["status", "--porcelain", "--", "."])
                start.ArgumentList.Add(argument);
            using var git = Process.Start(start)!;
            var output = git.StandardOutput.ReadToEnd();
            git.WaitForExit();
            if (git.ExitCode != 0)
                return null;
            return [.. output.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(static line => line.Length > 3 ? line[3..].Trim('"') : line)
                .Where(static path => System.IO.Path.GetFileName(path) != ReportFileName)];
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>The plan as one JSON document (<c>--json</c>, and the report file).</summary>
    public static byte[] Report(UpgradePlan plan, IReadOnlyList<CodeDiagnostic>? code, bool applied, NodeUpgrade? nodes = null)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, SceneFormat.WriteOptions))
        {
            w.WriteStartObject();
            w.WriteString("engine", EngineInfo.Version);
            w.WriteBoolean("applied", applied);
            w.WriteBoolean("upToDate", plan.UpToDate && nodes is not { IsEmpty: false });
            w.WriteStartArray("files");
            foreach (var change in plan.Files)
            {
                w.WriteStartObject();
                w.WriteString("path", change.Path);
                if (change.RenamedFrom is not null)
                    w.WriteString("renamedFrom", change.RenamedFrom);
                if (change.Kind is not null)
                {
                    w.WriteString("kind", change.Kind);
                    w.WriteNumber("from", change.From);
                    w.WriteNumber("to", change.To);
                }

                if (change.Types.Count > 0)
                {
                    w.WriteStartArray("types");
                    foreach (var type in change.Types)
                    {
                        w.WriteStartObject();
                        w.WriteString("type", type.Type);
                        w.WriteNumber("from", type.From);
                        w.WriteNumber("to", type.To);
                        w.WriteEndObject();
                    }

                    w.WriteEndArray();
                }

                if (change.PathsRewritten)
                    w.WriteBoolean("pathsRewritten", true);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            WriteStrings(w, "skipped", plan.Skipped);
            WriteStrings(w, "warnings", plan.Warnings);
            WriteStrings(w, "errors", plan.Errors);
            if (code is not null)
            {
                w.WriteStartArray("code");
                foreach (var diagnostic in code)
                {
                    w.WriteStartObject();
                    w.WriteString("id", diagnostic.Id);
                    w.WriteString("file", diagnostic.File);
                    w.WriteNumber("line", diagnostic.Line);
                    w.WriteString("message", diagnostic.Message);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
            }

            nodes?.Write(w);
            w.WriteEndObject();
        }

        stream.WriteByte((byte)'\n');
        return stream.ToArray();
    }

    internal static void WriteStrings(Utf8JsonWriter w, string name, IEnumerable<string> values)
    {
        w.WriteStartArray(name);
        foreach (var value in values)
            w.WriteStringValue(value);
        w.WriteEndArray();
    }

    private static void ReadChange(string file, string relative, FileFormat? format, bool isText, FileChange change, UpgradePlan plan)
    {
        var bytes = File.ReadAllBytes(file);
        var hasBom = bytes is [0xEF, 0xBB, 0xBF, ..];
        var text = Encoding.UTF8.GetString(bytes.AsSpan(hasBom ? 3 : 0));
        if (isText)
        {
            var rewritten = LegacyFileNames.Rewrite(text, code: file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase));
            change.PathsRewritten = !string.Equals(rewritten, text, StringComparison.Ordinal);
            text = rewritten;
        }

        if (format is not null)
        {
            try
            {
                var root = JsonNode.Parse(text, documentOptions: SceneFormat.ReadOptions) as JsonObject
                           ?? throw new InvalidDataException($"'{relative}' is not a JSON object.");
                var from = FileFormats.ReadVersion(format, root, relative);
                var upgraded = FileFormats.Upgrade(format, root, relative);
                if (upgraded)
                {
                    change.Kind = format.Name;
                    change.From = from;
                    change.To = format.Current;
                }

                if (format.HasTypeVersions)
                {
                    var log = new List<TypeUpgrade>();
                    upgraded |= FileFormats.UpgradeTypes(root, static name => TypeRegistry.Get(name) ?? MainframeEngine.Upgrade.NodeTypes.Get(name), log);
                    foreach (var type in log)
                    {
                        if (type.Problem is null)
                            change.Types.Add(type);
                        else
                            plan.Warnings.Add($"{relative}: {type.Problem}; left as it is");
                    }
                }

                if (upgraded)
                {
                    change.Content = FileFormats.Write(format, root);
                    return;
                }
            }
            catch (Exception e) when (e is InvalidDataException or JsonException or ArgumentException or InvalidOperationException or FormatException)
            {
                plan.Errors.Add(e is InvalidDataException ? e.Message : $"'{relative}' is not valid: {e.Message}");
                return;
            }
        }

        // Only the paths changed: the file keeps its own layout (and its byte-order mark).
        if (change.PathsRewritten)
            change.Content = [.. hasBom ? Encoding.UTF8.GetPreamble() : [], .. Encoding.UTF8.GetBytes(text)];
    }

    // project.mfproj only at the root; the player's own kinds are never rewritten.
    private static FileFormat? FormatOf(string root, string file)
    {
        var format = FileFormats.ForPath(file);
        if (format is null || !format.ToolUpgrades)
            return null;
        return format == FileFormats.Project && System.IO.Path.GetDirectoryName(file) != root ? null : format;
    }

    /// <summary>The project's files, without build output and hidden folders.</summary>
    internal static IEnumerable<string> Walk(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var sub in Directory.EnumerateDirectories(directory))
            {
                var name = System.IO.Path.GetFileName(sub);
                if (!name.StartsWith('.') && !SkippedFolders.Contains(name))
                    pending.Push(sub);
            }

            foreach (var file in Directory.EnumerateFiles(directory))
                yield return file;
        }
    }

    private static string Relative(string root, string file) => System.IO.Path.GetRelativePath(root, file).Replace('\\', '/');
}
