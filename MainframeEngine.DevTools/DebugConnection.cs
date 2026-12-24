using System.Buffers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MainframeEngine.DevTools;

/// <summary>A request of a client. <paramref name="Id"/> and <paramref name="Params"/> are undefined when it has none.</summary>
internal sealed record DebugRequest(DebugConnection Connection, JsonElement Id, string Method, JsonElement Params);

/// <summary>
/// A client: one JSON-RPC 2.0 message a line in both directions. Its first request must be <c>rpc.hello</c> with the token. A thread of its own reads;
/// answers are sent from the main thread, and one that nobody takes for two seconds closes the connection.
/// </summary>
internal sealed class DebugConnection : IDisposable
{
    public const string Hello = "rpc.hello";
    private const int MaxLine = 4 << 20;
    private const int SendTimeoutMilliseconds = 2000;

    private readonly Socket _socket;
    private readonly byte[] _token;
    private readonly Action<DebugRequest> _received;
    private readonly Action<Utf8JsonWriter> _writeHello;
    private readonly Lock _sending = new();
    private readonly ArrayBufferWriter<byte> _buffer = new(1024);
    private readonly Utf8JsonWriter _writer;
    private int _closed;

    public DebugConnection(Socket socket, string token, Action<Utf8JsonWriter> writeHello, Action<DebugRequest> received)
    {
        (_socket, _token, _writeHello, _received) = (socket, Encoding.UTF8.GetBytes(token), writeHello, received);
        _socket.NoDelay = true;
        _socket.SendTimeout = SendTimeoutMilliseconds;
        _writer = new Utf8JsonWriter(_buffer);
    }

    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    /// <summary>Reads until the client goes. Runs on its own thread.</summary>
    public void Read()
    {
        try
        {
            ReadLines();
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            // Gone.
        }
        finally
        {
            Dispose();
        }
    }

    private void ReadLines()
    {
        var buffer = new byte[4096];
        var (length, scanned, welcome) = (0, 0, false);
        while (!IsClosed)
        {
            if (length == buffer.Length)
            {
                if (length >= MaxLine)
                    return;
                Array.Resize(ref buffer, length * 2);
            }

            var read = _socket.Receive(buffer.AsSpan(length));
            if (read == 0)
                return;
            length += read;
            var start = 0;
            while (buffer.AsSpan(scanned, length - scanned).IndexOf((byte)'\n') is >= 0 and var end)
            {
                var line = buffer.AsMemory(start, scanned + end - start);
                start = scanned = scanned + end + 1;
                if (!line.Span.Trim(" \r\t"u8).IsEmpty && !Take(line, ref welcome))
                    return;
            }

            buffer.AsSpan(start, length - start).CopyTo(buffer);
            length -= start;
            scanned = length;
        }
    }

    // False ends the connection: before the hello anything wrong does, so another protocol (a web page's request) gets nowhere.
    private bool Take(ReadOnlyMemory<byte> line, ref bool welcome)
    {
        JsonElement id = default;
        try
        {
            var root = JsonElement.Parse(line.Span);
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("method", out var name) || name.ValueKind != JsonValueKind.String)
                throw new DebugException(DebugException.InvalidRequest, "A request is an object with a \"method\".");
            _ = root.TryGetProperty("id", out id);
            _ = root.TryGetProperty("params", out var parameters);
            var method = name.GetString()!;
            if (!welcome)
            {
                welcome = method == Hello && HasToken(parameters);
                if (!welcome)
                    throw new DebugException(DebugException.WrongToken, $"The first request must be {Hello} with the token of this run.");
                Answer(id, _writeHello);
                return true;
            }

            _received(new DebugRequest(this, id, method, parameters));
            return true;
        }
        catch (JsonException e)
        {
            Fail(default, DebugException.ParseError, e.Message);
        }
        catch (DebugException e)
        {
            Fail(id, e.Code, e.Message);
        }

        return welcome;
    }

    private bool HasToken(JsonElement parameters) =>
        parameters.ValueKind == JsonValueKind.Object && parameters.TryGetProperty("token", out var token) && token.ValueKind == JsonValueKind.String
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(token.GetString()!), _token);

    /// <summary>Sends the result that <paramref name="write"/> writes; one that throws a <see cref="DebugException"/> sends that.</summary>
    public void Answer(JsonElement id, Action<Utf8JsonWriter> write)
    {
        lock (_sending)
        {
            try
            {
                Begin(id);
                _writer.WritePropertyName("result"u8);
                write(_writer);
                End();
                return;
            }
            catch (DebugException e)
            {
                Fail(id, e.Code, e.Message);
            }
        }
    }

    public void Fail(JsonElement id, int code, string message)
    {
        lock (_sending)
        {
            Begin(id);
            _writer.WriteStartObject("error"u8);
            _writer.WriteNumber("code"u8, code);
            _writer.WriteString("message"u8, message);
            _writer.WriteEndObject();
            End();
        }
    }

    /// <summary>Sends a message that nobody asked for just now: the values of a watch. Allocates nothing.</summary>
    public void NotifyWatch(int watch, long tick, ReadOnlySpan<byte> values)
    {
        lock (_sending)
        {
            _buffer.ResetWrittenCount();
            _writer.Reset();
            _writer.WriteStartObject();
            _writer.WriteString("jsonrpc"u8, "2.0"u8);
            _writer.WriteString("method"u8, "watch.changed"u8);
            _writer.WriteStartObject("params"u8);
            _writer.WriteNumber("watch"u8, watch);
            _writer.WriteNumber("tick"u8, tick);
            _writer.WritePropertyName("values"u8);
            _writer.WriteRawValue(values, skipInputValidation: true);
            _writer.WriteEndObject();
            End();
        }
    }

    private void Begin(JsonElement id)
    {
        _buffer.ResetWrittenCount();
        _writer.Reset();
        _writer.WriteStartObject();
        _writer.WriteString("jsonrpc"u8, "2.0"u8);
        _writer.WritePropertyName("id"u8);
        if (id.ValueKind == JsonValueKind.Undefined)
            _writer.WriteNullValue();
        else
            id.WriteTo(_writer);
    }

    private void End()
    {
        _writer.WriteEndObject();
        _writer.Flush();
        _buffer.Write("\n"u8);
        try
        {
            for (var rest = _buffer.WrittenSpan; rest.Length > 0;)
                rest = rest[_socket.Send(rest)..];
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException)
        {
            Dispose();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 0)
            _socket.Dispose(); // the reader wakes up with an error
    }
}
