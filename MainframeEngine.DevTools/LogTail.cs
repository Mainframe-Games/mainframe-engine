using System.Text.Json;

namespace MainframeEngine.DevTools;

/// <summary>The last log entries of the run, numbered from 1.</summary>
internal sealed class LogTail : ILogSink, IDisposable
{
    private const int Kept = 1000;

    private readonly Lock _gate = new();
    private readonly LogEntry[] _entries = new LogEntry[Kept];
    private readonly (long Frame, long Tick)[] _times = new (long, long)[Kept];
    private long _count;

    public LogTail() => Log.AddSink(this);

    void ILogSink.Write(in LogEntry entry)
    {
        lock (_gate)
        {
            var at = (int)(_count++ % Kept);
            (_entries[at], _times[at]) = (entry, RunSession.Now);
        }
    }

    public DebugReply Read(DebugParams p)
    {
        var since = p.Integer("since", 0, 0, int.MaxValue);
        var limit = p.Integer("limit", 50, 1, Kept);
        var level = p.OptionalText("level") is not { } name ? Log.Level.Debug
            : Enum.TryParse<Log.Level>(name, ignoreCase: true, out var given) ? given
            : throw DebugException.Params("'level' is debug, info, warning, error or fatal.");
        return new(json => Write(json, since, level, limit));
    }

    private void Write(Utf8JsonWriter json, long since, Log.Level level, int limit)
    {
        lock (_gate)
        {
            var found = new List<long>();
            for (var number = _count; number > Math.Max(since, _count - Kept) && found.Count < limit; number--)
            {
                if (_entries[(number - 1) % Kept].Level >= level)
                    found.Add(number);
            }

            found.Reverse();
            json.WriteStartObject();
            json.WriteNumber("last", _count); // the "since" of the next request
            json.WriteStartArray("entries");
            foreach (var number in found)
            {
                ref readonly var entry = ref _entries[(number - 1) % Kept];
                var (frame, tick) = _times[(number - 1) % Kept];
                json.WriteStartObject();
                json.WriteNumber("number", number);
                json.WriteNumber("frame", frame);
                json.WriteNumber("tick", tick);
                json.WriteString("level", entry.Level.ToString());
                json.WriteString("text", entry.Message);
                json.WriteString("file", entry.CallerFile);
                json.WriteNumber("line", entry.CallerLine);
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }
    }

    public void Dispose() => Log.RemoveSink(this);
}
