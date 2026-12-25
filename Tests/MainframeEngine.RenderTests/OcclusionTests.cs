using System.Globalization;
using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>#444: what the GPU leaves out of the main view because it was behind something in the last frame (docs/rendering/gpu-scene.md#occlusion).</summary>
public class OcclusionTests
{
    /// <summary>
    /// The scene counts what is drawn: nothing behind a wall, all of it a frame after the wall went and in the frame the camera jumps, and always a box that runs away.
    /// </summary>
    [Fact]
    public void OcclusionCullsHiddenInstancesAndRevealsThemWithinOneFrame()
    {
        var result = HostRunner.Run("occlusion", Output("occlusion"), "--frames", "76", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
    }

    [Fact]
    public void OcclusionNoFalseCulls()
    {
        // A walk along a street and round a corner. What comes out from behind a house may be a frame late: a few pixels.
        AssertSame("occlusion-street", ["60", "100", "120", "140", "160", "180", "200", "220"]);
    }

    [Theory]
    [InlineData("occlusion-street", 100, 0.05)] // every frame of the walk round the corner
    [InlineData("occlusion-street-fast", 20, 0.05)] // a run round the block, four times as fast, turning by up to 30 degrees a frame
    public void NothingPopsInAMovingStreet(string scene, int first, double maxPercent) =>
        AssertSame(scene, [.. Enumerable.Range(first, 120).Select(static f => f.ToString(CultureInfo.InvariantCulture))], maxPercent);

    [Fact]
    public void OcclusionHidesNothingInSightOfACameraThatStandsStill()
    {
        // The scene of the walk stands still from frame 220 on: nothing is late any more, so not one pixel may be missing.
        AssertSame("occlusion-street", ["225"], maxPercent: 0);
    }

    [Theory]
    [InlineData("shadow-lights", "6")] // what is hidden still casts
    [InlineData("far-shadow", "10")]
    [InlineData("taa-ghost", "20")] // a jittered depth
    [InlineData("render-origin", "6")]
    [InlineData("picking", "6")] // the object-ID pass
    [InlineData("spatial-shaders", "20")]
    [InlineData("materials", "6")]
    public void AWholeSceneLooksTheSame(string scene, string frame) => AssertSame(scene, [frame]);

    [Fact]
    public void OcclusionFramesAllocateNothing()
    {
        const int warmup = 60, measured = 120;
        var result = Run(occlusion: true, "gpu-scene", "--count", "5000", "--alloc", $"{warmup}:{measured}");

        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"frames allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
    }

    private static void AssertSame(string scene, string[] frames, double maxPercent = 0.05)
    {
        string[] arguments = ["--capture", string.Join(',', frames), "--prepass"];
        var without = Run(occlusion: false, scene, arguments);
        var with = Run(occlusion: true, scene, arguments);

        Assert.True(with.MeshGpuInstances > 0, "the GPU culled nothing");
        Assert.Equal(frames.Length, with.Captures.Count);
        foreach (var (a, b) in without.Captures.Zip(with.Captures))
        {
            var result = ImageComparison.Compare(Png.ReadRgba8(a.Path), Png.ReadRgba8(b.Path));
            TestContext.Current.SendDiagnosticMessage(string.Create(CultureInfo.InvariantCulture, $"{b.Path}: {result.DifferingPercent:F3} % differ, by up to {result.MaxChannelDelta}"));
            Assert.True(ImageComparison.IsMatch(result, maxPercent), $"{b.Path}: {result.DifferingPercent:F3} % of the pixels differ, by up to {result.MaxChannelDelta}");
        }
    }

    private static HostResult Run(bool occlusion, string scene, params string[] arguments)
    {
        var environment = new Dictionary<string, string> { ["RENDER_GPU_CULLING"] = "1", ["RENDER_OCCLUSION_CULLING"] = occlusion ? "1" : "0" }; // read by RenderTestGame
        var result = HostRunner.RunWithEnvironment(environment, scene, Output($"occlusion-{(occlusion ? "on" : "off")}-{scene}"), ["--hidden", .. arguments]);
        Gates.AssertValidationClean(result);
        return result;
    }

    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);
}
