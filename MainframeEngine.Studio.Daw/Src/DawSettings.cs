using System.Text.Json;
using System.Text.Json.Serialization;

namespace MainframeEngine.Studio.Daw;

/// <summary>What the window remembers of this developer on this machine, in a file beside the games' user data: where its panels are, and the keyboards it listens to.</summary>
internal sealed record DawSettings
{
    public const string FileName = "studio.json";

    public const float MinPaneHeight = 120f;

    public const float MinBrowserWidth = 200f;

    // What the tracks keep.
    internal const float MinTracksHeight = 96f;
    private const float MinTracksWidth = 400f;

    /// <summary>The header of the bottom pane, as in song.rml.</summary>
    internal const float PaneHeaderHeight = 28f;

    /// <summary>Between two panels, as in song.rml.</summary>
    public const float SplitterSize = 5f;

    /// <summary>What is under the tracks.</summary>
    public SongBottomPanel Pane { get; init; } = SongBottomPanel.PianoRoll;

    public float PaneHeight { get; init; } = 300f;

    /// <summary>The column on the right is open.</summary>
    public bool ShowBrowser { get; init; }

    /// <summary>That column has the song's adaptive music in it, not the browser.</summary>
    public bool AdaptiveTab { get; init; }

    public float BrowserWidth { get; init; } = 260f;

    /// <summary>The ids of the browser's groups that are closed.</summary>
    public string[] BrowserCollapsed { get; init; } = [];

    /// <summary>The names of the MIDI keyboards that are listened to.</summary>
    public string[] MidiInputs { get; init; } = [];

    /// <summary>The bottom pane's height in a view of this height.</summary>
    public static float ClampPane(float height, float view) => Math.Clamp(Finite(height, 300f), MinPaneHeight, MathF.Max(MinPaneHeight, view - MinTracksHeight - PaneHeaderHeight - SplitterSize));

    /// <summary>The right column's width in a view of this width.</summary>
    public static float ClampBrowser(float width, float view) => Math.Clamp(Finite(width, 260f), MinBrowserWidth, MathF.Max(MinBrowserWidth, view - MinTracksWidth));

    private static float Finite(float value, float otherwise) => float.IsFinite(value) ? value : otherwise;

    /// <summary>Where they are kept for real.</summary>
    public static string DefaultPath => Path.Combine(UserDataPaths.BaseDirectory, "MainframeEngine", FileName);

    /// <summary>Reads them; the defaults when there are none or they cannot be read. They are only where panels are, so nothing is lost.</summary>
    public static DawSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path))
                return new DawSettings();
            var read = JsonSerializer.Deserialize(File.ReadAllBytes(path), DawSettingsJson.Default.DawSettings) ?? new DawSettings();
            return read with { Pane = Enum.IsDefined(read.Pane) ? read.Pane : SongBottomPanel.PianoRoll, BrowserCollapsed = read.BrowserCollapsed ?? [], MidiInputs = read.MidiInputs ?? [] };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Warning($"[Studio] The settings in '{path}' cannot be read, so the defaults are used: {e.Message}");
            return new DawSettings();
        }
    }

    public void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(this, DawSettingsJson.Default.DawSettings));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"[Studio] The settings could not be saved to '{path}': {e.Message}");
        }
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true)]
[JsonSerializable(typeof(DawSettings))]
internal sealed partial class DawSettingsJson : JsonSerializerContext;
