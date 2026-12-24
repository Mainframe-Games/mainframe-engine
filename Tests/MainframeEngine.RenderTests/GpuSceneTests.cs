using System.Globalization;
using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>#442 (ADR 0410): the main view culled on the GPU draws what the CPU's culling draws.</summary>
public class GpuSceneTests
{
    [Fact]
    public void GpuSceneCullMatchesCpuReference()
    {
        // The scene changes hundreds of instances and the camera every few frames, reads back what the GPU draws and compares it itself.
        var result = HostRunner.Run("gpu-scene", Output("gpu-scene"), "--frames", "100", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
    }

    [Fact]
    public void GpuSceneFramesAllocateNothing()
    {
        const int warmup = 60, measured = 240;
        var result = HostRunner.Run("gpu-scene", Output("gpu-scene-alloc"), "--count", "5000", "--alloc", $"{warmup}:{measured}", "--hidden");

        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures.Take(5))); // only what moved is uploaded
        Assert.True(result.MeshGpuInstances > 0, "the GPU culled nothing");
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"frames culled on the GPU allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }

    /// <summary>The scenes check the requests themselves, which come from the GPU here (docs/rendering/gpu-scene.md#texture-streaming).</summary>
    [Theory]
    [InlineData("texture-requests", "--frames", "10")]
    [InlineData("texture-streaming", "--frames", "241")]
    [InlineData("texture-streaming-walk", "--count", "1", "--alloc", "150:450")]
    public void TexturesAskForTheSameDetailCulledOnTheGpu(string scene, params string[] arguments)
    {
        var result = HostRunner.RunWithEnvironment(new Dictionary<string, string> { ["RENDER_GPU_CULLING"] = "1" }, scene, Output($"gpu-scene-{scene}"),
            ["--hidden", .. arguments]);

        Assert.True(result.MeshGpuInstances > 0, "the GPU culled nothing");
        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Assert.True(result.AllocatedBytes is null or 0, $"frames allocated {result.AllocatedBytes} managed bytes over {result.MeasuredFrames} frames.");
        Gates.AssertValidationClean(result);
    }

    /// <summary>
    /// Whole scenes with the main view culled on the GPU, against the same culled on the CPU. The checks some of them make themselves are left to their own tests: they
    /// read the CPU's draw lists, or run in a later frame.
    /// </summary>
    [Theory]
    [InlineData("lod", 6)]
    [InlineData("instances", 6)]
    [InlineData("materials", 6)] // next passes, cutouts, blended ones
    [InlineData("decals", 20)] // the GPU finds the decals of each instance
    [InlineData("shadow-lights", 6)]
    [InlineData("shadow-cutout", 6)]
    [InlineData("far-shadow", 10)] // coarse passes
    [InlineData("shadow-staggered", 10)] // cascades that are kept from earlier frames
    [InlineData("tree-shadow-handoff", 6)] // casters that are fine or coarse only
    [InlineData("velocity", 20, "--prepass")] // last frame's matrices in the depth prepass
    [InlineData("taa-ghost", 20)]
    [InlineData("visibility-fade", 20)] // what fades stays on the CPU
    [InlineData("spatial-shaders", 20)] // a game's shaders
    [InlineData("render-origin", 6)] // instances relative to an origin
    [InlineData("picking", 6)] // the object-ID pass
    [InlineData("pbr", 6)]
    [InlineData("gltf", 6)]
    public void AWholeSceneLooksTheSameCulledOnTheGpu(string scene, int frame, params string[] arguments)
    {
        var cpu = Render(scene, frame, arguments, gpu: false);
        var gpu = Render(scene, frame, arguments, gpu: true);

        Assert.True(gpu.MeshGpuInstances > 0, "the GPU culled nothing");
        var result = ImageComparison.Compare(Png.ReadRgba8(cpu.Captures.Single().Path), Png.ReadRgba8(gpu.Captures.Single().Path));
        TestContext.Current.SendDiagnosticMessage($"{result.DifferingPercent:F3} % of the pixels differ, by up to {result.MaxChannelDelta}");
        Assert.True(ImageComparison.IsMatch(result, 0.05), $"{result.DifferingPercent:F3} % of the pixels differ, by up to {result.MaxChannelDelta}");
    }

    private static HostResult Render(string scene, int frame, string[] arguments, bool gpu)
    {
        var environment = new Dictionary<string, string> { ["RENDER_GPU_CULLING"] = gpu ? "1" : "0" }; // read by RenderTestGame
        var result = HostRunner.RunWithEnvironment(environment, scene, Output($"gpu-scene-{(gpu ? "gpu" : "cpu")}-{scene}"),
            ["--capture", frame.ToString(CultureInfo.InvariantCulture), "--hidden", .. arguments]);
        Gates.AssertValidationClean(result);
        return result;
    }

    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);
}
