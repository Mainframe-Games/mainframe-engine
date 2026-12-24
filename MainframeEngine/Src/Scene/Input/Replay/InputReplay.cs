using System.Globalization;
using System.Numerics;
using System.Text.Json;
using MainframeEngine.Ecs;
using Silk.NET.Input;

namespace MainframeEngine;

/// <summary>
/// An <c>.mfinput</c> file loaded for replay (<c>--replay-input</c>): <see cref="Advance"/> pushes every event due at a
/// tick through the tree, as <see cref="Input.ParseInputEvent"/> does, from reused event objects (no allocation per
/// frame). Besides what <see cref="InputRecorder"/> writes, a file may hold hand-written action lines:
/// <c>{"tick":30,"action":"jump","pressed":true}</c>, <c>{"tick":30,"action":"move_right","strength":1}</c> (a
/// strength of 0 releases) and <c>{"tick":30,"action":"jump","hold":4}</c> (pressed at 30, released at 34). <c>{"tick":30,"hash":"9f2c41a07be3d118"}</c>
/// is the <see cref="StateHash"/> of the recorded run before step 30. Lines of a kind this engine does not know are skipped.
/// </summary>
internal sealed class InputReplay
{
    private enum Kind : byte
    {
        Key,
        Text,
        MouseButton,
        MouseMotion,
        MouseWheel,
        GamepadButton,
        GamepadAxis,
        Action,
    }

    private struct Entry
    {
        public long Tick;
        public int Order; // the file's order within a tick
        public Kind Kind;
        public bool Pressed;
        public int Code; // the key, button, axis or character
        public int Extra; // the scancode or device
        public Vector2 A;
        public Vector2 B;
        public string? Action;
    }

    private readonly Entry[] _entries;
    private readonly InputEventKey _key = new();
    private readonly InputEventText _text = new();
    private readonly InputEventMouseButton _mouseButton = new();
    private readonly InputEventMouseMotion _mouseMotion = new();
    private readonly InputEventMouseWheel _mouseWheel = new();
    private readonly InputEventGamepadButton _gamepadButton = new();
    private readonly InputEventGamepadAxis _gamepadAxis = new();
    private readonly InputEventAction _action = new();
    private int _next;

    private InputReplay(InputReplayHeader header, Entry[] entries, Dictionary<long, ulong> hashes)
    {
        Header = header;
        _entries = entries;
        Hashes = hashes;
    }

    public InputReplayHeader Header { get; }

    /// <summary>Events in the file (a <c>hold</c> counts as two).</summary>
    public int Count => _entries.Length;

    /// <summary>The recorded state hashes, by the tick they were taken before.</summary>
    public IReadOnlyDictionary<long, ulong> Hashes { get; }

    /// <summary>The tick of the last event, -1 without events.</summary>
    public long LastTick => _entries.Length > 0 ? _entries[^1].Tick : -1;

    /// <summary>True once every event has been pushed.</summary>
    public bool IsFinished => _next >= _entries.Length;

    /// <summary>Loads the file at <paramref name="path"/>; throws <see cref="InvalidDataException"/> naming the bad line.</summary>
    public static InputReplay Load(string path)
    {
        using var reader = new StreamReader(path); // disk-io: a file the developer names on the command line, never packed content
        return Read(reader);
    }

    /// <summary>Loads a replay from <paramref name="text"/>, the content of an <c>.mfinput</c> file.</summary>
    public static InputReplay Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        using var reader = new StringReader(text);
        return Read(reader);
    }

    /// <summary>Events of the debug link: the lines of a file, whose ticks (0 when left out) count from <paramref name="from"/>.</summary>
    /// <exception cref="InvalidDataException">An event is not one of a file.</exception>
    internal static InputReplay OfEvents(JsonElement events, long from)
    {
        var entries = new List<Entry>();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var e in events.EnumerateArray())
        {
            var count = entries.Count;
            if (e.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException("An event is an object, as {\"action\": \"jump\", \"hold\": 6}.");
            ReadEvent(e, e.TryGetProperty("tick", out var tick) ? Tick(tick) : 0, entries, [], names);
            if (entries.Count == count)
                throw new InvalidDataException($"No input event: {e.GetRawText()}");
        }

        foreach (ref var entry in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(entries))
            entry.Tick += from;
        return new InputReplay(new InputReplayHeader(), Sorted(entries), []);
    }

    private static Entry[] Sorted(List<Entry> entries)
    {
        entries.Sort(static (a, b) => a.Tick != b.Tick ? a.Tick.CompareTo(b.Tick) : a.Order.CompareTo(b.Order));
        return [.. entries];
    }

    private static InputReplay Read(TextReader reader)
    {
        InputReplayHeader? header = null;
        var entries = new List<Entry>();
        var hashes = new Dictionary<long, ulong>();
        var names = new Dictionary<string, string>(StringComparer.Ordinal); // one string per action name
        var number = 0;
        while (reader.ReadLine() is { } line)
        {
            number++;
            if (string.IsNullOrWhiteSpace(line))
                continue;
            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                if (header is null)
                    header = InputReplayHeader.Parse(root);
                else
                    ReadEvent(root, root.TryGetProperty("tick", out var tick) ? Tick(tick) : -1, entries, hashes, names);
            }
            catch (Exception e) when (e is JsonException or InvalidDataException or InvalidOperationException or FormatException)
            {
                throw new InvalidDataException($"Line {number}: {e.Message}", e);
            }
        }

        if (header is null)
            throw new InvalidDataException("The file is empty.");
        return new InputReplay(header, Sorted(entries), hashes);
    }

    private static long Tick(JsonElement value) => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var tick) ? tick : -1;

    private static void ReadEvent(JsonElement line, long tick, List<Entry> entries, Dictionary<long, ulong> hashes, Dictionary<string, string> names)
    {
        if (tick < 0)
            throw new InvalidDataException("An event needs a \"tick\" of 0 or more.");
        var entry = new Entry { Tick = tick, Order = entries.Count };
        if (line.TryGetProperty("pressed", out var pressed))
            entry.Pressed = pressed.GetBoolean();
        if (line.TryGetProperty("device", out var device))
            entry.Extra = device.GetInt32();

        if (line.TryGetProperty("action", out var action))
        {
            var name = action.GetString() ?? "";
            if (!names.TryGetValue(name, out var shared))
                names[name] = shared = name;
            entry.Kind = Kind.Action;
            entry.Action = shared;
            var strength = line.TryGetProperty("strength", out var s) ? s.GetSingle() : 1f;
            entry.A = new Vector2(strength, 0);
            var hold = line.TryGetProperty("hold", out var h) ? h.GetInt64() : 0;
            if (hold > 0)
            {
                entry.Pressed = true;
                entries.Add(entry);
                entries.Add(entry with { Tick = tick + hold, Order = entries.Count, Pressed = false });
                return;
            }

            if (pressed.ValueKind == JsonValueKind.Undefined)
                entry.Pressed = strength > 0f;
        }
        else if (line.TryGetProperty("key", out var key))
        {
            entry.Kind = Kind.Key;
            entry.Code = Code<Key>(key);
            entry.Extra = line.TryGetProperty("scancode", out var scancode) ? scancode.GetInt32() : 0;
        }
        else if (line.TryGetProperty("text", out var text))
        {
            entry.Kind = Kind.Text;
            entry.Code = text.GetString() is { Length: 1 } character ? character[0] : throw new InvalidDataException("\"text\" must be one character.");
        }
        else if (line.TryGetProperty("mouseButton", out var mouseButton))
        {
            entry.Kind = Kind.MouseButton;
            entry.Code = Code<MouseButton>(mouseButton);
            entry.A = line.TryGetProperty("position", out var position) ? Pair(position) : default;
        }
        else if (line.TryGetProperty("mouseMotion", out var motion))
        {
            entry.Kind = Kind.MouseMotion;
            entry.A = Pair(motion);
            entry.B = line.TryGetProperty("relative", out var relative) ? Pair(relative) : default;
        }
        else if (line.TryGetProperty("mouseWheel", out var wheel))
        {
            entry.Kind = Kind.MouseWheel;
            entry.A = Pair(wheel);
        }
        else if (line.TryGetProperty("gamepadButton", out var padButton))
        {
            entry.Kind = Kind.GamepadButton;
            entry.Code = Code<ButtonName>(padButton);
        }
        else if (line.TryGetProperty("gamepadAxis", out var padAxis))
        {
            entry.Kind = Kind.GamepadAxis;
            entry.Code = Code<GamepadAxis>(padAxis);
            entry.A = line.TryGetProperty("value", out var value) ? Pair(value) : default;
        }
        else if (line.TryGetProperty("hash", out var hash))
        {
            hashes[tick] = ulong.TryParse(hash.GetString(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
                ? value
                : throw new InvalidDataException("\"hash\" must be up to 16 hexadecimal digits.");
            return;
        }
        else
        {
            return; // a kind from a later engine: not input
        }

        entries.Add(entry);
    }

    private static int Code<T>(JsonElement value)
        where T : struct, Enum
    {
        if (value.ValueKind == JsonValueKind.Number)
            return value.GetInt32();
        var name = value.GetString();
        return Enum.TryParse<T>(name, out var parsed)
            ? Convert.ToInt32(parsed, System.Globalization.CultureInfo.InvariantCulture)
            : throw new InvalidDataException($"'{name}' is not a {typeof(T).Name}.");
    }

    private static Vector2 Pair(JsonElement value) =>
        value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 2
            ? new Vector2(value[0].GetSingle(), value[1].GetSingle())
            : throw new InvalidDataException("A position needs two numbers: [x, y].");

    /// <summary>Starts over from the first event.</summary>
    public void Rewind() => _next = 0;

    /// <summary>Pushes every event not yet pushed whose tick is at most <paramref name="tick"/>, in file order.</summary>
    /// <param name="tree">Where to.</param>
    /// <param name="tick">The step about to run.</param>
    /// <param name="recorder">Also writes them to a new recording.</param>
    public void Advance(SceneTree tree, long tick, InputRecorder? recorder = null)
    {
        ArgumentNullException.ThrowIfNull(tree);
        while (_next < _entries.Length && _entries[_next].Tick <= tick)
        {
            ref readonly var e = ref _entries[_next++];
            var inputEvent = Fill(in e);
            if (recorder is not null)
            {
                recorder.Tick = tick;
                recorder.Record(inputEvent);
            }

            tree.PushInput(inputEvent);
        }
    }

    private InputEvent Fill(in Entry e)
    {
        switch (e.Kind)
        {
            case Kind.Key:
                _key.Key = (Key)e.Code;
                _key.Scancode = e.Extra;
                _key.Pressed = e.Pressed;
                return _key;
            case Kind.Text:
                _text.Character = (char)e.Code;
                return _text;
            case Kind.MouseButton:
                _mouseButton.Button = (MouseButton)e.Code;
                _mouseButton.Pressed = e.Pressed;
                _mouseButton.Position = e.A;
                return _mouseButton;
            case Kind.MouseMotion:
                _mouseMotion.Position = e.A;
                _mouseMotion.Relative = e.B;
                return _mouseMotion;
            case Kind.MouseWheel:
                _mouseWheel.Delta = e.A;
                return _mouseWheel;
            case Kind.GamepadButton:
                _gamepadButton.Device = e.Extra;
                _gamepadButton.Button = (ButtonName)e.Code;
                _gamepadButton.Pressed = e.Pressed;
                return _gamepadButton;
            case Kind.GamepadAxis:
                _gamepadAxis.Device = e.Extra;
                _gamepadAxis.Axis = (GamepadAxis)e.Code;
                _gamepadAxis.Value = e.A;
                return _gamepadAxis;
            default:
                _action.Action = e.Action ?? "";
                _action.Pressed = e.Pressed;
                _action.Strength = e.A.X;
                return _action;
        }
    }
}
