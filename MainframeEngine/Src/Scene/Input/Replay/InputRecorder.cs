using System.Buffers;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Silk.NET.Input;

namespace MainframeEngine;

/// <summary>
/// Writes device input to an <c>.mfinput</c> file (<c>--record-input</c>): every key, mouse and gamepad event the
/// <see cref="InputRouter"/> sends, after the header, one JSON line each, keyed by the fixed tick it arrived before.
/// Actions that a device pressed are not written: the events drive them through the input map again on replay. The action lines of a replay that
/// is recorded again are. Recording an event or a hash allocates nothing.
/// </summary>
internal sealed class InputRecorder : IDisposable
{
    private static readonly JsonEncodedText s_tick = JsonEncodedText.Encode("tick");
    private static readonly JsonEncodedText s_key = JsonEncodedText.Encode("key");
    private static readonly JsonEncodedText s_scancode = JsonEncodedText.Encode("scancode");
    private static readonly JsonEncodedText s_pressed = JsonEncodedText.Encode("pressed");
    private static readonly JsonEncodedText s_text = JsonEncodedText.Encode("text");
    private static readonly JsonEncodedText s_mouseButton = JsonEncodedText.Encode("mouseButton");
    private static readonly JsonEncodedText s_position = JsonEncodedText.Encode("position");
    private static readonly JsonEncodedText s_mouseMotion = JsonEncodedText.Encode("mouseMotion");
    private static readonly JsonEncodedText s_relative = JsonEncodedText.Encode("relative");
    private static readonly JsonEncodedText s_mouseWheel = JsonEncodedText.Encode("mouseWheel");
    private static readonly JsonEncodedText s_gamepadButton = JsonEncodedText.Encode("gamepadButton");
    private static readonly JsonEncodedText s_gamepadAxis = JsonEncodedText.Encode("gamepadAxis");
    private static readonly JsonEncodedText s_device = JsonEncodedText.Encode("device");
    private static readonly JsonEncodedText s_value = JsonEncodedText.Encode("value");
    private static readonly JsonEncodedText s_action = JsonEncodedText.Encode("action");
    private static readonly JsonEncodedText s_strength = JsonEncodedText.Encode("strength");
    private static readonly JsonEncodedText s_hash = JsonEncodedText.Encode("hash");

    private readonly Stream _stream;
    private readonly ArrayBufferWriter<byte> _line = new(256);
    private readonly Utf8JsonWriter _writer;
    private bool _disposed;

    /// <param name="stream">Where the file goes; disposed with the recorder.</param>
    /// <param name="header">The first line.</param>
    public InputRecorder(Stream stream, InputReplayHeader header)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(header);
        _stream = stream;
        _writer = new Utf8JsonWriter(_line, new JsonWriterOptions { SkipValidation = true });
        header.Write(_writer);
        EndLine();
    }

    /// <summary>The tick the next events belong to; negative (the start) drops them.</summary>
    public long Tick { get; set; } = -1;

    /// <summary>Events written so far.</summary>
    public int Count { get; private set; }

    /// <summary>Writes <paramref name="inputEvent"/> at <see cref="Tick"/>. Event types a device never sends are ignored.</summary>
    public void Record(InputEvent inputEvent)
    {
        if (Tick < 0 || _disposed)
            return;
        var w = _writer;
        w.WriteStartObject();
        w.WriteNumber(s_tick, Tick);
        switch (inputEvent)
        {
            case InputEventKey key:
                Name(w, s_key, InputEnumNames<Key>.Of((int)key.Key), (int)key.Key);
                w.WriteNumber(s_scancode, key.Scancode);
                w.WriteBoolean(s_pressed, key.Pressed);
                break;
            case InputEventText text:
                Span<char> character = [text.Character];
                w.WriteString(s_text, character);
                break;
            case InputEventMouseButton button:
                Name(w, s_mouseButton, InputEnumNames<MouseButton>.Of((int)button.Button), (int)button.Button);
                w.WriteBoolean(s_pressed, button.Pressed);
                Pair(w, s_position, button.Position);
                break;
            case InputEventMouseMotion motion:
                Pair(w, s_mouseMotion, motion.Position);
                Pair(w, s_relative, motion.Relative);
                break;
            case InputEventMouseWheel wheel:
                Pair(w, s_mouseWheel, wheel.Delta);
                break;
            case InputEventGamepadButton pad:
                Name(w, s_gamepadButton, InputEnumNames<ButtonName>.Of((int)pad.Button), (int)pad.Button);
                w.WriteNumber(s_device, pad.Device);
                w.WriteBoolean(s_pressed, pad.Pressed);
                break;
            case InputEventGamepadAxis axis:
                Name(w, s_gamepadAxis, InputEnumNames<GamepadAxis>.Of((int)axis.Axis), (int)axis.Axis);
                w.WriteNumber(s_device, axis.Device);
                Pair(w, s_value, axis.Value);
                break;
            case InputEventAction action:
                w.WriteString(s_action, action.Action);
                w.WriteBoolean(s_pressed, action.Pressed);
                w.WriteNumber(s_strength, action.Strength);
                break;
            default:
                w.Reset(); // not a device event: drop the half-written line
                _line.ResetWrittenCount();
                return;
        }

        w.WriteEndObject();
        EndLine();
        Count++;
    }

    /// <summary>Writes the hash of the game's state before the step <paramref name="tick"/>, as 16 hexadecimal digits.</summary>
    public void RecordHash(long tick, ulong hash)
    {
        if (_disposed)
            return;
        Span<char> digits = stackalloc char[16];
        hash.TryFormat(digits, out _, "x16", CultureInfo.InvariantCulture);
        _writer.WriteStartObject();
        _writer.WriteNumber(s_tick, tick);
        _writer.WriteString(s_hash, digits);
        _writer.WriteEndObject();
        EndLine();
    }

    private static void Name(Utf8JsonWriter w, JsonEncodedText property, JsonEncodedText? name, int value)
    {
        if (name is { } known)
            w.WriteString(property, known);
        else
            w.WriteNumber(property, value); // a value the enum does not name
    }

    private static void Pair(Utf8JsonWriter w, JsonEncodedText property, Vector2 value)
    {
        w.WriteStartArray(property);
        w.WriteNumberValue(value.X); // the shortest text that reads back as the same float
        w.WriteNumberValue(value.Y);
        w.WriteEndArray();
    }

    private void EndLine()
    {
        _writer.Flush();
        _stream.Write(_line.WrittenSpan);
        _stream.WriteByte((byte)'\n');
        _line.ResetWrittenCount();
        _writer.Reset();
    }

    /// <summary>Pushes what was recorded so far to the file.</summary>
    public void Flush() => _stream.Flush();

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _writer.Dispose();
        _stream.Dispose();
    }
}

/// <summary>The names of an input enum's values as JSON text, built once, so recording writes them without allocating.</summary>
internal static class InputEnumNames<T>
    where T : struct, Enum
{
    private static readonly Dictionary<int, JsonEncodedText> s_names = Build();

    private static Dictionary<int, JsonEncodedText> Build()
    {
        var names = new Dictionary<int, JsonEncodedText>();
        foreach (var value in Enum.GetValues<T>())
        {
            // The first name of a value wins (Enum.GetName's choice), and it must read back as that value.
            var number = Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture);
            if (Enum.GetName(value) is { } name)
                names.TryAdd(number, JsonEncodedText.Encode(name));
        }

        return names;
    }

    public static JsonEncodedText? Of(int value) => s_names.TryGetValue(value, out var name) ? name : null;
}
