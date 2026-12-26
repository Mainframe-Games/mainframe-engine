using MainframeEngine.RenderTests.Host;
using MainframeEngine.RenderTests.Host.Scenes;

namespace MainframeEngine.RenderTests;

/// <summary>
/// The public compute API (docs/shaders/compute.md, GPU-driven rendering phase 1): a pass's results read back on the main
/// thread <see cref="IVulkanContext.MaxFramesInFlight"/> frames later; passes that read what earlier ones wrote (in the same
/// stage and across stages) see it, with the validation gate clean; passes and readback allocate nothing per frame; and a
/// removed pass's buffers and kernel outlive the frames still using them. The scenes check themselves
/// (<c>Scenes/ComputeScenes.cs</c>).
/// </summary>
public class ComputeTests
{
    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);

    private static void AssertClean(HostResult result)
    {
        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
    }

    [Fact]
    public void ComputePassWritesAndReadsBack() =>
        AssertClean(HostRunner.Run("compute-readback", Output("compute-readback"), "--frames", "24", "--hidden"));

    [Fact]
    public void ComputePassBarrierBetweenPasses() =>
        AssertClean(HostRunner.Run("compute-chain", Output("compute-chain"), "--frames", "24", "--hidden"));

    [Fact]
    public void ComputePassesAndReadbackAllocateNothingPerFrame()
    {
        const int warmup = 90, measured = 120;
        var result = HostRunner.Run("compute-chain", Output("compute-chain-alloc"), "--alloc", $"{warmup}:{measured}", "--hidden");

        AssertClean(result);
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Compute frames allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
    }

    [Fact]
    public void EachComputePassIsAGpuZoneNamedAfterIt()
    {
        var result = HostRunner.Run("compute-chain", Output("compute-chain-zones"), "--frames", "40", "--hidden", "--profile");
        AssertClean(result);
        if (!result.GpuTimestampsSupported)
            Assert.Skip($"{result.DeviceName} has no timestamps on its graphics queue: zones record debug labels only.");

        // Before the shadows: Fill, then Double; after the prepass (before the main pass): Double again.
        string[] expected = ["Fill", "Double", "Shadows", "Double again", "Main pass"];
        var order = result.GpuZoneOrder;
        var positions = expected.Select(name => order.IndexOf(name)).ToArray();
        Assert.True(positions.All(p => p >= 0), $"Missing zones: {string.Join(", ", expected.Where(n => !order.Contains(n)))}; got {string.Join(", ", order)}.");
        Assert.True(positions.SequenceEqual(positions.Order()), $"Zones out of order: {string.Join(", ", order)}.");
    }

    [Fact]
    public void ComputePassDisposeDefersToDeletions() =>
        AssertClean(HostRunner.Run("compute-dispose", Output("compute-dispose"), "--frames", "20", "--hidden"));

    [Fact]
    public void ComputeBufferResizeKeepsContents() =>
        AssertClean(HostRunner.Run("compute-resize", Output("compute-resize"), "--frames", "20", "--hidden"));

    [Fact]
    public void ComputeFramesAfterAResizeAllocateNothing()
    {
        const int warmup = 30, measured = 120;
        var result = HostRunner.Run("compute-resize", Output("compute-resize-alloc"), "--alloc", $"{warmup}:{measured}", "--hidden");

        AssertClean(result);
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Frames after a resize allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
    }

    [Fact]
    public void ATextureAPassWritesDisplacesAMeshTheSameFrame()
    {
        const uint Flat = ComputeTextureScene.FlatFrame, Wave = ComputeTextureScene.WaveFrame;
        var result = HostRunner.Run("compute-texture", Output("compute-texture"), "--capture", $"{Flat},{Wave}", "--frames", "22", "--hidden");
        AssertClean(result);
        Gates.AssertMatchesGolden(result, Flat);
        Gates.AssertMatchesGolden(result, Wave);
    }

    [Fact]
    public void AComputeTextureUnderTaaIsValidationClean() =>
        AssertClean(HostRunner.Run("compute-texture-taa", Output("compute-texture-taa"), "--frames", "14", "--hidden"));

    [Fact]
    public void ComputeTextureFramesAllocateNothing()
    {
        const int warmup = 30, measured = 120;
        var result = HostRunner.Run("compute-texture", Output("compute-texture-alloc"), "--alloc", $"{warmup}:{measured}", "--hidden");

        AssertClean(result);
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"Compute texture frames allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
    }

    [Fact]
    public void AComputeTextureDisposedWhileAMaterialSamplesItIsClean() =>
        AssertClean(HostRunner.Run("compute-texture-dispose", Output("compute-texture-dispose"), "--frames", "20", "--hidden"));
}
