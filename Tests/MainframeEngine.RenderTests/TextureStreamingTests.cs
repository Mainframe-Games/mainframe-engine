using MainframeEngine.RenderTests.Host;
using MainframeEngine.RenderTests.Host.Scenes;

namespace MainframeEngine.RenderTests;

/// <summary>
/// ADR 0302, texture streaming phase 2: KTX2 mips stream under <c>textureStreaming</c> and a budget. The scene checks every
/// frame that a streamed texture starts at its tail, moves one level per swap and stays in the budget, and that resident
/// levels follow the requested ones; the golden shows the finest levels of the wall the camera turned to.
/// </summary>
public class TextureStreamingTests
{
    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    [Fact]
    public void ResidentMipsFollowRequestsOneLevelPerSwapInsideTheBudget()
    {
        var frame = TextureStreamingScene.EndFrame.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var result = HostRunner.Run("texture-streaming", Output("texture-streaming"), "--frames", (TextureStreamingScene.EndFrame + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--capture", frame, "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
        Gates.AssertMatchesGolden(result, TextureStreamingScene.EndFrame);
    }

    [Fact]
    public void StreamingFramesAllocateNothingWithAMovingCamera()
    {
        const int warmup = 150, measured = 450; // three turns: gains, stale drops and reads in the measured frames
        var result = HostRunner.Run("texture-streaming-walk", Output("texture-streaming-walk"), "--count", "1", "--alloc", $"{warmup}:{measured}", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Texture streaming frames allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }
}
