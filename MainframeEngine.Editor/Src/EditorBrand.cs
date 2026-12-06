namespace MainframeEngine.Editor;

/// <summary>Brand assets and version text of the editor (logo "C3 Circuit", docs/images/brand).</summary>
public static class EditorBrand
{
    /// <summary>
    /// The window icon for this platform (engine content <c>Assets/Brand/</c>): macOS shows it in the Dock, so it uses the
    /// padded Apple icon-grid variant at Dock resolution; Windows and Linux show it in title bars and task bars (small,
    /// full-bleed: the simplified small logo reads better there).
    /// </summary>
    public static string WindowIconPath => OperatingSystem.IsMacOS() ? "Assets/Brand/logo-macos-512.png" : "Assets/Brand/logo-48.png";

    /// <summary>
    /// The editor's application id: the macOS bundle id and, on Linux, the window class (<see cref="EngineOptions.AppId"/>)
    /// that the release's <c>com.mainframegames.editor.desktop</c> entry matches (build/linux/install-editor.sh).
    /// </summary>
    public const string AppId = "com.mainframegames.editor";

    /// <summary>The splash logo (RmlUi renders PNGs, not SVG).</summary>
    public const string SplashLogoPath = "/Assets/Brand/logo-512.png";

    /// <summary>"v1.2.3": the editor's own version (<see cref="EditorInfo.Version"/>). "v0.0.0-dev" for local builds.</summary>
    public static string Version => "v" + EditorInfo.Version;

    /// <summary>"Mainframe Editor v1.2.3": the window title's suffix and the About box heading.</summary>
    public static string NameWithVersion => "Mainframe Editor " + Version;

    /// <summary>The engine and editor's source repository (the About box links to it).</summary>
    public static readonly Uri RepositoryUrl = new("https://github.com/Mainframe-Games/mainframe-engine");

    /// <summary>The editor's releases page (ADR 0289: the editor's own repository), where the updater's downloads come from.</summary>
    public static readonly Uri ReleasesUrl = new("https://github.com/Mainframe-Games/mainframe-editor/releases");

    /// <summary>The documentation, under /docs/ of the engine's website (docs/design/docs-site.md); Help › Documentation (F1) opens it.</summary>
    public static readonly Uri DocsUrl = new("https://engine.mainframe.games/docs/");
}
