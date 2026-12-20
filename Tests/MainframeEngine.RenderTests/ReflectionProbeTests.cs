using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>ADR 0307: reflection probes. Validation-clean, matching goldens, allocation-free while capturing.</summary>
public class ReflectionProbeTests
{
    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    [Fact]
    public void AMirrorInsideAProbeReflectsItsSurroundings()
    {
        // The capture takes six frames; frame 10 shows it, red on the mirror's right, green on its left.
        var result = HostRunner.Run("reflection-probe", Output("reflection-probe"), "--capture", "10", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
        Gates.AssertMatchesGolden(result, 10);
    }

    [Fact]
    public void WithoutAProbeTheMirrorReflectsTheSky()
    {
        var result = HostRunner.Run("reflection-probe", Output("reflection-probe-none"), "--count", "1", "--capture", "10", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
    }

    [Fact]
    public void UpdateRecapturesTheProbe()
    {
        // The red wall turns blue on frame 12 and the probe is updated: frame 24 reflects blue.
        var result = HostRunner.Run("reflection-probe", Output("reflection-probe-update"), "--count", "2", "--capture", "24", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
        Gates.AssertMatchesGolden(result, 24);
    }

    [Fact]
    public void CapturingEveryFrameAllocatesNothing()
    {
        const int warmup = 60, measured = 240;
        var result = HostRunner.Run("reflection-probe", Output("reflection-probe-alloc"), "--count", "3", "--alloc", $"{warmup}:{measured}", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0,
            $"Reflection probe captures allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }
}
