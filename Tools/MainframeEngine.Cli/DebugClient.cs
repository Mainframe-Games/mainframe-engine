using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace MainframeEngine.Cli;

/// <summary>A connection to the debug server of a running game (docs/tools/debug-link.md).</summary>
internal sealed class DebugClient : IDisposable
{
    /// <summary>What a run with <c>--debug-port</c> writes beside its report, and removes when it ends.</summary>
    public const string FileName = "debug.json";

    private readonly TcpClient _client = new();
    private readonly StreamReader _reader;
    private readonly NetworkStream _stream;
    private int _lastId;

    /// <exception cref="SocketException">Nothing listens on the port.</exception>
    /// <exception cref="InputException">The token is not that of the run.</exception>
    public DebugClient(int port, string token)
    {
        try
        {
            _client.Connect(IPAddress.Loopback, port);
            _client.NoDelay = true;
            _stream = _client.GetStream();
            _reader = new StreamReader(_stream, new UTF8Encoding(false));
            Call("rpc.hello", [("token", JsonSerializer.SerializeToElement(token))]);
        }
        catch
        {
            _client.Dispose();
            throw;
        }
    }

    /// <summary>The port and token in a run's folder; null while there is none.</summary>
    public static (int Port, string Token)? ReadFile(string folder)
    {
        try
        {
            var file = JsonElement.Parse(File.ReadAllBytes(Path.Combine(folder, FileName)));
            return (file.GetProperty("port").GetInt32(), file.GetProperty("token").GetString()!);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Asks and waits for the answer; what a watch sends meanwhile is passed over.</summary>
    /// <exception cref="InputException">The game answered with an error, or closed the connection.</exception>
    public JsonElement Call(string method, IReadOnlyList<(string Name, JsonElement Value)> parameters)
    {
        var id = ++_lastId;
        using (var buffer = new MemoryStream())
        {
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                json.WriteString("jsonrpc", "2.0");
                json.WriteNumber("id", id);
                json.WriteString("method", method);
                json.WriteStartObject("params");
                foreach (var (name, value) in parameters)
                {
                    json.WritePropertyName(name);
                    value.WriteTo(json);
                }

                json.WriteEndObject();
                json.WriteEndObject();
            }

            buffer.WriteByte((byte)'\n');
            _stream.Write(buffer.GetBuffer(), 0, (int)buffer.Length);
        }

        while (true)
        {
            var message = Read();
            if (!message.TryGetProperty("id", out var answered))
                continue;
            if (message.TryGetProperty("error", out var error))
                throw new InputException(error.GetProperty("message").GetString() ?? "The game answered with an error.");
            if (answered.ValueKind == JsonValueKind.Number && answered.GetInt32() == id)
                return message.GetProperty("result");
        }
    }

    /// <summary>What the game sends next within <paramref name="limit"/>, or null.</summary>
    public JsonElement? Next(TimeSpan limit)
    {
        _stream.ReadTimeout = Math.Max(1, (int)limit.TotalMilliseconds);
        try
        {
            return Read();
        }
        catch (IOException e) when (e.InnerException is SocketException { SocketErrorCode: SocketError.TimedOut or SocketError.WouldBlock })
        {
            return null;
        }
        finally
        {
            _stream.ReadTimeout = Timeout.Infinite;
        }
    }

    private JsonElement Read() =>
        JsonElement.Parse(_reader.ReadLine() ?? throw new InputException("The game closed the connection: it has ended."));

    public void Dispose()
    {
        _reader?.Dispose();
        _client.Dispose();
    }
}
