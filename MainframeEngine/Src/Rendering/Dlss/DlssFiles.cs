using System.Runtime.InteropServices;

namespace MainframeEngine;

/// <summary>
/// Where NVIDIA's DLSS library and the engine's shim over it are (docs/rendering/post-processing.md#dlss). Neither is in the
/// engine's package: <c>mfe add dlss</c> puts both on the developer's machine, and a game may carry them in a <c>dlss</c>
/// folder beside its executable.
/// </summary>
internal static class DlssFiles
{
    /// <summary>The release of NVIDIA's SDK that the engine is built and tested with.</summary>
    public const string Version = "310.9.16";

    public const string Shim = "libmfdlss.so";
    public const string Library = "libnvidia-ngx-dlss.so." + Version;

    /// <summary>The SHA-256 of NVIDIA's release library. The development one, which draws a watermark, has the same name.</summary>
    public const string LibrarySha256 = "30982c937afed85c96b8d313323de9a650a2eec6de1bb0f714b21750f4ce98f6";

    /// <summary>NVIDIA's licence, which goes wherever the library goes.</summary>
    public const string License = "NVIDIA-DLSS-LICENSE.txt";

    /// <summary>The folder beside a game's executable that they ship in.</summary>
    public const string GameFolder = "dlss";

    /// <summary>A folder with both files instead of the usual ones, or <c>off</c>.</summary>
    public const string Variable = "MAINFRAME_DLSS";

    /// <summary>The engine can run DLSS on Linux with an x64 processor so far.</summary>
    public static bool IsPlatformSupported => OperatingSystem.IsLinux() && RuntimeInformation.ProcessArchitecture == Architecture.X64;

    /// <summary>Where <c>mfe add dlss</c> puts them: the user's cache, for all games on this machine.</summary>
    public static string UserFolder => Path.Combine(PipelineCache.ResolveDirectory(null)!, "dlss", Version);

    /// <summary>The folder with both files, or null.</summary>
    public static string? Find() => IsPlatformSupported
        ? Find(Environment.GetEnvironmentVariable(Variable), AppContext.BaseDirectory, UserFolder)
        : null;

    internal static string? Find(string? overrideValue, string applicationFolder, string userFolder)
    {
        if (!string.IsNullOrEmpty(overrideValue))
            return !overrideValue.Equals("off", StringComparison.OrdinalIgnoreCase) && IsComplete(overrideValue) ? Path.GetFullPath(overrideValue) : null;
        var shipped = Path.Combine(applicationFolder, GameFolder);
        return IsComplete(shipped) ? shipped : IsComplete(userFolder) ? userFolder : null;
    }

    private static bool IsComplete(string folder) =>
        File.Exists(Path.Combine(folder, Shim)) && File.Exists(Path.Combine(folder, Library)); // disk-io: the system loads native libraries
}
