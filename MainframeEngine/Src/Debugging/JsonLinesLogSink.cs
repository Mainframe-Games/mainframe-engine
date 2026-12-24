using System.Buffers;
using System.Text.Json;

namespace MainframeEngine;

/// <summary>
/// Writes entries as JSON Lines for tools (<c>--log-json</c>, docs/tools/run-reports.md#the-json-log): one object per
/// entry with <c>t</c>, <c>frame</c>, <c>tick</c>, <c>level</c>, <c>source</c>, <c>category</c>, <c>text</c>, <c>file</c>
/// and <c>line</c>.
/// </summary>
/// <remarks>
/// <see cref="Write"/> puts the entry in a preallocated ring and allocates nothing; a background thread formats and
/// writes, at least every <see cref="FlushInterval"/> and right away after errors. When the ring is full the entry is dropped and
/// a <c>{"dropped":n}</c> line says how many.
/// </remarks>
public sealed class JsonLinesLogSink : ILogSink, IDisposable
{
    /// <summary>Longest time an entry waits in memory.</summary>
    public static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(250);

    // A bounded queue of many writers and one reader (Vyukov's): a slot's sequence says whose turn it is. No lock, because
    // .NET allocates at a lock's first contention.
    private struct Slot
    {
        public long Sequence;
        public LogEntry Entry;
        public long Frame;
        public long Tick;
    }

    private readonly Slot[] _slots;
    private readonly long _mask;
    private readonly Stream _stream;
    private readonly ArrayBufferWriter<byte> _buffer = new(4096);
    private readonly Utf8JsonWriter _json;
    private readonly AutoResetEvent _signal = new(false);
    private readonly Lock _ioGate = new(); // the writer thread and Flush drain under it
    private readonly Thread _thread;
    private long _tail; // next slot to write
    private long _head; // next slot to read (under _ioGate)
    private long _dropped;
    private long _droppedReported;
    private bool _errorReported;
    private volatile bool _disposed;

    /// <param name="stream">Where the lines go; disposed with the sink.</param>
    /// <param name="capacity">Most entries waiting for the writer thread (rounded up to a power of two).</param>
    public JsonLinesLogSink(Stream stream, int capacity = 8192)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentOutOfRangeException.ThrowIfLessThan(capacity, 2);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(capacity, 1 << 20);
        _stream = stream;
        _slots = new Slot[System.Numerics.BitOperations.RoundUpToPowerOf2((uint)capacity)];
        _mask = _slots.Length - 1;
        for (var i = 0; i < _slots.Length; i++)
            _slots[i].Sequence = i;
        // Log text is for people and tools, not for HTML: quotes and non-ASCII stay readable.
        _json = new Utf8JsonWriter(_buffer, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        _thread = new Thread(Run) { IsBackground = true, Name = "JsonLinesLogSink" };
        _thread.Start();
    }

    /// <summary>A sink writing to a new file at <paramref name="path"/> (an existing one is replaced), or to stdout for <c>-</c>.</summary>
    public static JsonLinesLogSink Open(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (path == "-")
            return new JsonLinesLogSink(Console.OpenStandardOutput());
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } directory)
            Directory.CreateDirectory(directory);
        return new JsonLinesLogSink(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read)); // disk-io: writes the log the developer named
    }

    /// <summary>Entries dropped because the ring was full.</summary>
    public long DroppedCount => Interlocked.Read(ref _dropped);

    /// <summary>Queues the entry with the run's frame and tick. Any thread; never blocks and never allocates.</summary>
    public void Write(in LogEntry entry)
    {
        if (_disposed)
            return;
        var position = Volatile.Read(ref _tail);
        while (true)
        {
            ref var slot = ref _slots[position & _mask];
            var ahead = Volatile.Read(ref slot.Sequence) - position;
            if (ahead < 0)
            {
                Interlocked.Increment(ref _dropped);
                return;
            }

            if (ahead > 0)
            {
                position = Volatile.Read(ref _tail);
                continue;
            }

            var seen = Interlocked.CompareExchange(ref _tail, position + 1, position);
            if (seen != position)
            {
                position = seen;
                continue;
            }

            slot.Entry = entry;
            (slot.Frame, slot.Tick) = RunSession.Now;
            Volatile.Write(ref slot.Sequence, position + 1);
            break;
        }

        if (entry.Level >= Log.Level.Error)
            Wake();
    }

    /// <summary>Writes everything queued so far, on the calling thread.</summary>
    public void Flush()
    {
        lock (_ioGate)
            Drain();
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Wake();
        _thread.Join(TimeSpan.FromSeconds(2));
        lock (_ioGate)
        {
            Drain();
            _json.Dispose();
            _stream.Dispose();
        }

        _signal.Dispose();
    }

    private void Wake()
    {
        try
        {
            _signal.Set();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void Run()
    {
        while (!_disposed)
        {
            _signal.WaitOne(FlushInterval);
            Flush();
        }
    }

    private void Drain()
    {
        try
        {
            var wrote = false;
            while (true)
            {
                ref var slot = ref _slots[_head & _mask];
                if (Volatile.Read(ref slot.Sequence) != _head + 1)
                    break;
                WriteLine(slot.Entry, slot.Frame, slot.Tick);
                slot.Entry = default;
                Volatile.Write(ref slot.Sequence, _head + _slots.Length);
                _head++;
                wrote = true;
            }

            if (DroppedCount is var dropped && dropped != _droppedReported)
            {
                _json.WriteStartObject();
                _json.WriteNumber("dropped", dropped - _droppedReported);
                EndLine();
                _droppedReported = dropped;
                wrote = true;
            }

            if (wrote)
                _stream.Flush();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException)
        {
            if (_errorReported)
                return;
            _errorReported = true;
            Console.Error.WriteLine($"[Log] The JSON log cannot be written: {e.Message}");
        }
    }

    private void WriteLine(in LogEntry entry, long frame, long tick)
    {
        _json.WriteStartObject();
        _json.WriteString("t", entry.Timestamp);
        _json.WriteNumber("frame", frame);
        _json.WriteNumber("tick", tick);
        _json.WriteString("level", entry.Level.ToString());
        _json.WriteString("source", entry.Source.ToString());
        _json.WriteString("category", entry.Category);
        _json.WriteString("text", entry.Message);
        _json.WriteString("file", entry.CallerFile);
        _json.WriteNumber("line", entry.CallerLine);
        EndLine();
    }

    private void EndLine()
    {
        _json.WriteEndObject();
        _json.Flush();
        _buffer.Write("\n"u8);
        var line = _buffer.WrittenSpan;
        try
        {
            _stream.Write(line);
        }
        finally
        {
            _buffer.Clear();
            _json.Reset();
        }
    }
}
