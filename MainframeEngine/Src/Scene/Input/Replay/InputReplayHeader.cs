using System.Text.Json;

namespace MainframeEngine;

/// <summary>
/// The first line of an <c>.mfinput</c> file (<see cref="FileExtensions.InputReplay"/>): what the recording was made on
/// and what a replay must set to repeat it. The file is JSON Lines: this header, then one event per line, keyed by the
/// fixed tick (physics step) since the start scene entered. See docs/input/input-replay.md.
/// </summary>
internal sealed record InputReplayHeader
{
    /// <summary>The format this engine writes. A file with a higher format is refused.</summary>
    public const int CurrentFormat = 1;

    public int Format { get; init; } = CurrentFormat;

    /// <summary>The project's name.</summary>
    public string Project { get; init; } = "";

    /// <summary>The scene that was playing (path or UID); a replay starts it unless <c>--scene</c> names another.</summary>
    public string Scene { get; init; } = "";

    /// <summary>The <c>--fixed-fps</c> a replay runs at unless the command line gives one.</summary>
    public int FixedFps { get; init; } = 60;

    /// <summary>The <see cref="GameRandom.Seed"/> of the run.</summary>
    public int Seed { get; init; }

    /// <summary>The engine version that recorded the file.</summary>
    public string Engine { get; init; } = "";

    /// <summary>The engine commit that recorded the file, when the build knew it.</summary>
    public string? Commit { get; init; }

    internal void Write(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteNumber("format", Format);
        writer.WriteString("project", Project);
        writer.WriteString("scene", Scene);
        writer.WriteNumber("fixedFps", FixedFps);
        writer.WriteNumber("seed", Seed);
        writer.WriteString("engine", Engine);
        if (Commit is not null)
            writer.WriteString("commit", Commit);
        writer.WriteEndObject();
    }

    /// <summary>Reads a header line; throws <see cref="InvalidDataException"/> when it is not one this engine can replay.</summary>
    internal static InputReplayHeader Parse(JsonElement line)
    {
        if (line.ValueKind != JsonValueKind.Object || !line.TryGetProperty("format", out var format) || !format.TryGetInt32(out var version))
            throw new InvalidDataException("The first line is not an .mfinput header (no \"format\").");
        if (version < 1 || version > CurrentFormat)
            throw new InvalidDataException($"The file is .mfinput format {version}; this engine reads up to format {CurrentFormat}.");
        return new InputReplayHeader
        {
            Format = version,
            Project = Text(line, "project") ?? "",
            Scene = Text(line, "scene") ?? "",
            FixedFps = line.TryGetProperty("fixedFps", out var fps) && fps.TryGetInt32(out var f) && f is >= 1 and <= 1000 ? f : 60,
            Seed = line.TryGetProperty("seed", out var seed) && seed.TryGetInt32(out var s) ? s : 0,
            Engine = Text(line, "engine") ?? "",
            Commit = Text(line, "commit"),
        };

        static string? Text(JsonElement e, string name) =>
            e.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    /// <summary>Reads only the header of the file at <paramref name="path"/>.</summary>
    internal static InputReplayHeader ReadFile(string path)
    {
        using var reader = new StreamReader(path); // disk-io: a file the developer names on the command line, never packed content
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            try
            {
                using var document = JsonDocument.Parse(line);
                return Parse(document.RootElement);
            }
            catch (JsonException e)
            {
                throw new InvalidDataException($"The first line is not JSON: {e.Message}", e);
            }
        }

        throw new InvalidDataException("The file is empty.");
    }
}
