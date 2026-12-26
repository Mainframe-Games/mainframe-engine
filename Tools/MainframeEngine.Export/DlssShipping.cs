using System.Security.Cryptography;

namespace MainframeEngine.Export;

/// <summary>
/// Puts NVIDIA's DLSS library, the engine's shim over it and NVIDIA's licence in a game (docs/export/game-export.md#dlss), from
/// the folder <c>mfe add dlss</c> made. The engine's package has none of them (ADR 0445).
/// </summary>
internal static class DlssShipping
{
    /// <summary>The only target the engine runs DLSS on so far.</summary>
    public const string Rid = "linux-x64";

    /// <summary>What a game that ships DLSS owes NVIDIA, for the export's log.</summary>
    public const string Duties =
        "The game ships NVIDIA DLSS: show NVIDIA's mark on its splash screen, in its about box and in its credits, and tell NVIDIA before a commercial release.";

    private static readonly string[] Files = [DlssFiles.Shim, DlssFiles.Library, DlssFiles.License];

    /// <summary>The folder the files come from: <c>MAINFRAME_DLSS</c> when it names one, else <c>mfe add dlss</c>'s.</summary>
    public static string SourceFolder(ExportEnvironment environment) =>
        environment.GetVariable(DlssFiles.Variable) is { Length: > 0 } folder && !folder.Equals("off", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFullPath(folder)
            : DlssFiles.UserFolder;

    /// <summary>Why the files cannot ship, or null.</summary>
    public static ExportIssue? Problem(ExportEnvironment environment)
    {
        var folder = SourceFolder(environment);
        var missing = Files.Where(f => !File.Exists(Path.Combine(folder, f))).ToArray();
        if (missing.Length > 0)
            return new ExportIssue(ExportIssueSeverity.Error, "dlss-missing", $"The preset ships DLSS, but {folder} has no {string.Join(", ", missing)}.",
                $"Run mfe add dlss once on this machine, or point {DlssFiles.Variable} at a folder with the files.");
        using var library = File.OpenRead(Path.Combine(folder, DlssFiles.Library));
        return Convert.ToHexStringLower(SHA256.HashData(library)) == environment.DlssLibrarySha256
            ? null
            : new ExportIssue(ExportIssueSeverity.Error, "dlss-library", $"{library.Name} is not NVIDIA's release library of DLSS {DlssFiles.Version}. The development one may not ship.",
                "Run mfe add dlss --force.");
    }

    /// <summary>Copies the files beside the game's executable, where <see cref="DlssFiles"/> looks first.</summary>
    public static void Copy(ExportEnvironment environment, string publishDirectory)
    {
        var target = Path.Combine(publishDirectory, DlssFiles.GameFolder);
        Directory.CreateDirectory(target);
        foreach (var file in Files)
            File.Copy(Path.Combine(SourceFolder(environment), file), Path.Combine(target, file), overwrite: true);
    }
}
