using System.Diagnostics.CodeAnalysis;

namespace MainframeEngine.DevTools;

/// <summary>A request that cannot be answered, with its JSON-RPC error code.</summary>
[SuppressMessage("Design", "CA1032", Justification = "Always made with a code and a message.")]
internal sealed class DebugException(int code, string message) : Exception(message)
{
    public const int ParseError = -32700;
    public const int InvalidRequest = -32600;
    public const int NoSuchMethod = -32601;
    public const int InvalidParams = -32602;
    public const int Failed = -32000;
    public const int WrongToken = -32001;

    public int Code => code;

    public static DebugException Params(string message) => new(InvalidParams, message);
}
