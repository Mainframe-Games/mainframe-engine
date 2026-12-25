using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace MainframeEngine.Studio;

/// <summary>An edit that cannot be made: which one, and why.</summary>
public sealed class SongEditException : Exception
{
    public SongEditException()
    {
    }

    public SongEditException(string message)
        : base(message)
    {
    }

    public SongEditException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// One edit's JSON object, read by name: every reader method marks its property as known, so <see cref="Done"/> can refuse the ones the edit does
/// not have (a misspelled property must not be silently ignored).
/// </summary>
internal sealed class SongEditReader
{
    private readonly JsonElement _element;
    private readonly Song _song;
    private readonly HashSet<string> _known = new(StringComparer.Ordinal);

    public SongEditReader(JsonElement element, Song song)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new SongEditException("an edit is an object with an \"op\"");
        (_element, _song) = (element, song);
    }

    /// <summary>The property's value; false when it is not there. A JSON null counts as there.</summary>
    public bool Try(string name, out JsonElement value)
    {
        _known.Add(name);
        return _element.TryGetProperty(name, out value);
    }

    public bool Has(string name) => Try(name, out _);

    public string String(string name) => OptionalString(name) ?? throw Missing(name);

    /// <summary>The string, or null when it is left out or null.</summary>
    public string? OptionalString(string name)
    {
        if (!Try(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : throw Wrong(name, "a text");
    }

    public float? Float(string name)
    {
        if (!Try(name, out var value))
            return null;
        return value.ValueKind == JsonValueKind.Number && value.TryGetSingle(out var number) && float.IsFinite(number) ? number : throw Wrong(name, "a number");
    }

    public double? Double(string name)
    {
        if (!Try(name, out var value))
            return null;
        return value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) && double.IsFinite(number) ? number : throw Wrong(name, "a number");
    }

    public int? Int(string name)
    {
        if (!Try(name, out var value))
            return null;
        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) ? number : throw Wrong(name, "a whole number");
    }

    public bool? Bool(string name)
    {
        if (!Try(name, out var value))
            return null;
        return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : throw Wrong(name, "true or false");
    }

    public long? Position(string name) => Try(name, out var value) ? Position(value, _song, name) : null;

    public long? Length(string name) => Try(name, out var value) ? Length(value, _song, name) : null;

    public static long Position(JsonElement value, Song song, string name)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var tick) && tick >= 0)
            return tick;
        return value.ValueKind == JsonValueKind.String && SongTime.TryParsePosition(value.GetString(), song, out tick)
            ? tick
            : throw Wrong(name, "a position: ticks from 0, or \"bar:beat\" from \"1:1\"");
    }

    public static long Length(JsonElement value, Song song, string name)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var ticks))
            return ticks;
        return value.ValueKind == JsonValueKind.String && SongTime.TryParseLength(value.GetString(), song, out ticks)
            ? ticks
            : throw Wrong(name, "a length: ticks, \"2 bars\", \"1.5 beats\" or a note value such as \"1/8\"");
    }

    public static int Pitch(JsonElement value, string name)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var pitch) && pitch is >= SongDocument.MinPitch and <= SongDocument.MaxPitch)
            return pitch;
        return value.ValueKind == JsonValueKind.String && SongTime.TryParsePitch(value.GetString(), out pitch)
            ? pitch
            : throw Wrong(name, "a pitch: \"C#4\" or 0 to 127");
    }

    /// <summary>A value of an enum by the name songs store it under.</summary>
    public T? Enum<T>(string name, JsonTypeInfo<T> type)
        where T : struct, System.Enum
    {
        if (OptionalString(name) is not { } text)
            return null;
        foreach (var value in System.Enum.GetValues<T>())
        {
            if (string.Equals(NameOf(value, type), text, StringComparison.OrdinalIgnoreCase))
                return value;
        }

        throw Wrong(name, "one of " + string.Join(", ", System.Enum.GetValues<T>().Select(v => NameOf(v, type))));
    }

    public static string NameOf<T>(T value, JsonTypeInfo<T> type) => JsonSerializer.SerializeToElement(value, type).GetString() ?? "";

    /// <summary>A whole object as songs store it.</summary>
    public T? Object<T>(string name, JsonTypeInfo<T> type)
        where T : class
    {
        if (!Try(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return null;
        try
        {
            return value.Deserialize(type);
        }
        catch (JsonException e)
        {
            throw new SongEditException($"\"{name}\" cannot be read: {e.Message}", e);
        }
    }

    /// <summary>Numbers by name (synth and effect parameters).</summary>
    public Dictionary<string, float>? Numbers(string name)
    {
        if (!Try(name, out var value))
            return null;
        if (value.ValueKind != JsonValueKind.Object)
            throw Wrong(name, "an object of numbers");
        var result = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            result[property.Name] = property.Value.ValueKind == JsonValueKind.Number && property.Value.TryGetSingle(out var number)
                ? number
                : throw Wrong(name + "." + property.Name, "a number");
        }

        return result;
    }

    public List<MidiNote>? Notes(string name)
    {
        if (!Try(name, out var value))
            return null;
        if (value.ValueKind != JsonValueKind.Array)
            throw Wrong(name, "a list of notes");
        var notes = new List<MidiNote>(value.GetArrayLength());
        foreach (var item in value.EnumerateArray())
        {
            try
            {
                notes.Add(Note(item));
            }
            catch (SongEditException e)
            {
                throw new SongEditException($"note {notes.Count}: {e.Message}", e);
            }
        }

        return notes;
    }

    // ["A2", start, length, velocity] as describe writes it, or an object with those names. The velocity can be left out.
    private MidiNote Note(JsonElement item)
    {
        JsonElement pitch, start, length, velocity = default;
        if (item.ValueKind == JsonValueKind.Array)
        {
            var count = item.GetArrayLength();
            if (count is not (3 or 4))
                throw new SongEditException("a note is [pitch, start, length, velocity]");
            (pitch, start, length) = (item[0], item[1], item[2]);
            if (count == 4)
                velocity = item[3];
        }
        else
        {
            var reader = new SongEditReader(item, _song);
            if (!reader.Try("pitch", out pitch) || !reader.Try("start", out start) || !reader.Try("length", out length))
                throw new SongEditException("a note needs a pitch, a start and a length");
            reader.Try("velocity", out velocity);
            reader.Done();
        }

        var note = new MidiNote { Pitch = Pitch(pitch, "pitch"), Start = Position(start, _song, "start"), Length = Length(length, _song, "length") };
        if (note.Length <= 0)
            throw Wrong("length", "more than 0");
        if (velocity.ValueKind != JsonValueKind.Undefined)
        {
            note.Velocity = velocity.ValueKind == JsonValueKind.Number && velocity.TryGetInt32(out var v) && v is >= 1 and <= 127
                ? v
                : throw Wrong("velocity", "1 to 127");
        }

        return note;
    }

    /// <summary>Refuses properties no reader method asked for.</summary>
    public void Done()
    {
        foreach (var property in _element.EnumerateObject())
        {
            if (!_known.Contains(property.Name))
                throw new SongEditException($"there is no \"{property.Name}\" here; it knows {string.Join(", ", _known.Where(static k => k != "op").Order(StringComparer.Ordinal))}");
        }
    }

    public static SongEditException Missing(string name) => new($"\"{name}\" is missing");

    public static SongEditException Wrong(string name, string wanted) => new($"\"{name}\" must be {wanted}");
}
