namespace MainframeEngine;

/// <summary>
/// The file extensions the engine, editor and video library define. All of them start with <see cref="Prefix"/>
/// (ADR 0249), and <c>FileExtensionRuleTests</c> fails on a new one that does not. Projects made before ADR 0249 have
/// other names (<c>.mscene</c>, <c>.mres</c>, <c>.meta</c>, …), which <c>mfe upgrade</c> replaces: 2.0 does not read them.
/// </summary>
public static class FileExtensions
{
    /// <summary>What every engine extension starts with.</summary>
    public const string Prefix = ".mf";

    /// <summary>A scene (<c>x.mfscene</c>, JSON with its own UID).</summary>
    public const string Scene = ".mfscene";

    /// <summary>A resource (<c>x.mfres</c>, JSON with its own UID).</summary>
    public const string Resource = ".mfres";

    /// <summary>An adaptive music manifest (<c>x.mfmusic</c>, ADR 0196).</summary>
    public const string Music = ".mfmusic";

    /// <summary>An editor song (<c>x.mfsong</c>).</summary>
    public const string Song = ".mfsong";

    /// <summary>A save slot (<c>slot.mfsave</c>, header + payload).</summary>
    public const string Save = ".mfsave";

    /// <summary>The sidecar of an imported asset (<c>x.png.mfmeta</c>: its UID and import settings).</summary>
    public const string Meta = ".mfmeta";

    /// <summary>A light-probe bake's coefficients (<c>x.mfprobes</c>, the data file of <c>x.mfres</c>).</summary>
    public const string LightProbes = ".mfprobes";

    /// <summary>A motion database's frames (<c>x.mfmotiondb</c>, the data file of <c>x.mfres</c>, G1g.4).</summary>
    public const string MotionDatabase = ".mfmotiondb";

    /// <summary>A surface shader's build lock (<c>x.slang.mfspvlock</c>: source hash and dependencies).</summary>
    public const string ShaderLock = ".mfspvlock";

    /// <summary>A surface shader's reflected layout (<c>x.slang.mflayout.json</c>).</summary>
    public const string ShaderLayout = ".mflayout.json";

    /// <summary>The project file (<c>project.mfproj</c>).</summary>
    public const string Project = ".mfproj";

    /// <summary>An export's content pack (<c>Assets.mfpak</c>).</summary>
    public const string Pack = ".mfpak";

    /// <summary>A video timeline (<c>x.mftimeline</c>, ADR 0241).</summary>
    public const string Timeline = ".mftimeline";

    /// <summary>A recording's capture sidecar (<c>video.mp4.mfcap.json</c>, ADR 0190).</summary>
    public const string CaptureSidecar = ".mfcap.json";

    /// <summary>A media file's cached transcript (<c>media.mp4.mftranscript.json</c>).</summary>
    public const string Transcript = ".mftranscript.json";

    /// <summary>A recorded input replay (<c>x.mfinput</c>, JSON Lines: a header, then one event per line by fixed tick).</summary>
    public const string InputReplay = ".mfinput";

    /// <summary>A scenario test of a game (<c>x.mfscenario.json</c>, docs/tools/scenario-tests.md).</summary>
    public const string Scenario = ".mfscenario.json";

    /// <summary>Changes from edit mode that no scene or resource file can hold (<c>x.mfedits.json</c>, docs/tools/edit-mode.md).</summary>
    public const string Edits = ".mfedits.json";

    /// <summary>Whether <paramref name="path"/> ends with the extension <paramref name="current"/>, in upper or lower case.</summary>
    public static bool Matches(string path, string current)
    {
        ArgumentNullException.ThrowIfNull(path);
        return path.EndsWith(current, StringComparison.OrdinalIgnoreCase);
    }
}
