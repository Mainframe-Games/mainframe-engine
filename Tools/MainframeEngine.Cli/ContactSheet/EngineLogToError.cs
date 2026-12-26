namespace MainframeEngine.Cli.ContactSheet;

/// <summary>
/// The engine logs to stdout, which carries mfe's own output (and <c>--json</c>). Until this is disposed, its warnings and errors go to stderr and the rest nowhere.
/// </summary>
internal sealed class EngineLogToError : ILogSink, IDisposable
{
    private readonly TextWriter _error;
    private readonly bool _consoleWasOn;

    private EngineLogToError(TextWriter error)
    {
        _error = error;
        _consoleWasOn = Log.RemoveSink(Log.ConsoleSink);
        Log.AddSink(this);
    }

    public static EngineLogToError Redirect(TextWriter error) => new(error);

    public void Write(in LogEntry entry)
    {
        if (entry.Level is Log.Level.Warning or Log.Level.Error or Log.Level.Fatal)
            lock (_error)
                _error.WriteLine($"mfe: render {LogEntry.LevelTag(entry.Level)} {entry.Category}: {entry.Message}");
    }

    public void Dispose()
    {
        Log.RemoveSink(this);
        if (_consoleWasOn)
            Log.AddSink(Log.ConsoleSink);
    }
}
