using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>#361: draw lists built from the render world equal the ones built by asking every node.</summary>
public class RenderExtractionTests
{
    [Fact]
    public void RenderExtractionMatchesNodePath()
    {
        // The scene changes nodes at random every frame and compares both lists itself.
        var result = HostRunner.Run("render-extraction", Path.Combine(RenderTestEnvironment.ArtifactsDirectory, "render-extraction"),
            "--frames", "240", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
    }
}
