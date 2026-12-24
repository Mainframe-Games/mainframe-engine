namespace MainframeEngine.Tests.Scene;

// Types used by the tests of scenes and resources. They are internal (not private nested) so the source generator registers them,
// exactly like a game's types.

internal enum TestMode
{
    First,
    Second,
    Third,
}

[Flags]
internal enum TestFlags
{
    None = 0,
    A = 1,
    B = 2,
    C = 4,
}

internal sealed class TestResource : Resource
{
    [Export] public int Value { get; set; }
    [Export] public string Label { get; set; } = string.Empty;
    [Export] public TestResource? Next { get; set; }
}

[TypeName("Custom.Renamed")]
internal sealed class RenamedTypeResource : Resource
{
    [Export] public int Value { get; set; }
}
