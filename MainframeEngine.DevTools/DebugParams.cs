using System.Text.Json;

namespace MainframeEngine.DevTools;

/// <summary>The parameters of a request, by name. One that the method does not have is an error, so that a typing mistake is not passed over.</summary>
internal sealed class DebugParams
{
    private readonly JsonElement _values;

    public DebugParams(DebugRequest request, string[] known)
    {
        Connection = request.Connection;
        _values = request.Params;
        if (_values.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return;
        if (_values.ValueKind != JsonValueKind.Object)
            throw DebugException.Params("\"params\" is an object.");
        foreach (var value in _values.EnumerateObject())
        {
            if (!Array.Exists(known, name => name.TrimEnd('?') == value.Name))
                throw DebugException.Params($"{request.Method} has no parameter '{value.Name}'. It has: {string.Join(", ", known)}.");
        }
    }

    public DebugConnection Connection { get; }

    public JsonElement Value(string name) =>
        TryGet(name, out var value) ? value : throw DebugException.Params($"The parameter '{name}' is missing.");

    public string Text(string name) => OptionalText(name) ?? throw DebugException.Params($"The parameter '{name}' is missing.");

    public string? OptionalText(string name) =>
        !TryGet(name, out var value) || value.ValueKind == JsonValueKind.Null ? null
        : value.ValueKind == JsonValueKind.String ? value.GetString()
        : value.GetRawText(); // an entity called 7

    public int Integer(string name, int without, int min, int max) =>
        !TryGet(name, out var value) ? without
        : value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number >= min && number <= max ? number
        : throw DebugException.Params($"'{name}' is a whole number from {min} to {max}.");

    public float Number(string name, float min, float max) =>
        Value(name) is { ValueKind: JsonValueKind.Number } value && value.TryGetSingle(out var number) && number >= min && number <= max ? number
        : throw DebugException.Params($"'{name}' is a number from {min} to {max}.");

    /// <summary>A list of texts, or one text with commas.</summary>
    public string[] Texts(string name)
    {
        var value = Value(name);
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()!.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
            JsonValueKind.Array when value.EnumerateArray().All(static e => e.ValueKind == JsonValueKind.String) => [.. value.EnumerateArray().Select(static e => e.GetString()!)],
            _ => throw DebugException.Params($"'{name}' is a list of texts."),
        };
    }

    public string[] OptionalTexts(string name) => TryGet(name, out _) ? Texts(name) : [];

    private bool TryGet(string name, out JsonElement value)
    {
        value = default;
        return _values.ValueKind == JsonValueKind.Object && _values.TryGetProperty(name, out value);
    }
}
