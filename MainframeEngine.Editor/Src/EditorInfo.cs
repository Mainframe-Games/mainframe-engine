using System.Reflection;

namespace MainframeEngine.Editor;

/// <summary>Facts about the running editor build (the engine core's are <see cref="EngineInfo"/>).</summary>
public static class EditorInfo
{
    /// <summary>
    /// The editor's own version (SemVer, without build metadata), which the window title, About, the updater and crash
    /// reports show: the release's <c>-p:MainframeEditorVersion</c> (or <c>-p:Version</c>), <c>0.0.0-dev</c> in local
    /// and CI builds. It may differ from <see cref="EngineInfo.Version"/>, the engine the editor was built against, which
    /// New Project and the example downloads use (ADR 0289).
    /// </summary>
    public static string Version { get; } = ReadVersion();

    private static string ReadVersion()
    {
        var assembly = typeof(EditorInfo).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                            ?? assembly.GetName().Version?.ToString(3) ?? "0.0.0-dev";
        var plus = informational.IndexOf('+', StringComparison.Ordinal);
        return plus >= 0 ? informational[..plus] : informational;
    }
}
