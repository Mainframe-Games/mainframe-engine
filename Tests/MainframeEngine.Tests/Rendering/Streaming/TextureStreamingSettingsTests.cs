namespace MainframeEngine.Tests.Rendering.Streaming;

/// <summary>ADR 0302 phase 2: <c>rendering.textureStreaming</c> and <c>rendering.textureBudgetMB</c> in <c>project.mfproj</c> and on the render server.</summary>
public sealed class TextureStreamingSettingsTests
{
    private static ProjectSettings Parse(string json) =>
        ProjectSettings.Parse(System.Text.Encoding.UTF8.GetBytes(json), "test.mfproj");

    [Fact]
    public void StreamingKeysRoundTripAndAreOmittedAtTheirDefaults()
    {
        var defaults = new ProjectSettings();
        Assert.False(defaults.Rendering.TextureStreaming); // off by default in this release
        Assert.Equal(1024, defaults.Rendering.TextureBudgetMB);
        Assert.DoesNotContain("texture", System.Text.Encoding.UTF8.GetString(defaults.ToJson()), StringComparison.Ordinal);

        var settings = new ProjectSettings();
        settings.Rendering.TextureStreaming = true;
        settings.Rendering.TextureBudgetMB = 512;
        var json = System.Text.Encoding.UTF8.GetString(settings.ToJson());
        Assert.Contains("\"textureStreaming\": true", json, StringComparison.Ordinal);
        Assert.Contains("\"textureBudgetMB\": 512", json, StringComparison.Ordinal);
        var parsed = Parse(json);
        Assert.Equal((true, 512), (parsed.Rendering.TextureStreaming, parsed.Rendering.TextureBudgetMB));

        Assert.Contains("rendering.textureBudgetMB",
            Assert.ThrowsAny<Exception>(() => Parse("""{ "format": 2, "rendering": { "textureBudgetMB": 8 } }""")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderServerValidatesTheBudget()
    {
        using var server = new RenderServer(new MainframeEngine.Tests.Nodes.SpineNodeTests.HeadlessRenderer());
        server.TextureBudgetMB = 64;
        server.TextureStreaming = true;
        Assert.Equal((64, true), (server.TextureBudgetMB, server.TextureStreaming));
        Assert.Throws<ArgumentOutOfRangeException>(() => server.TextureBudgetMB = 15);
        Assert.Equal(default, server.TextureStreamingStats); // no mesh renderer without Vulkan
    }
}
