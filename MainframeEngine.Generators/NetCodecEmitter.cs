namespace MainframeEngine.Generators;

/// <summary>The statements that write a value for the network and read it.</summary>
internal static class NetCodecEmitter
{
    private const string Codec = "global::MainframeEngine.Networking.NetCodec";

    internal static string WriteStatement(NetValueModel value, string expression, string writer) => value.Kind switch
    {
        NetCodecKind.Enum => $"{Codec}.Write({writer}, ({value.UnderlyingType}){expression});",
        NetCodecKind.Transferable => $"{Codec}.WriteValue({writer}, in {expression});",
        _ => $"{Codec}.Write({writer}, {expression});",
    };

    internal static string ReadStatement(NetValueModel value, string variable, string reader) => value.Kind switch
    {
        NetCodecKind.Enum => $"{Codec}.Read({reader}, out {value.UnderlyingType} {variable}Raw); var {variable} = ({value.Type}){variable}Raw;",
        NetCodecKind.Transferable => $"{Codec}.ReadValue({reader}, out {value.Type} {variable});",
        _ => $"{Codec}.Read({reader}, out {value.Type} {variable});",
    };
}
