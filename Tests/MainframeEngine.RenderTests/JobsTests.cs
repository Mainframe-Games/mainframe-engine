using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>
/// The job system in a rendering game (#242, docs/engine/jobs.md): a chain scheduled in the physics step and completed in
/// process gives the right values, and allocates nothing per frame on the main thread or the job workers. The scene checks
/// itself (<c>Scenes/JobsScene.cs</c>).
/// </summary>
public class JobsTests
{
    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    [Fact]
    public void JobsScheduledInPhysicsAndCompletedInProcessAllocateNothing()
    {
        const int warmup = 90, measured = 120;
        var result = HostRunner.Run("jobs", Output("jobs-alloc"), "--alloc", $"{warmup}:{measured}", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Job frames allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
    }
}
