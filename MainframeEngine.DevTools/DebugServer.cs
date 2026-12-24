using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;

namespace MainframeEngine.DevTools;

/// <summary>
/// Answers debug requests about the running game (docs/tools/debug-link.md): it listens on 127.0.0.1 only, and a client needs the token of the run. Threads
/// read the sockets; the main thread answers, in order, before a frame. A request that takes frames (<c>run.step</c>) holds up those after it.
/// </summary>
[SuppressMessage("Performance", "CA1812", Justification = "The engine makes it, by name.")]
internal sealed class DebugServer : IDebugServer
{
    /// <summary>Goes up when a client of an older one no longer understands the answers.</summary>
    public const int Protocol = 1;

    /// <summary>What <c>mfe debug</c> reads the port and the token from, beside the run report.</summary>
    public const string FileName = "debug.json";

    private const int MaxConnections = 8;

    private readonly DebugTarget _target;
    private readonly Socket _listener = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
    private readonly ConcurrentQueue<DebugRequest> _requests = new();
    private readonly List<DebugConnection> _connections = []; // under its own lock
    private readonly DebugMethods _methods;
    private readonly string? _file;
    private (DebugRequest Request, DebugReply Reply)? _pending;
    private volatile bool _disposed;

    public DebugServer(DebugTarget target)
    {
        _target = target;
        _methods = new DebugMethods(target);
        Token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        _listener.Bind(new IPEndPoint(IPAddress.Loopback, target.Options.DebugPort ?? 0));
        _listener.Listen();
        Port = ((IPEndPoint)_listener.LocalEndPoint!).Port;
        if (target.Options.ReportPath is { } report)
            WriteFile(_file = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report))!, FileName));
        Log.Info(_file is null
            ? $"[Debug] Listening on 127.0.0.1:{Port}: mfe debug --port {Port} --token {Token} run.status"
            : $"[Debug] Listening on 127.0.0.1:{Port} (the token is in {_file}).");
        new Thread(Accept) { IsBackground = true, Name = "Debug link" }.Start();
    }

    public int Port { get; }

    public string Token { get; }

    // Only this user can read it. Moved into place, so nobody reads half of it.
    private void WriteFile(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var file = new FileStream(path + ".tmp", options))
        using (var json = new Utf8JsonWriter(file, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteNumber("port", Port);
            json.WriteString("token", Token);
            json.WriteNumber("process", Environment.ProcessId);
            json.WriteString("project", _target.Settings.Name);
            json.WriteEndObject();
        }

        File.Move(path + ".tmp", path, overwrite: true);
    }

    private void Accept()
    {
        while (!_disposed)
        {
            try
            {
                Add(_listener.Accept());
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                if (_disposed || e is ObjectDisposedException)
                    return;
            }
        }
    }

    private void Add(Socket socket)
    {
        var connection = new DebugConnection(socket, Token, WriteHello, Received);
        lock (_connections)
        {
            _connections.RemoveAll(static c => c.IsClosed);
            if (_disposed || _connections.Count == MaxConnections)
            {
                connection.Dispose();
                return;
            }

            _connections.Add(connection);
        }

        new Thread(connection.Read) { IsBackground = true, Name = "Debug link client" }.Start();
    }

    private void WriteHello(Utf8JsonWriter json)
    {
        json.WriteStartObject();
        json.WriteNumber("protocol", Protocol);
        json.WriteString("engine", EngineInfo.Version);
        json.WriteString("project", _target.Settings.Name);
        json.WriteEndObject();
    }

    // On a reader's thread.
    private void Received(DebugRequest request)
    {
        _requests.Enqueue(request);
        _target.Tree.Frames.Request(); // a game that draws on demand may be waiting
    }

    public void Update()
    {
        if (_pending is { } pending)
        {
            RunSession.Current?.SkipAllocations();
            if (!pending.Reply.IsReady!())
            {
                _target.Tree.Frames.Request();
                return;
            }

            _pending = null;
            pending.Request.Connection.Answer(pending.Request.Id, pending.Reply.Write);
        }

        while (_pending is null && _requests.TryDequeue(out var request))
        {
            RunSession.Current?.SkipAllocations(); // answering allocates; the game did not
            Answer(request);
        }

        _methods.Watches.Update();
    }

    public void BeforeStep() => _methods.SendInput();

    private void Answer(DebugRequest request)
    {
        var connection = request.Connection;
        try
        {
            var reply = _methods.Call(request);
            if (reply.IsReady is null)
                connection.Answer(request.Id, reply.Write);
            else
                _pending = (request, reply);
        }
        catch (DebugException e)
        {
            connection.Fail(request.Id, e.Code, e.Message);
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException or IOException or ArgumentException or FormatException
                                      or NotSupportedException or KeyNotFoundException or UnauthorizedAccessException)
        {
            connection.Fail(request.Id, DebugException.Failed, string.Create(CultureInfo.InvariantCulture, $"{request.Method}: {e.Message}"));
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _listener.Dispose();
        lock (_connections)
        {
            foreach (var connection in _connections)
                connection.Dispose();
            _connections.Clear();
        }

        _methods.Dispose();
        if (_file is not null)
            File.Delete(_file);
    }
}
