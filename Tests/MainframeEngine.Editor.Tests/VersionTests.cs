namespace MainframeEngine.Editor.Tests;

public sealed class VersionTests
{
    [Fact]
    public void TheEditorShowsItsOwnVersion()
    {
        // ADR 0289: the editor has its own version line; EngineInfo.Version is the engine it was built against.
        Assert.Equal("v" + EditorInfo.Version, EditorBrand.Version);
        Assert.Equal("Mainframe Editor v" + EditorInfo.Version, EditorBrand.NameWithVersion);
        Assert.DoesNotContain("+", EditorInfo.Version, StringComparison.Ordinal);
    }
}
