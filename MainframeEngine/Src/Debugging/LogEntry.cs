using System.Globalization;
using System.Text;

namespace MainframeEngine;

/// <summary>One log message, as handed to every <see cref="ILogSink"/>.</summary>
/// <param name="Level">A single severity flag (<see cref="Log.Level.Debug"/> … <see cref="Log.Level.Fatal"/>).</param>
/// <param name="Timestamp">When it was logged (UTC).</param>
/// <param name="Category">The subsystem (<c>"Audio"</c> for <c>"[Audio] ..."</c>); empty when none was given.</param>
/// <param name="Message">The text, without the <c>[Category] </c> prefix.</param>
/// <param name="CallerMember">The calling member.</param>
/// <param name="CallerFile">The calling source file (full path at compile time).</param>
/// <param name="CallerLine">The calling line.</param>
public readonly record struct LogEntry(
    Log.Level Level,
    DateTime Timestamp,
    string Category,
    string Message,
    string CallerMember,
    string CallerFile,
    int CallerLine)
{
    /// <summary>Who logged it, from <see cref="CallerFile"/> (<see cref="Log.SourceOf"/>): the engine or the game.</summary>
    public LogSource Source => Log.SourceOf(CallerFile);

    /// <summary>The fixed-width tag the console and file sinks print (<c>INFO</c>, <c>WARN</c>, …).</summary>
    public static string LevelTag(Log.Level level) => level switch
    {
        Log.Level.Debug => "Debug",
        Log.Level.Info => "INFO",
        Log.Level.Warning => "WARN",
        Log.Level.Error => "ERROR",
        Log.Level.Fatal => "FATAL",
        _ => "LOG",
    };

    /// <summary>The console and file lines' source tag, padded so the level column lines up: <c>[Engine] </c> or <c>[Game]   </c>.</summary>
    public static string SourceLabel(LogSource source) => source == LogSource.Engine ? "[Engine] " : "[Game]   ";

    /// <summary>The console and file lines' level tag, padded so the message column lines up: <c>[INFO]  </c>, <c>[ERROR] </c>.</summary>
    public static string LevelLabel(Log.Level level) => level switch
    {
        Log.Level.Debug => "[Debug] ",
        Log.Level.Info => "[INFO]  ",
        Log.Level.Warning => "[WARN]  ",
        Log.Level.Error => "[ERROR] ",
        Log.Level.Fatal => "[FATAL] ",
        _ => "[LOG]   ",
    };

    /// <summary>
    /// One line, laid out like the console's: <c>[2026-10-05T12:00:00.123Z] [Engine] [WARN]  Audio: message</c>
    /// (<c>[Game]</c> for the game's own entries; no <c>Name: </c> without a category), plus <c>(File.cs:12 Member)</c>
    /// when <paramref name="includeCallSite"/>. Used by the file sink and tools.
    /// </summary>
    public string Format(bool includeCallSite)
    {
        var builder = new StringBuilder(Message.Length + 64);
        AppendTo(builder, includeCallSite);
        return builder.ToString();
    }

    /// <summary>Appends <see cref="Format"/>'s line to <paramref name="builder"/>.</summary>
    public void AppendTo(StringBuilder builder, bool includeCallSite)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Append('[').Append(Timestamp.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture))
            .Append("] ").Append(SourceLabel(Source)).Append(LevelLabel(Level));
        if (Category.Length > 0)
            builder.Append(Category).Append(": ");
        builder.Append(Message);
        if (includeCallSite && CallerFile.Length > 0)
            builder.Append(" (").Append(Path.GetFileName(CallerFile)).Append(':')
                .Append(CallerLine.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(CallerMember).Append(')');
    }
}

/// <summary>
/// Receives every enabled log message (see <see cref="Log.AddSink"/>). Called on the thread that logged, possibly
/// several at once: implementations must be thread-safe and fast (queue slow work; never block on I/O peers).
/// </summary>
public interface ILogSink
{
    void Write(in LogEntry entry);
}

/// <summary>
/// Splits the engine's <c>"[Category] message"</c> convention. Category strings are interned in a lock-free map
/// looked up by span, so a known category costs no allocation; the message body is one substring.
/// </summary>
internal static class LogCategories
{
    private const int MaxCategoryLength = 48;
    private const int MaxInterned = 1024; // beyond this (a runaway generator of categories) names are not cached
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Interned = new(StringComparer.Ordinal);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> Lookup =
        Interned.GetAlternateLookup<ReadOnlySpan<char>>();

    /// <summary>The category of <paramref name="message"/> (empty when it has none) and the rest of the text.</summary>
    public static string Split(string message, out string body)
    {
        body = message;
        if (message.Length < 3 || message[0] != '[')
            return string.Empty;
        var end = message.AsSpan(1, Math.Min(message.Length - 1, MaxCategoryLength + 1)).IndexOf(']');
        if (end <= 0)
            return string.Empty;
        var name = message.AsSpan(1, end);
        if (name.ContainsAny(' ', '\t', '['))
            return string.Empty;
        var rest = end + 2; // past "]"
        if (rest < message.Length && message[rest] == ' ')
            rest++;
        else if (rest < message.Length && message[rest] != '\t')
            return string.Empty; // "[x]y" is not a category prefix

        while (rest < message.Length && message[rest] == '\t')
            rest++;
        body = rest >= message.Length ? string.Empty : message[rest..];
        return Intern(name);
    }

    public static string Intern(ReadOnlySpan<char> name)
    {
        if (Lookup.TryGetValue(name, out var existing))
            return existing;
        var created = name.ToString();
        return Interned.Count < MaxInterned ? Interned.GetOrAdd(created, created) : created;
    }
}
